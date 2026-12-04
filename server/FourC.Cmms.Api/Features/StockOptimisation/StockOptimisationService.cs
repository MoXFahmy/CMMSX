using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.StockOptimisation;

/// <summary>What one calculation did: the store levels it wrote a recommendation for, how many got numbers, how many of each kind (every kind, 0 included), and the seconds it took.</summary>
public sealed record StockRun(int Levels, int WithNumbers, IReadOnlyDictionary<StockKind, int> ByKind, double Seconds);

/// <summary>One counted month of a level: "2026-11" and its use.</summary>
public sealed record MonthUse(string Month, decimal Use);

/// <summary>Another store, on any site, where the part had use in the window: a "Move to" target.</summary>
public sealed record UsedInStore(Guid StoreId, string StoreName, string SiteName);

/// <summary>
/// The working behind one recommendation, stored as JSON (camelCase) in <see cref="StockRecommendation.Facts"/>. Readers take every
/// organization-wide fact from here and never from the ledger, so a person limited to some sites still sees the whole reason.
/// </summary>
/// <param name="Months">The counted months, oldest first.</param>
/// <param name="LeadSamples">The newest 24 of the delivery times the lead time was measured on, in days, newest first; the row's LeadTimeSamples counts them all.</param>
/// <param name="ClassRule">Why the part has its class: "flag" (marked critical), "asset" (by the assets that list it: Critical when one of them is protected,
/// else their highest level) or "unlinked" (the setting).</param>
/// <param name="ClassAsset">With "asset": the number of the asset with that highest level (the lowest number on a tie), protected or not; otherwise null.</param>
/// <param name="ProtectedAssets">Up to 5 asset numbers of the Critical or very-high-risk assets that list the part, in order; <paramref name="ProtectedAssetCount"/> counts them all.</param>
/// <param name="UnitCost">The cost the money figures use: average cost, else the last purchase price, else the standard price.</param>
/// <param name="PackSize">The preferred supplier's pack, when its catalogue row exists.</param>
/// <param name="OrderRule">"eoq" (an ordering cost is set and the part has a cost) or "cover" (the order covers OrderCoverDays of use).</param>
/// <param name="OrderingCost">The settings the calculation used for the order (the "why" lines show them as they were, not as they are now):
/// the ordering cost, the holding rate (percent a year) and the days one order covers.</param>
/// <param name="CriticalSpareMinimum">The critical-spare minimum n the calculation used (the insurance levels and the floor of a covered level).</param>
public sealed record StockFacts(IReadOnlyList<MonthUse> Months, int MonthsWithUse, IReadOnlyList<int> LeadSamples, string ClassRule, string? ClassAsset,
    IReadOnlyList<string> ProtectedAssets, int ProtectedAssetCount, IReadOnlyList<UsedInStore> UsedIn, decimal UnitCost, decimal? PackSize, int? MinPacks, string OrderRule,
    decimal? OrderingCost = null, int HoldingRatePercent = 0, int OrderCoverDays = 0, int CriticalSpareMinimum = 0);

/// <summary>A covered site of a critical spare: enough held, less than its minimum, or none.</summary>
public enum CriticalSpareStatus { Ok = 1, BelowMinimum = 2, NoneHeld = 3 }

/// <summary>What one store on the site holds (a serial-tracked part's units in stock).</summary>
public sealed record StoreHolding(Guid StoreId, decimal OnHand);

/// <summary>
/// One critical spare on one of its covered sites: what the site's stores hold, the least it must hold (the larger of the organization's
/// critical-spare minimum and the site's recommended minimums), and why the part is critical.
/// </summary>
public sealed record CriticalSpareRow(Guid PartId, Guid SiteId, IReadOnlyList<StoreHolding> Stores, decimal OnHand, decimal RequiredMinimum, CriticalSpareStatus Status,
    string ClassRule, IReadOnlyList<string> ProtectedAssets, int ProtectedAssetCount, decimal LeadTimeDays, LeadTimeSource LeadTimeSource);

/// <summary>
/// Stock-level optimisation (0.38.0): turns the stock ledger into one stored <see cref="StockRecommendation"/> per store level, with the facts it rests on.
/// The arithmetic is <see cref="StockMath"/>; this class gathers the facts with one grouped query per kind of fact for the whole organization, never one per
/// level. Dates are the organization's local dates. It is the only place that reads stock in a full-organization context (no site limit): the
/// critical-spares check is built here too, and filtered to the caller's sites before it is returned.
/// </summary>
public static class StockOptimisationService
{
    public const string Busy = "Stock levels are being calculated. Try again in a minute.";

    /// <summary>One calculation at a time per organization: the daily job, Recalculate now and the sample-data load queue on it.</summary>
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();
    private static SemaphoreSlim Gate(Guid tenantId) => Gates.GetOrAdd(tenantId, _ => new SemaphoreSlim(1, 1));

