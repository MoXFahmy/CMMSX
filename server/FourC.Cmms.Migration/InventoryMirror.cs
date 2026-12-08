using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Purchasing;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>The parts of the materials import a mirror sync (0.45.0) adds, and the store-level balances both kinds of import share (D10).</summary>
static partial class InventoryImport
{
    /// <summary>The most ids one query lists (SQL Server takes at most 2,100 parameters).</summary>
    private const int MirrorPage = 1000;

    /// <summary>A ledger row as a mirror sync compares it with 4CSQL: no more than it needs.</summary>
    private sealed record LedgerRow(Guid Id, string Ref, Guid PartId, decimal Quantity, decimal UnitCost, DateOnly Date);

    /// <summary>
    /// Sets every store level's quantity on hand to its ledger total (D10). The materials pass calls it once its ledger rows are saved, and a
    /// mirror sync's Remove stage again once it removed ledger rows or store levels, or added an opening balance. A level of a part from 4CSQL
    /// that no ledger row moves holds nothing; a part from 4CSQL that a store holds stock of gets a level there when it has none (the Remove
    /// stage took it). A level of a part made in CMX that no ledger row moves is left as it is. Reads the totals and the levels once, untracked;
    /// tracks, changes and saves the levels that differ a batch at a time (<see cref="ImportBatch.Size"/>, as an import saves).
    /// </summary>
    public static Task RecomputeBalancesAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) => RecomputeBalancesAsync(db, tenantId, ImportBatch.Size, ct);

    /// <summary><see cref="RecomputeBalancesAsync(CmmsDbContext, Guid, CancellationToken)"/>, no save writing more than <paramref name="batchSize"/> levels (0.29.7).</summary>
    public static async Task RecomputeBalancesAsync(CmmsDbContext db, Guid tenantId, int batchSize, CancellationToken ct)
    {
        var page = Math.Clamp(batchSize, 1, MirrorPage);
        var totals = (await db.StockTransactions.IgnoreQueryFilters().Where(t => t.TenantId == tenantId).GroupBy(t => new { t.PartId, t.StoreId })
            .Select(g => new { g.Key.PartId, g.Key.StoreId, Qty = g.Sum(t => t.Quantity) }).ToListAsync(ct)).ToDictionary(x => (x.PartId, x.StoreId), x => x.Qty);
        var legacyParts = (await db.Parts.IgnoreQueryFilters().Where(p => p.TenantId == tenantId && p.LegacyRef != null).Select(p => new { p.Id, p.IsDeleted }).ToListAsync(ct))
            .ToDictionary(p => p.Id, p => p.IsDeleted);
        var levels = await db.StockLevels.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == tenantId)
            .Select(l => new { l.Id, l.PartId, l.StoreId, l.QuantityOnHand }).ToListAsync(ct);
        var change = new Dictionary<Guid, decimal>();
        foreach (var l in levels)
            if ((totals.TryGetValue((l.PartId, l.StoreId), out var qty) || legacyParts.ContainsKey(l.PartId)) && l.QuantityOnHand != qty) change[l.Id] = qty;
        foreach (var ids in change.Keys.Chunk(page))
        {
            foreach (var level in await db.StockLevels.IgnoreQueryFilters().Where(l => ids.Contains(l.Id)).ToListAsync(ct)) level.QuantityOnHand = change[level.Id];
            await db.SaveChangesAsync(ct);
        }
        var placed = levels.Select(l => (l.PartId, l.StoreId)).ToHashSet();
        var missing = totals.Where(t => t.Value != 0 && !placed.Contains(t.Key) && legacyParts.TryGetValue(t.Key.PartId, out var deleted) && !deleted).ToList();
        foreach (var rows in missing.Chunk(page))
        {
            foreach (var ((partId, storeId), qty) in rows) db.StockLevels.Add(new StockLevel { TenantId = tenantId, PartId = partId, StoreId = storeId, QuantityOnHand = qty });
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// A mirror sync's supplier catalogue: for each part from 4CSQL (it has a <c>stock:</c> ref), CMX's rows against the suppliers 4CSQL lists
    /// for it (its <c>stock_code_supplier</c> rows, and its own supplier while 4CSQL still has the part). A row is marked doomed when its
    /// supplier came from 4CSQL too (it has a <c>supplier:</c> ref) and 4CSQL does not list the pair (R21), a part 4CSQL deleted included: its
    /// rows go first (children first), so the part can go after them. A CMX-made supplier's row, with the prices and packs 4CSQL never holds,
    /// always stays. A missing row of a part this run read waits for the Remove stage (R15). The rows are read once, untracked.
    /// </summary>
    private static async Task MirrorCatalogueAsync(CmmsDbContext db, Guid tenantId, LegacyMaterials m, LegacyReport report, ImportBatcher b, MirrorBook book,
        Dictionary<string, Part> parts, Dictionary<string, Supplier> suppliers, Func<Part, Supplier, SupplierPart> newRow)
    {
        var ct = b.Token;
        var seen = book.SeenOf("Part");
        var supplierById = suppliers.Values.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        var fromLegacy = supplierById.Values.Where(s => s.LegacyRef is { } r && r.StartsWith("supplier:", StringComparison.OrdinalIgnoreCase)).Select(s => s.Id).ToHashSet();
        var listed = m.PartSuppliers.Select(x => (Part: parts.GetValueOrDefault(x.Part.Trim()), Supplier: suppliers.GetValueOrDefault(x.Supplier.Trim())))
            .Where(x => x.Part is not null && x.Supplier is not null).ToLookup(x => x.Part!.Id, x => x.Supplier!);
        var have = (await db.SupplierParts.IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == tenantId && !r.IsDeleted).ToListAsync(ct)).ToLookup(r => r.PartId);
        foreach (var part in parts.Values.Where(p => p.LegacyRef is { } r && r.StartsWith("stock:", StringComparison.OrdinalIgnoreCase)))
        {
            var read = seen.Contains(part.LegacyRef!); // else 4CSQL deleted the part: its own supplier (stockcode's) is gone with it
            var want = new Dictionary<Guid, Supplier>();
            foreach (var s in listed[part.Id]) want.TryAdd(s.Id, s);
            if (read && part.PreferredSupplierId is { } id && supplierById.TryGetValue(id, out var own)) want.TryAdd(id, own);
            var rows = have[part.Id].ToList();
            book.Managed("Catalogue row", rows.Count);
            foreach (var row in rows.Where(r => !want.ContainsKey(r.SupplierId) && fromLegacy.Contains(r.SupplierId))) book.Doomed("Catalogue row", row);
            if (!read) continue;
            var had = rows.Select(r => r.SupplierId).ToHashSet();
            var missing = want.Values.Where(s => !had.Contains(s.Id)).Select(s => newRow(part, s)).ToList();
            if (missing.Count == 0) continue;
            book.Pending("Catalogue row", missing.Count, async () =>
            {
                foreach (var row in missing)
                {
                    db.SupplierParts.Add(row);
                    report.Created("Catalogue row");
                    await b.ReleaseAsync(row);
                }
            });
        }
    }
}
