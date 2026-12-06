using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>
/// What a copy of a safety plan added to a work order, and how many isolation points it left out for being on another site (B6). <c>TypeIds</c>
/// (0.41.0) are the permit types it required, in order: a work order being made passes them to the qualification check, which reads no change tracker.
/// </summary>
public sealed record SafetyCopyResult(int Hazards, int Requirements, int Isolations, int SkippedOffSite, IReadOnlyList<Guid> TypeIds)
{
    public static SafetyCopyResult Nothing { get; } = new(0, 0, 0, 0, []);
    public int Added => Hazards + Requirements + Isolations;
}

/// <summary>
/// 0.40.0: the copy of a work template's and an asset's safety plan onto a work order, at creation (<c>WorkOrderEndpoints.CreateAsync</c>, every
/// caller) and by "Add from the plan". The copy is a snapshot: later plan changes reach a work order only through "Add from the plan" (C5).
/// <list type="bullet">
/// <item>The sources are the template plan of <c>w.PmTaskId</c> and, when the work order lists no round assets, the asset plan of <c>w.AssetId</c>
/// (a round copies its template's plan only, C28); the template's items come first.</item>
/// <item>Only active hazards, permit types and isolation points are copied; points not on the work order's site are left out and counted (B6).</item>
/// <item>Hazards become Check steps that must be answered before the start (<c>BeforeStart</c>, <c>HazardId</c>), numbered after the steps already
/// on the work order; permit types become requirements and points become isolation rows (a snapshot of the point), each with the source it came
/// from. A work order holds at most 30 hazards, 30 isolation points and 5 permit types; the copy stops at those limits.</item>
/// <item>The plans and their points are read whatever the creator's site or branch limits (<c>AllSites</c>; the organization filter stays), so a
/// work order made by a branch-limited person or in the background gets the same copy and the same count of points left out.</item>
/// </list>
/// Nothing is saved here: the caller saves with the rest of its change.
/// </summary>
public static class SafetyPlans
{
    public const int MaxHazards = 30, MaxIsolationPoints = 30, MaxPermitTypes = 5, MaxStepText = 1000;

    internal const string TooManyHazards = "A plan can have at most 30 hazards.";
    internal const string TooManyPoints = "A plan can have at most 30 isolation points.";
    internal const string TooManyTypes = "A plan can have at most 5 permit types.";

    /// <summary>What a work order's safety plan already holds (hazards of its steps, permit types, isolation points) and the next step and row numbers.</summary>
    internal sealed record Present(HashSet<Guid> Hazards, HashSet<Guid> Types, HashSet<Guid> Points, int NextStep, int NextRow);

    /// <summary>What a copy would add, in order, and how many active points of the plans it would leave out for being on another site.</summary>
    internal sealed record Missing(List<Hazard> Hazards, List<(Guid TypeId, SafetySource Source)> Types, List<(IsolationPoint Point, SafetySource Source)> Points, int SkippedOffSite)
    {
        public bool Any => Hazards.Count + Types.Count + Points.Count > 0;
    }

    internal sealed record Source(Guid? HazardId, Guid? PermitTypeId, Guid? IsolationPointId, SafetySource From);

