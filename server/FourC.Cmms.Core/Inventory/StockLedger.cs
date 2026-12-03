using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Inventory;

/// <summary>An opening balance for a new stock level (see <see cref="StockLedger.PostOpeningBalances"/>).</summary>
public sealed record OpeningBalance(Part Part, Store Store, StockLevel Level, decimal Quantity, DateOnly Date, string? BatchNumber, DateOnly? ExpiryDate, string Notes);

public sealed record StockPost(
    StockTransactionType Type, Guid PartId, Guid StoreId, decimal Quantity, DateOnly Date,
    decimal? UnitCost = null, Guid? WorkOrderId = null, Guid? LocationId = null, Guid? SupplierId = null,
    Guid? PurchaseOrderId = null, Guid? PurchaseOrderLineId = null, string? Reference = null, string? BatchNumber = null,
    DateOnly? ExpiryDate = null, string? Notes = null, Guid? RelatedTransactionId = null, string? LegacyRef = null, Guid? CostCentreId = null,
    bool UnitMove = false, Guid? KitPartId = null);

/// <summary>
/// The only place stock quantities change. Each call writes one immutable ledger entry and moves the store balance with a
/// single conditional UPDATE, so concurrent issues can never take a non-negative part below zero.
/// Callers wrap related posts in a transaction (<see cref="CmmsDbContext.InTransactionAsync{T}"/>).
/// </summary>
public static class StockLedger
{
    /// <summary>
    /// The checks a post fails on before it moves anything (quantity, store, shelf-life batch and expiry), without posting.
    /// Lets a caller ask "Issue anyway?" about reserved stock only when the issue could actually go through.
    /// </summary>
    public static async Task CheckAsync(CmmsDbContext db, StockPost p, CancellationToken ct = default) => await ValidateAsync(db, p, ct);

    private static async Task<(Part Part, Store Store, decimal Delta, string? Batch)> ValidateAsync(CmmsDbContext db, StockPost p, CancellationToken ct)
    {
        if (p.Quantity == 0) throw new DomainException("Quantity must not be zero.");
        if (p.Type != StockTransactionType.Adjustment && p.Quantity < 0) throw new DomainException("Quantity must be positive.");
        var part = await db.Parts.FirstOrDefaultAsync(x => x.Id == p.PartId, ct) ?? throw new DomainException("Part not found.");
        if (part.IsSerialTracked && !p.UnitMove && p.LegacyRef is null) throw new DomainException(SerialRefusal(p.Type));
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(x => x.Id == p.StoreId, ct) ?? throw new DomainException("Store not found.");
        if (!store.IsActive) throw new DomainException($"Store {store.Code} is inactive.");
        var delta = p.Type switch
        {
            StockTransactionType.Receipt or StockTransactionType.Return or StockTransactionType.TransferIn or StockTransactionType.KitIn => p.Quantity,
            StockTransactionType.Issue or StockTransactionType.TransferOut or StockTransactionType.KitOut => -p.Quantity,
            _ => p.Quantity,
        };
        var batch = string.IsNullOrWhiteSpace(p.BatchNumber) ? null : p.BatchNumber.Trim();
        // A part that is somehow both serial-tracked and shelf-life is handled as a serial part (0.26.1): its units carry no batch.
        if (part.IsShelfItem && !part.IsSerialTracked && p.LegacyRef is null)
        {
            if (batch is null) throw new DomainException($"{part.PartNumber} is a shelf-life item: enter the batch number.");
            if (p.Type == StockTransactionType.Receipt && p.ExpiryDate is null) throw new DomainException($"{part.PartNumber} is a shelf-life item: enter the batch expiry date.");
            if (delta < 0)
            {
                var b = await db.StockTransactions.Where(t => t.PartId == part.Id && t.StoreId == store.Id && t.BatchNumber == batch)
                    .GroupBy(_ => 1).Select(g => new { Qty = g.Sum(t => t.Quantity), Expiry = g.Max(t => t.ExpiryDate) }).FirstOrDefaultAsync(ct);
                if (b is null || b.Qty < -delta) throw new DomainException($"Batch {batch} has only {b?.Qty ?? 0:0.###} {part.UnitOfMeasure} in {store.Code}.");
                if (b.Expiry is { } exp && exp < p.Date && p.Type == StockTransactionType.Issue) throw new DomainException($"Batch {batch} expired on {exp:yyyy-MM-dd} and cannot be issued.");
            }
        }
        return (part, store, delta, batch);
    }

