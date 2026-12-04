using System.Globalization;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.StockOptimisation;

/// <summary>
/// Settings › Stock optimisation (0.38.0): service levels per class, history, lead time, ordering, slow and obsolete days, the critical-spare minimum,
/// the class of unlinked parts and whether changes need approval. Saving does not recalculate: the next daily run, or Recalculate now, uses the new values.
/// </summary>
public static class StockSettingsEndpoints
{
    internal const string HistoryRange = "Enter between 6 and 36 months.";
    internal const string LeadTimeRange = "Enter between 1 and 365 days.";
    internal const string CoverRange = "Enter between 7 and 365 days.";
    internal const string CostRange = "Enter a cost of 0 or more.";
    internal const string HoldingRange = "Enter between 1 and 100 per cent.";
    internal const string SlowRange = "Enter between 30 and 730 days.";
    internal const string SlowHistory = "Must be at most {0} days (the history length).";
    internal const string ObsoleteRange = "Must be more than the slow-moving days, up to 1825.";
    internal const string MinimumRange = "Enter between 1 and 100.";
    internal const string ClassChoice = "Choose a class.";
    internal const string ApprovalChoice = "Choose whether changes need approval.";
    internal const string ServiceLevelChoice = "Give each class one of these service levels: {0}.";

    /// <summary>The form as sent: every field is required; <see cref="ServiceLevels"/> holds all four classes by name ("Low", "Medium", "High", "Critical").</summary>
    public sealed record StockSettingsInput(Dictionary<string, decimal>? ServiceLevels, int? HistoryMonths, int? DefaultLeadTimeDays, int? OrderCoverDays, decimal? OrderingCost,
        int? HoldingRatePercent, int? SlowMovingDays, int? ObsoleteDays, int? CriticalSpareMinimum, Criticality? UnlinkedClass, bool? NeedsApproval);

    public static void MapStockSettingsEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/settings/stock").WithTags("Settings");

        g.MapGet("/", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var settings = await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct);
            return Results.Ok(Completed(settings.Stock));
        }).RequirePermission(Permissions.SettingsManage);

        g.MapPut("/", async (StockSettingsInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var levels = ServiceLevelsOf(input.ServiceLevels);
            var history = input.HistoryMonths is >= 6 and <= 36 ? input.HistoryMonths : null;
            var slow = input.SlowMovingDays is >= 30 and <= 730 ? input.SlowMovingDays : null;
            var v = new Validator()
                .When(levels is null, "serviceLevels", string.Format(ServiceLevelChoice, Choices()))
                .When(history is null, "historyMonths", HistoryRange)
                .When(input.DefaultLeadTimeDays is null or < 1 or > 365, "defaultLeadTimeDays", LeadTimeRange)
                .When(input.OrderCoverDays is null or < 7 or > 365, "orderCoverDays", CoverRange)
                .When(input.OrderingCost is < 0m, "orderingCost", CostRange)
                .When(input.HoldingRatePercent is null or < 1 or > 100, "holdingRatePercent", HoldingRange)
                .When(slow is null, "slowMovingDays", SlowRange)
                .When(slow is { } s && history is { } h && s > h * 30, "slowMovingDays",
                    string.Format(SlowHistory, ((history ?? 0) * 30).ToString(CultureInfo.InvariantCulture)))
                .When(input.ObsoleteDays is null or > 1825 || (slow is { } s2 && input.ObsoleteDays <= s2), "obsoleteDays", ObsoleteRange)
                .When(input.CriticalSpareMinimum is null or < 1 or > 100, "criticalSpareMinimum", MinimumRange)
                .When(input.UnlinkedClass is not { } cls || !Enum.IsDefined(cls), "unlinkedClass", ClassChoice)
                .When(input.NeedsApproval is null, "needsApproval", ApprovalChoice);
            if (!v.IsValid) return v.Problem();

            var t = await db.Tenants.FirstAsync(x => x.Id == db.CurrentTenantId, ct);
            var copy = JsonSerializer.Deserialize<TenantSettings>(JsonSerializer.Serialize(t.Settings))!;
            copy.Stock = new StockSettings
            {
                ServiceLevels = levels!, HistoryMonths = history!.Value, DefaultLeadTimeDays = input.DefaultLeadTimeDays!.Value, OrderCoverDays = input.OrderCoverDays!.Value,
                OrderingCost = input.OrderingCost, HoldingRatePercent = input.HoldingRatePercent!.Value, SlowMovingDays = slow!.Value, ObsoleteDays = input.ObsoleteDays!.Value,
                CriticalSpareMinimum = input.CriticalSpareMinimum!.Value, UnlinkedClass = input.UnlinkedClass!.Value, NeedsApproval = input.NeedsApproval!.Value,
            };
            if (SettingsDiff.Changes(t.Settings, copy, keep: "stock") is { Count: > 0 } changed)
                AuditLog.Event(db, "Tenant", t.Id, "SettingsChanged", changed);
            t.Settings = copy;
            await db.SaveChangesAsync(ct);
            return Results.Ok(Completed(copy.Stock));
        }).RequirePermission(Permissions.SettingsManage);
    }

    /// <summary>"90, 95, 97.5, 98, 99, 99.5".</summary>
    private static string Choices() => string.Join(", ", StockMath.ServiceLevelChoices.Select(c => c.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// The four classes' service levels, Low to Critical, each one of the choices (as the choice, so 97.50 is kept as 97.5); null unless the input names
    /// exactly the four classes, by name, each with a choice.
    /// </summary>
    private static Dictionary<Criticality, decimal>? ServiceLevelsOf(Dictionary<string, decimal>? input)
    {
        if (input is null || input.Count != 4) return null;
        var levels = new Dictionary<Criticality, decimal>();
        foreach (var (name, value) in input)
        {
            if (!Enum.GetNames<Criticality>().Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
            var cls = Enum.Parse<Criticality>(name, ignoreCase: true);
            var choice = StockMath.ServiceLevelChoices.Where(c => c == value).Select(c => (decimal?)c).FirstOrDefault();
            if (choice is null || !levels.TryAdd(cls, choice.Value)) return null;
        }
        return Enum.GetValues<Criticality>().ToDictionary(c => c, c => levels[c]);
    }

    /// <summary>The stored block as the page shows it: every class's service level in order, a missing or unknown one read as the default.</summary>
    private static StockSettings Completed(StockSettings? stored)
    {
        var s = stored ?? new StockSettings();
        var defaults = new StockSettings().ServiceLevels;
        var levels = Enum.GetValues<Criticality>().ToDictionary(c => c,
            c => s.ServiceLevels is { } saved && saved.TryGetValue(c, out var sl) && StockMath.ServiceLevelChoices.Contains(sl) ? sl : defaults[c]);
        return new StockSettings
        {
            ServiceLevels = levels, HistoryMonths = s.HistoryMonths, DefaultLeadTimeDays = s.DefaultLeadTimeDays, OrderCoverDays = s.OrderCoverDays, OrderingCost = s.OrderingCost,
            HoldingRatePercent = s.HoldingRatePercent, SlowMovingDays = s.SlowMovingDays, ObsoleteDays = s.ObsoleteDays, CriticalSpareMinimum = s.CriticalSpareMinimum,
            UnlinkedClass = s.UnlinkedClass, NeedsApproval = s.NeedsApproval,
        };
    }
}
