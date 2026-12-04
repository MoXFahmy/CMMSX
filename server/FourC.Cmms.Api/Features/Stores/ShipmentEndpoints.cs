using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Shipments between stores (0.34.0): the list and a shipment's page, shipping, and receiving, sending back or closing short what is in transit. A shipment
/// is seen from either end; of the store at the other end, people see only its code, name and site.
/// </summary>
public static class ShipmentEndpoints
{
    public sealed record ShipInput(Guid? FromStoreId, Guid? ToStoreId, DateOnly? Date, string? Note, List<ShipLine>? Lines, bool Confirm = false);
    public sealed record ReceiveLineInput(Guid LineId, decimal Quantity);
    public sealed record ReceiveInput(DateOnly? Date, List<ReceiveLineInput>? Lines);
    public sealed record SendBackInput(DateOnly? Date);
    public sealed record CloseShortInput(DateOnly? Date, string? Reason);

    /// <summary>One end of a shipment as anyone who sees the shipment sees it: its code, name and site, nothing of its stock.</summary>
    public sealed record End(Guid Id, string Code, string Name, string SiteName);

    /// <summary>
    /// The stores at the ends of shipments, whatever sites the person sees (§5.2): a shipment seen from one end shows the other end's code, name and site.
    /// Only these three are read, and only for the stores asked for.
    /// </summary>
    internal static async Task<Dictionary<Guid, End>> EndsAsync(CmmsDbContext db, IEnumerable<Guid> storeIds, CancellationToken ct)
    {
        var ids = storeIds.Distinct().ToList();
        return await db.Stores.AllSites().AsNoTracking().Where(s => ids.Contains(s.Id)).Select(s => new End(s.Id, s.Code, s.Name, s.Site!.Name)).ToDictionaryAsync(e => e.Id, ct);
    }

    public static void MapShipmentEndpoints(this RouteGroupBuilder api)
    {
        // Where a store keeper can ship to: every active store of the organization, whatever sites they see (owner ruling, §5.2), by code, name and site only.
        api.MapGet("/inventory/stores/destinations", async (CmmsDbContext db, CancellationToken ct) =>
            await db.Stores.AllSites().AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Code).Select(s => new { s.Id, s.Code, s.Name, s.SiteId, SiteName = s.Site!.Name }).ToListAsync(ct))
            .WithTags("Shipments").RequirePermission(Permissions.InventoryTransact);

        var g = api.MapGroup("/inventory/shipments").WithTags("Shipments");

        // Shipments from or to a store (either end), newest first.
        g.MapGet("/", async (Guid? storeId, ShipmentStatus? status, CmmsDbContext db, CancellationToken ct) =>
        {
            var q = db.Shipments.AsNoTracking();
            if (storeId is { } sid) q = q.Where(s => s.FromStoreId == sid || s.ToStoreId == sid);
            if (status is { } st) q = q.Where(s => s.Status == st);
            var rows = await q.OrderByDescending(s => s.ShippedOn).ThenByDescending(s => s.CreatedAt).Take(500).Select(s => new
            {
                s.Id, s.Number, s.FromStoreId, s.ToStoreId, s.ShippedOn, s.Status, Lines = s.Lines.Count,
                Value = s.Lines.Sum(l => (decimal?)((l.Quantity - l.Received - l.SentBack - l.Lost) * l.UnitCost)) ?? 0,
            }).ToListAsync(ct);
            var ends = await EndsAsync(db, rows.SelectMany(r => new[] { r.FromStoreId, r.ToStoreId }), ct);
            return rows.Select(r => new
            {
                r.Id, r.Number, From = ends.GetValueOrDefault(r.FromStoreId), To = ends.GetValueOrDefault(r.ToStoreId), r.ShippedOn, r.Status, r.Lines, ValueInTransit = Math.Round(r.Value, 2),
            });
        }).RequirePermission(Permissions.InventoryView);

