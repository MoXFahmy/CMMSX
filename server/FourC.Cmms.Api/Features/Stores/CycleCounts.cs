using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>A level that may be on a count list (0.34.0): its class and the day it is next due.</summary>
public sealed record DueLevel(Guid PartId, AbcClass Class, DateOnly NextCountOn, string? Bin, string PartNumber);

/// <summary>A classed stock level of an active, quantity-counted part, as the cycle counts read it.</summary>
internal sealed record ClassedLevel(Guid StoreId, Guid PartId, AbcClass Class, DateOnly? NextCountOn, string? Bin, string PartNumber, decimal Value);

/// <summary>Cycle counts (0.34.0): the daily list of parts to count, starting a cycle count, and placing next-count dates on stock lines by the count cycle of each line's class.</summary>
public static class CycleCounts
{
    /// <summary>Used only if cycle counting is somehow on without a start day (the settings page always sets one): a fixed Sunday, so dates stay deterministic.</summary>
    private static readonly DateOnly FallbackSince = new(2026, 1, 4);

    /// <summary>Days between counts of a class.</summary>
    public static int IntervalOf(InventorySettings s, AbcClass c) => c switch { AbcClass.A => s.IntervalA, AbcClass.B => s.IntervalB, _ => s.IntervalC };

    /// <summary>The count cycle of a class under the organization's settings.</summary>
    public static CountCycle CycleFor(TenantSettings s, AbcClass c) => new(s.Inventory.CycleCountingSince ?? FallbackSince, IntervalOf(s.Inventory, c), CountSlots.WorkingDays(s));

    /// <summary>Places a first date on every classed line that has none; returns how many.</summary>
    public static async Task<int> PlaceMissingAsync(CmmsDbContext db, TenantSettings s, DateOnly today, CancellationToken ct)
    {
        var levels = await db.StockLevels.AllSites().Where(l => l.AbcClass != null && l.NextCountOn == null).ToListAsync(ct);
        foreach (var l in levels)
            l.NextCountOn = CountSlots.FirstPlacing(CycleFor(s, l.AbcClass!.Value), l.PartId, l.StoreId, today, l.LastCountedOn);
        await db.SaveChangesAsync(ct);
        return levels.Count;
    }

    /// <summary>
    /// Re-places every line of class <paramref name="c"/> after its interval changed from <paramref name="oldInterval"/> (the new one is in <paramref name="s"/>):
    /// a shorter interval never makes a date later. Returns how many.
    /// </summary>
    public static async Task<int> ReplaceClassAsync(CmmsDbContext db, TenantSettings s, AbcClass c, int oldInterval, DateOnly today, CancellationToken ct)
    {
        var cycle = CycleFor(s, c);
        var levels = await db.StockLevels.AllSites().Where(l => l.AbcClass == c).ToListAsync(ct);
        foreach (var l in levels)
            l.NextCountOn = CountSlots.OnClassChange(cycle, l.PartId, l.StoreId, today, l.LastCountedOn, l.NextCountOn, oldInterval);
        await db.SaveChangesAsync(ct);
        return levels.Count;
    }

    public const string NothingDue = "Nothing is due for counting in this store today.";

    /// <summary>Bins in shelf order for now: ordinal, a part without a bin last. One place, so the pick list's order can replace it.</summary>
    private static int CompareBins(string? a, string? b) =>
        string.IsNullOrWhiteSpace(a) ? (string.IsNullOrWhiteSpace(b) ? 0 : 1) : string.IsNullOrWhiteSpace(b) ? -1 : string.CompareOrdinal(a, b);

    /// <summary>
    /// The parts to count today, at most <paramref name="cap"/>: the levels due by <paramref name="today"/>, overdue ones first, then class A, B, C,
    /// then bin order, then part number.
    /// </summary>
    public static IReadOnlyList<Guid> DueList(IEnumerable<DueLevel> levels, DateOnly today, int cap) =>
        levels.Where(l => l.NextCountOn <= today)
            .OrderBy(l => l.NextCountOn < today ? 0 : 1).ThenBy(l => l.Class).ThenBy(l => l.Bin, Comparer<string?>.Create(CompareBins)).ThenBy(l => l.PartNumber, StringComparer.Ordinal)
            .Take(Math.Max(cap, 0)).Select(l => l.PartId).ToList();

    /// <summary>The daily number of lines of a store: the one set for it, or what keeps up with its intervals.</summary>
    internal static int DailyLines(TenantSettings s, Guid storeId, IReadOnlyCollection<ClassedLevel> storeLevels) =>
        s.Inventory.DailyLines.TryGetValue(storeId, out var set) ? set
            : CountSlots.KeepUp(storeLevels.Count(l => l.Class == AbcClass.A), storeLevels.Count(l => l.Class == AbcClass.B), storeLevels.Count(l => l.Class == AbcClass.C),
                s.Inventory, CountSlots.WorkingDays(s).Count);

    /// <summary>Today's list for a store from its classed levels.</summary>
    internal static IReadOnlyList<Guid> TodaysList(TenantSettings s, Guid storeId, IReadOnlyCollection<ClassedLevel> storeLevels, DateOnly today) =>
        DueList(storeLevels.Where(l => l.NextCountOn != null).Select(l => new DueLevel(l.PartId, l.Class, l.NextCountOn!.Value, l.Bin, l.PartNumber)), today, DailyLines(s, storeId, storeLevels));

    /// <summary>The classed levels of one store, or of every store.</summary>
    internal static IQueryable<ClassedLevel> ClassedLevels(CmmsDbContext db, Guid? storeId = null) =>
        db.StockLevels.AsNoTracking()
            .Where(l => (storeId == null || l.StoreId == storeId) && l.AbcClass != null && l.Part!.IsActive && !l.Part.IsSerialTracked && !l.Part.IsShelfItem)
            .Select(l => new ClassedLevel(l.StoreId, l.PartId, l.AbcClass!.Value, l.NextCountOn, l.Bin, l.Part!.PartNumber, l.AbcValue ?? 0));

    private static Task<Guid?> OpenCycleCountAsync(CmmsDbContext db, Guid storeId, CancellationToken ct) =>
        db.StockCounts.AsNoTracking().Where(c => c.StoreId == storeId && c.Kind == StockCountKind.Cycle && c.Status == StockCountStatus.Open).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);

    /// <summary>
    /// "Count today's parts": the store's open cycle count, or a new one holding today's list. Two people starting at once end up on the same count:
    /// the unique index lets one in, and the other reads the winner.
    /// </summary>
    public static async Task<Guid> StartAsync(CmmsDbContext db, Guid storeId, string storeCode, CancellationToken ct)
    {
        if (await OpenCycleCountAsync(db, storeId, ct) is { } open) return open;
        var settings = await SlaQueries.SettingsAsync(db, ct);
        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, settings.TimeZone);
        var list = TodaysList(settings, storeId, await ClassedLevels(db, storeId).ToListAsync(ct), today);
        if (list.Count == 0) throw new DomainException(NothingDue);
        var count = new StockCount
        {
            StoreId = storeId, Kind = StockCountKind.Cycle, Name = $"{storeCode} cycle {today:yyyy-MM-dd}",
            Items = list.Select((id, i) => new StockCountItem { PartId = id, Order = i }).ToList(),
        };
        db.StockCounts.Add(count);
        try
        {
            await db.SaveChangesAsync(ct);
            return count.Id;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await OpenCycleCountAsync(db, storeId, ct) is not { } winner) throw; // not the index: a real failure
            return winner;
        }
    }
}
