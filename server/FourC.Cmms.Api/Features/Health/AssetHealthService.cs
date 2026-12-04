using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>What one calculation did: scored assets (every asset that is not disposed or a spare unit), how many of them got a health figure, and the seconds it took.</summary>
public sealed record HealthRunResult(int Assets, int Scored, double Seconds);

/// <summary>
/// Asset health (0.37.0): turns each asset's records into the stored, traceable score every list, map, tab and report reads. The arithmetic is
/// <see cref="HealthMath"/>; this class only gathers the facts, with one grouped query per contributor for the whole organization (or for the given
/// assets), never one per asset. Windows are the organization's local dates: 365 days is today-364 to today.
/// </summary>
public static class AssetHealthService
{
    public const string AlreadyRunning = "A recalculation is already running.";

    /// <summary>One run at a time per organization; the daily job, Recalculate now, a settings save and an asset refresh all queue on it.</summary>
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();
    private static SemaphoreSlim Gate(Guid tenantId) => Gates.GetOrAdd(tenantId, _ => new SemaphoreSlim(1, 1));

    /// <summary>Tests only: awaited by a whole-organization run right after it takes the lock (to hold a run while a second is tried).</summary>
    internal static Func<Guid, CancellationToken, Task>? HoldForTests;

    // How long each caller waits for the lock. Requests stay well inside CloudFront's 60 s origin timeout. Tests lower them.
    /// <summary>The daily run: 60 s, then that organization is skipped and the next night catches up.</summary>
    internal static TimeSpan LockWait = TimeSpan.FromSeconds(60);
    /// <summary>The refresh after a save (an assessment, a bulk assessment, health inputs, the Assets-list bulk change): 15 s, then the save answers and the next run catches up.</summary>
    internal static TimeSpan SaveWait = TimeSpan.FromSeconds(15);
    /// <summary>Calculate now for one asset: 30 s, then 409 "A recalculation is already running.".</summary>
    internal static TimeSpan RefreshWait = TimeSpan.FromSeconds(30);
    public const decimal MrrCap = 99999.9m;
    private const int Chunk = 2000;
    private const int BatchSize = 1000;
    private const int KeepDays = 1100;

    // ---------------- Entry points ----------------

    /// <summary>The whole organization. Refused (409) while another run holds the lock.</summary>
    public static async Task<HealthRunResult> RecalculateOrgAsync(IServiceProvider sp, Guid tenantId, Guid? userId, string? userName, CancellationToken ct)
    {
        var gate = Gate(tenantId);
        if (!await gate.WaitAsync(0, ct)) throw new DomainException(AlreadyRunning, 409);
        try
        {
            if (HoldForTests is { } hold) await hold(tenantId, ct);
            return await RunAsync(sp, tenantId, new FixedTenantContext(tenantId, userId, userName, source: "Settings"), null, ct);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// A whole-organization run after a change that is already saved (a settings save, loading sample data). Never fails the caller: a run already
    /// going gives null (the next run catches up), and any other failure is logged by type and gives null. Callers pass CancellationToken.None, so
    /// the work after a committed save always finishes.
    /// </summary>
    internal static async Task<HealthRunResult?> TryRecalculateOrgAsync(IServiceProvider sp, Guid tenantId, Guid? userId, string? userName, CancellationToken ct)
    {
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AssetHealthService));
        try { return await RecalculateOrgAsync(sp, tenantId, userId, userName, ct); }
        catch (DomainException e) when (e.Status == 409)
        {
            log.LogInformation("Asset health recalculation after a save left to the run already going for {TenantId}", tenantId);
            return null;
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            log.LogWarning("Asset health recalculation after a save failed for {TenantId} ({ExceptionType})", tenantId, e.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Just these assets (after a change that moves their score). When the lock is not free within <paramref name="wait"/> it gives up, logs and
    /// returns null (the next daily run catches up): a save passes <see cref="SaveWait"/>, Calculate now <see cref="RefreshWait"/>.
    /// </summary>
    public static async Task<HealthRunResult?> RefreshAsync(IServiceProvider sp, Guid tenantId, IReadOnlyCollection<Guid> assetIds, TimeSpan wait, CancellationToken ct)
    {
        var gate = Gate(tenantId);
        if (!await gate.WaitAsync(wait, ct))
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AssetHealthService)).LogInformation("Asset health refresh skipped for {TenantId}: a calculation was still running", tenantId);
            return null;
        }
        try { return await RunAsync(sp, tenantId, new FixedTenantContext(tenantId, source: "Settings"), assetIds, ct); }
        finally { gate.Release(); }
    }

