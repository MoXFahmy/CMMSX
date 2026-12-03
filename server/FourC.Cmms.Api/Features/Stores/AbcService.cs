using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>What one recalculation did: stock lines classed (and how they split), lines left without a class, and lines whose class changed.</summary>
public sealed record AbcRun(int Classed, int A, int B, int C, int Unclassed, int Changed);

/// <summary>
/// ABC classes per store (0.34.0). A stock line is classed when its part is active and neither serial-tracked nor shelf-life, and it holds stock or
/// had net use in the last 12 months. Use is what the store issued less what came back, at the cost of the moment; kit, transfer, shipment and
/// adjustment entries are not use. Never changes stock. Dates of the next count are placed by cycle counting, not here.
/// </summary>
public static class AbcService
{
    public const string NotClassed = "This stock line isn't classed: it has no stock and no use in the last 12 months, or its part is inactive, serial-tracked or a shelf-life item.";
    public const string LineNotFound = "Stock line not found.";

    private sealed record Use(decimal Value, decimal NetIssued);

    /// <summary>Per (part, store): the value used and the net quantity issued in the 12 months before <paramref name="today"/>; only the part's own when <paramref name="partId"/> is given.</summary>
    private static async Task<Dictionary<(Guid PartId, Guid StoreId), Use>> UseAsync(CmmsDbContext db, DateOnly today, Guid? partId, CancellationToken ct)
    {
        var (from, to) = Abc.Window(today);
        var moves = db.StockTransactions.AllSites().Where(t => (t.Type == StockTransactionType.Issue || t.Type == StockTransactionType.Return) && t.Date >= from && t.Date <= to);
        if (partId is { } id) moves = moves.Where(t => t.PartId == id);
        var rows = await moves.GroupBy(t => new { t.PartId, t.StoreId })
            .Select(g => new { g.Key.PartId, g.Key.StoreId, Value = -g.Sum(t => t.Quantity * t.UnitCost), Net = -g.Sum(t => t.Quantity) }).ToListAsync(ct);
        return rows.ToDictionary(r => (r.PartId, r.StoreId), r => new Use(r.Value, r.Net));
    }

    private static bool InScope(bool partOk, StockLevel level, Use? use) => partOk && (level.QuantityOnHand > 0 || use is { NetIssued: > 0 });

    /// <summary>With cycle counting on: a level newly classed (<paramref name="before"/> null) gets its first date, one whose class changed is re-placed by the new class's cycle. Dates are never written when it is off.</summary>
    private static void Place(TenantSettings settings, StockLevel level, AbcClass? before, DateOnly today)
    {
        var cycle = CycleCounts.CycleFor(settings, level.AbcClass!.Value);
        level.NextCountOn = before is { } old
            ? CountSlots.OnClassChange(cycle, level.PartId, level.StoreId, today, level.LastCountedOn, level.NextCountOn, CycleCounts.IntervalOf(settings.Inventory, old))
            : CountSlots.FirstPlacing(cycle, level.PartId, level.StoreId, today, level.LastCountedOn);
    }

