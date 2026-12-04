using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.37.0 Task 6: reading health: one asset's trace, the heat map, the ranked list and its Excel file, the trend and the data-quality queues.</summary>
public class AssetHealthReadTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static DateTimeOffset DaysAgo(int days) => DateTimeOffset.UtcNow.AddDays(-days);

    private static async Task<Guid> AssetAsync(HttpClient c, Guid site, string name, string criticality = "Medium", string status = "Active", Guid? category = null, DateOnly? commissioned = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = site, status, criticality, warrantyType = "None", categoryId = category, commissionedOn = commissioned?.ToString("yyyy-MM-dd") })));

    private static async Task<Guid> SecondSiteAsync(HttpClient c) => Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));

    private static async Task<JsonElement> RecalcAsync(HttpClient c) => await Ok(await c.PostAsync("/api/asset-health/recalculate", null));

    private Task<T> InDbAsync<T>(Func<CmmsDbContext, Task<T>> work) => DbAsync(fx, work);

    /// <summary>Puts known figures on an asset's current row and its day rows (health null = no data), so a test does not depend on the arithmetic.</summary>
    private Task SetRowAsync(Guid asset, int? health, int consequence) => InDbAsync(async db =>
    {
        byte? likelihood = HealthMath.LikelihoodFromHealth((byte?)health);
        byte? risk = HealthMath.Risk((byte)consequence, likelihood);
        byte? h = (byte?)health;
        var c = (byte)consequence;
        await db.AssetHealth.IgnoreQueryFilters().Where(x => x.AssetId == asset)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Health, h).SetProperty(x => x.Likelihood, likelihood).SetProperty(x => x.Consequence, c).SetProperty(x => x.Risk, risk));
        await db.AssetHealthDays.IgnoreQueryFilters().Where(x => x.AssetId == asset)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Health, h).SetProperty(x => x.Likelihood, likelihood).SetProperty(x => x.Consequence, c).SetProperty(x => x.Risk, risk));
        return 0;
    });

    private static async Task<JsonElement> ListAsync(HttpClient c, string query = "") => await Ok(await c.GetAsync("/api/asset-health/list" + query));

    private static string[] Names(JsonElement list) => list.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToArray();

    private static int Total(JsonElement list) => list.GetProperty("total").GetInt32();

    /// <summary>Seven assets with known figures across two sites, one with no data, one disposed and one added after the run.</summary>
    private sealed record Seeded(Loop.Org Org, Guid Other, Guid A1, Guid A2, Guid A3, Guid A4, Guid A5, Guid A6, Guid B1, Guid Late);

    private async Task<Seeded> SeedAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        var other = await SecondSiteAsync(o.Admin);
        var a1 = await AssetAsync(o.Admin, o.Site, "A1");
        var a2 = await AssetAsync(o.Admin, o.Site, "A2");
        var a3 = await AssetAsync(o.Admin, o.Site, "A3");
        var a4 = await AssetAsync(o.Admin, o.Site, "A4");
        var a5 = await AssetAsync(o.Admin, o.Site, "A5");
        var a6 = await AssetAsync(o.Admin, o.Site, "A6");
        var b1 = await AssetAsync(o.Admin, other, "B1");
        await AssetAsync(o.Admin, o.Site, "Gone", status: "Disposed");
        await RecalcAsync(o.Admin);
        await SetRowAsync(a1, 90, 2); // risk 2, low
        await SetRowAsync(a2, 70, 3); // 6, medium
        await SetRowAsync(a3, 50, 4); // 12, high
        await SetRowAsync(a4, 30, 5); // 20, very high
        await SetRowAsync(a5, 10, 5); // 25, very high
        await SetRowAsync(a6, null, 3); // no data
        await SetRowAsync(b1, 30, 5); // 20, very high, other site
        var late = await AssetAsync(o.Admin, o.Site, "Late"); // no row yet
        return new Seeded(o, other, a1, a2, a3, a4, a5, a6, b1, late);
    }

    [SkippableFact]
    public async Task Map_counts_equal_list_counts_per_cell_and_band()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var map = await Ok(await s.Org.Admin.GetAsync("/api/asset-health/map"));

        Assert.Equal(25, map.GetProperty("cells").GetArrayLength());
        Assert.Equal(JsonValueKind.String, map.GetProperty("asOf").ValueKind);
        var bands = map.GetProperty("bands");
        Assert.Equal((1, 1, 1, 3), (bands.GetProperty("low").GetInt32(), bands.GetProperty("medium").GetInt32(), bands.GetProperty("high").GetInt32(), bands.GetProperty("veryHigh").GetInt32()));
        Assert.Equal(2, map.GetProperty("notScored").GetInt32()); // A6 has no data, Late has no row; the disposed asset is neither

        var mapped = 0;
        foreach (var cell in map.GetProperty("cells").EnumerateArray())
        {
            var (c, l, n) = (cell.GetProperty("consequence").GetInt32(), cell.GetProperty("likelihood").GetInt32(), cell.GetProperty("count").GetInt32());
            Assert.Equal(n, Total(await ListAsync(s.Org.Admin, $"?consequence={c}&likelihood={l}")));
            mapped += n;
        }
        Assert.Equal(6, mapped);
        foreach (var band in new[] { "low", "medium", "high", "veryHigh" })
            Assert.Equal(bands.GetProperty(band).GetInt32(), Total(await ListAsync(s.Org.Admin, $"?band={band}")));

        // The list also holds the asset with no data (ranked last), so it is one more than the map shows.
        Assert.Equal(7, Total(await ListAsync(s.Org.Admin)));

        var mine = await Ok(await s.Org.Admin.GetAsync($"/api/asset-health/map?siteId={s.Org.Site}"));
        Assert.Equal((2, 2), (mine.GetProperty("bands").GetProperty("veryHigh").GetInt32(), mine.GetProperty("notScored").GetInt32()));
        var theirs = await Ok(await s.Org.Admin.GetAsync($"/api/asset-health/map?siteId={s.Other}"));
        Assert.Equal((1, 0), (theirs.GetProperty("bands").GetProperty("veryHigh").GetInt32(), theirs.GetProperty("notScored").GetInt32()));
    }

    [SkippableFact]
    public async Task Trend_counts_the_bands_and_averages_health_per_day()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var all = await Ok(await s.Org.Admin.GetAsync("/api/asset-health/trend?days=7"));
        var day = Assert.Single(all.EnumerateArray());
        Assert.Equal((1, 1, 1, 3), (day.GetProperty("low").GetInt32(), day.GetProperty("medium").GetInt32(), day.GetProperty("high").GetInt32(), day.GetProperty("veryHigh").GetInt32()));
        Assert.Equal(46.7, day.GetProperty("averageHealth").GetDouble()); // (90 + 70 + 50 + 30 + 10 + 30) / 6

        var mine = Assert.Single((await Ok(await s.Org.Admin.GetAsync($"/api/asset-health/trend?days=7&siteId={s.Org.Site}"))).EnumerateArray());
        Assert.Equal(2, mine.GetProperty("veryHigh").GetInt32());
        Assert.Equal(50, mine.GetProperty("averageHealth").GetDouble()); // (90 + 70 + 50 + 30 + 10) / 5
        // Days outside 7 to 365 are brought into range, not refused.
        Assert.Equal(HttpStatusCode.OK, (await s.Org.Admin.GetAsync("/api/asset-health/trend?days=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Org.Admin.GetAsync("/api/asset-health/trend?days=9999")).StatusCode);
    }

    [SkippableFact]
    public async Task Org_wide_trend_leaves_out_a_deleted_assets_days()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await s.Org.Admin.DeleteAsync($"/api/assets/{s.A5}")).StatusCode);

        // With no site chosen: A5 (health 10, risk 25) is gone, so A4 and B1 are left very high and the average is (90 + 70 + 50 + 30 + 30) / 5.
        var day = Assert.Single((await Ok(await s.Org.Admin.GetAsync("/api/asset-health/trend?days=7"))).EnumerateArray());
        Assert.Equal((1, 1, 1, 2), (day.GetProperty("low").GetInt32(), day.GetProperty("medium").GetInt32(), day.GetProperty("high").GetInt32(), day.GetProperty("veryHigh").GetInt32()));
        Assert.Equal(54, day.GetProperty("averageHealth").GetDouble());
        // Its stored days are kept (hidden while it is deleted), so the trend leaves them out by reading through the assets.
        Assert.True(await InDbAsync(db => db.AssetHealthDays.IgnoreQueryFilters().AnyAsync(d => d.AssetId == s.A5)));
        var mine = Assert.Single((await Ok(await s.Org.Admin.GetAsync($"/api/asset-health/trend?days=7&siteId={s.Org.Site}"))).EnumerateArray());
        Assert.Equal(1, mine.GetProperty("veryHigh").GetInt32());
    }

    [SkippableFact]
    public async Task List_is_ranked_by_risk_then_health_then_number()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var ids = new Dictionary<string, Guid>();
        foreach (var name in new[] { "E", "G", "H", "C", "D", "B", "A", "F" }) ids[name] = await AssetAsync(o.Admin, o.Site, name);
        await RecalcAsync(o.Admin);
        await SetRowAsync(ids["A"], 10, 5); // 25
        await SetRowAsync(ids["B"], 30, 5); // 20
        await SetRowAsync(ids["C"], 30, 4); // 16, health 30
        await SetRowAsync(ids["D"], 25, 4); // 16, health 25: before C
        foreach (var name in new[] { "E", "G", "H" }) await SetRowAsync(ids[name], 55, 3); // 9 each: by asset number, which follows the order created (E, G, H)
        await SetRowAsync(ids["F"], null, 5); // no data: last

        var list = await ListAsync(o.Admin);
        Assert.Equal(["A", "B", "D", "C", "E", "G", "H", "F"], Names(list));
        var first = list.GetProperty("rows")[0];
        Assert.Equal(("failing", "veryHigh", 25, 5, 5), (first.GetProperty("band").GetString(), first.GetProperty("riskBand").GetString(), first.GetProperty("risk").GetInt32(),
            first.GetProperty("likelihood").GetInt32(), first.GetProperty("consequence").GetInt32()));
        var last = list.GetProperty("rows")[7];
        Assert.Equal(JsonValueKind.Null, last.GetProperty("risk").ValueKind);
        Assert.Equal(JsonValueKind.Null, last.GetProperty("band").ValueKind);

        // Filters: the level the row holds, a search, the risk band; and a health band name is not a band here.
        Assert.Equal(8, Total(await ListAsync(o.Admin, "?criticality=Medium")));
        Assert.Equal(0, Total(await ListAsync(o.Admin, "?criticality=Critical")));
        Assert.Equal(["B"], Names(await ListAsync(o.Admin, "?search=B")));
        var bad = await o.Admin.GetAsync("/api/asset-health/list?band=poor");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Choose a band from the list.", await bad.Content.ReadAsStringAsync());
        var arabic = new HttpRequestMessage(HttpMethod.Get, "/api/asset-health/list?band=poor");
        arabic.Headers.Add("Accept-Language", "ar");
        Assert.Contains("اختر فئة من القائمة.", await (await o.Admin.SendAsync(arabic)).Content.ReadAsStringAsync()); // فئة: a band; مستوى is the criticality level
    }

    [SkippableFact]
    public async Task Points_lost_add_up_to_100_minus_health()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var cat = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "PUMP", name = "Pump", isActive = true, expectedLifeYears = 12m })));
        var worn = await AssetAsync(o.Admin, o.Site, "Worn", "High", category: cat, commissioned: DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-9)));
        var plain = await AssetAsync(o.Admin, o.Site, "Plain");
        await InDbAsync(async db =>
        {
            foreach (var d in new[] { 10, 50, 100, 250 })
                db.DowntimeEvents.Add(new DowntimeEvent { TenantId = o.Tenant, AssetId = worn, StartedAt = DaysAgo(d), EndedAt = DaysAgo(d).AddHours(2), Source = DowntimeSource.Manual });
            db.WorkOrders.Add(new WorkOrder { TenantId = o.Tenant, Number = "H-OLD", Title = "Old", SiteId = o.Site, AssetId = worn, Type = WorkType.Corrective, Status = WorkOrderStatus.Open, CreatedAt = DaysAgo(40) });
            await db.SaveChangesAsync();
            return 0;
        });
        await RecalcAsync(o.Admin);

        foreach (var asset in new[] { worn, plain })
        {
            var h = await Ok(await o.Admin.GetAsync($"/api/assets/{asset}/health"));
            var health = h.GetProperty("health").GetInt32();
            var contributors = h.GetProperty("contributors").EnumerateArray().ToList();
            Assert.Equal(HealthKeys.All.OrderBy(k => k), contributors.Select(c => c.GetProperty("key").GetString()!).OrderBy(k => k));
            var lost = contributors.Select(c => c.GetProperty("pointsLost").GetDouble()).ToList();
            Assert.InRange(lost.Sum(), 100 - health - 0.5, 100 - health + 0.5);
            Assert.Equal(lost.OrderByDescending(x => x), lost); // sorted by points lost
            // The stored figures: each sub-score is the contributor's score, a contributor with no data has none and loses nothing.
            foreach (var c in contributors.Where(c => c.GetProperty("score").ValueKind == JsonValueKind.Null)) Assert.Equal(0, c.GetProperty("pointsLost").GetDouble());
        }

        var detail = await Ok(await o.Admin.GetAsync($"/api/assets/{worn}/health"));
        Assert.True(detail.GetProperty("health").GetInt32() < 100);
        Assert.Equal(detail.GetProperty("health").GetInt32(), (await ListAsync(o.Admin, "?search=Worn")).GetProperty("rows")[0].GetProperty("health").GetInt32());
        var top = detail.GetProperty("contributors")[0];
        Assert.Equal(top.GetProperty("key").GetString(), (await ListAsync(o.Admin, "?search=Worn")).GetProperty("rows")[0].GetProperty("topContributor").GetString());
        Assert.Equal("level", detail.GetProperty("consequenceSource").GetString());
        Assert.Equal(4, detail.GetProperty("consequence").GetInt32());
        Assert.Equal(JsonValueKind.Array, detail.GetProperty("trend").ValueKind);
        Assert.Equal("High", detail.GetProperty("assessment").GetProperty("criticality").GetString());
        Assert.False(detail.GetProperty("assessment").GetProperty("assessed").GetBoolean());

        await Ok(await o.Admin.PutAsJsonAsync($"/api/assets/{plain}/criticality", new { safety = 5, likelihood = 2 }));
        var assessed = await Ok(await o.Admin.GetAsync($"/api/assets/{plain}/health"));
        Assert.Equal(("assessment", 5), (assessed.GetProperty("consequenceSource").GetString(), assessed.GetProperty("consequence").GetInt32()));
    }

    [SkippableFact]
    public async Task Not_calculated_asset_returns_asOf_null()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var fresh = await AssetAsync(o.Admin, o.Site, "Fresh");
        var h = await Ok(await o.Admin.GetAsync($"/api/assets/{fresh}/health"));
        Assert.Equal(JsonValueKind.Null, h.GetProperty("asOf").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.GetAsync($"/api/assets/{Guid.NewGuid()}/health")).StatusCode);
        // Calculated on its own, it has a trace.
        await Ok(await o.Admin.PostAsync($"/api/assets/{fresh}/health/refresh", null));
        Assert.Equal(JsonValueKind.String, (await Ok(await o.Admin.GetAsync($"/api/assets/{fresh}/health"))).GetProperty("asOf").ValueKind);
        // Disposed since, it is no longer scored: its old row is not shown.
        await InDbAsync(db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == fresh).ExecuteUpdateAsync(x => x.SetProperty(a => a.Status, AssetStatus.Disposed)));
        Assert.Equal(JsonValueKind.Null, (await Ok(await o.Admin.GetAsync($"/api/assets/{fresh}/health"))).GetProperty("asOf").ValueKind);
    }

    [SkippableFact]
    public async Task Money_is_hidden_without_work_orders_view()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(o.Admin, o.Site, "Costly");
        await RecalcAsync(o.Admin);
        await InDbAsync(db => db.AssetHealth.IgnoreQueryFilters().Where(h => h.AssetId == asset).ExecuteUpdateAsync(s => s
            .SetProperty(h => h.Mrr, 40.0m)
            .SetProperty(h => h.Facts, "{\"age\":{\"effectiveAge\":9.0,\"expectedLife\":12},\"cost\":{\"c1\":6000.0,\"c0\":4000.0},\"endOfLife\":\"2030-01-01\",\"mrr\":40.0,\"replacementCost\":15000.0,\"replacementSource\":\"replacement\",\"c1\":6000.0}")));

        var admin = await Ok(await o.Admin.GetAsync($"/api/assets/{asset}/health"));
        var money = admin.GetProperty("money");
        Assert.Equal((6000m, 4000m, 15000m), (money.GetProperty("c1").GetDecimal(), money.GetProperty("c0").GetDecimal(), money.GetProperty("replacementCost").GetDecimal()));
        var cost = admin.GetProperty("contributors").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "cost").GetProperty("facts");
        Assert.Equal((6000m, 4000m, 1.5m), (cost.GetProperty("c1").GetDecimal(), cost.GetProperty("c0").GetDecimal(), cost.GetProperty("ratio").GetDecimal()));

        var requester = await UserAsync(fx, o.Admin, "Requester"); // may see assets, not work orders
        var response = await requester.Client.GetAsync($"/api/assets/{asset}/health");
        var json = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var seen = JsonDocument.Parse(json).RootElement;
        Assert.False(seen.TryGetProperty("money", out _));
        var costSeen = seen.GetProperty("contributors").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "cost").GetProperty("facts");
        Assert.False(costSeen.TryGetProperty("c1", out _));
        Assert.False(costSeen.TryGetProperty("c0", out _));
        Assert.Equal(1.5m, costSeen.GetProperty("ratio").GetDecimal());
        Assert.DoesNotContain("6000", json);
        Assert.DoesNotContain("15000", json);
        // The sub-score, the ratio and the MRR percent stay.
        Assert.Equal((40m, true), (seen.GetProperty("mrr").GetDecimal(), seen.GetProperty("mrrFlag").GetBoolean()));
        Assert.Equal("replacement", seen.GetProperty("mrrSource").GetString());
    }

    [SkippableFact]
    public async Task Site_limited_user_sees_only_their_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var limited = await UserAsync(fx, s.Org.Admin, "Administrator", [s.Org.Site]);
        var c = limited.Client;

        var map = await Ok(await c.GetAsync("/api/asset-health/map"));
        var bands = map.GetProperty("bands");
        Assert.Equal((1, 1, 1, 2), (bands.GetProperty("low").GetInt32(), bands.GetProperty("medium").GetInt32(), bands.GetProperty("high").GetInt32(), bands.GetProperty("veryHigh").GetInt32()));
        Assert.Equal(2, map.GetProperty("notScored").GetInt32());

        var list = await ListAsync(c);
        Assert.Equal(6, Total(list));
        Assert.DoesNotContain("B1", Names(list));
        Assert.Empty(Names(await ListAsync(c, $"?siteId={s.Other}")));

        var trend = Assert.Single((await Ok(await c.GetAsync("/api/asset-health/trend?days=7"))).EnumerateArray());
        Assert.Equal(2, trend.GetProperty("veryHigh").GetInt32());

        var sheet = SpreadsheetReader.Read(new MemoryStream(await (await c.GetAsync("/api/asset-health/list.xlsx")).Content.ReadAsByteArrayAsync()), "x.xlsx").Sheets[0].Rows;
        Assert.Equal(7, sheet.Count); // the heading and six assets
        Assert.DoesNotContain(sheet.Skip(1), r => (string?)r[1] == "B1");

        var quality = await Ok(await c.GetAsync("/api/asset-health/quality?queue=no-install-date"));
        Assert.Equal(7, quality.GetProperty("counts").GetProperty("noInstallDate").GetInt32()); // A1 to A6 and Late; B1 and the disposed one are not theirs to see or count
        Assert.DoesNotContain("B1", quality.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("name").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/assets/{s.B1}/health")).StatusCode);

        // An administrator sees both sites.
        Assert.Equal(8, (await Ok(await s.Org.Admin.GetAsync("/api/asset-health/quality"))).GetProperty("counts").GetProperty("noInstallDate").GetInt32());
    }

    [SkippableFact]
    public async Task Each_quality_queue_holds_the_right_assets()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var cat = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "PUMP", name = "Pump", isActive = true, expectedLifeYears = 10m })));
        var other = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "FAN", name = "Fan", isActive = true })));
        var bare = await AssetAsync(o.Admin, o.Site, "Bare"); // no install date, no life, not assessed
        var rated = await AssetAsync(o.Admin, o.Site, "Rated", category: cat, commissioned: DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-3))); // life from its category
        await Ok(await o.Admin.PutAsJsonAsync($"/api/assets/{rated}/criticality", new { safety = 3, likelihood = 2 }));
        var own = await AssetAsync(o.Admin, o.Site, "OwnLife", category: other, commissioned: DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-3)));
        await InDbAsync(db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == own).ExecuteUpdateAsync(s => s.SetProperty(a => a.ExpectedLifeYears, 8m))); // its own life
        await AssetAsync(o.Admin, o.Site, "Disposed", status: "Disposed"); // in no queue
        var part = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/parts", new { partNumber = "SP-1", name = "Spare", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false, levels = Array.Empty<object>() })));
        var spare = await AssetAsync(o.Admin, o.Site, "SpareUnit");
        await InDbAsync(db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == spare).ExecuteUpdateAsync(s => s.SetProperty(a => a.PartId, part))); // a spare unit: in no queue

        // A specification field for pumps, and a plain (not specification) field that must not count.
        await Ok(await o.Admin.PostAsJsonAsync("/api/custom-fields", new { entityType = "Asset", key = "power", label = "Power", dataType = "Number", isRequired = false, sortOrder = 1, showInList = false, isSpecification = true, unit = "kW", categoryIds = new[] { cat } }));
        await Ok(await o.Admin.PostAsJsonAsync("/api/custom-fields", new { entityType = "Asset", key = "maker", label = "Maker", dataType = "Text", isRequired = false, sortOrder = 2, showInList = false, isSpecification = false, categoryIds = Array.Empty<Guid>() }));
        // "Rated" is a pump with no power value: missing. "OwnLife" (a fan) and "Bare" (no category) have no specification field that applies.
        var q = async (string queue) => await Ok(await o.Admin.GetAsync($"/api/asset-health/quality?queue={queue}"));
        string[] Held(JsonElement e) => e.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).Order().ToArray();

        var counts = (await q("no-install-date")).GetProperty("counts");
        Assert.Equal((1, 1, 2, 1, 0), (counts.GetProperty("noInstallDate").GetInt32(), counts.GetProperty("noExpectedLife").GetInt32(), counts.GetProperty("notAssessed").GetInt32(),
            counts.GetProperty("missingSpecifications").GetInt32(), counts.GetProperty("belowWhatStops").GetInt32()));
        Assert.Equal(["Bare"], Held(await q("no-install-date")));
        Assert.Equal(["Bare"], Held(await q("no-expected-life"))); // Rated has its category's life, OwnLife its own
        Assert.Equal(["Bare", "OwnLife"], Held(await q("not-assessed")));
        Assert.Equal(["Rated"], Held(await q("missing-specifications")));

        // Fill the pump's power in and it drops out; a specification field with no category listed applies to every category.
        await InDbAsync(db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == rated).ExecuteUpdateAsync(s => s.SetProperty(a => a.CustomFields, new Dictionary<string, string?> { ["power"] = "7.5" })));
        Assert.Empty(Held(await q("missing-specifications")));
        await Ok(await o.Admin.PostAsJsonAsync("/api/custom-fields", new { entityType = "Asset", key = "voltage", label = "Voltage", dataType = "Number", isRequired = false, sortOrder = 3, showInList = false, isSpecification = true, unit = "V", categoryIds = Array.Empty<Guid>() }));
        Assert.Equal(["Bare", "OwnLife", "Rated"], Held(await q("missing-specifications")));

        // Below what stops: A (Low) feeds B (Critical) with no backup: listed. C (Low) feeds D (Critical) but has a live backup E: not listed. F (Critical) feeds G (Low): not listed.
        var a = await AssetAsync(o.Admin, o.Site, "Aa", "Low");
        var b = await AssetAsync(o.Admin, o.Site, "Bb", "Critical");
        var c2 = await AssetAsync(o.Admin, o.Site, "Cc", "Low");
        var d = await AssetAsync(o.Admin, o.Site, "Dd", "Critical");
        var e = await AssetAsync(o.Admin, o.Site, "Ee", "Low");
        var f = await AssetAsync(o.Admin, o.Site, "Ff", "Critical");
        var g = await AssetAsync(o.Admin, o.Site, "Gg", "Low");
        async Task Link(Guid from, Guid to, string kind) => Assert.True((await o.Admin.PostAsJsonAsync($"/api/assets/{from}/links", new { toAssetId = to, kind })).IsSuccessStatusCode);
        await Link(a, b, "Feeds");
        await Link(c2, d, "Drives");
        await Link(e, c2, "BacksUp");
        await Link(f, g, "Feeds");
        var below = await q("below-what-stops");
        Assert.Equal(["Aa"], Held(below));
        Assert.Equal(1, below.GetProperty("counts").GetProperty("belowWhatStops").GetInt32());
    }

    [SkippableFact]
    public async Task Xlsx_has_the_rows()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var response = await s.Org.Admin.GetAsync("/api/asset-health/list.xlsx?band=veryHigh");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", response.Content.Headers.ContentType?.MediaType);
        var rows = SpreadsheetReader.Read(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), "x.xlsx").Sheets[0].Rows;
        Assert.Equal("Asset number", rows[0][0]);
        Assert.Equal(["A5", "A4", "B1"], rows.Skip(1).Select(r => (string)r[1]!).ToArray()); // risk 25, then the two at 20 by health (both 30), then asset number
        Assert.Equal("Very high", rows[1][10]);

        // The same filters as the list: its rows, in its order.
        var list = await ListAsync(s.Org.Admin, "?band=veryHigh");
        Assert.Equal(Names(list), rows.Skip(1).Select(r => (string)r[1]!).ToArray());

        // Arabic headings for an Arabic reader.
        var arabic = new HttpRequestMessage(HttpMethod.Get, "/api/asset-health/list.xlsx");
        arabic.Headers.Add("Accept-Language", "ar");
        var heading = SpreadsheetReader.Read(new MemoryStream(await (await s.Org.Admin.SendAsync(arabic)).Content.ReadAsByteArrayAsync()), "x.xlsx").Sheets[0].Rows[0];
        Assert.Equal("رقم الأصل", heading[0]);
        Assert.Equal("الصحة", heading[6]);
    }

    [SkippableFact]
    public async Task Xlsx_says_when_it_is_cut()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var was = HealthList.ExportMost;
        try
        {
            HealthList.ExportMost = 2; // stands in for 5,000 so the test needs no 5,000 assets
            var cut = await s.Org.Admin.GetAsync("/api/asset-health/list.xlsx");
            Assert.Equal("true", Assert.Single(cut.Headers.GetValues("X-Export-Truncated")));
            var rows = SpreadsheetReader.Read(new MemoryStream(await cut.Content.ReadAsByteArrayAsync()), "x.xlsx").Sheets[0].Rows;
            Assert.Equal(["A5", "A4"], rows.Skip(1).Select(r => (string)r[1]!).ToArray()); // the first two by rank

            HealthList.ExportMost = 7; // exactly the seven rows: nothing is cut, no header
            Assert.False((await s.Org.Admin.GetAsync("/api/asset-health/list.xlsx")).Headers.Contains("X-Export-Truncated"));
        }
        finally { HealthList.ExportMost = was; }
    }

    [SkippableFact]
    public async Task Page_size_over_100_is_capped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await InDbAsync(async db =>
        {
            for (var i = 1; i <= 105; i++)
            {
                var asset = new Asset { TenantId = o.Tenant, AssetNumber = $"BULK-{i:000}", Name = $"Bulk {i}", SiteId = o.Site, Status = AssetStatus.Active, Criticality = Criticality.Medium };
                db.Assets.Add(asset);
                db.AssetHealth.Add(new AssetHealth { TenantId = o.Tenant, AssetId = asset.Id, Day = DateOnly.FromDateTime(DateTime.UtcNow), CalculatedAt = DateTimeOffset.UtcNow, Health = 50, Likelihood = 3, Consequence = 3, Risk = 9, Criticality = Criticality.Medium, Weights = "3,2,3,2,1,2,1,1" });
            }
            await db.SaveChangesAsync();
            return 0;
        });
        var big = await ListAsync(o.Admin, "?pageSize=1000");
        Assert.Equal((105, 100), (Total(big), Names(big).Length));
        Assert.Equal(5, Names(await ListAsync(o.Admin, "?pageSize=1000&page=2")).Length);
        Assert.Single(Names(await ListAsync(o.Admin, "?pageSize=0")));

        // The quality queues go 100 at a time.
        var queue = await Ok(await o.Admin.GetAsync("/api/asset-health/quality?queue=no-install-date"));
        Assert.Equal((105, 100), (queue.GetProperty("counts").GetProperty("noInstallDate").GetInt32(), queue.GetProperty("rows").GetArrayLength()));
        Assert.Equal(5, (await Ok(await o.Admin.GetAsync("/api/asset-health/quality?queue=no-install-date&page=2"))).GetProperty("rows").GetArrayLength());
    }

    [SkippableFact]
    public async Task An_expected_life_of_zero_counts_as_missing()
    {
        // 0.38.0 (R28, pre-flight F9): a regression pin; the queue already counted a life of 0 or less as missing in 0.37.0.
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var zero = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "ZERO", name = "Zero life", isActive = true, expectedLifeYears = 10m })));
        var ten = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "TEN", name = "Ten years", isActive = true, expectedLifeYears = 10m })));
        await InDbAsync(db => db.AssetCategories.IgnoreQueryFilters().Where(c => c.Id == zero).ExecuteUpdateAsync(s => s.SetProperty(c => c.ExpectedLifeYears, 0m)));
        var own = await AssetAsync(o.Admin, o.Site, "OwnZero", category: ten); // its own life of 0 wins over its category's 10
        await InDbAsync(db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == own).ExecuteUpdateAsync(s => s.SetProperty(a => a.ExpectedLifeYears, 0m)));
        await AssetAsync(o.Admin, o.Site, "CategoryZero", category: zero); // no life of its own; its category's is 0
        await AssetAsync(o.Admin, o.Site, "TenYears", category: ten); // a real life: not in the queue

        var queue = await Ok(await o.Admin.GetAsync("/api/asset-health/quality?queue=no-expected-life"));
        Assert.Equal(["CategoryZero", "OwnZero"], queue.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).Order().ToList());
        Assert.Equal(2, queue.GetProperty("counts").GetProperty("noExpectedLife").GetInt32());
    }

    [SkippableFact]
    public async Task Unknown_queue_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var r = await o.Admin.GetAsync("/api/asset-health/quality?queue=nope");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Choose a queue from the list.", await r.Content.ReadAsStringAsync());
        var arabic = new HttpRequestMessage(HttpMethod.Get, "/api/asset-health/quality?queue=nope");
        arabic.Headers.Add("Accept-Language", "ar");
        Assert.Contains("اختر قائمة من القوائم.", await (await o.Admin.SendAsync(arabic)).Content.ReadAsStringAsync());
        // No queue: just the counts.
        var counts = await Ok(await o.Admin.GetAsync("/api/asset-health/quality"));
        Assert.Equal(0, counts.GetProperty("rows").GetArrayLength());
    }
}
