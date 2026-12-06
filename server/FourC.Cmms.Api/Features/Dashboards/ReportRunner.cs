using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>What running a report gave: its result, "no such report (or choice)", or "not allowed to see it".</summary>
public abstract record ReportOutcome
{
    public sealed record Ok(ReportResult Result) : ReportOutcome;
    public sealed record NotFound : ReportOutcome;
    public sealed record Forbidden : ReportOutcome;
}

/// <summary>
/// The one place a report is run (0.36.0): the reports endpoint, saved reports, dashboards, scheduled e-mails and the BI feed all call it,
/// so a figure is the same wherever it is shown. It runs on the caller's database context, so the caller's sites apply.
/// </summary>
public sealed class ReportRunner(CmmsDbContext db, PermissionService perms, IServiceProvider? services = null)
{
    /// <summary>The year a year report is for when none was chosen: the organization's current year (not UTC's, which differs around New Year).</summary>
    public static int DefaultYear(int? year, DateOnly orgToday) => year ?? orgToday.Year;

    /// <summary>Runs report <paramref name="key"/> for <paramref name="userId"/>. Invalid choices throw a <see cref="DomainException"/>. The result is in <c>Translator.CurrentLanguage</c>.</summary>
    public async Task<ReportOutcome> RunAsync(Guid userId, string key, ReportChoices c, CancellationToken ct)
    {
        var def = Catalog.FirstOrDefault(r => r.Key == key);
        if (def is null) return new ReportOutcome.NotFound();
        if (!(await perms.GetAsync(userId)).Contains(def.Permission)) return new ReportOutcome.Forbidden();
        // The organization's own today (0.29.1), not UTC's: a range left open at the end stops on the organization's date.
        var orgSettings = (await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == db.CurrentTenantId, ct)).Settings;
        var today = Downtime.LocalDay(DateTimeOffset.UtcNow, Downtime.Zone(orgSettings.TimeZone));
        var (f, t) = ReportPeriods.Resolve(c.Preset, c.From, c.To, today);
        if (f > t) throw new DomainException("The start date is after the end date.");
        if (t.DayNumber - f.DayNumber > 3700) throw new DomainException("Choose a period of ten years or less.");
        var allowed = def.Params.FirstOrDefault(p => p.Name == "groupBy");
        var gb = allowed?.Options?.Any(o => o.Value == c.GroupBy) == true ? c.GroupBy : allowed?.Default as string;
        if (def.Params.Any(p => p.Type == "asset") && c.AssetId is null) throw new DomainException(ChooseAsset);
        if (c.AssetId is { } chosen && def.Params.Any(p => p.Type == "asset") && !await db.Assets.AnyAsync(x => x.Id == chosen, ct)) return new ReportOutcome.NotFound();
        // A cost centre the person can't see (another site's) can't be reported on.
        if (c.CostCentreId is { } centre && def.Params.Any(p => p.Type == "costCentre") && !await db.CostCentres.AnyAsync(x => x.Id == centre, ct)) return new ReportOutcome.NotFound();
        var byGroup = def.Params.Any(p => p.Type == "assetGroup") ? c.AssetGroupId : null;
        if (byGroup is { } grp && !await db.AssetGroups.AnyAsync(x => x.Id == grp, ct)) return new ReportOutcome.NotFound();
        // 0.39.0: an asset category, for the FMEA report; one that doesn't exist is refused like an unknown asset group.
        var byCategory = def.Params.Any(p => p.Type == "category") ? c.CategoryId : null;
        if (byCategory is { } cat && !await db.AssetCategories.AnyAsync(x => x.Id == cat, ct)) return new ReportOutcome.NotFound();
        // 0.41.0: a trade, for the Expiring qualifications report; one that doesn't exist is refused like an unknown asset group.
        var byTrade = def.Params.Any(p => p.Type == "trade") ? c.TradeId : null;
        if (byTrade is { } trade && !await db.Trades.AnyAsync(x => x.Id == trade, ct)) return new ReportOutcome.NotFound();
        var y = DefaultYear(c.Year, today);
        if (def.Params.Any(p => p.Type == "year") && y is < 2000 or > 2100) throw new DomainException(ChooseYear);
        // The organization's names for types, priorities, statuses and criticality (0.21.0) label the rows.
        var a = new ReportArgs(f, t, c.SiteId, gb, Math.Clamp(c.Days ?? 180, 1, 3650), c.AssetId, y, c.Components == true, c.CostCentreId, orgSettings, byGroup, byCategory, byTrade, c.ShowEnded);
        ReportResult r = key switch
        {
            "wo-backlog" => await BacklogAsync(db, a, ct),
            "wo-throughput" => await ThroughputAsync(db, a, ct),
            "targets-met" => await TargetsMetAsync(db, a, ct),
            "pm-compliance" => await PmComplianceAsync(db, a, ct),
            "pm-annual-plan" => await PmAnnualPlanAsync(db, a, ct),
            "asset-work-history" => await AssetHistoryAsync(db, a, ct),
            "labor-hours" => await LaborAsync(db, a, ct),
            "requester-satisfaction" => await SatisfactionAsync(db, a, ct),
            "cancelled-work" => await CancelledAsync(db, a, ct),
            "reliability" => await ReliabilityAsync(db, a, ct),
            "failure-pareto" => await FailureParetoAsync(db, a, ct),
            "failure-tree" => await FailureTreeAsync(db, a, ct),
            "responsiveness" => await ResponsivenessAsync(db, a, ct),
            "out-of-limits" => await OutOfLimitsAsync(db, a, ct),
            "downtime" => await DowntimeLogAsync(db, a, ct),
            "maintenance-costs" => await CostsAsync(db, a, ct),
            "budget-vs-actual" => await BudgetReport.BuildAsync(db, a, ct),
            "contracts" => await ContractsAsync(db, a, ct),
            "assets-by-category" => await AssetsAsync(db, a, ct),
            "asset-risk" => await AssetHealthReports.RiskAsync(db, a, ct),
            "maintenance-replacement" => await AssetHealthReports.ReplacementAsync(db, a, ct),
            "fmea" => await Fmea.FmeaReport.RunAsync(db, a, ct),
            "stock-valuation" => await ValuationAsync(db, a, ct),
            "stock-reorder" => await ReorderAsync(db, a, ct),
            "parts-consumption" => await ConsumptionAsync(db, a, ct),
            "dormant-stock" => await DormantAsync(db, a, ct),
            "stock-recommendations" => await StockOptimisation.StockOptimisationReports.RecommendationsAsync(db, a, ct),
            "critical-spares" => await StockOptimisation.StockOptimisationReports.CriticalSparesAsync(db, services ?? throw new InvalidOperationException("The critical spares report needs the service provider."), a, ct),
            "tool-use" => await Tools.ToolReports.ToolUseAsync(db, a, ct),
            "expiring-qualifications" => await Qualifications.PeopleReports.ExpiringAsync(db, a, ct),
            "permit-register" => await Safety.SafetyReports.PermitRegisterAsync(db, a, ct),
            "lockout-log" => await Safety.SafetyReports.LockoutLogAsync(db, a, ct),
            "spend-by-supplier" => await SpendAsync(db, a, ct),
            "open-purchase-orders" => await OpenPoAsync(db, a, ct),
            _ => throw new InvalidOperationException(),
        };
        return new ReportOutcome.Ok(Localized(r));
    }
}

/// <summary>Chooses and orders the columns of a report result (0.36.0), for saved reports and e-mails that show only some.</summary>
public static class ReportColumns
{
    /// <summary>
    /// Keeps the listed columns, in the listed order; unknown and repeated keys are dropped, and each row keeps only those columns' cells.
    /// The chart stays only if its X and every series survive. A null or empty list leaves the report as it is.
    /// </summary>
    public static ReportResult Apply(ReportResult r, IReadOnlyList<string>? columns)
    {
        if (columns is null || columns.Count == 0) return r;
        var byKey = r.Columns.ToDictionary(c => c.Key);
        var kept = columns.Distinct().Where(byKey.ContainsKey).Select(k => byKey[k]).ToList();
        var keys = kept.Select(c => c.Key).ToHashSet();
        var chart = r.Chart is { } ch && keys.Contains(ch.X) && ch.Series.All(keys.Contains) ? ch : null;
        return r with
        {
            Columns = kept,
            Rows = r.Rows.Select(row => row.Where(cell => keys.Contains(cell.Key)).ToDictionary(cell => cell.Key, cell => cell.Value)).ToList(),
            Chart = chart,
        };
    }
}
