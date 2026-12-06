using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Tools;

/// <summary>
/// Tools on the web (0.41.0): the tool units and their states (<c>inventory.view</c>), each unit's checkouts, and checkout, return, mark lost and the change of a
/// return's hours (<c>inventory.transact</c>). The moves themselves are <see cref="ToolDesk"/>'s, shared with the phone.
/// </summary>
public static class ToolEndpoints
{
    /// <summary>The states a tool unit shows in, worked out (not stored).</summary>
    public const string InCrib = "inCrib", Out = "out", Overdue = "overdue", AtRepair = "atRepair", Lost = "lost";

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/tools").WithTags("Tools");

        // One row per tool unit the person sees: in the crib, out, overdue, at repair, or lost (other scrapped units are left out).
        g.MapGet("/", async (Guid? storeId, string? state, Guid? partId, CmmsDbContext db, CancellationToken ct) =>
        {
            var parts = (await db.Parts.AsNoTracking().Where(p => p.IsTool && (partId == null || p.Id == partId))
                .Select(p => new { p.Id, p.PartNumber, p.Name, p.NameAr }).ToListAsync(ct)).ToDictionary(p => p.Id);
            if (parts.Count == 0) return Results.Ok(Array.Empty<object>());
            var partIds = parts.Keys.ToList();
            var units = await db.Assets.AsNoTracking().Where(a => a.PartId != null && partIds.Contains(a.PartId.Value))
                .Select(a => new { a.Id, PartId = a.PartId!.Value, a.AssetNumber, a.SerialNumber, a.StoreId, a.Status, a.ParentAssetId }).ToListAsync(ct);
            var unitIds = units.Select(u => u.Id).ToList();
            var checkouts = unitIds.Count == 0 ? [] : await db.ToolCheckouts.AllSites().AsNoTracking()
                .Where(c => unitIds.Contains(c.UnitId) && c.ReturnedAt == null).ToListAsync(ct); // open or lost
            var open = checkouts.Where(c => c.ReturnedAt == null && c.LostAt == null).ToDictionary(c => c.UnitId);
            var lost = checkouts.Where(c => c.LostAt != null).GroupBy(c => c.UnitId).ToDictionary(x => x.Key, x => x.OrderByDescending(c => c.LostAt).First());
            var (people, jobs) = await ToolDesk.NamesAsync(db, checkouts.Select(c => c.EmployeeId), checkouts.Select(c => c.WorkOrderId), ct);
            var now = DateTimeOffset.UtcNow;
            var rows = units.Select(u =>
            {
                var o = open.GetValueOrDefault(u.Id);
                var gone = o is null ? lost.GetValueOrDefault(u.Id) : null;
                var s = u.Status switch
                {
                    AssetStatus.Disposed => gone is null ? null : Lost,
                    AssetStatus.UnderRepair => AtRepair,
                    _ when u.ParentAssetId is not null => null, // never for a tool: fitting one is refused
                    _ => o is null ? InCrib : o.DueBackAt < now ? Overdue : Out,
                };
                return new { u, State = s, Checkout = o ?? gone, StoreId = u.StoreId ?? gone?.StoreId };
            }).Where(x => x.State is not null && (storeId == null || x.StoreId == storeId) && (string.IsNullOrEmpty(state) || x.State == state)).ToList();
            var storeIds = rows.Select(x => x.StoreId).OfType<Guid>().Distinct().ToList();
            var stores = storeIds.Count == 0 ? [] : await db.Stores.AllSites().AsNoTracking().Where(s => storeIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => new { s.Code, s.Name }, ct);
            return Results.Ok(rows.OrderBy(x => parts[x.u.PartId].PartNumber, StringComparer.Ordinal).ThenBy(x => x.u.AssetNumber, StringComparer.Ordinal).Select(x =>
            {
                var c = x.Checkout;
                var part = parts[x.u.PartId];
                return new
                {
                    UnitId = x.u.Id, x.u.PartId, part.PartNumber, PartName = Bilingual.Pick(part.Name, part.NameAr), UnitNumber = x.u.AssetNumber, x.u.SerialNumber,
                    x.StoreId, StoreCode = x.StoreId is { } sid ? stores.GetValueOrDefault(sid)?.Code : null, StoreName = x.StoreId is { } sn ? stores.GetValueOrDefault(sn)?.Name : null,
                    x.State, Holder = c is null ? null : ToolDesk.Holder(people, jobs, c.EmployeeId, c.WorkOrderId),
                    EmployeeId = c?.EmployeeId, WorkOrderId = c?.WorkOrderId, WorkOrderNumber = c?.WorkOrderId is { } w ? jobs.GetValueOrDefault(w) : null,
                    OutAt = c?.OutAt, DueBackAt = c?.DueBackAt, LostAt = c?.LostAt,
                    CheckoutId = x.State is Out or Overdue ? c?.Id : null,
                };
            }));
        }).RequirePermission(Permissions.InventoryView);

