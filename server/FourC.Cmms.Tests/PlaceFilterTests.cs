using System.Net.Http.Json;
using System.Text.Json;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.29.5: the list filters agree with the pickers. A place includes every place below it, an asset includes its components at every level.</summary>
public class PlaceFilterTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> AssetAsync(PlaceRulesTests.Tree t, string name, Guid? parent = null, Guid? loc = null) =>
        Id(await Ok(await t.Admin.PostAsJsonAsync("/api/assets", new { name, siteId = t.Site, locationId = loc, parentAssetId = parent, status = "Active", criticality = "Low", warrantyType = "None" })));

    private static async Task<Guid[]> ItemsAsync(HttpClient c, string url) =>
        (await Ok(await c.GetAsync(url))).GetProperty("items").EnumerateArray().Select(Id).ToArray();

    private static async Task<Guid> PmAsync(PlaceRulesTests.Tree t, Guid task, string name, Guid? loc, Guid? asset) =>
        Id(await Ok(await t.Admin.PostAsJsonAsync("/api/pm-schedules", new
        {
            name, siteId = t.Site, locationId = loc, assetId = asset, priority = "Medium", pmTaskId = task, type = "FixedInterval", basis = "Scheduled",
            frequency = 1, unit = "Month", workPeriodDays = 2, wholeMonth = false, leadDays = 0, startDate = Iso(Today), timeBased = false, extraTasks = Array.Empty<object>(),
        })));

    private static async Task<Guid> TaskAsync(PlaceRulesTests.Tree t) =>
        Id(await Ok(await t.Admin.PostAsJsonAsync("/api/pm-tasks", new { code = "C1", name = "Clean", steps = new[] { "Clean" } })));

    private static async Task<Guid> JobAsync(PlaceRulesTests.Tree t, string title, Guid? loc, Guid? asset, bool planned = false) =>
        Id(await Ok(await t.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title, siteId = t.Site, locationId = loc, assetId = asset, type = "Corrective", priority = "Low", plannedStart = planned ? Iso(Today.AddDays(1)) : null,
        })));

    [SkippableFact]
    public async Task Work_order_asset_filter_includes_grandchild_components()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await PlaceRulesTests.TreeAsync(fx);
        var line = await AssetAsync(t, "Line");
        var gearbox = await AssetAsync(t, "Gearbox", line);
        var motor = await AssetAsync(t, "Motor", gearbox);
        var other = await AssetAsync(t, "Other");
        var onMotor = await JobAsync(t, "Motor job", null, motor);
        await JobAsync(t, "Other job", null, other);
        Assert.Equal([onMotor], await ItemsAsync(t.Admin, $"/api/work-orders?assetId={line}&pageSize=50"));
        Assert.Equal([onMotor], await ItemsAsync(t.Admin, $"/api/work-orders?assetId={motor}&pageSize=50"));
    }

    [SkippableFact]
    public async Task Pm_asset_filter_includes_grandchild_components()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await PlaceRulesTests.TreeAsync(fx);
        var task = await TaskAsync(t);
        var line = await AssetAsync(t, "Line");
        var motor = await AssetAsync(t, "Motor", await AssetAsync(t, "Gearbox", line));
        var other = await AssetAsync(t, "Other");
        var onMotor = await PmAsync(t, task, "Motor PM", null, motor);
        await PmAsync(t, task, "Other PM", null, other);
        Assert.Equal([onMotor], await ItemsAsync(t.Admin, $"/api/pm-schedules?assetId={line}&pageSize=50"));
    }

    [SkippableFact]
    public async Task Request_list_filters_by_location_and_below()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await PlaceRulesTests.TreeAsync(fx);
        async Task<Guid> Req(string title, Guid loc) => Id(await Ok(await t.Admin.PostAsJsonAsync("/api/work-requests", new { title, siteId = t.Site, locationId = loc, priority = "Low", type = "Corrective" })));
        var inRoom = await Req("In room", t.R1);
        var inFloor = await Req("On floor", t.F1);
        await Req("In B2", t.B2);
        Assert.Equal(new[] { inRoom, inFloor }.Order(), (await ItemsAsync(t.Admin, $"/api/work-requests?locationId={t.B1}&pageSize=50")).Order());
        Assert.Equal([inRoom], await ItemsAsync(t.Admin, $"/api/work-requests?locationId={t.R1}&pageSize=50"));
        Assert.Empty(await ItemsAsync(t.Admin, $"/api/work-requests?locationId={Guid.NewGuid()}&pageSize=50"));
    }

    [SkippableFact]
    public async Task Request_asset_filter_includes_components()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await PlaceRulesTests.TreeAsync(fx);
        var line = await AssetAsync(t, "Line");
        var motor = await AssetAsync(t, "Motor", await AssetAsync(t, "Gearbox", line));
        var other = await AssetAsync(t, "Other");
        async Task<Guid> Req(string title, Guid asset) => Id(await Ok(await t.Admin.PostAsJsonAsync("/api/work-requests", new { title, siteId = t.Site, assetId = asset, priority = "Low", type = "Corrective" })));
        var onMotor = await Req("Motor", motor);
        await Req("Other", other);
        Assert.Equal([onMotor], await ItemsAsync(t.Admin, $"/api/work-requests?assetId={line}&pageSize=50"));
    }

    [SkippableFact]
    public async Task Pm_list_filters_by_location_and_below()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await PlaceRulesTests.TreeAsync(fx);
        var task = await TaskAsync(t);
        var own = await PmAsync(t, task, "Own location", t.R1, null);
        var viaAsset = await PmAsync(t, task, "Asset in R1", null, t.AssetR1);
        await PmAsync(t, task, "In B2", t.B2, t.AssetB2);
        var found = await ItemsAsync(t.Admin, $"/api/pm-schedules?locationId={t.B1}&pageSize=50");
        Assert.Equal(new[] { own, viaAsset }.Order(), found.Order());
    }

    [SkippableFact]
    public async Task Planning_board_filters_by_location()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await PlaceRulesTests.TreeAsync(fx);
        var inRoom = await JobAsync(t, "In R1", t.R1, null, planned: true);
        await JobAsync(t, "In B2", t.B2, null, planned: true);
        var board = await Ok(await t.Admin.GetAsync($"/api/planning/board?from={Iso(Today)}&to={Iso(Today.AddDays(6))}&locationId={t.B1}"));
        Assert.Equal([inRoom], board.GetProperty("jobs").EnumerateArray().Select(Id).ToArray());
        var both = await Ok(await t.Admin.GetAsync($"/api/planning/board?from={Iso(Today)}&to={Iso(Today.AddDays(6))}"));
        Assert.Equal(2, both.GetProperty("jobs").GetArrayLength());

        var task = await TaskAsync(t);
        await PmAsync(t, task, "PM R1", t.R1, null);
        await PmAsync(t, task, "PM B2", t.B2, null);
        var pms = (await Ok(await t.Admin.GetAsync($"/api/planning/board?from={Iso(Today)}&to={Iso(Today.AddDays(40))}&locationId={t.B1}"))).GetProperty("pms").EnumerateArray()
            .Select(x => x.GetProperty("name").GetString()).Distinct().ToArray();
        Assert.Equal(["PM R1"], pms);
    }

    [SkippableFact]
    public async Task Work_order_location_filter_includes_places_below()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await PlaceRulesTests.TreeAsync(fx);
        var inRoom = await JobAsync(t, "In R1", t.R1, null);
        await JobAsync(t, "In B2", t.B2, null);
        Assert.Equal([inRoom], await ItemsAsync(t.Admin, $"/api/work-orders?locationId={t.B1}&pageSize=50"));
    }
}
