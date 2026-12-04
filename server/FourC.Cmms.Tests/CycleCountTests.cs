using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: cycle counts: today's list, one open cycle count per store, the dates a posted count sets, and the cycle view.</summary>
public class CycleCountTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private sealed record Ws(Loop.Org O, Guid Store)
    {
        public HttpClient C => O.Admin;
    }

    /// <summary>An organization with cycle counting on, one store and the admin as an employee (to count on the phone).</summary>
    private async Task<Ws> SetupAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        var store = await StoreAsync(o.Admin, o.Site, "MAIN");
        await EmployeeAsync(o.Admin, "ME", userId: o.AdminId);
        await TestSettings.SetSettingsAsync(o.Admin, s => s["inventory"]!["cycleCounting"] = true);
        return new Ws(o, store);
    }

    private static async Task<Guid> PartAsync(Ws w, string no, string? bin = "A1", decimal stock = 10, Guid? store = null)
    {
        var part = Id(await Ok(await w.C.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false,
            levels = new[] { new { storeId = store ?? w.Store, bin, minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } },
        })));
        if (stock > 0) await ReceiveAsync(w.C, part, store ?? w.Store, stock);
        return part;
    }

    private Task SetAsync(Guid part, Guid store, AbcClass? cls, DateOnly? next, DateOnly? last = null, decimal? value = null) =>
        DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().Where(l => l.PartId == part && l.StoreId == store).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.AbcClass, cls).SetProperty(l => l.NextCountOn, next).SetProperty(l => l.LastCountedOn, last).SetProperty(l => l.AbcValue, value)));

    private Task<StockLevel> LevelAsync(Guid part, Guid store) =>
        DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.PartId == part && l.StoreId == store));

    private async Task<(TenantSettings Settings, DateOnly Today)> NowAsync(Ws w)
    {
        var settings = JsonSerializer.Deserialize<TenantSettings>((await Ok(await w.C.GetAsync("/api/settings"))).GetProperty("settings").GetRawText(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })!;
        return (settings, OrganizationTime.Today(DateTimeOffset.UtcNow, settings.TimeZone));
    }

    private static async Task<Guid> StartAsync(Ws w, Guid? store = null) =>
        (await Ok(await w.C.PostAsync($"/api/inventory/cycle-counts/{store ?? w.Store}/start", null))).GetProperty("countId").GetGuid();

    private static async Task<List<Guid>> ItemsAsync(Ws w, Guid count) =>
        (await Ok(await w.C.GetAsync($"/api/stock-counts/{count}"))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("partId").GetGuid()).ToList();

    private static async Task CountAsync(Ws w, Guid count, Guid part, decimal quantity) =>
        Assert.Equal("done", Status(await ActAsync(w.C, "count.line", new { countId = count, partId = part, quantity })));

    private static DueLevel Due(string no, AbcClass cls, DateOnly next, string? bin = "A1") => new(Guid.NewGuid(), cls, next, bin, no);

    [Fact]
    public void DueList_takes_levels_due_by_today_and_stops_at_the_cap()
    {
        var today = new DateOnly(2027, 3, 10);
        var late = Due("C-9", AbcClass.C, today.AddDays(-4), "Z1");
        var a2 = Due("A-2", AbcClass.A, today, "B1");
        var a1 = Due("A-1", AbcClass.A, today, "A1");
        var b = Due("B-1", AbcClass.B, today, "A1");
        var noBin = Due("A-0", AbcClass.A, today, null);
        var tomorrow = Due("A-3", AbcClass.A, today.AddDays(1));
        var all = new[] { b, tomorrow, noBin, a2, late, a1 };

        Assert.Equal([late.PartId, a1.PartId, a2.PartId, noBin.PartId, b.PartId], CycleCounts.DueList(all, today, 10));
        Assert.Equal([late.PartId, a1.PartId], CycleCounts.DueList(all, today, 2));
        // Same class and bin: by part number.
        var x = Due("A-7", AbcClass.A, today); var y = Due("A-5", AbcClass.A, today);
        Assert.Equal([y.PartId, x.PartId], CycleCounts.DueList([x, y], today, 5));
    }

    [SkippableFact]
    public async Task Count_todays_parts_lists_due_levels_overdue_first_then_class_then_bin_up_to_the_daily_number()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (_, today) = await NowAsync(w);
        var overdueA = await PartAsync(w, "OA", "Y1"); var overdueC = await PartAsync(w, "OC", "Z1");
        var a2 = await PartAsync(w, "A-2", "B1"); var a1 = await PartAsync(w, "A-1", "A1"); var a0 = await PartAsync(w, "A-0", null);
        var b1 = await PartAsync(w, "B-1", "A1"); var c1 = await PartAsync(w, "C-1", "A1"); var later = await PartAsync(w, "A-9", "A1");
        await SetAsync(overdueA, w.Store, AbcClass.A, today.AddDays(-2)); await SetAsync(overdueC, w.Store, AbcClass.C, today.AddDays(-5));
        await SetAsync(a2, w.Store, AbcClass.A, today); await SetAsync(a1, w.Store, AbcClass.A, today); await SetAsync(a0, w.Store, AbcClass.A, today);
        await SetAsync(b1, w.Store, AbcClass.B, today); await SetAsync(c1, w.Store, AbcClass.C, today); await SetAsync(later, w.Store, AbcClass.A, today.AddDays(1));

        await TestSettings.SetSettingsAsync(w.C, s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 5 });
        var count = await StartAsync(w);

        var detail = await Ok(await w.C.GetAsync($"/api/stock-counts/{count}"));
        Assert.Equal("Cycle", detail.GetProperty("kind").GetString());
        Assert.Equal($"MAIN cycle {today:yyyy-MM-dd}", detail.GetProperty("name").GetString());
        // Overdue first (class A before C), then today's A in bin order (no bin last), up to 5.
        Assert.Equal([overdueA, overdueC, a1, a2, a0], await ItemsAsync(w, count));

        // With room for all, the rest follows: B, then C.
        await Ok(await w.C.PostAsync($"/api/stock-counts/{count}/cancel", null));
        await TestSettings.SetSettingsAsync(w.C, s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 50 });
        Assert.Equal([overdueA, overdueC, a1, a2, a0, b1, c1], await ItemsAsync(w, await StartAsync(w)));
    }

    [SkippableFact]
    public async Task A_part_counted_on_its_slot_30_days_ago_is_on_todays_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (settings, today) = await NowAsync(w);
        var part = await PartAsync(w, "A-1");
        var counted = today.AddDays(-30);
        // What posting a cycle count on its slot 30 days ago left: counted then, next due a full interval (30 days for A) later.
        var next = CountSlots.AfterCycleCount(CycleCounts.CycleFor(settings, AbcClass.A), part, w.Store, counted);
        Assert.Equal(today, next);
        await SetAsync(part, w.Store, AbcClass.A, next, counted);
        await TestSettings.SetSettingsAsync(w.C, s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 10 });

        Assert.Equal([part], await ItemsAsync(w, await StartAsync(w)));
    }

    [SkippableFact]
    public async Task Only_one_open_cycle_count_per_store()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (_, today) = await NowAsync(w);
        var part = await PartAsync(w, "A-1");
        await SetAsync(part, w.Store, AbcClass.A, today);
        var other = await StoreAsync(w.C, w.O.Site, "SAT");
        await SetAsync(await PartAsync(w, "A-2", store: other), other, AbcClass.A, today);

        // Starting again opens the same count; two people starting at once end up on the same one.
        var first = await StartAsync(w);
        Assert.Equal(first, await StartAsync(w));
        var both = await Task.WhenAll(StartAsync(w, other), StartAsync(w, other), StartAsync(w, other));
        Assert.Single(both.Distinct());
        Assert.NotEqual(first, both[0]);
        Assert.Equal(2, await DbAsync(fx, db => db.StockCounts.IgnoreQueryFilters().CountAsync(c => c.TenantId == w.O.Tenant && c.Kind == StockCountKind.Cycle && c.Status == StockCountStatus.Open)));

        // A full count can still be open beside it; once the cycle count is closed, the next start makes a new one.
        await Ok(await w.C.PostAsJsonAsync("/api/stock-counts", new { storeId = w.Store, name = "Full" }));
        await Ok(await w.C.PostAsync($"/api/stock-counts/{first}/cancel", null));
        Assert.NotEqual(first, await StartAsync(w));
    }

    [SkippableFact]
    public async Task Starting_with_nothing_due_creates_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync(); // a store with no classed levels
        await PartAsync(w, "P-1");
        var r = await w.C.PostAsync($"/api/inventory/cycle-counts/{w.Store}/start", null);
        Assert.Contains("Nothing is due for counting in this store today.", await Bad(r));
        Assert.Equal(0, await DbAsync(fx, db => db.StockCounts.IgnoreQueryFilters().CountAsync(c => c.TenantId == w.O.Tenant && c.Kind == StockCountKind.Cycle)));
    }

    [SkippableFact]
    public async Task Posting_any_count_sets_last_counted_and_next_due()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (settings, today) = await NowAsync(w);
        var cyclePart = await PartAsync(w, "P-CYC"); var fullPart = await PartAsync(w, "P-FULL"); var takePart = await PartAsync(w, "P-TAKE"); var unclassed = await PartAsync(w, "P-NONE");
        var earlier = today.AddDays(-40);
        await SetAsync(cyclePart, w.Store, AbcClass.A, today); await SetAsync(fullPart, w.Store, AbcClass.B, today.AddDays(9), earlier);
        await SetAsync(takePart, w.Store, AbcClass.C, today.AddDays(20), earlier); await SetAsync(unclassed, w.Store, null, null);
        await TestSettings.SetSettingsAsync(w.C, s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 10 });

        // A cycle count: counted today, next due exactly a class interval later.
        var cycle = await StartAsync(w);
        Assert.Equal([cyclePart], await ItemsAsync(w, cycle));
        await CountAsync(w, cycle, cyclePart, 8);
        await Ok(await w.C.PostAsync($"/api/stock-counts/{cycle}/post", null));
        var l1 = await LevelAsync(cyclePart, w.Store);
        Assert.Equal(today, l1.LastCountedOn);
        Assert.Equal(CountSlots.AfterCycleCount(CycleCounts.CycleFor(settings, AbcClass.A), cyclePart, w.Store, today), l1.NextCountOn);
        Assert.Equal(8m, await OnHandAsync(w.C, cyclePart, w.Store));

        // A full count and a stock-take: back on the part's own slots, nearest a full interval later; an unclassed part only gets its last day.
        var full = Id(await Ok(await w.C.PostAsJsonAsync("/api/stock-counts", new { storeId = w.Store, name = "Year end" })));
        await CountAsync(w, full, fullPart, 10); await CountAsync(w, full, unclassed, 10);
        await Ok(await w.C.PostAsync($"/api/stock-counts/{full}/post", null));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/stock-take", new { storeId = w.Store, lines = new[] { new { partId = takePart, countedQuantity = 9 } } }));

        var l2 = await LevelAsync(fullPart, w.Store); var l3 = await LevelAsync(takePart, w.Store); var l4 = await LevelAsync(unclassed, w.Store);
        Assert.Equal([today, today, today], [l2.LastCountedOn, l3.LastCountedOn, l4.LastCountedOn]);
        Assert.Equal(CountSlots.AfterOtherCount(CycleCounts.CycleFor(settings, AbcClass.B), fullPart, w.Store, today, today), l2.NextCountOn);
        Assert.Equal(CountSlots.AfterOtherCount(CycleCounts.CycleFor(settings, AbcClass.C), takePart, w.Store, today, today), l3.NextCountOn);
        Assert.Null(l4.NextCountOn);
        Assert.Equal(9m, await OnHandAsync(w.C, takePart, w.Store));
    }

    [SkippableFact]
    public async Task A_stock_take_of_hundreds_of_lines_dates_every_level()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (settings, today) = await NowAsync(w);
        var parts = new List<Guid>();
        for (var i = 0; i < 300; i++) parts.Add(await PartAsync(w, $"BULK-{i:000}", stock: 0));
        var classA = parts.Take(120).ToList(); var classB = parts.Skip(120).Take(120).ToList(); var unclassed = parts.Skip(240).ToList();
        await DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().Where(l => l.StoreId == w.Store && classA.Contains(l.PartId)).ExecuteUpdateAsync(s => s.SetProperty(l => l.AbcClass, AbcClass.A)));
        await DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().Where(l => l.StoreId == w.Store && classB.Contains(l.PartId)).ExecuteUpdateAsync(s => s.SetProperty(l => l.AbcClass, AbcClass.B)));

        await Ok(await w.C.PostAsJsonAsync("/api/inventory/stock-take", new { storeId = w.Store, lines = parts.Select(p => new { partId = p, countedQuantity = 0 }).ToArray() }));

        var levels = await DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().AsNoTracking().Where(l => l.StoreId == w.Store).ToListAsync());
        Assert.Equal(300, levels.Count);
        Assert.All(levels, l => Assert.Equal(today, l.LastCountedOn));
        foreach (var l in levels.Where(l => l.AbcClass is not null))
            Assert.Equal(CountSlots.AfterOtherCount(CycleCounts.CycleFor(settings, l.AbcClass!.Value), l.PartId, w.Store, today, today), l.NextCountOn);
        Assert.All(levels.Where(l => unclassed.Contains(l.PartId)), l => Assert.Null(l.NextCountOn));
        Assert.True(levels.Where(l => l.AbcClass is not null).Select(l => l.NextCountOn).Distinct().Count() > 1, "the parts' own slots differ, so the days differ");
    }

    [SkippableFact]
    public async Task Uncounted_listed_parts_keep_their_due_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (_, today) = await NowAsync(w);
        var counted = await PartAsync(w, "A-1"); var skipped = await PartAsync(w, "A-2");
        var lastTime = today.AddDays(-31);
        await SetAsync(counted, w.Store, AbcClass.A, today); await SetAsync(skipped, w.Store, AbcClass.A, today.AddDays(-1), lastTime);
        await TestSettings.SetSettingsAsync(w.C, s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 10 });

        var count = await StartAsync(w);
        Assert.Equal([skipped, counted], await ItemsAsync(w, count));
        await CountAsync(w, count, counted, 6);
        Assert.Equal(1, (await Ok(await w.C.PostAsync($"/api/stock-counts/{count}/post", null))).GetProperty("adjusted").GetInt32());

        var left = await LevelAsync(skipped, w.Store);
        Assert.Equal(today.AddDays(-1), left.NextCountOn);
        Assert.Equal(lastTime, left.LastCountedOn);
        Assert.Equal(10m, await OnHandAsync(w.C, skipped, w.Store));
        Assert.Equal(today, (await LevelAsync(counted, w.Store)).LastCountedOn);
        // It is still due: it comes up first on the next list.
        Assert.Equal(skipped, (await ItemsAsync(w, await StartAsync(w)))[0]);
    }

    [SkippableFact]
    public async Task Stock_take_line_equal_to_balance_counts_as_counted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (settings, today) = await NowAsync(w);
        var part = await PartAsync(w, "B-1");
        await SetAsync(part, w.Store, AbcClass.B, today.AddDays(-3));

        var taken = await Ok(await w.C.PostAsJsonAsync("/api/inventory/stock-take", new { storeId = w.Store, lines = new[] { new { partId = part, countedQuantity = 10 } } }));

        Assert.Equal(0, taken.GetProperty("adjusted").GetInt32());
        var level = await LevelAsync(part, w.Store);
        Assert.Equal(10m, level.QuantityOnHand);
        Assert.Equal(today, level.LastCountedOn);
        Assert.Equal(CountSlots.AfterOtherCount(CycleCounts.CycleFor(settings, AbcClass.B), part, w.Store, today, today), level.NextCountOn);
        Assert.True(level.NextCountOn >= today);
    }

    [SkippableFact]
    public async Task Counts_posted_after_local_midnight_are_dated_by_the_organizations_day()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        // A zone whose date is not the UTC date right now (at any moment one of these two is a day away).
        var zone = new[] { "Pacific/Kiritimati", "Pacific/Pago_Pago" }.First(z => OrganizationTime.Today(DateTimeOffset.UtcNow, z) != DateOnly.FromDateTime(DateTime.UtcNow));
        await TestSettings.SetSettingsAsync(w.C, s => s["timeZone"] = zone);
        var (_, day) = await NowAsync(w);
        Assert.NotEqual(DateOnly.FromDateTime(DateTime.UtcNow), day);
        var takePart = await PartAsync(w, "P-TAKE"); var countPart = await PartAsync(w, "P-COUNT");
        await SetAsync(takePart, w.Store, AbcClass.A, day); await SetAsync(countPart, w.Store, AbcClass.A, day);

        await Ok(await w.C.PostAsJsonAsync("/api/inventory/stock-take", new { storeId = w.Store, lines = new[] { new { partId = takePart, countedQuantity = 8 } } }));
        var count = Id(await Ok(await w.C.PostAsJsonAsync("/api/stock-counts", new { storeId = w.Store, name = "Late" })));
        await CountAsync(w, count, countPart, 7);
        await Ok(await w.C.PostAsync($"/api/stock-counts/{count}/post", null));

        foreach (var part in new[] { takePart, countPart })
        {
            Assert.Equal(day, (await LevelAsync(part, w.Store)).LastCountedOn);
            var adjustment = await DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.PartId == part && t.Type == StockTransactionType.Adjustment));
            Assert.Equal(day, adjustment.Date);
        }
    }

    [SkippableFact]
    public async Task Count_list_survives_a_part_changing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (_, today) = await NowAsync(w);
        var kept = await PartAsync(w, "A-1"); var gone = await PartAsync(w, "A-2"); var serial = await PartAsync(w, "A-3");
        foreach (var p in new[] { kept, gone, serial }) await SetAsync(p, w.Store, AbcClass.A, today);
        await TestSettings.SetSettingsAsync(w.C, s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 10 });

        var count = await StartAsync(w);
        Assert.Equal(3, (await ItemsAsync(w, count)).Count);
        foreach (var p in new[] { kept, gone, serial }) await CountAsync(w, count, p, 7);
        // Before it is posted, one listed part is made inactive and another serial-tracked.
        await DbAsync(fx, async db =>
        {
            await db.Parts.IgnoreQueryFilters().Where(p => p.Id == gone).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false));
            return await db.Parts.IgnoreQueryFilters().Where(p => p.Id == serial).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsSerialTracked, true));
        });

        var posted = await Ok(await w.C.PostAsync($"/api/stock-counts/{count}/post", null));

        Assert.Equal(1, posted.GetProperty("adjusted").GetInt32());
        Assert.Equal(7m, await OnHandAsync(w.C, kept, w.Store));
        Assert.Equal(today, (await LevelAsync(kept, w.Store)).LastCountedOn);
        foreach (var p in new[] { gone, serial })
        {
            var level = await LevelAsync(p, w.Store);
            Assert.Equal(10m, level.QuantityOnHand);
            Assert.Null(level.LastCountedOn);
            Assert.Equal(today, level.NextCountOn);
        }
        Assert.Equal("Posted", (await Ok(await w.C.GetAsync($"/api/stock-counts/{count}"))).GetProperty("status").GetString());
    }

    [SkippableFact]
    public async Task Cycle_view_shows_due_overdue_four_weeks_and_class_split()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (_, today) = await NowAsync(w);
        var weekStart = today.AddDays(-(int)today.DayOfWeek);
        var plan = new (string No, AbcClass Class, int In, decimal Value)[]
        {
            ("A-LATE", AbcClass.A, -3, 500), ("A-NOW", AbcClass.A, 0, 300), ("B-NOW", AbcClass.B, 0, 40), ("C-LATE", AbcClass.C, -1, 5),
            ("B-8", AbcClass.B, 8, 20), ("C-15", AbcClass.C, 15, 2), ("A-24", AbcClass.A, 24, 100), ("A-60", AbcClass.A, 60, 250),
        };
        foreach (var p in plan)
            await SetAsync(await PartAsync(w, p.No), w.Store, p.Class, today.AddDays(p.In), value: p.Value);
        await PartAsync(w, "NOT-CLASSED");
        var second = await StoreAsync(w.C, w.O.Site, "SAT"); // a store with nothing classed
        await TestSettings.SetSettingsAsync(w.C, s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 3 });

        JsonElement Main(JsonElement all) => all.EnumerateArray().Single(s => s.GetProperty("storeId").GetGuid() == w.Store);
        var view = Main(await Ok(await w.C.GetAsync("/api/inventory/cycle-counts")));

        Assert.Equal("MAIN", view.GetProperty("code").GetString());
        Assert.Equal(3, view.GetProperty("dailyLines").GetInt32());
        // Four are due by today (two overdue); the list stops at the daily number.
        Assert.Equal(3, view.GetProperty("dueToday").GetInt32());
        Assert.Equal(2, view.GetProperty("overdue").GetInt32());
        var weeks = view.GetProperty("nextWeeks").EnumerateArray().ToList();
        Assert.Equal(4, weeks.Count);
        Assert.Equal(Enumerable.Range(0, 4).Select(i => weekStart.AddDays(7 * i)), weeks.Select(x => DateOnly.Parse(x.GetProperty("weekStart").GetString()!)));
        // Week by week (a week starts on Sunday): the levels whose date falls in it, by class. Overdue ones from before this week are in no week.
        int Cell(int week, string cls) => weeks[week].GetProperty(cls).GetInt32();
        for (var i = 0; i < 4; i++)
        {
            var inWeek = plan.Where(p => today.AddDays(p.In) >= weekStart.AddDays(7 * i) && today.AddDays(p.In) < weekStart.AddDays(7 * i + 7)).ToList();
            Assert.Equal([inWeek.Count(p => p.Class == AbcClass.A), inWeek.Count(p => p.Class == AbcClass.B), inWeek.Count(p => p.Class == AbcClass.C)],
                [Cell(i, "a"), Cell(i, "b"), Cell(i, "c")]);
        }
        Assert.True(weeks.Sum(x => x.GetProperty("a").GetInt32() + x.GetProperty("b").GetInt32() + x.GetProperty("c").GetInt32()) >= 3); // today's two and the dates ahead
        var summary = view.GetProperty("summary");
        Assert.Equal([4, 2, 2], [summary.GetProperty("a").GetInt32(), summary.GetProperty("b").GetInt32(), summary.GetProperty("c").GetInt32()]);
        Assert.Equal([1150m, 60m, 7m], [summary.GetProperty("valueA").GetDecimal(), summary.GetProperty("valueB").GetDecimal(), summary.GetProperty("valueC").GetDecimal()]);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("openCycleCountId").ValueKind);

        var other = (await Ok(await w.C.GetAsync("/api/inventory/cycle-counts"))).EnumerateArray().Single(s => s.GetProperty("storeId").GetGuid() == second);
        Assert.Equal([0, 0], [other.GetProperty("dueToday").GetInt32(), other.GetProperty("overdue").GetInt32()]);

        var count = await StartAsync(w);
        Assert.Equal(count, Main(await Ok(await w.C.GetAsync("/api/inventory/cycle-counts"))).GetProperty("openCycleCountId").GetGuid());
    }

    [SkippableFact]
    public async Task Phone_bundle_carries_count_kind_list_and_kit_mark()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (_, today) = await NowAsync(w);
        var a2 = await PartAsync(w, "A-2", "B1"); var a1 = await PartAsync(w, "A-1", "A1"); var kit = await PartAsync(w, "KIT-1", "K1");
        await SetAsync(a2, w.Store, AbcClass.A, today); await SetAsync(a1, w.Store, AbcClass.A, today.AddDays(-1));
        await DbAsync(fx, db => db.Parts.IgnoreQueryFilters().Where(p => p.Id == kit).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsKit, true)));
        await TestSettings.SetSettingsAsync(w.C, s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 10 });
        var cycle = await StartAsync(w);
        var full = Id(await Ok(await w.C.PostAsJsonAsync("/api/stock-counts", new { storeId = w.Store, name = "Full" })));

        var bundle = await Ok(await w.C.GetAsync("/api/tech/stock"));

        var counts = bundle.GetProperty("counts").EnumerateArray().ToDictionary(Id);
        Assert.Equal("Cycle", counts[cycle].GetProperty("kind").GetString());
        Assert.Equal([a1, a2], counts[cycle].GetProperty("items").EnumerateArray().Select(i => i.GetGuid()));
        Assert.Equal("Full", counts[full].GetProperty("kind").GetString());
        Assert.Empty(counts[full].GetProperty("items").EnumerateArray());
        var parts = bundle.GetProperty("parts").EnumerateArray().ToDictionary(Id);
        Assert.True(parts[kit].GetProperty("isKit").GetBoolean());
        Assert.False(parts[a1].GetProperty("isKit").GetBoolean());
    }
}