    /// <summary>
    /// Why a quantity move on a serial-tracked part is refused, and what to do instead (0.24.0): its stock moves only through its
    /// units, so the quantity in a store always equals the units there.
    /// </summary>
    public static string SerialRefusal(StockTransactionType type) => type switch
    {
        StockTransactionType.Issue or StockTransactionType.Return => "This part is serial-tracked: fit or remove a unit on the work order.",
        StockTransactionType.Adjustment => "This part is serial-tracked: scrap a unit or register a found one on the part's units.",
        StockTransactionType.Receipt => "Enter a serial number for each piece received.",
        _ => "This part is serial-tracked: transfer units by choosing them on the part's units.",
    };

    /// <summary>Refuses a quantity move on a serial-tracked part before anything else is checked (the same rule the ledger applies).</summary>
    public static async Task RefuseSerialAsync(CmmsDbContext db, Guid partId, StockTransactionType type, CancellationToken ct = default)
    {
        if (await db.Parts.AnyAsync(x => x.Id == partId && x.IsSerialTracked, ct)) throw new DomainException(SerialRefusal(type));
    }

    /// <summary>
    /// The quantity an average-cost calculation weighs a new receipt against (0.34.0): the part's stock in every store plus what is still
    /// in transit on shipments (sent, not yet received, sent back or written off), never below zero.
    /// </summary>
    public static async Task<decimal> AverageBasisAsync(CmmsDbContext db, Guid partId, CancellationToken ct)
    {
        var onHand = await db.StockLevels.AllSites().Where(l => l.PartId == partId).SumAsync(l => (decimal?)l.QuantityOnHand, ct) ?? 0;
        var inTransit = await db.ShipmentLines.AllSites().Where(l => l.PartId == partId).SumAsync(l => (decimal?)(l.Quantity - l.Received - l.SentBack - l.Lost), ct) ?? 0;
        return Math.Max(onHand + inTransit, 0);
    }