    private static async Task<HealthRunResult> RunAsync(IServiceProvider sp, Guid tenantId, ITenantContext context, IReadOnlyCollection<Guid>? assetIds, CancellationToken ct)
    {
        await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), context);
        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, await OrganizationTime.ZoneOfAsync(db, ct));
        return await CalculateAsync(db, tenantId, today, assetIds, ct);
    }

    /// <summary>
    /// The daily job: every writable organization whose local today has no snapshot yet. Safe to repeat. A failure for one organization is logged by id
    /// and type, and the others go on. An organization already being recalculated is left to that run.
    /// </summary>
    public static async Task RunDailyAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AssetHealthService));
        List<(Guid Id, string Zone)> orgs;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
        {
            // Settings is JSON, so it is read whole.
            var open = await root.Tenants.AsNoTracking().Writable().Where(t => t.SignUpPendingSince == null).Select(t => new { t.Id, t.Settings }).ToListAsync(ct);
            orgs = open.Select(t => (t.Id, t.Settings.TimeZone)).ToList();
        }
        foreach (var (id, zone) in orgs)
        {
            try { await RunDayAsync(sp, id, zone, now, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Asset health calculation failed for {TenantId} ({Error})", id, ex.GetType().Name);
            }
        }
    }

    /// <summary>One organization's day: nothing to do when it already has a snapshot for its today, or a run is going. True when it calculated.</summary>
    internal static async Task<bool> RunDayAsync(IServiceProvider sp, Guid tenantId, string? zone, DateTimeOffset now, CancellationToken ct)
    {
        var today = OrganizationTime.Today(now, zone);
        await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, source: "Job"));
        var gate = Gate(tenantId);
        if (!await gate.WaitAsync(LockWait, ct))
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AssetHealthService)).LogInformation("Daily asset health skipped for {TenantId}: a calculation was still running", tenantId);
            return false;
        }
        try
        {
            // Done only when today's snapshot is complete: a day row exists and every scored asset has its current row from today (a single-asset refresh leaves some without).
            if (await db.AssetHealthDays.AnyAsync(d => d.Day == today, ct)
                && !await db.Assets.Where(a => a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit).AnyAsync(a => !db.AssetHealth.Any(h => h.AssetId == a.Id && h.Day == today), ct)) return false;
            await CalculateAsync(db, tenantId, today, null, ct);
            return true;
        }
        finally { gate.Release(); }
    }

    // ---------------- Calculation ----------------

    private sealed record AssetFacts(Guid Id, DateOnly? CommissionedOn, decimal? AgeAdjustYears, decimal? ExpectedLifeYears, decimal? CategoryLife, decimal? PurchasePrice,
        decimal? ReplacementCost, decimal RunsHoursPerDay, List<DayOfWeek> RunsOn, Criticality Criticality, byte? Safety, byte? Production, byte? CostRating, byte? Environment, byte? Likelihood);

    private sealed record PmRow(Guid WoId, Guid AssetId, DateOnly Due, DateTimeOffset? CompletedAt, WorkOrderStatus Status);
    private sealed record BacklogRow(Guid WoId, Guid AssetId, DateTimeOffset CreatedAt);
    private sealed record ReadingRow(Guid AssetId, Guid PointId, MeasureLevel Level);
    private sealed record StepCount(Guid AssetId, int Ok, int NotOk);

    /// <summary>
    /// Scores the assets of the organization <paramref name="db"/> is bound to (a full-organization context: no site limit), or only <paramref name="assetIds"/>,
    /// and replaces their rows: a full run replaces every <see cref="AssetHealth"/> row and today's <see cref="AssetHealthDay"/> rows and trims history
    /// past 1,100 days; a set run replaces just those assets' rows. Running it twice on one day gives the same rows. The caller holds the organization's lock.
    /// </summary>
    internal static async Task<HealthRunResult> CalculateAsync(CmmsDbContext db, Guid tenantId, DateOnly today, IReadOnlyCollection<Guid>? assetIds, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var settings = (await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Settings).FirstOrDefaultAsync(ct)) ?? new TenantSettings();
        var weights = settings.Health.Weights is { Length: 8 } w ? w : new HealthSettings().Weights;
        var tz = Sla.Zone(settings.TimeZone);
        var calculatedAt = DateTimeOffset.UtcNow;

        var set = assetIds?.Distinct().ToList();
        var health = new List<AssetHealth>();
        if (set is null) health.AddRange(await ScoreAsync(db, tenantId, today, tz, weights, null, calculatedAt, ct));
        else foreach (var part in set.Chunk(Chunk)) health.AddRange(await ScoreAsync(db, tenantId, today, tz, weights, [.. part], calculatedAt, ct));

        var days = health.Select(h => new AssetHealthDay { TenantId = tenantId, AssetId = h.AssetId, Day = today, Health = h.Health, Likelihood = h.Likelihood, Consequence = h.Consequence, Risk = h.Risk }).ToList();
        await ReplaceAsync(db, today, set, health, days, ct);
        return new HealthRunResult(health.Count, health.Count(h => h.Health is not null), Math.Round(clock.Elapsed.TotalSeconds, 2));
    }

    /// <summary>Removes the old rows and writes the new ones, all or nothing, so a reader never sees the table half empty.</summary>
    private static async Task ReplaceAsync(CmmsDbContext db, DateOnly today, List<Guid>? set, List<AssetHealth> health, List<AssetHealthDay> days, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (set is null)
            {
                var oldest = today.AddDays(-KeepDays);
                await db.AssetHealth.ExecuteDeleteAsync(ct);
                await db.AssetHealthDays.Where(d => d.Day == today || d.Day < oldest).ExecuteDeleteAsync(ct);
            }
            else
                foreach (var part in set.Chunk(Chunk))
                {
                    var ids = part.ToList();
                    await db.AssetHealth.Where(h => ids.Contains(h.AssetId)).ExecuteDeleteAsync(ct);
                    await db.AssetHealthDays.Where(d => d.Day == today && ids.Contains(d.AssetId)).ExecuteDeleteAsync(ct);
                }
            foreach (var batch in health.Chunk(BatchSize)) { db.AssetHealth.AddRange(batch); await db.SaveChangesAsync(ct); db.ChangeTracker.Clear(); }
            foreach (var batch in days.Chunk(BatchSize)) { db.AssetHealthDays.AddRange(batch); await db.SaveChangesAsync(ct); db.ChangeTracker.Clear(); }
            await tx.CommitAsync(ct);
        });
    }

    private static readonly JsonSerializerOptions FactsJson = new(JsonSerializerDefaults.Web);

    /// <summary>The rows of the scored assets among <paramref name="ids"/> (all of them when null).</summary>
    private static async Task<List<AssetHealth>> ScoreAsync(CmmsDbContext db, Guid tenantId, DateOnly today, TimeZoneInfo tz, int[] weights, List<Guid>? ids, DateTimeOffset calculatedAt, CancellationToken ct)
    {
        // Every window is local dates. 365 days: today-364 to today; the last 182: today-181 to today; the 182 before: today-363 to today-182.
        var from = today.AddDays(-364);
        var startAt = DowntimeMath.Midnight(from, tz);
        var endAt = DowntimeMath.Midnight(today.AddDays(1), tz);
        var lastStart = DowntimeMath.Midnight(today.AddDays(-181), tz);
        var prevStart = DowntimeMath.Midnight(today.AddDays(-363), tz);
        var now = DateTimeOffset.UtcNow;
        if (Sla.LocalDay(now, tz) != today) now = endAt.AddTicks(-1); // a calculation for another day measures up to the end of that day

        var assetsQuery = db.Assets.AsNoTracking().Where(a => a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit);
        if (ids is not null) assetsQuery = assetsQuery.Where(a => ids.Contains(a.Id));
        var assets = await assetsQuery.Select(a => new AssetFacts(a.Id, a.CommissionedOn, a.AgeAdjustYears, a.ExpectedLifeYears, a.Category == null ? null : a.Category.ExpectedLifeYears,
            a.PurchasePrice, a.ReplacementCost, a.RunsHoursPerDay, a.RunsOn, a.Criticality, a.SafetyConsequence, a.ProductionConsequence, a.CostConsequence, a.EnvironmentConsequence,
            a.FailureLikelihood)).ToListAsync(ct);
        if (assets.Count == 0) return [];
        var scored = assets.Select(a => a.Id).ToList();
        // One query per contributor, for the whole organization (ids null) or for the given assets.
        var pm = await PmAsync(db, ids, from, today, ct);
        var backlog = await BacklogAsync(db, ids, ct);
        var readings = await ReadingsAsync(db, ids, startAt, endAt, ct);
        var steps = await StepsAsync(db, ids, startAt, endAt, ct);
        var (c1, c0) = await CostsAsync(db, ids, today, ct);

        // Breakdowns and downtime: the same stops, typed hours and old-way breakdowns the reliability report measures, over the 365 days, read once.
        var history = new Dictionary<Guid, Downtime.History>();
        foreach (var part in scored.Chunk(Chunk))
            foreach (var (id, h) in await Downtime.LoadAsync(db, [.. part], from, today, tz, ct)) history[id] = h;

        var rows = new List<AssetHealth>(assets.Count);
        foreach (var a in assets)
        {
            var h = history[a.Id];
            var life = a.ExpectedLifeYears ?? a.CategoryLife;
            var age = HealthMath.EffectiveAge(a.CommissionedOn, a.AgeAdjustYears, today);

            var pmRows = pm.GetValueOrDefault(a.Id) ?? [];
            var counted = pmRows.Count(r => r.Due >= from && ReportEndpoints.PmOutcome(r.Due, r.CompletedAt, r.Status, today) is "onTime" or "late" or "missed");
            var onTime = pmRows.Count(r => r.Due >= from && ReportEndpoints.PmOutcome(r.Due, r.CompletedAt, r.Status, today) == "onTime");
            var overdue = pmRows.Count(r => r.Due < today && r.Status is not (WorkOrderStatus.Completed or WorkOrderStatus.Closed or WorkOrderStatus.Cancelled));

            // The reliability report's breakdowns: stops that began in the period plus the old-way breakdowns (typed hours on work done without a stop).
            int Breakdowns(DateTimeOffset s, DateTimeOffset e, DateOnly d1, DateOnly d2) =>
                h.Stops.Count(st => st.Start >= s && st.Start < e) + h.OldBreakdowns.Count(o => o.Day >= d1 && o.Day <= d2);
            var n = Breakdowns(startAt, endAt, from, today);
            var last = Breakdowns(lastStart, endAt, today.AddDays(-181), today);
            var prev = Breakdowns(prevStart, lastStart, today.AddDays(-363), today.AddDays(-182));

            var measure = DowntimeMath.Measure(h.Stops, h.Typed, from, today, now, a.RunsHoursPerDay, a.RunsOn, tz);
            var read = readings.GetValueOrDefault(a.Id) ?? [];
            var points = read.Count;
            var alarms = read.Count(r => r.Level is MeasureLevel.AlarmHigh or MeasureLevel.AlarmLow);
            var alerts = read.Count(r => r.Level is MeasureLevel.AlertHigh or MeasureLevel.AlertLow);

            var backlogRows = backlog.GetValueOrDefault(a.Id) ?? [];
            var old = backlogRows.Count(r => r.CreatedAt < now.AddDays(-30));
            var cost1 = c1.GetValueOrDefault(a.Id);
            var cost0 = c0.GetValueOrDefault(a.Id);
            var step = steps.GetValueOrDefault(a.Id);

            byte?[] scores =
            [
                HealthMath.AgeScore(age, life),
                HealthMath.PmScore(counted, onTime, overdue),
                HealthMath.BreakdownsScore(n, last, prev),
                HealthMath.ReadingsScore(points, alarms, alerts),
                HealthMath.BacklogScore(backlogRows.Count, old),
                HealthMath.DowntimeScore((double)measure.PlannedHours, (double)measure.DownHours),
                HealthMath.CostScore(cost1, cost0),
                HealthMath.StepsScore(step?.Ok ?? 0, step?.NotOk ?? 0),
            ];
            var combined = HealthMath.Combine(scores, weights);
            var likelihood = HealthMath.LikelihoodFromHealth(combined.Health);
            var asset = new Asset
            {
                AssetNumber = "", Name = "", Criticality = a.Criticality, SafetyConsequence = a.Safety, ProductionConsequence = a.Production, CostConsequence = a.CostRating,
                EnvironmentConsequence = a.Environment, FailureLikelihood = a.Likelihood,
            };
            var consequence = Consequence.Of(asset);
            var (mrr, source) = HealthMath.Mrr(cost1, a.ReplacementCost, a.PurchasePrice);
            var replacement = a.ReplacementCost ?? a.PurchasePrice;

            rows.Add(new AssetHealth
            {
                TenantId = tenantId, AssetId = a.Id, Day = today, CalculatedAt = calculatedAt,
                Health = combined.Health, Likelihood = likelihood, Consequence = consequence, Risk = HealthMath.Risk(consequence, likelihood), Criticality = a.Criticality,
                AgeScore = scores[0], PmScore = scores[1], BreakdownsScore = scores[2], ReadingsScore = scores[3], BacklogScore = scores[4], DowntimeScore = scores[5], CostScore = scores[6], StepsScore = scores[7],
                Weights = string.Join(",", weights), Mrr = mrr is { } m ? Math.Min(m, MrrCap) : null, // the column holds 9 digits; a tiny price must not roll the run back
                Facts = JsonSerializer.Serialize(new
                {
                    age = new { effectiveAge = age, expectedLife = life },
                    pm = new { counted, onTime, overdue },
                    breakdowns = new { n, last, prev },
                    readings = new { points, alarms, alerts },
                    backlog = new { open = backlogRows.Count, old },
                    downtime = new { planned = Math.Round(measure.PlannedHours, 2), down = Math.Round(measure.DownHours, 2) },
                    cost = new { c1 = Math.Round(cost1, 2), c0 = Math.Round(cost0, 2) },
                    steps = new { ok = step?.Ok ?? 0, notOk = step?.NotOk ?? 0 },
                    endOfLife = HealthMath.EndOfLife(age, life, today), mrr, replacementCost = replacement, replacementSource = source, c1 = Math.Round(cost1, 2),
                }, FactsJson),
            });
        }
        return rows;
    }

    /// <summary>Work orders whose own asset is set (and among <paramref name="ids"/>, when given).</summary>
    private static IQueryable<WorkOrder> OwnAsset(IQueryable<WorkOrder> orders, List<Guid>? ids) =>
        ids is null ? orders.Where(w => w.AssetId != null) : orders.Where(w => w.AssetId != null && ids.Contains(w.AssetId.Value));

    /// <summary>The round rows (an asset on a round work order), among <paramref name="ids"/> when given.</summary>
    private static IQueryable<WorkOrderAsset> RoundAssets(CmmsDbContext db, List<Guid>? ids) =>
        ids is null ? db.WorkOrderAssets.AsNoTracking() : db.WorkOrderAssets.AsNoTracking().Where(wa => ids.Contains(wa.AssetId));

    /// <summary>PM work on each asset (its own, or on its round), due in the window or still open and overdue. One row per work order and asset.</summary>
    private static async Task<Dictionary<Guid, List<PmRow>>> PmAsync(CmmsDbContext db, List<Guid>? ids, DateOnly from, DateOnly today, CancellationToken ct)
    {
        var pm = db.WorkOrders.AsNoTracking().Where(w => w.PmScheduleId != null && (w.PmDueDate ?? w.DueDate) != null && (w.PmDueDate ?? w.DueDate) <= today
            && ((w.PmDueDate ?? w.DueDate) >= from || (w.Status != WorkOrderStatus.Completed && w.Status != WorkOrderStatus.Closed && w.Status != WorkOrderStatus.Cancelled)));
        var own = await OwnAsset(pm, ids)
            .Select(w => new PmRow(w.Id, w.AssetId!.Value, (w.PmDueDate ?? w.DueDate)!.Value, w.CompletedAt, w.Status)).ToListAsync(ct);
        var round = await (from w in pm join wa in RoundAssets(db, ids) on w.Id equals wa.WorkOrderId
                           select new PmRow(w.Id, wa.AssetId, (w.PmDueDate ?? w.DueDate)!.Value, w.CompletedAt, w.Status)).ToListAsync(ct);
        return own.Concat(round).DistinctBy(r => (r.WoId, r.AssetId)).GroupBy(r => r.AssetId).ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>Open corrective and breakdown work now, on each asset (its own, or on its round).</summary>
    private static async Task<Dictionary<Guid, List<BacklogRow>>> BacklogAsync(CmmsDbContext db, List<Guid>? ids, CancellationToken ct)
    {
        var open = db.WorkOrders.AsNoTracking().Where(w => (w.Type == WorkType.Corrective || w.Type == WorkType.Breakdown)
            && (w.Status == WorkOrderStatus.Open || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold));
        var own = await OwnAsset(open, ids).Select(w => new BacklogRow(w.Id, w.AssetId!.Value, w.CreatedAt)).ToListAsync(ct);
        var round = await (from w in open join wa in RoundAssets(db, ids) on w.Id equals wa.WorkOrderId
                           select new BacklogRow(w.Id, wa.AssetId, w.CreatedAt)).ToListAsync(ct);
        return own.Concat(round).DistinctBy(r => (r.WoId, r.AssetId)).GroupBy(r => r.AssetId).ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>The latest reading of each measurement point on each asset, among the readings in the window.</summary>
    private static async Task<Dictionary<Guid, List<ReadingRow>>> ReadingsAsync(CmmsDbContext db, List<Guid>? ids, DateTimeOffset startAt, DateTimeOffset endAt, CancellationToken ct)
    {
        var inWindow = db.MeasurementReadings.AsNoTracking().Where(r => r.AssetId != null && r.ReadAt >= startAt && r.ReadAt < endAt);
        if (ids is not null) inWindow = inWindow.Where(r => ids.Contains(r.AssetId!.Value));
        var latest = await inWindow
            .GroupBy(r => new { r.AssetId, r.PointId })
            .Select(g => g.OrderByDescending(r => r.ReadAt).ThenByDescending(r => r.Id).Select(r => new ReadingRow(r.AssetId!.Value, r.PointId, r.Level)).First())
            .ToListAsync(ct);
        return latest.GroupBy(r => r.AssetId).ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>Ok and Not OK answers on work completed in the window: a step counts for its own asset, else its work order's.</summary>
    private static async Task<Dictionary<Guid, StepCount>> StepsAsync(CmmsDbContext db, List<Guid>? ids, DateTimeOffset startAt, DateTimeOffset endAt, CancellationToken ct)
    {
        var answered = from t in db.WorkOrderTasks.AsNoTracking()
                       join w in db.WorkOrders on t.WorkOrderId equals w.Id
                       where w.CompletedAt >= startAt && w.CompletedAt < endAt && (t.Answer == StepAnswer.Ok || t.Answer == StepAnswer.NotOk)
                       select new { AssetId = t.AssetId ?? w.AssetId, t.Answer };
        var withAsset = answered.Where(x => x.AssetId != null);
        if (ids is not null) withAsset = withAsset.Where(x => ids.Contains(x.AssetId!.Value));
        var counts = await withAsset.GroupBy(x => x.AssetId!.Value)
            .Select(g => new StepCount(g.Key, g.Count(x => x.Answer == StepAnswer.Ok), g.Count(x => x.Answer == StepAnswer.NotOk))).ToListAsync(ct);
        return counts.ToDictionary(c => c.AssetId);
    }

    /// <summary>Maintenance cost per asset (the work order's own asset) in the last 365 days and the 365 before, from the same cost lines as the cost reports.</summary>
    private static async Task<(Dictionary<Guid, decimal> C1, Dictionary<Guid, decimal> C0)> CostsAsync(CmmsDbContext db, List<Guid>? ids, DateOnly today, CancellationToken ct)
    {
        var orders = OwnAsset(db.WorkOrders.AsNoTracking(), ids);
        var current = await ReportEndpoints.CostLinesAsync(db, orders, today.AddDays(-364), today, ct);
        var before = await ReportEndpoints.CostLinesAsync(db, orders, today.AddDays(-729), today.AddDays(-365), ct);
        var owner = new Dictionary<Guid, Guid>();
        foreach (var part in current.Concat(before).Select(l => l.WoId).Distinct().Chunk(Chunk))
        {
            var woIds = part.ToList();
            foreach (var w in await db.WorkOrders.AsNoTracking().Where(w => woIds.Contains(w.Id)).Select(w => new { w.Id, w.AssetId }).ToListAsync(ct))
                if (w.AssetId is { } asset) owner[w.Id] = asset;
        }
        Dictionary<Guid, decimal> Sum(List<ReportEndpoints.CostLine> lines) => lines.Where(l => owner.ContainsKey(l.WoId)).GroupBy(l => owner[l.WoId]).ToDictionary(g => g.Key, g => g.Sum(l => l.Total));
        return (Sum(current), Sum(before));
    }
}
