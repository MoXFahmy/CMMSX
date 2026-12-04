using System.Globalization;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>What an assembly or a break did: the reference every one of its ledger entries carries, the kit's unit cost, and the entries.</summary>
public sealed record KitResult(string Reference, decimal KitUnitCost, IReadOnlyList<Guid> TransactionIds);

/// <summary>One part of a kit as it stands now: how many go into one kit, and the figures the stock moves need.</summary>
public sealed record KitPart(Guid PartId, string PartNumber, decimal QuantityPerKit, bool AllowNegativeStock);

/// <summary>
/// Assembling kits from parts in a store and breaking them back (0.34.0). Every move goes through the stock ledger in one transaction,
/// so a failed move leaves nothing behind, and every entry carries the same reference and the kit it belongs to.
/// </summary>
public static class KitService
{
    /// <summary>The kit's current list, by part number. A part that isn't a kit is refused.</summary>
    public static async Task<(Part Kit, IReadOnlyList<KitPart> Parts)> ListAsync(CmmsDbContext db, Guid kitPartId, CancellationToken ct)
    {
        var kit = await db.Parts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == kitPartId, ct) ?? throw new DomainException("Part not found.");
        if (!kit.IsKit) throw new DomainException(Kits.NotAKit);
        var parts = await db.KitComponents.AsNoTracking().Where(k => k.KitPartId == kitPartId).OrderBy(k => k.ComponentPart!.PartNumber)
            .Select(k => new KitPart(k.ComponentPartId, k.ComponentPart!.PartNumber, k.QuantityPerKit, k.ComponentPart.AllowNegativeStock)).ToListAsync(ct);
        return (kit, parts);
    }

    /// <summary>The same for every entry of a kit's moves on a day, so they read as one job in the ledger.</summary>
    private static string ReferenceFor(string kitNumber, DateOnly date)
    {
        var reference = $"KIT-{kitNumber}-{date:yyyyMMdd}";
        return reference.Length <= 100 ? reference : reference[..100];
    }

    private static async Task<string> StoreCodeAsync(CmmsDbContext db, Guid storeId, CancellationToken ct) =>
        await db.Stores.AsNoTracking().Where(s => s.Id == storeId).Select(s => s.Code).FirstOrDefaultAsync(ct) ?? throw new DomainException("Store not found.");

    private static string Number(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>Takes <paramref name="kits"/> times the list out of the store and puts the kits in, at what the parts cost. Nothing is posted when a part is short.</summary>
    public static async Task<KitResult> AssembleAsync(CmmsDbContext db, ITenantContext ctx, Guid kitPartId, Guid storeId, int kits, DateOnly date, CancellationToken ct)
    {
        if (kits < 1) throw new DomainException(Kits.AssembleOne);
        var (kit, parts) = await ListAsync(db, kitPartId, ct);
        await StoreCodeAsync(db, storeId, ct);
        var ids = parts.Select(p => p.PartId).ToList();
        var onHand = await db.StockLevels.AsNoTracking().Where(l => l.StoreId == storeId && ids.Contains(l.PartId)).ToDictionaryAsync(l => l.PartId, l => l.QuantityOnHand, ct);
        var short1 = parts.Where(p => !p.AllowNegativeStock && onHand.GetValueOrDefault(p.PartId) < p.QuantityPerKit * kits)
            .Select(p => $"{p.PartNumber} needs {Number(p.QuantityPerKit * kits)}, has {Number(onHand.GetValueOrDefault(p.PartId))}").ToList();
        if (short1.Count > 0) throw new DomainException(Kits.Format(Kits.ShortParts, string.Join("; ", short1)));

        var reference = ReferenceFor(kit.PartNumber, date);
        return await db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear();
            var moved = new List<Guid>();
            var value = 0m;
            foreach (var part in parts)
            {
                var o = await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.KitOut, part.PartId, storeId, part.QuantityPerKit * kits, date, Reference: reference, KitPartId: kitPartId), tk);
                value += -o.Quantity * o.UnitCost;
                moved.Add(o.Id);
            }
            var unitCost = Math.Round(value / kits, 4);
            var kitIn = await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.KitIn, kitPartId, storeId, kits, date, UnitCost: unitCost, Reference: reference, KitPartId: kitPartId), tk);
            moved.Add(kitIn.Id);
            return new KitResult(reference, unitCost, moved);
        }, ct);
    }

    /// <summary>
    /// Takes <paramref name="kits"/> kits out of the store at the kit's average cost and puts the kit's current list back in, the kits' value shared between
    /// the parts by <see cref="Kits.BreakUnitCosts"/>. The list may have been edited since the kits were made: the kits' value is what goes back, whatever the list says now.
    /// </summary>
    public static async Task<KitResult> BreakAsync(CmmsDbContext db, ITenantContext ctx, Guid kitPartId, Guid storeId, int kits, DateOnly date, CancellationToken ct)
    {
        if (kits < 1) throw new DomainException(Kits.BreakOne);
        var (kit, parts) = await ListAsync(db, kitPartId, ct);
        var storeCode = await StoreCodeAsync(db, storeId, ct);
        var inStore = await db.StockLevels.AsNoTracking().Where(l => l.StoreId == storeId && l.PartId == kitPartId).Select(l => (decimal?)l.QuantityOnHand).FirstOrDefaultAsync(ct) ?? 0;
        if (!kit.AllowNegativeStock && inStore < kits) throw new DomainException(Kits.Format(Kits.OnlyKits, Number(inStore), storeCode));

        var reference = ReferenceFor(kit.PartNumber, date);
        return await db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear();
            var ids = parts.Select(p => p.PartId).ToList();
            var averages = await db.Parts.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.AverageCost, tk);
            var moved = new List<Guid>();
            var o = await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.KitOut, kitPartId, storeId, kits, date, Reference: reference, KitPartId: kitPartId), tk);
            moved.Add(o.Id);
            var costs = Kits.BreakUnitCosts(kits * o.UnitCost, parts.Select(p => (averages[p.PartId], p.QuantityPerKit * kits)).ToList());
            for (var i = 0; i < parts.Count; i++)
            {
                var back = await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.KitIn, parts[i].PartId, storeId, parts[i].QuantityPerKit * kits, date,
                    UnitCost: costs[i], Reference: reference, KitPartId: kitPartId), tk);
                moved.Add(back.Id);
            }
            return new KitResult(reference, o.UnitCost, moved);
        }, ct);
    }
}