    /// <summary>Tests only: awaited by <see cref="RecalculateOrgAsync"/> right after it takes the lock (to hold a run while a second is tried).</summary>
    internal static Func<Guid, CancellationToken, Task>? HoldForTests;

    /// <summary>How long the daily run waits for the lock: 60 s, then that organization is skipped and the next night catches up. Tests lower it.</summary>
    internal static TimeSpan LockWait = TimeSpan.FromSeconds(60);

    /// <summary>Delivery times the facts show per part, newest first. The lead time is measured on every sample, however many.</summary>
    internal const int LeadSamplesShown = 24;
    /// <summary>Months back a delivery may be to count as a lead-time sample.</summary>
    private const int LeadSampleMonths = 24;
    /// <summary>Asset numbers the facts name; the rest are counted.</summary>
    private const int ProtectedShown = 5;
    private const int BatchSize = 1000;

    private static readonly JsonSerializerOptions FactsJson = new(JsonSerializerDefaults.Web);

    // ---------------- Entry points ----------------

    /// <summary>
    /// The whole organization, for its local date at <paramref name="now"/>. Waits <paramref name="wait"/> for the lock (none when null) and is refused
    /// with 409 when another calculation still holds it.
    /// </summary>
    public static async Task<StockRun> RecalculateOrgAsync(IServiceProvider sp, Guid tenantId, DateTimeOffset now, CancellationToken ct, TimeSpan? wait = null)
    {
        var gate = Gate(tenantId);
        if (!await gate.WaitAsync(wait ?? TimeSpan.Zero, ct)) throw new DomainException(Busy, 409);
        try
        {
            if (HoldForTests is { } hold) await hold(tenantId, ct);
            await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, source: "Settings"));
            var today = OrganizationTime.Today(now, await OrganizationTime.ZoneOfAsync(db, ct));
            return await CalculateAsync(db, tenantId, today, ct);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// A calculation after a change that is already saved (loading sample data). Never fails the caller: a calculation already going gives null
    /// (the next run catches up), and any other failure is logged by type and gives null.
    /// </summary>
    internal static async Task<StockRun?> TryRecalculateOrgAsync(IServiceProvider sp, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(StockOptimisationService));
        try { return await RecalculateOrgAsync(sp, tenantId, now, ct); }
        catch (DomainException e) when (e.Status == 409)
        {
            log.LogInformation("Stock level calculation after a save left to the run already going for {TenantId}", tenantId);
            return null;
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            log.LogWarning("Stock level calculation after a save failed for {TenantId} ({ExceptionType})", tenantId, e.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The daily job: every writable organization not yet calculated on its local today. Safe to repeat. A failure for one organization is logged by
    /// id and type, and the others go on; one line at the end says how many were calculated, with how many levels, in how long.
    /// </summary>
    public static async Task RunDailyAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(StockOptimisationService));
        List<(Guid Id, string Zone)> orgs;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
        {
            // Settings is JSON, so it is read whole.
            var open = await root.Tenants.AsNoTracking().Writable().Where(t => t.SignUpPendingSince == null).Select(t => new { t.Id, t.Settings }).ToListAsync(ct);
            orgs = open.Select(t => (t.Id, t.Settings.TimeZone)).ToList();
        }
        var (done, levels) = (0, 0);
        foreach (var (id, zone) in orgs)
        {
            try
            {
                if (await RunDayAsync(sp, id, zone, now, ct) is { } run) { done++; levels += run.Levels; }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Stock level calculation failed for {TenantId} ({Error})", id, ex.GetType().Name);
            }
        }
        log.LogInformation("Stock levels calculated for {Organizations} organizations: {Levels} levels in {Seconds} s", done, levels, Math.Round(clock.Elapsed.TotalSeconds, 1));
    }

