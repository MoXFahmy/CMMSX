using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: Settings › Inventory: its checks, switching cycle counting on and off, changing an interval, and each store's keep-up number.</summary>
public class InventorySettingsTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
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

    private static DateOnly Past(int days) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-days);

    /// <summary>A part in the main store with <paramref name="stock"/> received at 10 each and <paramref name="used"/> issued: its use is used × 10.</summary>
    private static async Task<Guid> PartAsync(Ws w, string no, decimal stock = 100, decimal used = 0)
    {
        var part = Id(await Ok(await w.C.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false, isSerialTracked = false,
            levels = new[] { new { storeId = w.Store, bin = "A1", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } },
        })));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/receive", new { partId = part, storeId = w.Store, quantity = stock, unitCost = 10, date = Past(30) }));
        if (used > 0) await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = part, storeId = w.Store, quantity = used, workOrderId = w.Wo, date = Past(5) }));
        return part;
    }

    private Task<List<StockLevel>> LevelsAsync(Guid store) => DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().AsNoTracking().Where(l => l.StoreId == store).ToListAsync());

    private Task SetLevelAsync(Guid level, DateOnly? next, DateOnly? last = null) => DbAsync(fx, db => db.StockLevels.IgnoreQueryFilters().Where(l => l.Id == level)
        .ExecuteUpdateAsync(s => s.SetProperty(l => l.NextCountOn, next).SetProperty(l => l.LastCountedOn, last)));

    private static Task<HttpResponseMessage> SaveAsync(Ws w, Action<JsonObject> change) => TestSettings.TrySetSettingsAsync(w.C, change);

    private static Task SetAsync(Ws w, Action<JsonObject> inventory) => TestSettings.SetSettingsAsync(w.C, s => inventory(s["inventory"]!.AsObject()));

    private async Task<(TenantSettings Settings, DateOnly Today)> NowAsync(Ws w)
    {
        var settings = JsonSerializer.Deserialize<TenantSettings>((await Ok(await w.C.GetAsync("/api/settings"))).GetProperty("settings").GetRawText(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })!;
        return (settings, OrganizationTime.Today(DateTimeOffset.UtcNow, settings.TimeZone));
    }

    /// <summary>The date the settings place a level on when it has never been counted.</summary>
    private static DateOnly FirstDate(TenantSettings s, StockLevel l, DateOnly today) =>
        CountSlots.FirstPlacing(CycleCounts.CycleFor(s, l.AbcClass!.Value), l.PartId, l.StoreId, today, l.LastCountedOn);

    [SkippableTheory]
    [InlineData("shares-sum", "settings.inventory.abcShares", "The A and B shares are whole percents, together under 100.")]
    [InlineData("shares-zero", "settings.inventory.abcShares", "The A and B shares are whole percents, together under 100.")]
    [InlineData("intervals-order", "settings.inventory.intervals", "Count intervals are 1 to 730 days, A no longer than B, B no longer than C.")]
    [InlineData("intervals-range", "settings.inventory.intervals", "Count intervals are 1 to 730 days, A no longer than B, B no longer than C.")]
    [InlineData("lines-range", "settings.inventory.dailyLines", "A daily number of lines is 1 to 5,000.")]
    [InlineData("lines-store", "settings.inventory.dailyLines", "A daily number of lines is 1 to 5,000.")]
    [InlineData("rates-order", "settings.inventory.rates", "Condition rates are 0 to 100 percent, Used no higher than Refurbished.")]
    [InlineData("rates-range", "settings.inventory.rates", "Condition rates are 0 to 100 percent, Used no higher than Refurbished.")]
    [InlineData("prefix-long", "settings.shipmentNumberPrefix", "The shipment number prefix is 1 to 10 characters.")]
    [InlineData("prefix-empty", "settings.shipmentNumberPrefix", "The shipment number prefix is 1 to 10 characters.")]
    public async Task Each_validation_message(string wrong, string field, string text)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        Action<JsonObject> bad = wrong switch
        {
            "shares-sum" => s => { s["inventory"]!["abcShareA"] = 80; s["inventory"]!["abcShareB"] = 20; },
            "shares-zero" => s => s["inventory"]!["abcShareA"] = 0,
            "intervals-order" => s => s["inventory"]!["intervalA"] = 100,
            "intervals-range" => s => s["inventory"]!["intervalC"] = 731,
            "lines-range" => s => s["inventory"]!["dailyLines"] = new JsonObject { [w.Store.ToString()] = 5001 },
            "lines-store" => s => s["inventory"]!["dailyLines"] = new JsonObject { [Guid.NewGuid().ToString()] = 20 },
            "rates-order" => s => { s["inventory"]!["refurbishedRate"] = 60; s["inventory"]!["usedRate"] = 70; },
            "rates-range" => s => s["inventory"]!["refurbishedRate"] = 101,
            "prefix-long" => s => s["shipmentNumberPrefix"] = "TOOLONGPREFIX",
            _ => s => s["shipmentNumberPrefix"] = "  ",
        };
        var body = await Bad(await SaveAsync(w, bad));
        Assert.Contains(field, body);
        Assert.Contains(text, body);
        // Nothing was saved.
        Assert.Equal(80, (await Ok(await w.C.GetAsync("/api/settings"))).GetProperty("settings").GetProperty("inventory").GetProperty("abcShareA").GetInt32());
    }

    [SkippableFact]
    public async Task Good_inventory_settings_are_saved_and_a_removed_stores_lines_are_dropped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        await SetAsync(w, i => { i["abcShareA"] = 70; i["abcShareB"] = 20; i["intervalA"] = 14; i["usedRate"] = 40; i["dailyLines"] = new JsonObject { [w.Store.ToString()] = 25 }; });
        var saved = (await Ok(await w.C.GetAsync("/api/settings"))).GetProperty("settings").GetProperty("inventory");
        Assert.Equal([70, 20, 14, 40, 25], [saved.GetProperty("abcShareA").GetInt32(), saved.GetProperty("abcShareB").GetInt32(), saved.GetProperty("intervalA").GetInt32(),
            saved.GetProperty("usedRate").GetInt32(), saved.GetProperty("dailyLines").GetProperty(w.Store.ToString()).GetInt32()]);
        // A store that is gone (here: a key stored before) is dropped on the next save, not refused.
        var gone = Guid.NewGuid();
        await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.FirstAsync(x => x.Id == w.O.Tenant);
            var copy = JsonSerializer.Deserialize<TenantSettings>(JsonSerializer.Serialize(t.Settings))!;
            copy.Inventory.DailyLines[gone] = 10;
            t.Settings = copy;
            return await db.SaveChangesAsync();
        });
        await SetAsync(w, i => { });
        var again = (await Ok(await w.C.GetAsync("/api/settings"))).GetProperty("settings").GetProperty("inventory").GetProperty("dailyLines");
        Assert.False(again.TryGetProperty(gone.ToString(), out _));
        Assert.Equal(25, again.GetProperty(w.Store.ToString()).GetInt32());
    }

    [SkippableFact]
    public async Task Switching_on_records_since_once_and_places_every_level()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        await PartAsync(w, "P-1", used: 50); await PartAsync(w, "P-2", used: 10); await PartAsync(w, "P-3", used: 1); await PartAsync(w, "P-4");
        Assert.All(await LevelsAsync(w.Store), l => { Assert.Null(l.AbcClass); Assert.Null(l.NextCountOn); });

        // The start day is the organization's day of switching on, whatever the page sends.
        await SetAsync(w, i => { i["cycleCounting"] = true; i["cycleCountingSince"] = "2020-01-01"; });
        var (settings, today) = await NowAsync(w);
        Assert.True(settings.Inventory.CycleCounting);
        Assert.Equal(today, settings.Inventory.CycleCountingSince);

        var levels = await LevelsAsync(w.Store);
        Assert.Equal(4, levels.Count);
        Assert.All(levels, l =>
        {
            Assert.NotNull(l.AbcClass);
            Assert.Equal(FirstDate(settings, l, today), l.NextCountOn);
            Assert.True(l.NextCountOn >= today);
        });

        // Off and on again: the first day stays.
        await SetAsync(w, i => i["cycleCounting"] = false);
        await SetAsync(w, i => { i["cycleCounting"] = true; i["cycleCountingSince"] = "2021-01-01"; });
        Assert.Equal(today, (await NowAsync(w)).Settings.Inventory.CycleCountingSince);
    }

    [SkippableFact]
    public async Task Switching_off_and_on_places_only_levels_without_a_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p1 = await PartAsync(w, "P-1", used: 50); var p2 = await PartAsync(w, "P-2", used: 10);
        await SetAsync(w, i => i["cycleCounting"] = true);
        var (settings, today) = await NowAsync(w);
        var first = (await LevelsAsync(w.Store)).ToDictionary(l => l.PartId);
        var kept = today.AddDays(3);
        await SetLevelAsync(first[p1].Id, kept);

        // Off keeps classes and dates; a recalculation while off writes no dates.
        await SetAsync(w, i => i["cycleCounting"] = false);
        var p3 = await PartAsync(w, "P-3", used: 5);
        await Ok(await w.C.PostAsync("/api/inventory/abc/recalculate", null));
        var off = (await LevelsAsync(w.Store)).ToDictionary(l => l.PartId);
        Assert.Equal(kept, off[p1].NextCountOn);
        Assert.Equal(first[p2].NextCountOn, off[p2].NextCountOn);
        Assert.NotNull(off[p3].AbcClass);
        Assert.Null(off[p3].NextCountOn);
        Assert.NotNull(off[p1].AbcClass);

        // On again: only the level without a date is placed.
        await SetAsync(w, i => i["cycleCounting"] = true);
        var on = (await LevelsAsync(w.Store)).ToDictionary(l => l.PartId);
        Assert.Equal(kept, on[p1].NextCountOn);
        Assert.Equal(first[p2].NextCountOn, on[p2].NextCountOn);
        Assert.Equal(FirstDate(settings, on[p3], today), on[p3].NextCountOn);
    }

    [SkippableFact]
    public async Task Changing_an_interval_replaces_that_class()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var big = await PartAsync(w, "P-1", used: 90); var small = await PartAsync(w, "P-2", used: 1);
        await SetAsync(w, i => i["cycleCounting"] = true);
        var before = (await LevelsAsync(w.Store)).ToDictionary(l => l.PartId);
        Assert.Equal([AbcClass.A, AbcClass.C], [before[big].AbcClass, before[small].AbcClass]);
        var (_, today) = await NowAsync(w);

        // A shorter A interval: the A level is re-placed, never later than it was; C is untouched.
        await SetAsync(w, i => i["intervalA"] = 10);
        var (settings, _) = await NowAsync(w);
        var shorter = (await LevelsAsync(w.Store)).ToDictionary(l => l.PartId);
        var expected = CountSlots.OnClassChange(CycleCounts.CycleFor(settings, AbcClass.A), big, w.Store, today, null, before[big].NextCountOn, 30);
        Assert.Equal(expected, shorter[big].NextCountOn);
        Assert.True(shorter[big].NextCountOn <= before[big].NextCountOn);
        Assert.Equal(before[small].NextCountOn, shorter[small].NextCountOn);

        // A longer one: re-placed on the new cycle.
        await SetAsync(w, i => i["intervalA"] = 60);
        var longer = (await LevelsAsync(w.Store)).ToDictionary(l => l.PartId);
        Assert.Equal(CountSlots.OnClassChange(CycleCounts.CycleFor((await NowAsync(w)).Settings, AbcClass.A), big, w.Store, today, null, shorter[big].NextCountOn, 10), longer[big].NextCountOn);
        Assert.Equal(before[small].NextCountOn, longer[small].NextCountOn);
    }

    [SkippableFact]
    public async Task Recalculation_places_levels_without_a_date_while_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p1 = await PartAsync(w, "P-1", used: 50); var p2 = await PartAsync(w, "P-2", used: 10);
        await SetAsync(w, i => i["cycleCounting"] = true);
        var (settings, today) = await NowAsync(w);
        var levels = (await LevelsAsync(w.Store)).ToDictionary(l => l.PartId);
        var kept = levels[p2].NextCountOn;
        // A level classed earlier but left without a date (an interrupted switch-on): the manual recalculation heals it, and leaves the others alone.
        await SetLevelAsync(levels[p1].Id, null);
        await Ok(await w.C.PostAsync("/api/inventory/abc/recalculate", null));
        var after = (await LevelsAsync(w.Store)).ToDictionary(l => l.PartId);
        Assert.Equal(FirstDate(settings, after[p1], today), after[p1].NextCountOn);
        Assert.Equal(kept, after[p2].NextCountOn);
    }

    [SkippableFact]
    public async Task A_recalculation_that_changes_a_class_re_places_the_level_while_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var big = await PartAsync(w, "P-1", used: 90); var small = await PartAsync(w, "P-2", used: 1);
        await SetAsync(w, i => i["cycleCounting"] = true);
        var (settings, today) = await NowAsync(w);
        var level = (await LevelsAsync(w.Store)).Single(l => l.PartId == small);
        Assert.Equal(AbcClass.C, level.AbcClass);
        var last = today.AddDays(-10); var current = today.AddDays(200);
        await SetLevelAsync(level.Id, current, last);

        // More use makes it class A (900 and 1,000 share the top 80%): its C date is re-placed on the A cycle, never later than it was.
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = small, storeId = w.Store, quantity = 99, workOrderId = w.Wo, date = Past(3) }));
        await Ok(await w.C.PostAsync("/api/inventory/abc/recalculate", null));
        var after = (await LevelsAsync(w.Store)).Single(l => l.PartId == small);
        Assert.Equal(AbcClass.A, after.AbcClass);
        var expected = CountSlots.OnClassChange(CycleCounts.CycleFor(settings, AbcClass.A), small, w.Store, today, last, current, settings.Inventory.IntervalC);
        Assert.Equal(expected, after.NextCountOn);
        Assert.True(after.NextCountOn < current);
    }

    [SkippableFact]
    public async Task Pinning_re_places_a_level_while_on_and_a_first_pin_places_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var big = await PartAsync(w, "P-1", used: 90);
        await SetAsync(w, i => i["cycleCounting"] = true);
        var (settings, today) = await NowAsync(w);
        var level = (await LevelsAsync(w.Store)).Single(l => l.PartId == big);
        Assert.Equal(AbcClass.A, level.AbcClass);
        var last = today.AddDays(-5);
        await SetLevelAsync(level.Id, today.AddDays(20), last);

        // Class A to C: re-placed on the C cycle (a longer interval has no cap).
        await Ok(await w.C.PutAsJsonAsync($"/api/inventory/stock-levels/{level.Id}/abc", new { abcClass = "C" }));
        var pinned = (await LevelsAsync(w.Store)).Single(l => l.PartId == big);
        Assert.Equal(CountSlots.OnClassChange(CycleCounts.CycleFor(settings, AbcClass.C), big, w.Store, today, last, today.AddDays(20), settings.Inventory.IntervalA), pinned.NextCountOn);

        // A line stocked after the last recalculation has no class yet: its first pin gives it a class and a first date.
        var fresh = await PartAsync(w, "P-2");
        var freshLevel = (await LevelsAsync(w.Store)).Single(l => l.PartId == fresh);
        Assert.Null(freshLevel.AbcClass);
        Assert.Null(freshLevel.NextCountOn);
        await Ok(await w.C.PutAsJsonAsync($"/api/inventory/stock-levels/{freshLevel.Id}/abc", new { abcClass = "B" }));
        var placed = (await LevelsAsync(w.Store)).Single(l => l.PartId == fresh);
        Assert.Equal(AbcClass.B, placed.AbcClass);
        Assert.Equal(FirstDate(settings, placed, today), placed.NextCountOn);
    }

    [SkippableFact]
    public async Task Keep_up_numbers_per_store()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        for (var n = 0; n < 21; n++) await PartAsync(w, $"P-{n:00}");
        var levels = (await LevelsAsync(w.Store)).OrderBy(l => l.Id).ToList();
        var classes = Enumerable.Repeat(AbcClass.A, 4).Concat(Enumerable.Repeat(AbcClass.B, 2)).Concat(Enumerable.Repeat(AbcClass.C, 15)).ToList();
        await DbAsync(fx, async db =>
        {
            foreach (var (level, cls) in levels.Zip(classes)) await db.StockLevels.IgnoreQueryFilters().Where(l => l.Id == level.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.AbcClass, (AbcClass?)cls));
            return 0;
        });
        await SetAsync(w, i => { i["intervalA"] = 5; i["intervalB"] = 10; i["intervalC"] = 20; });

        // 4/5 + 2/10 + 15/20 = 1.75 a day on a seven-day week.
        var sevenDays = await Ok(await w.C.GetAsync("/api/inventory/cycle-counts/keep-up"));
        var main = sevenDays.EnumerateArray().Single(x => x.GetProperty("code").GetString() == "MAIN");
        Assert.Equal(w.Store, main.GetProperty("storeId").GetGuid());
        Assert.Equal([4, 2, 15, 2], [main.GetProperty("levelsA").GetInt32(), main.GetProperty("levelsB").GetInt32(), main.GetProperty("levelsC").GetInt32(), main.GetProperty("keepUp").GetInt32()]);
        var sat = sevenDays.EnumerateArray().Single(x => x.GetProperty("code").GetString() == "SAT");
        Assert.Equal([0, 0, 0, 0], [sat.GetProperty("levelsA").GetInt32(), sat.GetProperty("levelsB").GetInt32(), sat.GetProperty("levelsC").GetInt32(), sat.GetProperty("keepUp").GetInt32()]);

        // The same week over five working days is 1.75 × 7 ÷ 5 = 2.45, so 3.
        await TestSettings.SetSettingsAsync(w.C, s => s["workingHours"] = new JsonArray(new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday" }
            .Select(d => (JsonNode)new JsonObject { ["day"] = d, ["start"] = "08:00", ["end"] = "16:00" }).ToArray()));
        var fiveDays = (await Ok(await w.C.GetAsync("/api/inventory/cycle-counts/keep-up"))).EnumerateArray().Single(x => x.GetProperty("code").GetString() == "MAIN");
        Assert.Equal(3, fiveDays.GetProperty("keepUp").GetInt32());
    }

    [SkippableFact]
    public async Task Settings_need_settings_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var tech = await UserAsync(fx, w.C, "Technician", [w.O.Site]);
        var current = JsonNode.Parse((await Ok(await tech.Client.GetAsync("/api/settings"))).GetRawText())!;
        current["settings"]!["inventory"]!["cycleCounting"] = true;
        var r = await tech.Client.PutAsJsonAsync("/api/settings", new { name = current["name"]!.GetValue<string>(), settings = current["settings"] });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.False((await NowAsync(w)).Settings.Inventory.CycleCounting);
    }
}
