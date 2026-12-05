using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Fmea;

/// <summary>How "Make template and PMs" makes PMs for the ticked assets: one PM per asset, or one round per site (a new round every 100 assets).</summary>
public enum AdoptStyle { PerAsset = 1, RoundPerSite = 2 }

/// <summary>One asset the adopt dialog offers.</summary>
public sealed record AdoptAsset(Guid Id, string AssetNumber, string Name);

/// <summary>A site of the adopt dialog with its counted assets of the category, by asset number.</summary>
public sealed record AdoptSite(Guid SiteId, string SiteName, List<AdoptAsset> Assets);

/// <summary>
/// "Make template and PMs". <c>ExistingTemplateId</c> reuses a template (then <c>Code</c> and <c>Name</c> are not used); otherwise <c>Code</c> and <c>Name</c>
/// make a new one from the task. No <c>AssetIds</c> makes the template only. The interval is the task's unless given; the start date is the organization's
/// today and the lead time 7 days unless given.
/// </summary>
public sealed record AdoptInput(Guid? ExistingTemplateId, string? Code, string? Name, List<Guid>? AssetIds, AdoptStyle Style = AdoptStyle.PerAsset, int? Frequency = null,
    FrequencyUnit? Unit = null, DateOnly? StartDate = null, int? LeadDays = null);

public sealed record AdoptRef(Guid Id, string Code);

/// <summary>The template made or reused, and the PMs made (none when no asset was ticked).</summary>
public sealed record AdoptResult(AdoptRef Template, List<AdoptRef> Schedules);

/// <summary>
/// A failure mode's recommended task becomes a work template (new or existing) and PMs for the category's assets the person ticks (0.39.0): one PM per
/// asset, or rounds per site. Everything is made in one transaction: a refused template or PM leaves nothing behind. The assets come through the person's
/// own site filter, so PMs are never made on sites they can't see.
/// </summary>
public static class FmeaAdopt
{
    /// <summary>The most assets one round may list (the PM check's limit).</summary>
    public const int RoundSize = 100;
    /// <summary>The longest PM name (<see cref="PmEndpoints.PmScheduleRules"/>).</summary>
    public const int MaxPmName = 300;
    public const int DefaultLeadDays = 7;
    public const string TemplateDeleted = "This work template was deleted.";
    public const string NoPmForStrategy = "There is no PM for run to failure or redesign; make the template only.";
    public const string NoInterval = "Choose an interval for the PMs.";
    public const string AssetsRefused = "Some ticked assets can't be used: they are not in this category or not on your sites.";
    public const string TooManyPms = "One step can make at most 500 PMs.";
    /// <summary>Between a PM name's template name and its asset or site (an en dash).</summary>
    private const string Dash = " – ";

    public static void Map(RouteGroupBuilder g)
    {
        g.MapGet("/{id:guid}/tasks/{taskId:guid}/adopt-assets", async (Guid id, Guid taskId, CmmsDbContext db, CancellationToken ct) =>
            await FindAsync(db, id, taskId, ct) is { } found ? Results.Ok(await AssetsAsync(db, found.CategoryId, ct)) : Results.NotFound())
            .RequirePermission(Permissions.FmeaManage);

        g.MapPost("/{id:guid}/tasks/{taskId:guid}/adopt", (Guid id, Guid taskId, AdoptInput input, CmmsDbContext db, AccessService access, CancellationToken ct) =>
            AdoptAsync(db, access, id, taskId, input, ct))
            .RequirePermission(Permissions.FmeaManage).RequirePermission(Permissions.PmManage);
    }

    private sealed record Found(string ModeName, Guid CategoryId, FailureModeTask Task);

    private sealed record Existing(Guid Id, string Code, string Name, Guid? TradeId);

    private sealed record Ticked(Guid Id, string AssetNumber, Guid SiteId, string SiteName, Guid? LocationId, bool OnlyWhenStopped);

