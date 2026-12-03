using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Placing next-count dates on stock lines (0.34.0), by the count cycle of each line's class. Saves what it places.</summary>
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
}
