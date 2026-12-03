using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Cycle counting routes (0.34.0): ABC classes now; the count lists come with the counting itself.</summary>
public static class CycleCountEndpoints
{
    /// <summary>The class to pin a stock line to ("A", "B" or "C"); null unpins it.</summary>
    public sealed record AbcInput(AbcClass? AbcClass);

    public static void MapCycleCountEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/inventory").WithTags("Cycle counting");

        g.MapPost("/abc/recalculate", async (CmmsDbContext db, CancellationToken ct) =>
            Results.Ok(await AbcService.RecalculateAsync(db, await PhoneStock.DayAsync(db, DateTimeOffset.UtcNow, ct), ct))).RequirePermission(Permissions.InventoryManage);

        g.MapPut("/stock-levels/{id:guid}/abc", async (Guid id, AbcInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!await db.StockLevels.AnyAsync(l => l.Id == id, ct)) return Results.NotFound();
            await AbcService.SetClassAsync(db, id, i.AbcClass, await PhoneStock.DayAsync(db, DateTimeOffset.UtcNow, ct), ct);
            var level = await db.StockLevels.AsNoTracking().Where(l => l.Id == id).Select(l => new { l.Id, l.AbcClass, l.AbcPinned }).FirstAsync(ct);
            return Results.Ok(level);
        }).RequirePermission(Permissions.InventoryManage);
    }
}
