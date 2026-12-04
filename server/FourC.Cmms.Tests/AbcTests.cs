using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: ABC classes per store: what counts as use, what is classed, pinning, the monthly run and the part page.</summary>
public class AbcTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static DateOnly Past(int days) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-days);

    private sealed record Ws(Loop.Org O, Guid Store, Guid Store2, Guid Wo)
    {
        public HttpClient C => O.Admin;
    }

    private async Task<Ws> SetupAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        var store = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main", siteId = o.Site })));
        var store2 = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SAT", name = "Satellite", siteId = o.Site })));
        var wo = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Job", siteId = o.Site, type = "Corrective", priority = "Medium" })));
        return new Ws(o, store, store2, wo);
    }

    private static async Task<Guid> PartAsync(Ws w, string no, bool shelf = false, bool serial = false, params Guid[] stores) =>
        Id(await Ok(await w.C.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = shelf, allowNegativeStock = false, isSerialTracked = serial,
            levels = (stores.Length == 0 ? [w.Store] : stores).Select(s => new { storeId = s, bin = "A1", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 }),
        })));

    private static async Task ReceiveAsync(Ws w, Guid part, decimal qty, decimal cost, Guid? store = null, int daysAgo = 30) =>
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/receive", new { partId = part, storeId = store ?? w.Store, quantity = qty, unitCost = cost, date = Past(daysAgo) }));

    private static async Task IssueAsync(Ws w, Guid part, decimal qty, Guid? store = null, int daysAgo = 5) =>
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = part, storeId = store ?? w.Store, quantity = qty, workOrderId = w.Wo, date = Past(daysAgo) }));

    private static async Task ReturnAsync(Ws w, Guid part, decimal qty, int daysAgo = 4) =>
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/return", new { partId = part, storeId = w.Store, quantity = qty, workOrderId = w.Wo, date = Past(daysAgo) }));

    private static async Task<JsonElement> RecalcAsync(Ws w) => await Ok(await w.C.PostAsync("/api/inventory/abc/recalculate", null));

    private static async Task<JsonElement> LevelAsync(Ws w, Guid part, Guid? store = null) =>
        (await Ok(await w.C.GetAsync($"/api/parts/{part}"))).GetProperty("levels").EnumerateArray().Single(l => l.GetProperty("storeId").GetGuid() == (store ?? w.Store));

    private static string? ClassOf(JsonElement level) => level.GetProperty("abcClass").ValueKind == JsonValueKind.Null ? null : level.GetProperty("abcClass").GetString();

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }

    private Task SetDatesAsync(Guid level, DateOnly last, DateOnly next) => DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().Where(l => l.Id == level)
        .ExecuteUpdateAsync(s => s.SetProperty(l => l.LastCountedOn, last).SetProperty(l => l.NextCountOn, next)));

    [SkippableFact]
    public async Task Usage_is_the_stores_issues_less_returns_at_their_cost()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p1 = await PartAsync(w, "P-1"); var p2 = await PartAsync(w, "P-2"); var p3 = await PartAsync(w, "P-3");
        await ReceiveAsync(w, p1, 100, 10); await IssueAsync(w, p1, 8); await ReturnAsync(w, p1, 3);   // 5 × 10 = 50
        await ReceiveAsync(w, p2, 100, 4); await IssueAsync(w, p2, 5);                                  // 5 × 4 = 20
        await ReceiveAsync(w, p3, 100, 1); await IssueAsync(w, p3, 10);                                 // 10 × 1 = 10

        var run = await RecalcAsync(w);

        var l1 = await LevelAsync(w, p1); var l2 = await LevelAsync(w, p2); var l3 = await LevelAsync(w, p3);
        Assert.Equal([50m, 20m, 10m], [l1.GetProperty("abcValue").GetDecimal(), l2.GetProperty("abcValue").GetDecimal(), l3.GetProperty("abcValue").GetDecimal()]);
        // 50 and 20 begin below 80% of 80; the last begins at 70 of 80, which is past it.
        Assert.Equal(["A", "A", "B"], [ClassOf(l1), ClassOf(l2), ClassOf(l3)]);
        Assert.Equal(3, run.GetProperty("classed").GetInt32());
        Assert.Equal(2, run.GetProperty("a").GetInt32());
        Assert.Equal(1, run.GetProperty("b").GetInt32());
        Assert.Equal(0, run.GetProperty("c").GetInt32());
    }

    [SkippableFact]
    public async Task Only_the_stores_own_issues_count()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var shared = await PartAsync(w, "S-1", false, false, w.Store, w.Store2);
        var other = await PartAsync(w, "O-1", false, false, w.Store2);
        await ReceiveAsync(w, shared, 100, 10, w.Store); await ReceiveAsync(w, shared, 100, 10, w.Store2);
        await ReceiveAsync(w, other, 100, 10, w.Store2);
        await IssueAsync(w, shared, 5, w.Store);   // 50 in Main
        await IssueAsync(w, shared, 1, w.Store2);  // 10 in Satellite
        await IssueAsync(w, other, 9, w.Store2);   // 90 in Satellite

        await RecalcAsync(w);

        var main = await LevelAsync(w, shared, w.Store); var sat = await LevelAsync(w, shared, w.Store2);
        Assert.Equal(50m, main.GetProperty("abcValue").GetDecimal());
        Assert.Equal("A", ClassOf(main)); // alone in Main, so the top
        Assert.Equal(10m, sat.GetProperty("abcValue").GetDecimal());
        Assert.Equal("B", ClassOf(sat)); // behind 90 of 100 in Satellite
    }

    [SkippableFact]
    public async Task Kit_moves_transfers_and_adjustments_are_not_usage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var x = await PartAsync(w, "X-1", false, false, w.Store, w.Store2);
        var y = await PartAsync(w, "Y-1");
        var kit = await PartAsync(w, "K-1");
        await ReceiveAsync(w, x, 100, 10); await ReceiveAsync(w, y, 100, 10);
        await IssueAsync(w, y, 2); // the only real use: 20
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/transfer", new { partId = x, fromStoreId = w.Store, toStoreId = w.Store2, quantity = 10, date = Past(5) }));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/adjust", new { partId = x, storeId = w.Store, quantity = -5, notes = "Damaged", date = Past(5) }));
        await Ok(await w.C.PutAsJsonAsync($"/api/inventory/parts/{kit}/kit", new { isKit = true, components = new[] { new { partId = x, quantityPerKit = 2 } } }));
        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/parts/{kit}/assemble", new { storeId = w.Store, kits = 3, date = Past(5) }));

        await RecalcAsync(w);

        var main = await LevelAsync(w, x); var sat = await LevelAsync(w, x, w.Store2); var k = await LevelAsync(w, kit);
        Assert.Equal([0m, 0m, 0m], [main.GetProperty("abcValue").GetDecimal(), sat.GetProperty("abcValue").GetDecimal(), k.GetProperty("abcValue").GetDecimal()]);
        Assert.Equal(["C", "C", "C"], [ClassOf(main), ClassOf(sat), ClassOf(k)]);
        Assert.Equal("A", ClassOf(await LevelAsync(w, y)));
    }

    [SkippableFact]
    public async Task Only_levels_with_stock_or_usage_are_classed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var stockOnly = await PartAsync(w, "S-1"); var usedUp = await PartAsync(w, "U-1"); var empty = await PartAsync(w, "E-1"); var old = await PartAsync(w, "O-1");
        await ReceiveAsync(w, stockOnly, 10, 5);
        await ReceiveAsync(w, usedUp, 5, 5); await IssueAsync(w, usedUp, 5); // nothing left, but used in the window
        await ReceiveAsync(w, old, 5, 5, daysAgo: 400); await IssueAsync(w, old, 5, daysAgo: 380); // used up before the window

        var run = await RecalcAsync(w);

        Assert.Equal("C", ClassOf(await LevelAsync(w, stockOnly)));
        Assert.Equal("A", ClassOf(await LevelAsync(w, usedUp)));
        Assert.Null(ClassOf(await LevelAsync(w, empty)));
        Assert.Null(ClassOf(await LevelAsync(w, old)));
        Assert.Equal(2, run.GetProperty("classed").GetInt32());
        Assert.Equal(2, run.GetProperty("unclassed").GetInt32());
    }

    [SkippableFact]
    public async Task Serial_and_shelf_parts_are_never_classed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var plain = await PartAsync(w, "P-1"); var shelf = await PartAsync(w, "SH-1", shelf: true); var serial = await PartAsync(w, "SE-1", serial: true); var inactive = await PartAsync(w, "IN-1");
        await ReceiveAsync(w, plain, 10, 5); await ReceiveAsync(w, inactive, 10, 5);
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/receive", new { partId = shelf, storeId = w.Store, quantity = 10, unitCost = 5, date = Past(30), batchNumber = "B1", expiryDate = Past(-365) }));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/receive", new { partId = serial, storeId = w.Store, quantity = 2, unitCost = 5, date = Past(30), serials = new[] { "SN-1", "SN-2" } }));
        await Ok(await w.C.PostAsJsonAsync("/api/parts/bulk", new { ids = new[] { inactive }, active = false }));

        await RecalcAsync(w);

        Assert.Equal("C", ClassOf(await LevelAsync(w, plain)));
        Assert.Null(ClassOf(await LevelAsync(w, shelf)));
        Assert.Null(ClassOf(await LevelAsync(w, serial)));
        Assert.Null(ClassOf(await LevelAsync(w, inactive)));
    }

    [SkippableFact]
    public async Task Out_of_scope_levels_lose_class_and_due_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "P-1");
        await ReceiveAsync(w, p, 10, 5);
        await RecalcAsync(w);
        var level = (await LevelAsync(w, p)).GetProperty("id").GetGuid();
        await Ok(await w.C.PutAsJsonAsync($"/api/inventory/stock-levels/{level}/abc", new { abcClass = "A" }));
        await SetDatesAsync(level, new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 20));
        var before = await LevelAsync(w, p);
        Assert.Equal("A", ClassOf(before));
        Assert.True(before.GetProperty("abcPinned").GetBoolean());
        Assert.Equal("2026-12-20", before.GetProperty("nextCountOn").GetString());

        await Ok(await w.C.PostAsJsonAsync("/api/inventory/adjust", new { partId = p, storeId = w.Store, quantity = -10, notes = "Written off", date = Past(2) })); // nothing left, and an adjustment is not use
        var run = await RecalcAsync(w);

        var after = await LevelAsync(w, p);
        Assert.Null(ClassOf(after));
        Assert.Equal(JsonValueKind.Null, after.GetProperty("abcValue").ValueKind);
        Assert.False(after.GetProperty("abcPinned").GetBoolean());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("nextCountOn").ValueKind);
        Assert.Equal("2026-11-01", after.GetProperty("lastCountedOn").GetString()); // the day it was last counted stays
        Assert.Equal(1, run.GetProperty("unclassed").GetInt32());
    }

    [SkippableFact]
    public async Task Recalculation_never_touches_stock()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p1 = await PartAsync(w, "P-1"); var p2 = await PartAsync(w, "P-2");
        await ReceiveAsync(w, p1, 40, 3); await IssueAsync(w, p1, 6);
        await ReceiveAsync(w, p2, 7, 9);
        Task<(decimal Qty, int Entries)> StockAsync() => InTenantAsync(w.O.Tenant, async db =>
            (await db.StockLevels.SumAsync(l => l.QuantityOnHand), await db.StockTransactions.CountAsync()));
        var before = await StockAsync();

        await RecalcAsync(w);
        await RecalcAsync(w);

        Assert.Equal(before, await StockAsync());
        Assert.Equal(41m, before.Qty);
    }

    [SkippableFact]
    public async Task Setting_a_class_pins_it_and_unpin_keeps_it_until_recalculated()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var big = await PartAsync(w, "B-1"); var small = await PartAsync(w, "S-1"); var none = await PartAsync(w, "N-1");
        await ReceiveAsync(w, big, 100, 10); await IssueAsync(w, big, 10);
        await ReceiveAsync(w, small, 100, 1); await IssueAsync(w, small, 1);
        await RecalcAsync(w);
        var bigLevel = (await LevelAsync(w, big)).GetProperty("id").GetGuid();
        Assert.Equal("A", ClassOf(await LevelAsync(w, big)));

        var pinned = await Ok(await w.C.PutAsJsonAsync($"/api/inventory/stock-levels/{bigLevel}/abc", new { abcClass = "C" }));
        Assert.Equal("C", pinned.GetProperty("abcClass").GetString());
        Assert.True(pinned.GetProperty("abcPinned").GetBoolean());
        await RecalcAsync(w);
        Assert.Equal("C", ClassOf(await LevelAsync(w, big))); // a recalculation leaves a pinned class alone

        var unpinned = await Ok(await w.C.PutAsJsonAsync($"/api/inventory/stock-levels/{bigLevel}/abc", new { abcClass = (string?)null }));
        Assert.False(unpinned.GetProperty("abcPinned").GetBoolean());
        Assert.Equal("C", ClassOf(await LevelAsync(w, big))); // kept until the next recalculation
        await RecalcAsync(w);
        Assert.Equal("A", ClassOf(await LevelAsync(w, big))); // then classed normally again

        // A line with no stock and no use isn't classed, so it can't be pinned.
        var noneLevel = (await LevelAsync(w, none)).GetProperty("id").GetGuid();
        var refused = await w.C.PutAsJsonAsync($"/api/inventory/stock-levels/{noneLevel}/abc", new { abcClass = "A" });
        Assert.Contains("This stock line isn't classed", await Bad(refused));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await w.C.PutAsJsonAsync($"/api/inventory/stock-levels/{Guid.NewGuid()}/abc", new { abcClass = "A" })).StatusCode);
    }

    [SkippableFact]
    public async Task Monthly_run_happens_once_a_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "P-1");
        await ReceiveAsync(w, p, 10, 5);
        await DbAsync(fx, async db =>
        {
            var tenant = await db.Tenants.FirstAsync(t => t.Id == w.O.Tenant);
            var settings = tenant.Settings;
            settings.Inventory.CycleCounting = true;
            tenant.Settings = settings;
            db.Entry(tenant).Property(t => t.Settings).IsModified = true;
            await db.SaveChangesAsync();
            return 0;
        });
        var level = (await LevelAsync(w, p)).GetProperty("id").GetGuid();
        Task<DateTimeOffset?> SetAtAsync() => DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().Where(l => l.Id == level).Select(l => l.AbcSetAt).SingleAsync());
        async Task RunAsync(DateTimeOffset at)
        {
            using var scope = fx.Factory!.Services.CreateScope();
            await AbcService.RunMonthlyAsync(scope.ServiceProvider, at, CancellationToken.None);
        }
        var firstRun = new DateTimeOffset(2030, 5, 10, 12, 0, 0, TimeSpan.Zero);

        await RunAsync(firstRun);
        Assert.Equal(firstRun, await SetAtAsync());
        Assert.Equal("C", ClassOf(await LevelAsync(w, p)));

        await RunAsync(firstRun.AddDays(10)); // the same month: nothing happens
        Assert.Equal(firstRun, await SetAtAsync());

        var nextMonth = new DateTimeOffset(2030, 6, 2, 12, 0, 0, TimeSpan.Zero);
        await RunAsync(nextMonth);
        Assert.Equal(nextMonth, await SetAtAsync());
        await RunAsync(nextMonth.AddDays(20));
        Assert.Equal(nextMonth, await SetAtAsync());
    }

    [SkippableFact]
    public async Task Monthly_run_skips_organizations_without_cycle_counting()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "P-1");
        await ReceiveAsync(w, p, 10, 5);
        using (var scope = fx.Factory!.Services.CreateScope())
            await AbcService.RunMonthlyAsync(scope.ServiceProvider, new DateTimeOffset(2030, 5, 10, 12, 0, 0, TimeSpan.Zero), CancellationToken.None);
        Assert.Null(ClassOf(await LevelAsync(w, p)));
    }

    [SkippableFact]
    public async Task Part_switched_to_serial_loses_class_and_due_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var toSerial = await PartAsync(w, "SE-1"); var toShelf = await PartAsync(w, "SH-1");
        foreach (var p in new[] { toSerial, toShelf })
        {
            await ReceiveAsync(w, p, 5, 5); await IssueAsync(w, p, 5); // used up: classed by its use
        }
        await RecalcAsync(w);
        foreach (var p in new[] { toSerial, toShelf })
        {
            var level = await LevelAsync(w, p);
            Assert.Equal("A", ClassOf(level));
            await SetDatesAsync(level.GetProperty("id").GetGuid(), new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 20));
        }

        await Ok(await w.C.PostAsJsonAsync($"/api/parts/{toSerial}/serial-tracking", new { on = true, stores = Array.Empty<object>() }));
        await Ok(await w.C.PutAsJsonAsync($"/api/parts/{toShelf}", new
        {
            partNumber = "SH-1", name = "Part SH-1", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = true, allowNegativeStock = false,
        }));

        foreach (var p in new[] { toSerial, toShelf })
        {
            var level = await LevelAsync(w, p);
            Assert.Null(ClassOf(level));
            Assert.False(level.GetProperty("abcPinned").GetBoolean());
            Assert.Equal(JsonValueKind.Null, level.GetProperty("nextCountOn").ValueKind);
            Assert.Equal("2026-11-01", level.GetProperty("lastCountedOn").GetString());
        }
    }

    [SkippableFact]
    public async Task Part_switched_to_shelf_life_by_the_parts_sheet_loses_class_and_due_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "IMP-1");
        await ReceiveAsync(w, p, 5, 5); await IssueAsync(w, p, 5);
        await RecalcAsync(w);
        var level = await LevelAsync(w, p);
        Assert.Equal("A", ClassOf(level));
        await SetDatesAsync(level.GetProperty("id").GetGuid(), new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 20));

        await ImportFiles.RunAsync(w.C, ImportFiles.Book(new ImportFiles.Sheet("Parts", ["Part number", "Name", "Unit", "Shelf-life item"], ["IMP-1", "Part IMP-1", "EA", "Yes"])));

        var after = await LevelAsync(w, p);
        Assert.Null(ClassOf(after));
        Assert.Equal(JsonValueKind.Null, after.GetProperty("nextCountOn").ValueKind);
        Assert.Equal("2026-11-01", after.GetProperty("lastCountedOn").GetString());
    }

    [SkippableFact]
    public async Task Parts_list_filters_by_class_for_a_store()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var a = await PartAsync(w, "A-1", false, false, w.Store, w.Store2); var c = await PartAsync(w, "C-1"); await PartAsync(w, "N-1"); // N-1 has no stock and no use
        await ReceiveAsync(w, a, 100, 10); await IssueAsync(w, a, 10);
        await ReceiveAsync(w, a, 100, 10, w.Store2); await IssueAsync(w, a, 1, w.Store2);
        await ReceiveAsync(w, c, 50, 1);
        var ordinary = await PartAsync(w, "B-1", false, false, w.Store2);
        await ReceiveAsync(w, ordinary, 100, 10, w.Store2); await IssueAsync(w, ordinary, 9, w.Store2);
        await RecalcAsync(w);

        static List<string> Numbers(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("partNumber").GetString()!).OrderBy(x => x).ToList();
        var main = await Ok(await w.C.GetAsync($"/api/parts?storeId={w.Store}"));
        var aMain = await Ok(await w.C.GetAsync($"/api/parts?storeId={w.Store}&abc=A"));
        var cMain = await Ok(await w.C.GetAsync($"/api/parts?storeId={w.Store}&abc=C"));
        var bSat = await Ok(await w.C.GetAsync($"/api/parts?storeId={w.Store2}&abc=B"));
        var noStore = await Ok(await w.C.GetAsync("/api/parts"));

        Assert.Equal(["A-1", "C-1", "N-1"], Numbers(main));
        Assert.Equal("A", main.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("partNumber").GetString() == "A-1").GetProperty("abcClass").GetString());
        Assert.Equal(JsonValueKind.Null, main.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("partNumber").GetString() == "N-1").GetProperty("abcClass").ValueKind);
        Assert.Equal(["A-1"], Numbers(aMain));
        Assert.Equal(["C-1"], Numbers(cMain));
        Assert.Equal(["A-1"], Numbers(bSat)); // in Satellite its small use is behind B-1's big one
        Assert.All(noStore.GetProperty("items").EnumerateArray(), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("abcClass").ValueKind));
    }
}