    /// <summary>One PM to make: an asset of its own (<see cref="Asset"/>) or a round of a site's assets (<see cref="Round"/>), and what follows the template name.</summary>
    private sealed record Plan(string Suffix, Guid SiteId, Ticked? Asset, List<Guid>? Round);

    /// <summary>A PM the schedule check refused: thrown inside the transaction, so the template saved in it is rolled back.</summary>
    private sealed class ScheduleRefused(Validator check) : Exception
    {
        public Validator Check { get; } = check;
    }

    /// <summary>The mode (the organization's, not deleted: its own filters) and its task; the task is only ever found through the mode.</summary>
    private static async Task<Found?> FindAsync(CmmsDbContext db, Guid id, Guid taskId, CancellationToken ct)
    {
        var mode = await db.FailureModes.AsNoTracking().Where(m => m.Id == id).Select(m => new { m.Id, m.Name, m.AssetCategoryId }).FirstOrDefaultAsync(ct);
        if (mode is null) return null;
        var task = await db.FailureModeTasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == taskId && t.FailureModeId == mode.Id, ct);
        return task is null ? null : new Found(mode.Name, mode.AssetCategoryId, task);
    }

    /// <summary>The category's counted assets (not disposed, not spare units) that the person sees: their site filter stays on.</summary>
    private static IQueryable<Asset> Counted(CmmsDbContext db, Guid categoryId) =>
        db.Assets.AsNoTracking().Where(a => a.CategoryId == categoryId && a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit);

    /// <summary>The adopt dialog's list: the counted assets the person sees, grouped by site (sites by name, assets by asset number).</summary>
    private static async Task<List<AdoptSite>> AssetsAsync(CmmsDbContext db, Guid categoryId, CancellationToken ct)
    {
        var rows = await Counted(db, categoryId).OrderBy(a => a.AssetNumber)
            .Select(a => new { a.Id, a.AssetNumber, a.Name, a.NameAr, a.SiteId, SiteName = a.Site!.Name }).ToListAsync(ct);
        return rows.GroupBy(r => r.SiteId)
            .Select(s => new AdoptSite(s.Key, s.First().SiteName, s.Select(a => new AdoptAsset(a.Id, a.AssetNumber, Bilingual.Pick(a.Name, a.NameAr))).ToList()))
            .OrderBy(s => s.SiteName, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.SiteId).ToList();
    }

    internal static async Task<IResult> AdoptAsync(CmmsDbContext db, AccessService access, Guid id, Guid taskId, AdoptInput input, CancellationToken ct)
    {
        if (await FindAsync(db, id, taskId, ct) is not { } found) return Results.NotFound();
        var task = found.Task;
        var v = new Validator();

        // The template: one that is not deleted (an unknown id answers the same), or a new one from the task through the template's own checks.
        PmEndpoints.TaskInput? fresh = null;
        Existing? existing = null;
        if (input.ExistingTemplateId is { } existingId)
        {
            existing = await db.PmTasks.AsNoTracking().Where(t => t.Id == existingId).Select(t => new Existing(t.Id, t.Code, t.Name, t.TradeId)).FirstOrDefaultAsync(ct);
            if (existing is null) { v.Add("existingTemplateId", TemplateDeleted); return v.Problem(); }
        }
        else
        {
            fresh = NewTemplate(input, found);
            var check = await PmEndpoints.ValidateTaskAsync(fresh, null, db, ct);
            if (!check.IsValid) return check.Problem();
        }
        var templateName = existing?.Name ?? fresh!.Name.Trim();
        var tradeId = existing is not null ? existing.TradeId : fresh!.TradeId;

        // The PMs: none without ticked assets.
        var plans = new List<Plan>();
        var (frequency, unit) = (0, FrequencyUnit.Month);
        var ticked = (input.AssetIds ?? []).Distinct().ToList();
        if (ticked.Count > 0)
        {
            if (task.Strategy is FmeaStrategy.RunToFailure or FmeaStrategy.Redesign) { v.Add("assetIds", NoPmForStrategy); return v.Problem(); }
            if ((input.Frequency ?? task.Frequency) is not { } f || (input.Unit ?? task.Unit) is not { } u || !Enum.IsDefined(u)) { v.Add("frequency", NoInterval); return v.Problem(); }
            (frequency, unit) = (f, u);
            // A stop before reading a long list: one PM per asset, or at most 100 assets in each round.
            if (ticked.Count > Bulk.MaxRows * (input.Style == AdoptStyle.RoundPerSite ? RoundSize : 1)) { v.Add("assetIds", TooManyPms); return v.Problem(); }
            // One query under the person's site filter: every ticked asset must be a counted asset of the mode's category that they see.
            var assets = await Counted(db, found.CategoryId).Where(a => ticked.Contains(a.Id)).OrderBy(a => a.AssetNumber)
                .Select(a => new Ticked(a.Id, a.AssetNumber, a.SiteId, a.Site!.Name, a.LocationId, a.OnlyWhenStopped)).ToListAsync(ct);
            if (assets.Count != ticked.Count) { v.Add("assetIds", AssetsRefused); return v.Problem(); }
            plans = input.Style == AdoptStyle.RoundPerSite ? Rounds(assets) : PerAsset(assets);
            if (plans.Count > Bulk.MaxRows) { v.Add("assetIds", TooManyPms); return v.Problem(); }
        }
        var start = input.StartDate ?? OrganizationTime.Today(DateTimeOffset.UtcNow, await OrganizationTime.ZoneOfAsync(db, ct));
        var lead = input.LeadDays ?? DefaultLeadDays;

        try
        {
            var result = await db.InTransactionAsync(async tk =>
            {
                db.ChangeTracker.Clear(); // may run again after a dropped connection: everything is made afresh
                AdoptRef template;
                if (existing is not null) template = new AdoptRef(existing.Id, existing.Code);
                else
                {
                    var made = PmEndpoints.CreateTask(db, fresh!);
                    await db.SaveChangesAsync(tk); // the PM check counts saved templates
                    template = new AdoptRef(made.Id, made.Code);
                }
                var inputs = plans.Select(p => Schedule(p, PmName(templateName, p.Suffix), template.Id, tradeId, frequency, unit, start, lead)).ToList();
                foreach (var i in inputs)
                {
                    var rules = await PmEndpoints.ValidateScheduleAsync(i, null, db, access, tk);
                    if (!rules.IsValid) throw new ScheduleRefused(rules);
                }
                var schedules = new List<PmSchedule>();
                foreach (var i in inputs)
                {
                    var code = await Numbering.NextAsync(db, "PmSchedule", "PM-", 5, n => db.PmSchedules.AllSites().AnyAsync(x => x.Code == n, tk),
                        p => db.PmSchedules.AllSites().Where(x => x.Code.StartsWith(p)).Select(x => x.Code).ToListAsync(tk), tk);
                    schedules.Add(PmEndpoints.CreateSchedule(db, i, code));
                }
                var row = await db.FailureModeTasks.FirstAsync(t => t.Id == task.Id, tk);
                row.PmTaskId = template.Id;
                await db.SaveChangesAsync(tk);
                return new AdoptResult(template, schedules.Select(s => new AdoptRef(s.Id, s.Code)).ToList());
            }, ct);
            return Results.Ok(result);
        }
        catch (ScheduleRefused refused)
        {
            db.ChangeTracker.Clear(); // the rolled-back template is not in the database
            return refused.Check.Problem();
        }
    }

    /// <summary>A new template from the task: the person's code and name, the description that says where it came from, the task's trade, hours and steps.</summary>
    private static PmEndpoints.TaskInput NewTemplate(AdoptInput input, Found found)
    {
        var t = found.Task;
        var steps = FmeaSteps.Read(t.StepsJson).Select(s => new PmEndpoints.StepInput(s.Description, s.Type, s.Unit, DescriptionAr: s.DescriptionAr)).ToList();
        return new PmEndpoints.TaskInput(input.Code ?? "", input.Name ?? "", Description(t.Strategy, t.Description, found.ModeName), t.TradeId, t.EstimatedHours,
            SafetyNotes: null, Steps: null, WorkType: WorkType.Preventive, StepDetails: steps);
    }

    /// <summary>"Inspect: Check bearing noise (failure mode: Bearing seizure)".</summary>
    internal static string Description(FmeaStrategy strategy, string task, string mode) => $"{Label(strategy)}: {task} (failure mode: {mode})";

    /// <summary>The strategy as the template description writes it (English, as the description is).</summary>
    internal static string Label(FmeaStrategy strategy) => strategy switch
    {
        FmeaStrategy.Inspect => "Inspect",
        FmeaStrategy.ConditionCheck => "Condition check",
        FmeaStrategy.Service => "Service",
        FmeaStrategy.Replace => "Replace",
        FmeaStrategy.Test => "Test",
        FmeaStrategy.RunToFailure => "Run to failure",
        FmeaStrategy.Redesign => "Redesign",
        _ => strategy.ToString(),
    };

    /// <summary>One PM per asset, in asset-number order.</summary>
    private static List<Plan> PerAsset(List<Ticked> assets) => assets.Select(a => new Plan($"{Dash}{a.AssetNumber}", a.SiteId, a, null)).ToList();

    /// <summary>Per site (by name), the site's assets in asset-number order, a round for every 100: "– Site A", or "– Site A (1 of 3)" when split.</summary>
    private static List<Plan> Rounds(List<Ticked> assets) => assets.GroupBy(a => a.SiteId)
        .OrderBy(s => s.First().SiteName, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Key)
        .SelectMany(s =>
        {
            var site = s.First().SiteName;
            var chunks = s.Chunk(RoundSize).ToList();
            return chunks.Select((chunk, n) => new Plan(chunks.Count == 1 ? $"{Dash}{site}" : $"{Dash}{site} ({n + 1} of {chunks.Count})", s.Key, null,
                chunk.Select(a => a.Id).ToList()));
        }).ToList();

    /// <summary>The template name, clipped so that it and the suffix fit in a PM name.</summary>
    internal static string PmName(string templateName, string suffix)
    {
        var room = Math.Max(0, MaxPmName - suffix.Length);
        var name = (templateName.Length > room ? templateName[..room].TrimEnd() : templateName) + suffix;
        return name.Length > MaxPmName ? name[..MaxPmName] : name;
    }

    /// <summary>A PM of the adopt: numbered, fixed interval on the scheduled basis, priority Medium, a one-day work period; nothing else set.</summary>
    private static PmEndpoints.ScheduleInput Schedule(Plan p, string name, Guid templateId, Guid? tradeId, int frequency, FrequencyUnit unit, DateOnly start, int lead) =>
        new(Code: null, Name: name, Description: null, SiteId: p.SiteId, LocationId: p.Asset?.LocationId, AssetId: p.Asset?.Id, TradeId: tradeId, Priority: WorkPriority.Medium,
            AssigneeIds: null, PmTaskId: templateId, ExtraTasks: null, Type: PmScheduleType.FixedInterval, Basis: PmBasis.Scheduled, Frequency: frequency, Unit: unit,
            WeekOfMonth: null, DayOfWeek: null, DayOfMonth: null, WorkPeriodDays: 1, WholeMonth: false, LeadDays: lead, StartDate: start, NextDueDate: null,
            MeterId: null, MeterTrigger: null, MeterInterval: null, NextDueReading: null, LowerLimit: null, UpperLimit: null, LowerTaskId: null, UpperTaskId: null,
            TimeBased: false, AssetIds: p.Round, OnlyWhenStopped: p.Asset?.OnlyWhenStopped, MultiAssetMode: p.Round is null ? null : MultiAssetMode.Round);
}