    /// <summary>One organization's day: null when it was already calculated on its local today, or a calculation held the lock past <see cref="LockWait"/>.</summary>
    internal static async Task<StockRun?> RunDayAsync(IServiceProvider sp, Guid tenantId, string? zone, DateTimeOffset now, CancellationToken ct)
    {
        var today = OrganizationTime.Today(now, zone);
        var gate = Gate(tenantId);
        if (!await gate.WaitAsync(LockWait, ct))
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(StockOptimisationService)).LogInformation("Daily stock levels skipped for {TenantId}: a calculation was still running", tenantId);
            return null;
        }
        try
        {
            await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, source: "Job"));
            if (await db.StockRecommendations.AnyAsync(r => r.CalculatedOn == today, ct)) return null;
            return await CalculateAsync(db, tenantId, today, ct);
        }
        finally { gate.Release(); }
    }

    // ---------------- Fact loaders (one grouped query each, for the organization the context is bound to) ----------------

    /// <summary>Use of one level in one month (the month's first day): −(Issue + Return + TransferOut + KitOut), so returns lower it.</summary>
    internal sealed record LevelUse(Guid PartId, Guid StoreId, DateOnly Month, decimal Use);

    /// <summary>A level's first ledger movement of any type, and its last Issue, TransferOut or KitOut, both up to today.</summary>
    internal sealed record LevelSpan(Guid PartId, Guid StoreId, DateOnly First, DateOnly? LastUse);

    /// <summary>One received order line: the date of its first receipt and the days from the order to it.</summary>
    internal sealed record LeadSample(Guid PartId, DateOnly ReceivedOn, int Days);

    /// <summary>A Critical or very-high-risk asset that lists a part, and its site.</summary>
    internal sealed record CoverAsset(string AssetNumber, Guid SiteId);

    /// <summary>
    /// What the assets that list a part say about it: the highest level among them, the asset with that level (the lowest number on a tie), and the
    /// protected ones (sorted by number).
    /// </summary>
    internal sealed record PartCover(Guid PartId, Criticality AssetClass, string TopAsset, IReadOnlyList<CoverAsset> Protected);

    /// <summary>A part's class, the rule that set it (and, by "asset", the asset), whether it is a critical spare and where it must be held.</summary>
    internal sealed record PartClass(Criticality Class, string ClassRule, string? ClassAsset, bool IsCriticalSpare, IReadOnlySet<Guid> CoveredSites, IReadOnlyList<string> ProtectedAssets, int ProtectedAssetCount);

    /// <summary>Monthly use per level between <paramref name="from"/> and <paramref name="to"/> (exclusive), every store.</summary>
    internal static async Task<List<LevelUse>> MonthlyUseAsync(CmmsDbContext db, DateOnly from, DateOnly to, CancellationToken ct) =>
        (await db.StockTransactions.AsNoTracking()
            .Where(t => t.Date >= from && t.Date < to && (t.Type == StockTransactionType.Issue || t.Type == StockTransactionType.Return
                || t.Type == StockTransactionType.TransferOut || t.Type == StockTransactionType.KitOut))
            .GroupBy(t => new { t.PartId, t.StoreId, t.Date.Year, t.Date.Month })
            .Select(g => new { g.Key.PartId, g.Key.StoreId, g.Key.Year, g.Key.Month, Moved = g.Sum(t => t.Quantity) })
            .ToListAsync(ct))
        .Select(x => new LevelUse(x.PartId, x.StoreId, new DateOnly(x.Year, x.Month, 1), -x.Moved)).ToList();

    /// <summary>First movement and last use per level, up to <paramref name="today"/> (the current month included).</summary>
    internal static async Task<List<LevelSpan>> SpansAsync(CmmsDbContext db, DateOnly today, CancellationToken ct) =>
        (await db.StockTransactions.AsNoTracking()
            .Where(t => t.Date <= today)
            .GroupBy(t => new { t.PartId, t.StoreId })
            .Select(g => new
            {
                g.Key.PartId, g.Key.StoreId, First = g.Min(t => t.Date),
                LastUse = g.Max(t => t.Type == StockTransactionType.Issue || t.Type == StockTransactionType.TransferOut || t.Type == StockTransactionType.KitOut ? (DateOnly?)t.Date : null),
            })
            .ToListAsync(ct))
        .Select(x => new LevelSpan(x.PartId, x.StoreId, x.First, x.LastUse)).ToList();

    /// <summary>
    /// Lead-time samples per part, organization-wide: for each purchase-order line first received in the last 24 months, its first receipt date minus
    /// the order date, in days, kept from 0 to 365.
    /// </summary>
    internal static async Task<List<LeadSample>> LeadSamplesAsync(CmmsDbContext db, DateOnly today, CancellationToken ct)
    {
        var since = today.AddMonths(-LeadSampleMonths);
        var firsts = db.StockTransactions
            .Where(t => t.Type == StockTransactionType.Receipt && t.PurchaseOrderId != null && t.PurchaseOrderLineId != null)
            .GroupBy(t => new { t.PartId, t.PurchaseOrderId, t.PurchaseOrderLineId })
            .Select(g => new { g.Key.PartId, g.Key.PurchaseOrderId, First = g.Min(t => t.Date) })
            .Where(x => x.First >= since && x.First <= today);
        var rows = await (from f in firsts
                          join po in db.PurchaseOrders on f.PurchaseOrderId equals (Guid?)po.Id
                          select new { f.PartId, f.First, po.OrderDate }).AsNoTracking().ToListAsync(ct);
        return rows.Select(r => new LeadSample(r.PartId, r.First, r.First.DayNumber - r.OrderDate.DayNumber)).Where(s => s.Days is >= 0 and <= 365).ToList();
    }

    /// <summary>
    /// Per part listed on any asset (serial-tracked parts and kits included): the highest level of the non-disposed assets that list it (spare units
    /// left out), and the protected ones among them: level Critical, or a very high 0.37.0 risk.
    /// </summary>
    internal static async Task<Dictionary<Guid, PartCover>> CoverAsync(CmmsDbContext db, CancellationToken ct)
    {
        var links = await (from ap in db.AssetParts
                           join a in db.Assets.Where(a => a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit) on ap.AssetId equals a.Id
                           select new { ap.PartId, a.AssetNumber, a.SiteId, a.Criticality, Risk = db.AssetHealth.Where(h => h.AssetId == a.Id).Max(h => h.Risk) })
                          .AsNoTracking().ToListAsync(ct);
        return links.GroupBy(l => l.PartId).ToDictionary(g => g.Key, g =>
        {
            var top = g.OrderByDescending(l => l.Criticality).ThenBy(l => l.AssetNumber, StringComparer.Ordinal).First();
            return new PartCover(g.Key, top.Criticality, top.AssetNumber, g.Where(l => l.Criticality == Criticality.Critical || l.Risk is { } r && HealthMath.RiskBand(r) == "veryHigh")
                .Select(l => new CoverAsset(l.AssetNumber, l.SiteId)).DistinctBy(x => x.AssetNumber).OrderBy(x => x.AssetNumber, StringComparer.Ordinal).ToList());
        });
    }

    /// <summary>
    /// Design §1. A critical spare is flagged or listed on a protected asset (level Critical or a very high risk), and its class is Critical on every
    /// site, so its levels off the covered sites follow the normal rules at the Critical service level. Otherwise the class is the highest level of the
    /// assets that list the part, else the setting. The rule says why: "flag", "asset" or "unlinked". A critical spare must be held on the protected
    /// assets' sites; flagged with no protected asset, on every site where it has a level (<paramref name="levelSites"/>, active stores only).
    /// </summary>
    internal static PartClass Classify(bool isCritical, PartCover? cover, Criticality unlinked, IEnumerable<Guid> levelSites)
    {
        var protectedAssets = cover?.Protected ?? [];
        var spare = isCritical || protectedAssets.Count > 0;
        var (cls, rule) = isCritical ? (Criticality.Critical, "flag") : cover is not null ? (spare ? Criticality.Critical : cover.AssetClass, "asset") : (unlinked, "unlinked");
        IReadOnlySet<Guid> covered = protectedAssets.Count > 0 ? protectedAssets.Select(a => a.SiteId).ToHashSet() : spare ? levelSites.ToHashSet() : new HashSet<Guid>();
        return new PartClass(cls, rule, rule == "asset" ? cover!.TopAsset : null, spare, covered, protectedAssets.Take(ProtectedShown).Select(a => a.AssetNumber).ToList(), protectedAssets.Count);
    }

    private sealed record CatalogueRow(Guid PartId, int? LeadTimeDays, decimal PackSize, int MinPacks);

    /// <summary>Each part's active catalogue row with its preferred supplier: the planned lead time and the pack.</summary>
    private static async Task<Dictionary<Guid, CatalogueRow>> CatalogueAsync(CmmsDbContext db, CancellationToken ct) =>
        (await db.SupplierParts.AsNoTracking()
            .Where(c => c.IsActive && db.Parts.Any(p => p.Id == c.PartId && p.PreferredSupplierId == c.SupplierId))
            .Select(c => new CatalogueRow(c.PartId, c.LeadTimeDays, c.PackSize, c.MinPacks))
            .ToListAsync(ct))
        .GroupBy(c => c.PartId).ToDictionary(g => g.Key, g => g.First());

    /// <summary>Each part's delivery times, all of them, newest first.</summary>
    private static async Task<Dictionary<Guid, List<int>>> SamplesByPartAsync(CmmsDbContext db, DateOnly today, CancellationToken ct) =>
        (await LeadSamplesAsync(db, today, ct)).GroupBy(x => x.PartId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ReceivedOn).Select(x => x.Days).ToList());

    /// <summary>The unit cost the money figures use: average cost, else the last purchase price, else the standard price.</summary>
    internal static decimal UnitCost(decimal averageCost, decimal? lastPurchasePrice, decimal standardPrice) =>
        averageCost > 0m ? averageCost : lastPurchasePrice is > 0m ? lastPurchasePrice.Value : standardPrice;

    /// <summary>The class's service level, or the default when the setting is missing or not one of the choices.</summary>
    private static decimal ServiceLevelOf(StockSettings s, Criticality cls) =>
        s.ServiceLevels is { } levels && levels.TryGetValue(cls, out var sl) && StockMath.ServiceLevelChoices.Contains(sl) ? sl : new StockSettings().ServiceLevels[cls];

    /// <summary>The <paramref name="months"/> whole calendar months before the month of <paramref name="today"/> (their first days, oldest first).</summary>
    internal static List<DateOnly> WindowMonths(DateOnly today, int months)
    {
        var current = new DateOnly(today.Year, today.Month, 1);
        var count = Math.Max(1, months);
        return Enumerable.Range(0, count).Select(i => current.AddMonths(i - count)).ToList();
    }

    private static int DaysIn(DateOnly month) => DateTime.DaysInMonth(month.Year, month.Month);

    // ---------------- Calculation ----------------

    private sealed record LevelRow(Guid Id, Guid PartId, Guid StoreId, Guid SiteId, decimal Min, decimal Reorder, decimal Max, decimal ReorderQuantity, decimal OnHand);
    private sealed record PartRow(Guid Id, bool IsCritical, decimal AverageCost, decimal? LastPurchasePrice, decimal StandardPrice, int? LeadTimeDays);
    private sealed record StoreRow(Guid Id, string Name, string SiteName, bool IsActive);
    private sealed record OldRow(Guid Id, Guid StockLevelId, StockKind Kind, decimal ServiceLevel, decimal? Min, decimal? Reorder, decimal? Max, decimal? ReorderQuantity,
        string? AiText, string? AiLanguage, DateTimeOffset? AiAt);

    /// <summary>
    /// Works out every store level of the organization <paramref name="db"/> is bound to (a full-organization context: no site limit) and replaces its
    /// recommendations. In scope: active, non-kit, non-serial parts in active stores. Running it twice on one day gives the same rows. The caller holds the lock.
    /// </summary>
    internal static async Task<StockRun> CalculateAsync(CmmsDbContext db, Guid tenantId, DateOnly today, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var settings = (await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Settings).FirstOrDefaultAsync(ct)) ?? new TenantSettings();
        var s = settings.Stock ?? new StockSettings();
        var n = Math.Max(1, s.CriticalSpareMinimum);
        var window = WindowMonths(today, s.HistoryMonths);
        var windowEnd = new DateOnly(today.Year, today.Month, 1);

        var levels = await db.StockLevels.AsNoTracking()
            .Where(l => l.Part!.IsActive && !l.Part.IsKit && !l.Part.IsSerialTracked && l.Store!.IsActive)
            .Select(l => new LevelRow(l.Id, l.PartId, l.StoreId, l.Store!.SiteId, l.MinLevel, l.ReorderLevel, l.MaxLevel, l.ReorderQuantity, l.QuantityOnHand))
            .ToListAsync(ct);
        var parts = await db.Parts.AsNoTracking()
            .Where(p => p.IsActive && !p.IsKit && !p.IsSerialTracked && db.StockLevels.Any(l => l.PartId == p.Id))
            .Select(p => new PartRow(p.Id, p.IsCritical, p.AverageCost, p.LastPurchasePrice, p.StandardPrice, p.LeadTimeDays))
            .ToDictionaryAsync(p => p.Id, ct);
        var stores = await db.Stores.AsNoTracking().Select(x => new StoreRow(x.Id, x.Name, x.Site!.Name, x.IsActive)).ToDictionaryAsync(x => x.Id, ct);
        var catalogue = await CatalogueAsync(db, ct);
        var samples = await SamplesByPartAsync(db, today, ct);
        var cover = await CoverAsync(db, ct);
        var spans = (await SpansAsync(db, today, ct)).ToDictionary(x => (x.PartId, x.StoreId));
        var useByLevel = (await MonthlyUseAsync(db, window[0], windowEnd, ct))
            .GroupBy(u => (u.PartId, u.StoreId)).ToDictionary(g => g.Key, g => g.ToDictionary(u => u.Month, u => u.Use));
        // The active stores with use in the window, per part: each level's "used in" is the others.
        var usedIn = useByLevel.Where(x => x.Value.Values.Sum() > 0m && stores.TryGetValue(x.Key.StoreId, out var st) && st.IsActive)
            .GroupBy(x => x.Key.PartId).ToDictionary(g => g.Key, g => g.Select(x => stores[x.Key.StoreId]).ToList());
        var levelSites = levels.GroupBy(l => l.PartId).ToDictionary(g => g.Key, g => g.Select(l => l.SiteId).Distinct().ToList());
        var classes = new Dictionary<Guid, PartClass>();

        var rows = new List<StockRecommendation>(levels.Count);
        foreach (var l in levels)
        {
            if (!parts.TryGetValue(l.PartId, out var part)) continue;
            if (!classes.TryGetValue(l.PartId, out var cls))
                classes[l.PartId] = cls = Classify(part.IsCritical, cover.GetValueOrDefault(l.PartId), s.UnlinkedClass, levelSites[l.PartId]);

            // Demand (§2): the window months that begin on or after the history start.
            var span = spans.GetValueOrDefault((l.PartId, l.StoreId));
            var monthly = useByLevel.GetValueOrDefault((l.PartId, l.StoreId));
            var counted = span is null ? [] : window.Where(m => m >= span.First).Select(m => (Start: m, Use: monthly?.GetValueOrDefault(m) ?? 0m)).ToList();
            var demand = StockMath.Rates(counted.Select(m => (DaysIn(m.Start), m.Use)).ToList());
            var start = span?.First;
            var lastUse = span?.LastUse;
            var since = today.DayNumber - (lastUse ?? start ?? today).DayNumber;
            var covered = cls.IsCriticalSpare && cls.CoveredSites.Contains(l.SiteId);
            var kind = StockMath.KindOf(new KindInput(covered, start is not null, lastUse is not null, demand.CountedMonths, demand.MonthsWithUse, demand.Daily, l.OnHand, since, s));

            // Lead time (§3), cost and the recommendation (§4).
            var serviceLevel = ServiceLevelOf(s, cls.Class);
            var pack = catalogue.GetValueOrDefault(l.PartId);
            var partSamples = samples.GetValueOrDefault(l.PartId) ?? [];
            var lt = StockMath.Lead(partSamples, pack?.LeadTimeDays, part.LeadTimeDays, s.DefaultLeadTimeDays);
            var c = UnitCost(part.AverageCost, part.LastPurchasePrice, part.StandardPrice);
            Levels? rec = kind switch
            {
                StockKind.CriticalInsurance => StockMath.Insurance(n),
                StockKind.Regular or StockKind.Sporadic => Floor(StockMath.Regular(demand.Daily, demand.DailySpread, lt, StockMath.Z(serviceLevel), c, s, pack?.PackSize, pack?.MinPacks)),
                StockKind.SlowMoving or StockKind.Obsolete or StockKind.NoUse => StockMath.Stop,
                _ => null,
            };
            Levels Floor(Levels r) => covered ? StockMath.WithInsuranceFloor(r, n) : r;

            // Before and after (§6); a level with no numbers keeps today's levels, so after = before.
            var before = StockMath.Outlook(new Levels(l.Min, l.Reorder, l.Max, l.ReorderQuantity), demand.Daily, lt, demand.DailySpread, l.OnHand, c);
            var after = rec is null ? before : StockMath.Outlook(rec, demand.Daily, lt, demand.DailySpread, l.OnHand, c);
            var excess = rec is null ? 0m : Math.Round(Math.Max(l.OnHand - rec.Max, 0m) * c, 2);

            var others = usedIn.GetValueOrDefault(l.PartId)?.Where(x => x.Id != l.StoreId).OrderBy(x => x.SiteName, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal)
                .Select(x => new UsedInStore(x.Id, x.Name, x.SiteName)).ToList() ?? [];
            var facts = new StockFacts(counted.Select(m => new MonthUse(m.Start.ToString("yyyy-MM", CultureInfo.InvariantCulture), m.Use)).ToList(), demand.MonthsWithUse, [.. partSamples.Take(LeadSamplesShown)],
                cls.ClassRule, cls.ClassAsset, cls.ProtectedAssets, cls.ProtectedAssetCount, others, c, pack?.PackSize, pack?.MinPacks, s.OrderingCost is not null && c > 0m ? "eoq" : "cover",
                s.OrderingCost, s.HoldingRatePercent, s.OrderCoverDays, n);

            // Stored at the columns' scales, rounded as StockMath rounds (Math.Round's default), so a re-read compares equal.
            rows.Add(new StockRecommendation
            {
                TenantId = tenantId, StockLevelId = l.Id, PartId = l.PartId, StoreId = l.StoreId, CalculatedOn = today, Kind = kind, Class = cls.Class, ServiceLevel = Math.Round(serviceLevel, 1),
                DailyUse = Math.Round(demand.Daily, 6), DailySpread = Math.Round(demand.DailySpread, 6),
                LeadTimeDays = Math.Round(lt.Days, 2), LeadTimeSpread = Math.Round(lt.Spread, 2), LeadTimeSource = lt.Source, LeadTimeSamples = lt.Samples,
                MinLevel = Round4(rec?.Min), ReorderLevel = Round4(rec?.Reorder), MaxLevel = Round4(rec?.Max), ReorderQuantity = Round4(rec?.ReorderQuantity),
                ValueBefore = Math.Round(before.AverageValue, 2), ValueAfter = Math.Round(after.AverageValue, 2), ExcessValue = excess,
                StockoutsBefore = Round1(before.StockoutsPerYear), StockoutsAfter = Round1(after.StockoutsPerYear),
                LastUseOn = lastUse, HistoryStart = start, IsCriticalSpare = cls.IsCriticalSpare, IsCovered = covered,
                Facts = JsonSerializer.Serialize(facts, FactsJson),
            });
        }

        await KeepAsync(db, rows, ct);
        var written = await ReplaceAsync(db, rows, ct);
        var byKind = Enum.GetValues<StockKind>().ToDictionary(k => k, k => written.Count(r => r.Kind == k));
        return new StockRun(written.Count, written.Count(r => r.MinLevel is not null), byKind, Math.Round(clock.Elapsed.TotalSeconds, 2));
    }

    private static decimal? Round4(decimal? x) => x is { } v ? Math.Round(v, 4) : null;
    private static decimal? Round1(decimal? x) => x is { } v ? Math.Round(v, 1) : null;

    /// <summary>
    /// Keeps each level's recommendation id, and its AI explanation while the kind, the service level and the four numbers are unchanged; any change
    /// clears it, because it explains numbers that are no longer there.
    /// </summary>
    private static async Task KeepAsync(CmmsDbContext db, List<StockRecommendation> rows, CancellationToken ct)
    {
        var old = await db.StockRecommendations.AsNoTracking()
            .Select(r => new OldRow(r.Id, r.StockLevelId, r.Kind, r.ServiceLevel, r.MinLevel, r.ReorderLevel, r.MaxLevel, r.ReorderQuantity, r.AiText, r.AiLanguage, r.AiAt))
            .ToDictionaryAsync(r => r.StockLevelId, ct);
        foreach (var row in rows)
        {
            if (!old.TryGetValue(row.StockLevelId, out var o)) continue;
            row.Id = o.Id;
            if (o.Kind != row.Kind || o.ServiceLevel != row.ServiceLevel || o.Min != row.MinLevel || o.Reorder != row.ReorderLevel || o.Max != row.MaxLevel || o.ReorderQuantity != row.ReorderQuantity) continue;
            (row.AiText, row.AiLanguage, row.AiAt) = (o.AiText, o.AiLanguage, o.AiAt);
        }
    }

    /// <summary>
    /// Removes the organization's rows and writes the new ones, all or nothing, so a reader never sees the table half empty. A level removed while the
    /// calculation ran (a part edited, a store removed) is left out rather than failing the run. Returns the rows written.
    /// </summary>
    private static async Task<List<StockRecommendation>> ReplaceAsync(CmmsDbContext db, List<StockRecommendation> rows, CancellationToken ct)
    {
        var written = new List<StockRecommendation>();
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await DeleteAllAsync(db, ct);
            var live = (await db.StockLevels.Select(l => l.Id).ToListAsync(ct)).ToHashSet();
            written = rows.Where(r => live.Contains(r.StockLevelId)).ToList();
            foreach (var batch in written.Chunk(BatchSize)) { db.StockRecommendations.AddRange(batch); await db.SaveChangesAsync(ct); db.ChangeTracker.Clear(); }
            await tx.CommitAsync(ct);
        });
        return written;
    }

    /// <summary>
    /// Rows removed per statement when the organization's recommendations are replaced: under SQL Server's 5,000-lock point, so a large organization's
    /// delete keeps row locks instead of escalating to a lock on the whole table (which every other organization reads).
    /// </summary>
    internal const int DeleteChunk = 4000;

    /// <summary>
    /// Removes the organization's recommendations, at most <paramref name="chunk"/> rows per statement (DELETE TOP, no order needed), inside the
    /// caller's transaction. Returns how many.
    /// </summary>
    internal static async Task<int> DeleteAllAsync(CmmsDbContext db, CancellationToken ct, int chunk = DeleteChunk)
    {
        var (total, deleted) = (0, 0);
        do
        {
            deleted = await db.StockRecommendations.Take(chunk).ExecuteDeleteAsync(ct);
            total += deleted;
        } while (deleted == chunk);
        return total;
    }

    // ---------------- The critical-spares check ----------------

    /// <summary>
    /// Design §9: every critical spare on each of its covered sites, from live levels (a serial-tracked part counts its units in stock: not under repair,
    /// not disposed). Cover is worked out organization-wide here, in the service's own full-organization context; only rows whose site is in
    /// <paramref name="siteIds"/> (the caller's sites; null = all) and, when given, equal to <paramref name="siteId"/> are returned. Ordered by part number, then site code.
    /// </summary>
    internal static async Task<List<CriticalSpareRow>> CriticalSparesAsync(IServiceProvider sp, Guid tenantId, IReadOnlyList<Guid>? siteIds, Guid? siteId, CancellationToken ct)
    {
        await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, source: "Settings"));
        var settings = (await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Settings).FirstOrDefaultAsync(ct)) ?? new TenantSettings();
        var s = settings.Stock ?? new StockSettings();
        var n = Math.Max(1, s.CriticalSpareMinimum);
        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, settings.TimeZone);

        // Candidates: active parts that are flagged or listed on an asset (kits and serial-tracked parts included).
        var parts = await db.Parts.AsNoTracking()
            .Where(p => p.IsActive && (p.IsCritical || db.AssetParts.Any(ap => ap.PartId == p.Id)))
            .Select(p => new { p.Id, p.PartNumber, p.IsCritical, p.IsSerialTracked, p.LeadTimeDays })
            .ToListAsync(ct);
        if (parts.Count == 0) return [];
        var cover = await CoverAsync(db, ct);
        var stores = await db.Stores.AsNoTracking().Where(x => x.IsActive).Select(x => new { x.Id, x.Code, x.SiteId }).ToDictionaryAsync(x => x.Id, ct);
        var levels = (await db.StockLevels.AsNoTracking()
                .Where(l => l.Part!.IsActive && (l.Part.IsCritical || db.AssetParts.Any(ap => ap.PartId == l.PartId)))
                .Select(l => new { l.PartId, l.StoreId, l.QuantityOnHand }).ToListAsync(ct))
            .Where(l => stores.ContainsKey(l.StoreId)).ToLookup(l => l.PartId);
        var units = (await db.Assets.AsNoTracking()
                .Where(a => a.PartId != null && a.StoreId != null && a.Status != AssetStatus.Disposed && a.Status != AssetStatus.UnderRepair)
                .GroupBy(a => new { a.PartId, a.StoreId })
                .Select(g => new { g.Key.PartId, g.Key.StoreId, Count = g.Count() }).ToListAsync(ct))
            .Where(u => stores.ContainsKey(u.StoreId!.Value)).ToLookup(u => u.PartId!.Value);
        // The site's recommended minimums (from the last calculation), summed per part and site.
        var mins = (await db.StockRecommendations.AsNoTracking().Where(r => r.MinLevel != null).Select(r => new { r.PartId, r.StoreId, r.MinLevel }).ToListAsync(ct))
            .Where(r => stores.ContainsKey(r.StoreId))
            .GroupBy(r => (r.PartId, stores[r.StoreId].SiteId)).ToDictionary(g => g.Key, g => g.Sum(r => r.MinLevel!.Value));
        var catalogue = await CatalogueAsync(db, ct);
        var samples = await SamplesByPartAsync(db, today, ct);
        var siteCodes = await db.Sites.AsNoTracking().Select(x => new { x.Id, x.Code }).ToDictionaryAsync(x => x.Id, x => x.Code, ct);

        var rows = new List<(string PartNumber, string SiteCode, CriticalSpareRow Row)>();
        foreach (var p in parts)
        {
            // What each active store holds: its level, or for a serial-tracked part its units there (a unit's store counts even without a level).
            var holdings = p.IsSerialTracked
                ? levels[p.Id].Select(l => l.StoreId).Union(units[p.Id].Select(u => u.StoreId!.Value))
                    .Select(st => (StoreId: st, OnHand: (decimal)units[p.Id].Where(u => u.StoreId == st).Sum(u => u.Count))).ToList()
                : levels[p.Id].Select(l => (l.StoreId, OnHand: l.QuantityOnHand)).ToList();
            var cls = Classify(p.IsCritical, cover.GetValueOrDefault(p.Id), s.UnlinkedClass, holdings.Select(h => stores[h.StoreId].SiteId).Distinct());
            if (!cls.IsCriticalSpare) continue;
            var pack = catalogue.GetValueOrDefault(p.Id);
            var lt = StockMath.Lead(samples.GetValueOrDefault(p.Id) ?? [], pack?.LeadTimeDays, p.LeadTimeDays, s.DefaultLeadTimeDays);
            foreach (var site in cls.CoveredSites)
            {
                if (siteIds is not null && !siteIds.Contains(site)) continue;
                if (siteId is { } only && site != only) continue;
                var here = holdings.Where(h => stores[h.StoreId].SiteId == site).OrderBy(h => stores[h.StoreId].Code, StringComparer.Ordinal)
                    .Select(h => new StoreHolding(h.StoreId, h.OnHand)).ToList();
                var onHand = here.Sum(h => h.OnHand);
                var required = Math.Max(n, mins.GetValueOrDefault((p.Id, site)));
                var status = here.Count == 0 || onHand <= 0m ? CriticalSpareStatus.NoneHeld : onHand < required ? CriticalSpareStatus.BelowMinimum : CriticalSpareStatus.Ok;
                rows.Add((p.PartNumber, siteCodes.GetValueOrDefault(site, ""), new CriticalSpareRow(p.Id, site, here, onHand, required, status,
                    cls.ClassRule, cls.ProtectedAssets, cls.ProtectedAssetCount, Math.Round(lt.Days, 2), lt.Source)));
            }
        }
        return rows.OrderBy(r => r.PartNumber, StringComparer.Ordinal).ThenBy(r => r.SiteCode, StringComparer.Ordinal).Select(r => r.Row).ToList();
    }
}