    /// <summary>Works out every store's classes from the last 12 months of use and writes them; with cycle counting on it also places every classed line that has no date. Pinned classes stay. <paramref name="now"/> (the real clock when null) only stamps the run.</summary>
    public static async Task<AbcRun> RecalculateAsync(CmmsDbContext db, DateOnly today, CancellationToken ct, DateTimeOffset? now = null)
    {
        var use = await UseAsync(db, today, null, ct);
        var partsOk = (await db.Parts.AsNoTracking().Where(p => p.IsActive && !p.IsSerialTracked && !p.IsShelfItem).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
        var settings = await SlaQueries.SettingsAsync(db, ct);
        var inventory = settings.Inventory;
        var levels = await db.StockLevels.AllSites().ToListAsync(ct);
        var stamp = now ?? DateTimeOffset.UtcNow;
        var counts = new int[3];
        int unclassed = 0, changed = 0;

        var scoped = levels.Select(l => (Level: l, Use: use.GetValueOrDefault((l.PartId, l.StoreId)), Ok: partsOk.Contains(l.PartId))).ToList();
        foreach (var store in scoped.Where(x => InScope(x.Ok, x.Level, x.Use)).GroupBy(x => x.Level.StoreId))
        {
            var classes = Abc.Classify(store.Select(x => new AbcLevel(x.Level.Id, x.Use?.Value ?? 0, x.Level.AbcPinned ? x.Level.AbcClass : null)).ToList(), inventory.AbcShareA, inventory.AbcShareB);
            foreach (var (level, usage, _) in store)
            {
                var cls = classes[level.Id];
                var before = level.AbcClass;
                level.AbcValue = usage?.Value ?? 0;
                level.AbcSetAt = stamp;
                if (before != cls)
                {
                    level.AbcClass = cls;
                    if (inventory.CycleCounting) Place(settings, level, before, today);
                    if (before is not null) changed++;
                }
                counts[(int)cls - 1]++;
            }
        }
        foreach (var (level, _, _) in scoped.Where(x => !InScope(x.Ok, x.Level, x.Use)))
        {
            unclassed++;
            // Out of scope: no class, no date to count (the day it was last counted stays as a fact).
            level.AbcClass = null; level.AbcValue = null; level.AbcSetAt = null; level.AbcPinned = false; level.NextCountOn = null;
        }
        await db.SaveChangesAsync(ct);
        // With cycle counting on, every classed line ends up with a date, also lines classed while it was off or by an interrupted run (the one place that heals them).
        if (inventory.CycleCounting) await CycleCounts.PlaceMissingAsync(db, settings, today, ct);
        return new AbcRun(counts.Sum(), counts[0], counts[1], counts[2], unclassed, changed);
    }

    /// <summary>Pins a line to a class (it keeps it through recalculations); null unpins it: it keeps its class until the next recalculation, which then classes it normally.</summary>
    public static async Task SetClassAsync(CmmsDbContext db, Guid levelId, AbcClass? pinTo, DateOnly today, CancellationToken ct)
    {
        var level = await db.StockLevels.FirstOrDefaultAsync(l => l.Id == levelId, ct) ?? throw new DomainException(LineNotFound);
        if (pinTo is not { } cls) { level.AbcPinned = false; await db.SaveChangesAsync(ct); return; }
        var use = (await UseAsync(db, today, level.PartId, ct)).GetValueOrDefault((level.PartId, level.StoreId));
        var partOk = await db.Parts.AsNoTracking().AnyAsync(p => p.Id == level.PartId && p.IsActive && !p.IsSerialTracked && !p.IsShelfItem, ct);
        if (!InScope(partOk, level, use)) throw new DomainException(NotClassed);
        // AbcSetAt stays: it says when the month's ranking was done, not when someone pinned a line.
        var before = level.AbcClass;
        level.AbcClass = cls;
        if (before != cls && (await SlaQueries.SettingsAsync(db, ct)) is { Inventory.CycleCounting: true } settings) Place(settings, level, before, today);
        level.AbcPinned = true;
        level.AbcValue = use?.Value ?? 0;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Whether this month's recalculation is still to do: no stock line has been ranked since local midnight of the 1st of <paramref name="today"/>'s month
    /// in <paramref name="timeZone"/>. (Lines that are out of scope carry no ranking date, so they never count as done.)
    /// </summary>
    public static async Task<bool> MonthlyDueAsync(CmmsDbContext db, DateOnly today, string? timeZone, CancellationToken ct)
    {
        var first = new DateTime(today.Year, today.Month, 1);
        var zone = Sla.Zone(timeZone);
        var since = new DateTimeOffset(first, zone.GetUtcOffset(first));
        return !await db.StockLevels.AllSites().AnyAsync(l => l.AbcSetAt >= since, ct);
    }

    /// <summary>
    /// The monthly look at every organization with cycle counting on that accepts changes: on the first run of the organization's month it recalculates.
    /// Safe to repeat. A failure for one organization is logged by id and type, and the others go on. Never writes the organization's settings.
    /// </summary>
    public static async Task RunMonthlyAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AbcService));
        List<(Guid Id, string Zone)> due;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
        {
            // Settings is JSON, so it is read whole.
            var open = await root.Tenants.AsNoTracking().Writable().Where(t => t.SignUpPendingSince == null).Select(t => new { t.Id, t.Settings }).ToListAsync(ct);
            due = open.Where(t => t.Settings.Inventory.CycleCounting).Select(t => (t.Id, t.Settings.TimeZone)).ToList();
        }
        foreach (var (id, zone) in due)
        {
            try
            {
                await using var db = new CmmsDbContext(options, new FixedTenantContext(id, source: "Job"));
                var today = OrganizationTime.Today(now, zone);
                if (await MonthlyDueAsync(db, today, zone, ct)) await RecalculateAsync(db, today, ct, now);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("ABC recalculation failed for {TenantId} ({Error})", id, ex.GetType().Name);
            }
        }
    }

    /// <summary>Whether this change of flags switches the part ON as serial-tracked or shelf-life (<paramref name="serial"/> / <paramref name="shelf"/>: the flags being switched on).</summary>
    internal static bool Switching(Part part, bool serial, bool shelf) => serial && !part.IsSerialTracked || shelf && !part.IsShelfItem;

    /// <summary>A part switched to serial-tracked or shelf-life is no longer classed anywhere: class columns and next count date cleared, last counted kept (a recalculation would do the same, later).</summary>
    internal static Task ClearAsync(CmmsDbContext db, Guid partId, CancellationToken ct) =>
        db.StockLevels.AllSites().Where(l => l.PartId == partId).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.AbcClass, (AbcClass?)null).SetProperty(l => l.AbcValue, (decimal?)null).SetProperty(l => l.AbcSetAt, (DateTimeOffset?)null)
            .SetProperty(l => l.AbcPinned, false).SetProperty(l => l.NextCountOn, (DateOnly?)null), ct);
}