    public static async Task<StockTransaction> PostAsync(CmmsDbContext db, ITenantContext ctx, StockPost p, CancellationToken ct = default)
    {
        var (part, store, delta, batch) = await ValidateAsync(db, p, ct);

        // Unit cost: receipts at the purchase price (recomputing the weighted average); everything else at average cost.
        var unitCost = p.UnitCost ?? part.AverageCost;
        if (p.Type is StockTransactionType.Receipt or StockTransactionType.KitIn)
        {
            var isReceipt = p.Type == StockTransactionType.Receipt;
            if (p.UnitCost is not { } price || price < 0) throw new DomainException(isReceipt ? "Enter the unit price." : "Enter the unit cost.");
            // The part's stock in every store, and in transit between them: its average cost is the organization's, whatever sites the person sees.
            var basis = await AverageBasisAsync(db, part.Id, ct);
            part.AverageCost = basis + p.Quantity > 0 ? Math.Round((part.AverageCost * basis + price * p.Quantity) / (basis + p.Quantity), 4) : price;
            if (isReceipt) part.LastPurchasePrice = price;
        }
        else if (p.Type == StockTransactionType.TransferIn && p.UnitCost is null && p.RelatedTransactionId is { } outId)
            unitCost = await db.StockTransactions.Where(t => t.Id == outId).Select(t => t.UnitCost).FirstAsync(ct);
        else if (p.Type == StockTransactionType.Return && p.RelatedTransactionId is { } issueId)
            unitCost = await db.StockTransactions.Where(t => t.Id == issueId).Select(t => t.UnitCost).FirstOrDefaultAsync(ct);

        var level = await db.StockLevels.FirstOrDefaultAsync(l => l.PartId == part.Id && l.StoreId == store.Id, ct);
        if (level is null)
        {
            if (delta < 0 && !part.AllowNegativeStock && p.LegacyRef is null) throw new DomainException($"{part.PartNumber} has no stock in {store.Code}.");
            level = new StockLevel { PartId = part.Id, StoreId = store.Id };
            db.StockLevels.Add(level);
            await db.SaveChangesAsync(ct);
        }
        var allowNegative = part.AllowNegativeStock || p.LegacyRef is not null;
        // A quantity move must not land on a part that was just switched to serial numbers (0.29.1): its stock would no longer equal its units.
        var byQuantity = !p.UnitMove && p.LegacyRef is null;
        var moved = await MoveAsync(db, part.Id, level.Id, delta, allowNegative, byQuantity, p.Type, ct);
        if (moved == 0)
        {
            var onHand = await db.StockLevels.Where(l => l.Id == level.Id).Select(l => l.QuantityOnHand).FirstAsync(ct);
            throw new NotEnoughStockException($"Not enough stock: {part.PartNumber} has {onHand:0.###} {part.UnitOfMeasure} in {store.Code}.");
        }

        var tx = new StockTransaction
        {
            Type = p.Type, PartId = part.Id, StoreId = store.Id, Quantity = delta, UnitCost = Math.Round(unitCost, 4), Date = p.Date,
            WorkOrderId = p.WorkOrderId, LocationId = p.LocationId, SupplierId = p.SupplierId, PurchaseOrderId = p.PurchaseOrderId, PurchaseOrderLineId = p.PurchaseOrderLineId, KitPartId = p.KitPartId,
            CostCentreId = p.WorkOrderId is null ? p.CostCentreId : null,
            Reference = Trim(p.Reference, 100), BatchNumber = Trim(batch, 100), ExpiryDate = p.ExpiryDate, Notes = Trim(p.Notes, 1000), RelatedTransactionId = p.RelatedTransactionId,
            CreatedAt = DateTimeOffset.UtcNow, CreatedById = ctx.UserId, CreatedByName = ctx.UserName, LegacyRef = p.LegacyRef,
        };
        db.StockTransactions.Add(tx);
        await db.SaveChangesAsync(ct);
        // An issue to a job lowers what is staged for it (0.34.0); an import's rows never stage, and skipping them saves a query per row.
        if (p.Type == StockTransactionType.Issue && p.WorkOrderId is { } workOrderId && p.LegacyRef is null) await Staging.AfterIssueAsync(db, workOrderId, part.Id, p.Quantity, ct);
        return tx;
    }

    /// <summary>
    /// Opening balances for stock levels that are new in this unit of work (added, not saved, so nobody else can move them):
    /// one adjustment entry each at the part's average cost, and the level's quantity set. These are the entries
    /// <see cref="PostAsync"/> would write, without its round trips for every line (an import posts thousands). The caller saves.
    /// </summary>
    public static void PostOpeningBalances(CmmsDbContext db, ITenantContext ctx, IEnumerable<OpeningBalance> lines)
    {
        foreach (var o in lines)
        {
            if (db.Entry(o.Level).State != EntityState.Added) throw new InvalidOperationException("Opening balances go only into new stock levels.");
            if (o.Quantity <= 0) throw new DomainException("Quantity must be positive.");
            if (!o.Store.IsActive) throw new DomainException($"Store {o.Store.Code} is inactive.");
            var batch = string.IsNullOrWhiteSpace(o.BatchNumber) ? null : o.BatchNumber.Trim();
            if (o.Part.IsShelfItem && !o.Part.IsSerialTracked && batch is null) throw new DomainException($"{o.Part.PartNumber} is a shelf-life item: enter the batch number.");
            o.Level.QuantityOnHand += o.Quantity;
            db.StockTransactions.Add(new StockTransaction
            {
                Type = StockTransactionType.Adjustment, PartId = o.Part.Id, StoreId = o.Store.Id, Quantity = o.Quantity, UnitCost = Math.Round(o.Part.AverageCost, 4),
                Date = o.Date, BatchNumber = Trim(batch, 100), ExpiryDate = o.ExpiryDate, Notes = Trim(o.Notes, 1000),
                CreatedAt = DateTimeOffset.UtcNow, CreatedById = ctx.UserId, CreatedByName = ctx.UserName,
            });
        }
    }

