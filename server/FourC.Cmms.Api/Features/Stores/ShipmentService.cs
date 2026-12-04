using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>One part to ship: how many, and from which batch (shelf-life parts).</summary>
public sealed record ShipLine(Guid PartId, decimal Quantity, string? BatchNumber);

/// <summary>
/// Stock sent from one store to another (0.34.0). Shipping takes it out of the sending store (a TransferOut per line) and into neither: it is
/// "in transit" until the receiving store receives it, or it is sent back to the sender, or written off as lost on the way ("closed short").
/// </summary>
/// <remarks>
/// Every move on a shipment locks the shipment's row first, so moves on one shipment run one after another and its status, recomputed from all its
/// lines at the end, is never computed from a line another move is still changing. Each line then moves with one conditional UPDATE that never takes
/// more than is still in transit; the ledger posts sit in the same transaction, so a move that loses a race posts nothing.
/// </remarks>
public static class ShipmentService
{
    private enum Move { Receive, SendBack, CloseShort }

    /// <summary>
    /// The checks a shipment fails on before anything moves (stores, parts, quantities, batches), so the "Ship anyway?" question about reserved stock
    /// is asked only of a shipment that could go through. The sending store must be one the person sees; the receiving store may be any active store
    /// of the organization (a site-limited store keeper ships to other sites).
    /// </summary>
    internal static async Task CheckAsync(CmmsDbContext db, Guid fromStoreId, Guid toStoreId, DateOnly date, IReadOnlyList<ShipLine> lines, CancellationToken ct)
    {
        if (fromStoreId == toStoreId) throw new DomainException("Choose a different store to ship to.");
        if (lines.Count == 0) throw new DomainException("Add at least one part to ship.");
        if (!await db.Stores.AnyAsync(s => s.Id == fromStoreId, ct)) throw new DomainException("Store not found.");
        var to = await db.Stores.AllSites().AsNoTracking().Where(s => s.Id == toStoreId).Select(s => new { s.Code, s.IsActive }).FirstOrDefaultAsync(ct)
            ?? throw new DomainException("Store not found.");
        if (!to.IsActive) throw new DomainException($"Store {to.Code} is inactive.");
        var ids = lines.Select(l => l.PartId).Distinct().ToList();
        var parts = await db.Parts.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        foreach (var l in lines)
        {
            var part = parts.GetValueOrDefault(l.PartId) ?? throw new DomainException("Part not found.");
            // A serial part's units move one by one (their own transfer); a shipment carries quantities only.
            if (part.IsSerialTracked) throw new DomainException($"{part.PartNumber} is serial-tracked: transfer its units one by one.");
            await StockLedger.CheckAsync(db, new StockPost(StockTransactionType.TransferOut, l.PartId, fromStoreId, l.Quantity, date, BatchNumber: l.BatchNumber.Clean()), ct);
        }
    }