        g.MapGet("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var s = await db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            var ar = Bilingual.Arabic;
            var lines = await (from l in db.ShipmentLines.AsNoTracking()
                               join p in db.Parts on l.PartId equals p.Id
                               where l.ShipmentId == id
                               orderby p.PartNumber
                               select new
                               {
                                   l.Id, l.PartId, p.PartNumber, PartName = ar && p.NameAr != null ? p.NameAr : p.Name, Unit = p.UnitOfMeasure, l.Quantity, l.Received, l.SentBack, l.Lost,
                                   InTransit = l.Quantity - l.Received - l.SentBack - l.Lost, l.UnitCost, l.BatchNumber, l.ExpiryDate, l.LossReason,
                               }).ToListAsync(ct);
            var ends = await EndsAsync(db, [s.FromStoreId, s.ToStoreId], ct);
            // What the person may do: receiving posts into the receiving store, sending back and closing short into the sending store (P3).
            var open = lines.Any(l => l.InTransit > 0);
            var seesTo = await db.Stores.AnyAsync(x => x.Id == s.ToStoreId, ct);
            var seesFrom = await db.Stores.AnyAsync(x => x.Id == s.FromStoreId, ct);
            return Results.Ok(new
            {
                s.Id, s.Number, s.Status, From = ends.GetValueOrDefault(s.FromStoreId), To = ends.GetValueOrDefault(s.ToStoreId), s.ShippedOn, s.ShippedByName, s.Note,
                ValueInTransit = Math.Round(lines.Sum(l => l.InTransit * l.UnitCost), 2), Lines = lines,
                Actions = new { Receive = open && seesTo, SendBack = open && seesFrom, CloseShort = open && seesFrom },
            });
        }).RequirePermission(Permissions.InventoryView);

        g.MapPost("/", async (ShipInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var v = new Validator().When(i.FromStoreId is null, "fromStoreId", "Choose a store.").When(i.ToStoreId is null, "toStoreId", "Choose the receiving store.");
            if (!v.IsValid) return v.Problem();
            var lines = i.Lines ?? [];
            var date = i.Date ?? await PhoneStock.DayAsync(db, DateTimeOffset.UtcNow, ct);
            await ShipmentService.CheckAsync(db, i.FromStoreId!.Value, i.ToStoreId!.Value, date, lines, ct);
            if (!i.Confirm && await ReservedAsync(db, i.FromStoreId.Value, lines, ct) is { Count: > 0 } reserved) return InventoryEndpoints.ReservedAnswer(reserved);
            var s = await ShipmentService.ShipAsync(db, ctx, i.FromStoreId.Value, i.ToStoreId.Value, date, i.Note, lines, ct);
            return Results.Ok(new { s.Id, s.Number, Lines = s.Lines.Select(l => new { l.Id, l.PartId, l.Quantity, l.UnitCost }) });
        }).RequirePermission(Permissions.InventoryTransact);

        g.MapPost("/{id:guid}/receive", async (Guid id, ReceiveInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var date = i.Date ?? await PhoneStock.DayAsync(db, DateTimeOffset.UtcNow, ct);
            await ShipmentService.ReceiveAsync(db, ctx, id, date, (i.Lines ?? []).Select(l => (l.LineId, l.Quantity)).ToList(), ct);
            return Results.Ok(await AfterAsync(db, id, ct));
        }).RequirePermission(Permissions.InventoryTransact);

        g.MapPost("/{id:guid}/send-back", async (Guid id, SendBackInput? i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var date = i?.Date ?? await PhoneStock.DayAsync(db, DateTimeOffset.UtcNow, ct);
            await ShipmentService.SendBackAsync(db, ctx, id, date, ct);
            return Results.Ok(await AfterAsync(db, id, ct));
        }).RequirePermission(Permissions.InventoryTransact);

        g.MapPost("/{id:guid}/close-short", async (Guid id, CloseShortInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var date = i.Date ?? await PhoneStock.DayAsync(db, DateTimeOffset.UtcNow, ct);
            await ShipmentService.CloseShortAsync(db, ctx, id, date, i.Reason ?? "", ct);
            return Results.Ok(await AfterAsync(db, id, ct));
        }).RequirePermission(Permissions.InventoryTransact);
    }

    /// <summary>A shipment's status after a move.</summary>
    private static async Task<object> AfterAsync(CmmsDbContext db, Guid id, CancellationToken ct) =>
        new { Id = id, Status = await db.Shipments.AsNoTracking().Where(s => s.Id == id).Select(s => s.Status).FirstAsync(ct) };

    /// <summary>
    /// The "Ship anyway?" question: the open work orders that taking the shipment's parts out of the sending store would leave short, one row per work order
    /// and part. Lines of the same part are asked about together, since together they take that much from the store.
    /// </summary>
    internal static async Task<List<object>> ReservedAsync(CmmsDbContext db, Guid fromStoreId, IReadOnlyList<ShipLine> lines, CancellationToken ct)
    {
        var rows = new List<object>();
        var ids = lines.Select(l => l.PartId).Distinct().ToList();
        var numbers = await db.Parts.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PartNumber, ct);
        foreach (var part in lines.GroupBy(l => l.PartId).OrderBy(g => numbers.GetValueOrDefault(g.Key)))
        {
            var partNumber = numbers.GetValueOrDefault(part.Key);
            rows.AddRange((await InventoryEndpoints.ReservedConflictsAsync(db, part.Key, fromStoreId, part.Sum(l => l.Quantity), null, ct))
                .Select(c => new { c.WorkOrderId, c.WorkOrderNumber, c.Title, c.MoreShort, PartNumber = partNumber }));
        }
        return rows;
    }
}