    /// <summary>
    /// The one conditional UPDATE that moves a store balance. The stock line is locked first, as everywhere (a switch to serial numbers locks the part's
    /// lines before it writes the part; a receipt writes the part last), so no one holds a lock on the part while waiting for a line. A quantity move then
    /// reads the part's serial flag in a statement of its own: it starts after the UPDATE got its lock, so a switch-on that committed while the move
    /// waited is seen (read-committed snapshot), and one that has not locked the lines yet waits for this transaction and counts after it. Serial: refused,
    /// and the transaction (this one, or the caller's) rolls the UPDATE back.
    /// </summary>
    private static Task<int> MoveAsync(CmmsDbContext db, Guid partId, Guid levelId, decimal delta, bool allowNegative, bool byQuantity, StockTransactionType type, CancellationToken ct)
    {
        async Task<int> Work(CancellationToken token)
        {
            var moved = await db.StockLevels.Where(l => l.Id == levelId && (allowNegative || l.QuantityOnHand + delta >= 0))
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.QuantityOnHand, l => l.QuantityOnHand + delta), token);
            if (moved > 0 && byQuantity && await db.Parts.AsNoTracking().AnyAsync(x => x.Id == partId && x.IsSerialTracked, token)) throw new DomainException(SerialRefusal(type));
            return moved;
        }
        return db.Database.CurrentTransaction is not null ? Work(ct) : db.InTransactionAsync(Work, ct);
    }

    /// <summary>Moves stock between stores at the outgoing average cost (or <paramref name="unitCost"/>: a unit's value at its condition, 0.34.0); returns (out, in).</summary>
    public static async Task<(StockTransaction Out, StockTransaction In)> TransferAsync(CmmsDbContext db, ITenantContext ctx, Guid partId, Guid fromStore, Guid toStore,
        decimal qty, DateOnly date, string? batch, string? notes, CancellationToken ct = default, bool unitMove = false, decimal? unitCost = null)
    {
        if (fromStore == toStore) throw new DomainException("Choose two different stores.");
        var expiry = batch is null ? null : await db.StockTransactions.Where(t => t.PartId == partId && t.StoreId == fromStore && t.BatchNumber == batch).MaxAsync(t => t.ExpiryDate, ct);
        var o = await PostAsync(db, ctx, new StockPost(StockTransactionType.TransferOut, partId, fromStore, qty, date, UnitCost: unitCost, BatchNumber: batch, Notes: notes, UnitMove: unitMove), ct);
        var i = await PostAsync(db, ctx, new StockPost(StockTransactionType.TransferIn, partId, toStore, qty, date, BatchNumber: batch, ExpiryDate: expiry, Notes: notes, RelatedTransactionId: o.Id, UnitMove: unitMove), ct);
        o.RelatedTransactionId = i.Id;
        await db.SaveChangesAsync(ct);
        return (o, i);
    }

    private static string? Trim(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];
}

/// <summary>The stock level couldn't cover the move (someone else may have just taken the stock): a refusal with the same text and status as any other.</summary>
public sealed class NotEnoughStockException(string message) : DomainException(message);
