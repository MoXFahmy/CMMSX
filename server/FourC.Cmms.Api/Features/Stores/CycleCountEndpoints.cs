using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Cycle counting routes (0.34.0): ABC classes and how many lines a day keep up with the cycles; the count lists come with the counting itself.</summary>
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

        // Per store: its classed lines and the lines a day that keep up with the intervals (shown beside the daily number in Settings › Inventory).
        g.MapGet("/cycle-counts/keep-up", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var settings = await SlaQueries.SettingsAsync(db, ct);
            var week = CountSlots.WorkingDays(settings).Count;
            var stores = await db.Stores.AsNoTracking().OrderBy(s => s.Code).Select(s => new { s.Id, s.Code }).ToListAsync(ct);
            var counts = (await db.StockLevels.AsNoTracking().Where(l => l.AbcClass != null).GroupBy(l => new { l.StoreId, l.AbcClass })
                .Select(x => new { x.Key.StoreId, x.Key.AbcClass, N = x.Count() }).ToListAsync(ct)).ToDictionary(x => (x.StoreId, x.AbcClass), x => x.N);
            int Levels(Guid store, AbcClass c) => counts.GetValueOrDefault((store, (AbcClass?)c));
            return Results.Ok(stores.Select(s => new
            {
                StoreId = s.Id, s.Code, LevelsA = Levels(s.Id, AbcClass.A), LevelsB = Levels(s.Id, AbcClass.B), LevelsC = Levels(s.Id, AbcClass.C),
                KeepUp = CountSlots.KeepUp(Levels(s.Id, AbcClass.A), Levels(s.Id, AbcClass.B), Levels(s.Id, AbcClass.C), settings.Inventory, week),
            }));
        }).RequirePermission(Permissions.InventoryView);
    }
}