    /// <summary>
    /// Adds the plans' items to <paramref name="w"/> (not saved). <paramref name="onlyMissing"/> is "Add from the plan": what the work order already
    /// holds is read and left out, and counts towards the limits; at creation (false) the work order is new, so only this request's own rows count.
    /// </summary>
    public static async Task<SafetyCopyResult> CopyAsync(CmmsDbContext db, WorkOrder w, bool onlyMissing, CancellationToken ct)
    {
        // The plans first (at most two small reads): with none, as in an organization that has set up nothing, there is nothing to copy and
        // nothing else is read. Every creation comes here, the PM generator's too, whose one context tracks everything its run has made.
        var sources = await SourcesAsync(db, w, ct);
        if (sources.Count == 0) return SafetyCopyResult.Nothing;
        var present = await PresentAsync(db, w, saved: onlyMissing, ct);
        var missing = await MissingAsync(db, w, sources, present, ct);
        var (step, row) = (present.NextStep, present.NextRow);
        foreach (var h in missing.Hazards) db.WorkOrderTasks.Add(HazardStep(h, w.Id, step++));
        foreach (var (typeId, source) in missing.Types) db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { WorkOrderId = w.Id, PermitTypeId = typeId, Source = source });
        foreach (var (point, source) in missing.Points) db.WorkOrderIsolations.Add(Row(point, w.Id, source, row++));
        return new SafetyCopyResult(missing.Hazards.Count, missing.Types.Count, missing.Points.Count, missing.SkippedOffSite,
            missing.Types.Select(t => t.TypeId).ToList());
    }

    /// <summary>"The template's or asset's plan has items this work order doesn't": "Add from the plan" would add something.</summary>
    public static async Task<bool> HasMoreAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct)
    {
        var sources = await SourcesAsync(db, w, ct);
        return sources.Count > 0 && (await MissingAsync(db, w, sources, await PresentAsync(db, w, saved: true, ct), ct)).Any;
    }

    /// <summary>
    /// The plans' items in copy order: the template plan of <c>w.PmTaskId</c>, then, when the work order lists no round assets, the asset plan of
    /// <c>w.AssetId</c>. One read for each it has, none for a work order with neither.
    /// </summary>
    internal static Task<List<Source>> SourcesAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct) =>
        SourcesAsync(db, w.PmTaskId, w.Assets.Count == 0 ? w.AssetId : null, ct);

    /// <summary>The template plan of <paramref name="pmTaskId"/>, then the asset plan of <paramref name="assetId"/> (the caller leaves it out for a round).</summary>
    internal static async Task<List<Source>> SourcesAsync(CmmsDbContext db, Guid? pmTaskId, Guid? assetId, CancellationToken ct)
    {
        var sources = new List<Source>();
        if (pmTaskId is { } templateId)
            sources.AddRange(await db.PmTaskSafetyItems.AsNoTracking().Where(x => x.PmTaskId == templateId && db.PmTasks.Any(t => t.Id == templateId)).OrderBy(x => x.Sequence)
                .Select(x => new Source(x.HazardId, x.PermitTypeId, null, SafetySource.Template)).ToListAsync(ct));
        if (assetId is { } onAsset)
            sources.AddRange(await db.AssetSafetyItems.AllSites().AsNoTracking().Where(x => x.AssetId == onAsset).OrderBy(x => x.Sequence)
                .Select(x => new Source(x.HazardId, x.PermitTypeId, x.IsolationPointId, SafetySource.Asset)).ToListAsync(ct));
        return sources;
    }

    /// <summary>
    /// 0.41.0 (F17): the permit types a new work order's copy would require, for the qualification check before it is saved. The same decision as
    /// <see cref="MissingAsync"/> on a new work order (<see cref="NewTypes"/>): the same sources (<see cref="SourcesAsync(CmmsDbContext, Guid?, Guid?, CancellationToken)"/>;
    /// the caller leaves <paramref name="assetId"/> out for a round), active types only, in plan order, at most <see cref="MaxPermitTypes"/>.
    /// Reads nothing more than the plans and their types; the change tracker isn't touched.
    /// </summary>
    internal static async Task<List<Guid>> PlannedTypeIdsAsync(CmmsDbContext db, Guid? pmTaskId, Guid? assetId, CancellationToken ct)
    {
        var sources = await SourcesAsync(db, pmTaskId, assetId, ct);
        var typeIds = sources.Where(s => s.HazardId is null).Select(s => s.PermitTypeId).OfType<Guid>().Distinct().ToList();
        if (typeIds.Count == 0) return [];
        var active = (await db.PermitTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id) && t.IsActive).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        return NewTypes(sources, active, []).Select(x => x.TypeId).ToList();
    }

    /// <summary>The planned types of a work order as it stands (its template, and its asset unless it lists round assets).</summary>
    internal static Task<List<Guid>> PlannedTypeIdsAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct) =>
        PlannedTypeIdsAsync(db, w.PmTaskId, w.Assets.Count == 0 ? w.AssetId : null, ct);

    /// <summary>
    /// 0.41.0 (F12): the permit types the copies of several new single-asset work orders would require between them (a group PM's children, each its
    /// template and its asset), each decided as <see cref="PlannedTypeIdsAsync(CmmsDbContext, Guid?, Guid?, CancellationToken)"/> decides one. Three
    /// queries whatever the number of work orders: the templates' plans, the assets' plans (whatever the reader's limits) and the types' state.
    /// </summary>
    internal static async Task<List<Guid>> PlannedTypeIdsOfManyAsync(CmmsDbContext db, IReadOnlyCollection<(Guid PmTaskId, Guid AssetId)> plans, CancellationToken ct)
    {
        if (plans.Count == 0) return [];
        var templateIds = plans.Select(p => p.PmTaskId).Distinct().ToList();
        var assetIds = plans.Select(p => p.AssetId).Distinct().ToList();
        var templates = (await db.PmTaskSafetyItems.AsNoTracking().Where(x => templateIds.Contains(x.PmTaskId) && db.PmTasks.Any(t => t.Id == x.PmTaskId))
            .OrderBy(x => x.Sequence).Select(x => new { x.PmTaskId, x.HazardId, x.PermitTypeId }).ToListAsync(ct))
            .ToLookup(x => x.PmTaskId, x => new Source(x.HazardId, x.PermitTypeId, null, SafetySource.Template));
        var assets = (await db.AssetSafetyItems.AllSites().AsNoTracking().Where(x => assetIds.Contains(x.AssetId))
            .OrderBy(x => x.Sequence).Select(x => new { x.AssetId, x.HazardId, x.PermitTypeId, x.IsolationPointId }).ToListAsync(ct))
            .ToLookup(x => x.AssetId, x => new Source(x.HazardId, x.PermitTypeId, x.IsolationPointId, SafetySource.Asset));
        var typeIds = templates.SelectMany(g => g).Concat(assets.SelectMany(g => g)).Where(s => s.HazardId is null).Select(s => s.PermitTypeId).OfType<Guid>()
            .Distinct().ToList();
        if (typeIds.Count == 0) return [];
        var active = (await db.PermitTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id) && t.IsActive).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        return plans.SelectMany(p => NewTypes(templates[p.PmTaskId].Concat(assets[p.AssetId]), active, [])).Select(x => x.TypeId).Distinct().ToList();
    }

    /// <summary>
    /// The permit types of <paramref name="sources"/> a copy adds, in order: an item that names no hazard, of an active type, not yet in
    /// <paramref name="seen"/> (which it fills), while <paramref name="seen"/> holds fewer than <see cref="MaxPermitTypes"/>.
    /// </summary>
    private static List<(Guid TypeId, SafetySource Source)> NewTypes(IEnumerable<Source> sources, IReadOnlySet<Guid> active, HashSet<Guid> seen)
    {
        var types = new List<(Guid TypeId, SafetySource Source)>();
        foreach (var s in sources)
            if (s.HazardId is null && s.PermitTypeId is { } t && active.Contains(t) && seen.Count < MaxPermitTypes && seen.Add(t)) types.Add((t, s.From));
        return types;
    }

    /// <summary>
    /// What the work order holds: the rows this request added and, with <paramref name="saved"/>, the saved ones (read as the person sees the work
    /// order, which they have already loaded).
    /// </summary>
    internal static async Task<Present> PresentAsync(CmmsDbContext db, WorkOrder w, bool saved, CancellationToken ct)
    {
        // This request's rows, read from the change tracker without a DetectChanges pass: each Entries call would otherwise run one over everything
        // the context tracks, which in the PM generator's run grows with every work order made. Rows of these three types become tracked only
        // through an explicit Add (no navigation leads to them), so the Added ones are known without detection.
        var tracker = db.ChangeTracker;
        var detect = tracker.AutoDetectChangesEnabled;
        List<WorkOrderTask> steps;
        List<WorkOrderIsolation> rows;
        HashSet<Guid> types;
        tracker.AutoDetectChangesEnabled = false;
        try
        {
            steps = tracker.Entries<WorkOrderTask>().Where(e => e.State == EntityState.Added && e.Entity.WorkOrderId == w.Id).Select(e => e.Entity).ToList();
            rows = tracker.Entries<WorkOrderIsolation>().Where(e => e.State == EntityState.Added && e.Entity.WorkOrderId == w.Id).Select(e => e.Entity).ToList();
            types = tracker.Entries<WorkOrderPermitRequirement>().Where(e => e.State == EntityState.Added && e.Entity.WorkOrderId == w.Id)
                .Select(e => e.Entity.PermitTypeId).ToHashSet();
        }
        finally
        {
            tracker.AutoDetectChangesEnabled = detect;
        }
        var hazards = steps.Select(t => t.HazardId).OfType<Guid>().ToHashSet();
        var points = rows.Select(r => r.IsolationPointId).ToHashSet();
        var lastStep = steps.Select(t => t.Sequence).DefaultIfEmpty(0).Max();
        var lastRow = rows.Select(r => r.Sequence).DefaultIfEmpty(0).Max();
        if (saved)
        {
            var savedSteps = await db.WorkOrderTasks.AsNoTracking().Where(t => t.WorkOrderId == w.Id).Select(t => new { t.Sequence, t.HazardId }).ToListAsync(ct);
            hazards.UnionWith(savedSteps.Select(t => t.HazardId).OfType<Guid>());
            lastStep = Math.Max(lastStep, savedSteps.Select(t => t.Sequence).DefaultIfEmpty(0).Max());
            types.UnionWith(await db.WorkOrderPermitRequirements.AsNoTracking().Where(r => r.WorkOrderId == w.Id).Select(r => r.PermitTypeId).ToListAsync(ct));
            var savedRows = await db.WorkOrderIsolations.AsNoTracking().Where(i => i.WorkOrderId == w.Id).Select(i => new { i.IsolationPointId, i.Sequence }).ToListAsync(ct);
            points.UnionWith(savedRows.Select(r => r.IsolationPointId));
            lastRow = Math.Max(lastRow, savedRows.Select(r => r.Sequence).DefaultIfEmpty(0).Max());
        }
        return new Present(hazards, types, points, lastStep + 1, lastRow + 1);
    }

    /// <summary>What of <paramref name="sources"/> (from <see cref="SourcesAsync(CmmsDbContext, WorkOrder, CancellationToken)"/>) the work order doesn't hold yet, within the limits.</summary>
    internal static async Task<Missing> MissingAsync(CmmsDbContext db, WorkOrder w, IReadOnlyList<Source> sources, Present present, CancellationToken ct)
    {
        if (sources.Count == 0) return new Missing([], [], [], 0);

        var hazardIds = sources.Select(s => s.HazardId).OfType<Guid>().Distinct().ToList();
        var typeIds = sources.Select(s => s.PermitTypeId).OfType<Guid>().Distinct().ToList();
        var pointIds = sources.Select(s => s.IsolationPointId).OfType<Guid>().Distinct().ToList();
        var hazards = hazardIds.Count == 0 ? new Dictionary<Guid, Hazard>()
            : await db.Hazards.AsNoTracking().Where(h => hazardIds.Contains(h.Id) && h.IsActive).ToDictionaryAsync(h => h.Id, ct);
        var types = typeIds.Count == 0 ? []
            : (await db.PermitTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id) && t.IsActive).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        var points = pointIds.Count == 0 ? new Dictionary<Guid, IsolationPoint>()
            : await db.IsolationPoints.AllSites().AsNoTracking().Where(p => pointIds.Contains(p.Id) && p.IsActive).ToDictionaryAsync(p => p.Id, ct);

        var (seenHazards, seenPoints, offSite) = (new HashSet<Guid>(present.Hazards), new HashSet<Guid>(present.Points), new HashSet<Guid>());
        // The types on their own: PlannedTypeIdsAsync makes the same decision before a work order exists (F17).
        var missing = new Missing([], NewTypes(sources, types, new HashSet<Guid>(present.Types)), [], 0);
        foreach (var s in sources)
        {
            if (s.HazardId is { } h)
            {
                if (hazards.TryGetValue(h, out var hazard) && seenHazards.Count < MaxHazards && seenHazards.Add(h)) missing.Hazards.Add(hazard);
            }
            else if (s.PermitTypeId is null && s.IsolationPointId is { } p && points.TryGetValue(p, out var point) && !seenPoints.Contains(p))
            {
                if (point.SiteId != w.SiteId) offSite.Add(p);
                else if (seenPoints.Count < MaxIsolationPoints && seenPoints.Add(p)) missing.Points.Add((point, s.From));
            }
        }
        return missing with { SkippedOffSite = offSite.Count };
    }

    /// <summary>A hazard's step: a Check answered before the start, "{name}: {precautions joined with '; '}" in each language, cut at 1,000 characters.</summary>
    internal static WorkOrderTask HazardStep(Hazard h, Guid workOrderId, int sequence) => new()
    {
        WorkOrderId = workOrderId, Sequence = sequence, Type = StepType.Check, BeforeStart = true, HazardId = h.Id,
        Description = StepText(h.Name, h.Precautions),
        DescriptionAr = h.NameAr is null && h.PrecautionsAr is null ? null : StepText(h.NameAr ?? h.Name, h.PrecautionsAr ?? h.Precautions),
    };

    internal static string StepText(string name, string? precautions)
    {
        var lines = (precautions ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var text = lines.Count == 0 ? name : $"{name}: {string.Join("; ", lines)}";
        return text.Length > MaxStepText ? text[..MaxStepText] : text;
    }

    /// <summary>An isolation row: the point as it is now (code, where, energy, lock and check), before its lock goes on.</summary>
    internal static WorkOrderIsolation Row(IsolationPoint p, Guid workOrderId, SafetySource source, int sequence) => new()
    {
        WorkOrderId = workOrderId, IsolationPointId = p.Id, Source = source, Sequence = sequence,
        Code = p.Code, Where = p.Where, WhereAr = p.WhereAr, EnergyType = p.EnergyType, LockType = p.LockType, VerifyMethod = p.VerifyMethod,
    };
}