        // A unit's checkouts, newest first, with the hours, the rate it went out at and its charge.
        g.MapGet("/units/{unitId:guid}/checkouts", async (Guid unitId, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!await db.Assets.AnyAsync(a => a.Id == unitId && a.PartId != null, ct)) return Results.NotFound();
            var list = await db.ToolCheckouts.AsNoTracking().Where(c => c.UnitId == unitId).OrderByDescending(c => c.OutAt).ToListAsync(ct);
            var ids = list.Select(c => (Guid?)c.Id).ToList();
            var charges = ids.Count == 0 ? [] : await db.WorkOrderCosts.AsNoTracking().Where(x => ids.Contains(x.ToolCheckoutId))
                .ToDictionaryAsync(x => x.ToolCheckoutId!.Value, x => ToolRules.Charge(x.Quantity, x.UnitCost), ct);
            var (people, jobs) = await ToolDesk.NamesAsync(db, list.Select(c => c.EmployeeId), list.Select(c => c.WorkOrderId), ct);
            var now = DateTimeOffset.UtcNow;
            return Results.Ok(list.Select(c => new
            {
                c.Id, c.EmployeeId, EmployeeName = c.EmployeeId is { } e ? people.GetValueOrDefault(e) : null,
                c.WorkOrderId, WorkOrderNumber = c.WorkOrderId is { } w ? jobs.GetValueOrDefault(w) : null,
                c.StoreId, c.OutAt, c.OutByName, c.DueBackAt, c.ReturnedAt, c.ReturnedByName, c.LostAt, c.Hours, c.Rate,
                Charge = charges.TryGetValue(c.Id, out var charge) ? charge : (decimal?)null, c.Notes,
                State = c.LostAt is not null ? Lost : c.ReturnedAt is not null ? "returned" : c.DueBackAt < now ? Overdue : Out,
                RowVersion = Convert.ToBase64String(c.RowVersion),
            }));
        }).RequirePermission(Permissions.InventoryView);

        g.MapPost("/{unitId:guid}/checkout", async (Guid unitId, CheckoutInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            if (!await db.Assets.AnyAsync(a => a.Id == unitId && a.PartId != null, ct)) return Results.NotFound();
            var c = await ToolDesk.CheckOutAsync(db, ctx, unitId, input, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { c.Id, c.OutAt, c.DueBackAt, RowVersion = Convert.ToBase64String(c.RowVersion) });
        }).RequirePermission(Permissions.InventoryTransact);

        g.MapPost("/checkouts/{id:guid}/return", async (Guid id, ReturnInput? input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            if (!await db.ToolCheckouts.AnyAsync(c => c.Id == id, ct)) return Results.NotFound();
            return Results.Ok(Answer(await ToolDesk.ReturnAsync(db, ctx, id, input ?? new ReturnInput(null, null, null), DateTimeOffset.UtcNow, ct)));
        }).RequirePermission(Permissions.InventoryTransact);

        g.MapPost("/checkouts/{id:guid}/lost", async (Guid id, ReturnInput? input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            if (!await db.ToolCheckouts.AnyAsync(c => c.Id == id, ct)) return Results.NotFound();
            return Results.Ok(Answer(await ToolDesk.LostAsync(db, ctx, id, input ?? new ReturnInput(null, null, null), DateTimeOffset.UtcNow, ct)));
        }).RequirePermission(Permissions.InventoryTransact);

        g.MapPut("/checkouts/{id:guid}", async (Guid id, ChangeReturnInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            if (!await db.ToolCheckouts.AnyAsync(c => c.Id == id, ct)) return Results.NotFound();
            var c = await ToolDesk.ChangeAsync(db, ctx, id, input, ct);
            var charge = await db.WorkOrderCosts.AsNoTracking().Where(x => x.ToolCheckoutId == c.Id).Select(x => (decimal?)(x.Quantity * x.UnitCost)).FirstOrDefaultAsync(ct);
            return Results.Ok(new { c.Id, c.Hours, Charge = charge is { } v ? Math.Round(v, 2, MidpointRounding.AwayFromZero) : (decimal?)null, RowVersion = Convert.ToBase64String(c.RowVersion) });
        }).RequirePermission(Permissions.InventoryTransact);
    }

    private static object Answer(ReturnOutcome o) => new
    {
        o.Checkout.Id, o.Checkout.Hours, Charge = o.Charge is { } c ? ToolRules.Charge(c.Quantity, c.UnitCost) : (decimal?)null,
        Note = o.Note is null ? null : Translator.T(o.Note), RowVersion = Convert.ToBase64String(o.Checkout.RowVersion),
    };
}
