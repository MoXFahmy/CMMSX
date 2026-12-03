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

    /// <summary>One week of the cycle view: the week's first day and how many lines of each class fall due in it.</summary>
    public sealed record WeekLoad(DateOnly WeekStart, int A, int B, int C);
    /// <summary>A store's classed lines and the value they were ranked on, by class.</summary>
    public sealed record ClassSummary(int A, int B, int C, decimal ValueA, decimal ValueB, decimal ValueC);
    /// <summary>One store on the Cycle counts page. <paramref name="DueToday"/> is the length of today's list (never past the daily number).</summary>
    public sealed record CycleStoreView(Guid StoreId, string Code, string Name, int DueToday, int Overdue, int DailyLines, IReadOnlyList<WeekLoad> NextWeeks,
        ClassSummary Summary, Guid? OpenCycleCountId);

    /// <summary>How many weeks ahead the Cycle counts page looks.</summary>
    private const int WeeksAhead = 4;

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

        // The Cycle counts page: per store what is due, what is overdue, the next four weeks by class and the class split. Two reads for every store.
        g.MapGet("/cycle-counts", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var settings = await SlaQueries.SettingsAsync(db, ct);
            var today = OrganizationTime.Today(DateTimeOffset.UtcNow, settings.TimeZone);
            // Weeks start on Sunday: the organization has no week-start setting.
            var firstWeek = today.AddDays(-(int)today.DayOfWeek);
            var stores = await db.Stores.AsNoTracking().OrderBy(s => s.Code).Select(s => new { s.Id, s.Code, s.Name }).ToListAsync(ct);
            var levels = (await CycleCounts.ClassedLevels(db).ToListAsync(ct)).ToLookup(l => l.StoreId);
            var open = (await db.StockCounts.AsNoTracking().Where(c => c.Kind == StockCountKind.Cycle && c.Status == StockCountStatus.Open)
                .Select(c => new { c.StoreId, c.Id }).ToListAsync(ct)).ToDictionary(c => c.StoreId, c => c.Id);
            return Results.Ok(stores.Select(s =>
            {
                var mine = levels[s.Id].ToList();
                int In(AbcClass c) => mine.Count(l => l.Class == c);
                decimal Value(AbcClass c) => mine.Where(l => l.Class == c).Sum(l => l.Value);
                var weeks = Enumerable.Range(0, WeeksAhead).Select(w =>
                {
                    var from = firstWeek.AddDays(7 * w);
                    var due = mine.Where(l => l.NextCountOn >= from && l.NextCountOn < from.AddDays(7)).ToList();
                    return new WeekLoad(from, due.Count(l => l.Class == AbcClass.A), due.Count(l => l.Class == AbcClass.B), due.Count(l => l.Class == AbcClass.C));
                }).ToList();
                return new CycleStoreView(s.Id, s.Code, s.Name, CycleCounts.TodaysList(settings, s.Id, mine, today).Count, mine.Count(l => l.NextCountOn < today),
                    CycleCounts.DailyLines(settings, s.Id, mine), weeks,
                    new ClassSummary(In(AbcClass.A), In(AbcClass.B), In(AbcClass.C), Value(AbcClass.A), Value(AbcClass.B), Value(AbcClass.C)),
                    open.TryGetValue(s.Id, out var id) ? id : null);
            }).ToList());
        }).RequirePermission(Permissions.InventoryView);

        // "Count today's parts": the store's open cycle count, or a new one with today's list.
        g.MapPost("/cycle-counts/{storeId:guid}/start", async (Guid storeId, CmmsDbContext db, CancellationToken ct) =>
        {
            var store = await db.Stores.AsNoTracking().Where(s => s.Id == storeId).Select(s => new { s.Id, s.Code }).FirstOrDefaultAsync(ct);
            if (store is null) return Results.NotFound();
            return Results.Ok(new { CountId = await CycleCounts.StartAsync(db, store.Id, store.Code, ct) });
        }).RequirePermission(Permissions.InventoryTransact);
    }
}