    /// <summary>
    /// Ships <paramref name="lines"/> from one store to another: one TransferOut per line (Reference = the shipment's number), and each line keeps its
    /// TransferOut's unit cost, batch and expiry, which travel with it to wherever it ends up.
    /// </summary>
    public static async Task<Shipment> ShipAsync(CmmsDbContext db, ITenantContext ctx, Guid fromStoreId, Guid toStoreId, DateOnly date,
        string? note, IReadOnlyList<ShipLine> lines, CancellationToken ct)
    {
        await CheckAsync(db, fromStoreId, toStoreId, date, lines, ct);
        return await db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear(); // may run again after a dropped connection: start from what is stored (0.29.1)
            var fromSite = await db.Stores.Where(s => s.Id == fromStoreId).Select(s => s.SiteId).FirstAsync(tk);
            var to = await db.Stores.AllSites().AsNoTracking().Where(s => s.Id == toStoreId).Select(s => new { s.Code, s.SiteId }).FirstAsync(tk);
            var (sequence, prefix) = Numbering.For(await SlaQueries.SettingsAsync(db, tk), null, NumberKind.Shipment);
            var number = await Numbering.NextAsync(db, sequence, prefix, 5,
                n => db.Shipments.AllSites().AnyAsync(s => s.Number == n, tk),
                p => db.Shipments.AllSites().Where(s => s.Number.StartsWith(p)).Select(s => s.Number).ToListAsync(tk), tk);
            var shipment = new Shipment
            {
                Number = number, FromStoreId = fromStoreId, ToStoreId = toStoreId, FromSiteId = fromSite, ToSiteId = to.SiteId, ShippedOn = date,
                ShippedById = ctx.UserId, ShippedByName = Trim(ctx.UserName, 200), Note = Trim(note, 1000), Status = ShipmentStatus.InTransit,
            };
            foreach (var l in lines)
            {
                var batch = l.BatchNumber.Clean();
                var expiry = batch is null ? null
                    : await db.StockTransactions.Where(t => t.PartId == l.PartId && t.StoreId == fromStoreId && t.BatchNumber == batch).MaxAsync(t => t.ExpiryDate, tk);
                var o = await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.TransferOut, l.PartId, fromStoreId, l.Quantity, date,
                    Reference: number, BatchNumber: batch, ExpiryDate: expiry, Notes: $"Shipment {number} to {to.Code}"), tk);
                shipment.Lines.Add(new ShipmentLine
                {
                    ShipmentId = shipment.Id, PartId = l.PartId, Quantity = l.Quantity, UnitCost = o.UnitCost, BatchNumber = o.BatchNumber, ExpiryDate = o.ExpiryDate, TransferOutId = o.Id,
                });
            }
            db.Shipments.Add(shipment);
            await db.SaveChangesAsync(tk);
            return shipment;
        }, ct);
    }

    /// <summary>Receives <paramref name="lines"/> (line, quantity) into the receiving store, which the person must see; the sending store need not be.</summary>
    public static async Task ReceiveAsync(CmmsDbContext db, ITenantContext ctx, Guid shipmentId, DateOnly date,
        IReadOnlyList<(Guid LineId, decimal Quantity)> lines, CancellationToken ct)
    {
        if (lines.Count == 0) throw new DomainException("Enter what was received.");
        if (lines.Any(l => l.Quantity <= 0)) throw new DomainException("Quantity must be positive.");
        var s = await SeenAsync(db, shipmentId, ct);
        await RequireStoreAsync(db, s.ToStoreId, ct);
        var fromCode = await db.Stores.AllSites().Where(x => x.Id == s.FromStoreId).Select(x => x.Code).FirstAsync(ct);
        await MoveAsync(db, ctx, s, date, Move.Receive, lines, $"Shipment {s.Number} from {fromCode}", null, ct);
    }

    /// <summary>Sends everything still in transit, on every line, back into the sending store (which the person must see) at the line's cost.</summary>
    public static async Task SendBackAsync(CmmsDbContext db, ITenantContext ctx, Guid shipmentId, DateOnly date, CancellationToken ct)
    {
        var s = await SeenAsync(db, shipmentId, ct);
        await RequireStoreAsync(db, s.FromStoreId, ct);
        await MoveAsync(db, ctx, s, date, Move.SendBack, null, $"Shipment {s.Number} sent back", null, ct);
    }

    /// <summary>
    /// Writes off everything still in transit, on every line, as lost on the way: it comes back into the sending store (which the person must see) at
    /// the line's cost and goes straight out again as an adjustment, so the sender's balance is unchanged and the loss shows in its ledger.
    /// </summary>
    public static async Task CloseShortAsync(CmmsDbContext db, ITenantContext ctx, Guid shipmentId, DateOnly date, string reason, CancellationToken ct)
    {
        if (reason.Clean() is not { } why) throw new DomainException("Enter the reason for the loss.");
        var s = await SeenAsync(db, shipmentId, ct);
        await RequireStoreAsync(db, s.FromStoreId, ct);
        await MoveAsync(db, ctx, s, date, Move.CloseShort, null, $"Shipment {s.Number} closed short", why, ct);
    }

    /// <summary>The shipment, if the person sees either end of it.</summary>
    private static async Task<Shipment> SeenAsync(CmmsDbContext db, Guid shipmentId, CancellationToken ct) =>
        await db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == shipmentId, ct) ?? throw new DomainException("Shipment not found.");

    /// <summary>A move posts into a store the person must see (P3).</summary>
    private static async Task RequireStoreAsync(CmmsDbContext db, Guid storeId, CancellationToken ct)
    {
        if (!await db.Stores.AnyAsync(x => x.Id == storeId, ct)) throw new DomainException("Store not found.");
    }

    /// <summary>
    /// One move on a shipment, in one transaction: lock the shipment, move each line with a conditional UPDATE, post the TransferIn (and, closing short,
    /// the adjustment) at the line's cost, then recompute the status. <paramref name="wanted"/> null: everything still in transit on every line.
    /// </summary>
    private static Task MoveAsync(CmmsDbContext db, ITenantContext ctx, Shipment s, DateOnly date, Move move, IReadOnlyList<(Guid LineId, decimal Quantity)>? wanted,
        string notes, string? reason, CancellationToken ct) =>
        db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear(); // may run again after a dropped connection: start from what is stored (0.29.1)
            var now = DateTimeOffset.UtcNow;
            // The lock: every move on this shipment waits here for the one before it to commit.
            if (await db.Shipments.Where(x => x.Id == s.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, now).SetProperty(x => x.UpdatedById, ctx.UserId), tk) == 0)
                throw new DomainException("Shipment not found.");
            var lines = await db.ShipmentLines.AsNoTracking().Where(l => l.ShipmentId == s.Id).ToListAsync(tk);
            var todo = wanted is not null
                ? wanted.Select(w => (Line: lines.FirstOrDefault(l => l.Id == w.LineId) ?? throw new DomainException("Shipment line not found."), w.Quantity)).ToList()
                : lines.Where(l => Shipments.InTransit(l) > 0).Select(l => (Line: l, Quantity: Shipments.InTransit(l))).ToList();
            if (todo.Count == 0) throw new DomainException("Nothing on this shipment is still in transit.");
            var into = move == Move.Receive ? s.ToStoreId : s.FromStoreId;
            var lossReason = Trim(reason, 500);
            foreach (var (line, q) in todo)
            {
                var still = db.ShipmentLines.Where(l => l.Id == line.Id && l.Quantity - l.Received - l.SentBack - l.Lost >= q);
                var moved = move switch
                {
                    Move.Receive => await still.ExecuteUpdateAsync(u => u.SetProperty(l => l.Received, l => l.Received + q)
                        .SetProperty(l => l.UpdatedAt, now).SetProperty(l => l.UpdatedById, ctx.UserId), tk),
                    Move.SendBack => await still.ExecuteUpdateAsync(u => u.SetProperty(l => l.SentBack, l => l.SentBack + q)
                        .SetProperty(l => l.UpdatedAt, now).SetProperty(l => l.UpdatedById, ctx.UserId), tk),
                    _ => await still.ExecuteUpdateAsync(u => u.SetProperty(l => l.Lost, l => l.Lost + q).SetProperty(l => l.LossReason, lossReason)
                        .SetProperty(l => l.UpdatedAt, now).SetProperty(l => l.UpdatedById, ctx.UserId), tk),
                };
                if (moved == 0)
                {
                    var left = await db.ShipmentLines.Where(l => l.Id == line.Id).Select(l => l.Quantity - l.Received - l.SentBack - l.Lost).FirstAsync(tk);
                    var partNumber = await db.Parts.Where(p => p.Id == line.PartId).Select(p => p.PartNumber).FirstAsync(tk);
                    throw new DomainException($"Only {left:0.###} of {partNumber} is still in transit.");
                }
                await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.TransferIn, line.PartId, into, q, date, UnitCost: line.UnitCost, Reference: s.Number,
                    BatchNumber: line.BatchNumber, ExpiryDate: line.ExpiryDate, Notes: notes, RelatedTransactionId: line.TransferOutId), tk);
                if (move == Move.CloseShort)
                    await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Adjustment, line.PartId, into, -q, date, UnitCost: line.UnitCost, Reference: s.Number,
                        BatchNumber: line.BatchNumber, ExpiryDate: line.ExpiryDate, Notes: $"Lost in transit, shipment {s.Number}: {reason}"), tk);
            }
            var status = Shipments.StatusOf(await db.ShipmentLines.AsNoTracking().Where(l => l.ShipmentId == s.Id).ToListAsync(tk));
            await db.Shipments.Where(x => x.Id == s.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, status), tk);
            return true;
        }, ct);

    private static string? Trim(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];
}
