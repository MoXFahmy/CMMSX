using System.Net;
using System.Net.Http.Json;
using FourC.Cmms.Api.Features;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.29.5: an asset named with a location must be at that location or below it; old records still save while their place is unchanged.</summary>
public class PlaceRulesTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    /// <summary>Site S1 with B1 › F1 › R1 and B2, assets in R1 and B2 and one with no location; a second site S2 with L2 and an asset.</summary>
    internal sealed record Tree(Loop.Org Org, Guid Site, Guid B1, Guid F1, Guid R1, Guid B2, Guid AssetR1, Guid AssetB2, Guid AssetSite, Guid Site2, Guid L2, Guid AssetS2)
    {
        public HttpClient Admin => Org.Admin;
    }

    internal static async Task<Tree> TreeAsync(ApiFixture fx)
    {
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        async Task<Guid> Loc(Guid site, Guid? parent, string code, string type) =>
            Id(await Ok(await admin.PostAsJsonAsync("/api/locations", new { siteId = site, parentId = parent, code, name = code, type, criticality = "Medium", isActive = true })));
        async Task<Guid> Asset(Guid site, Guid? loc, string name) =>
            Id(await Ok(await admin.PostAsJsonAsync("/api/assets", new { name, siteId = site, locationId = loc, status = "Active", criticality = "Low", warrantyType = "None" })));
        var b1 = await Loc(org.Site, null, "B1", "Building");
        var f1 = await Loc(org.Site, b1, "F1", "Floor");
        var r1 = await Loc(org.Site, f1, "R1", "Room");
        var b2 = await Loc(org.Site, null, "B2", "Building");
        var site2 = Id(await Ok(await admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        var l2 = await Loc(site2, null, "L2", "Building");
        return new Tree(org, org.Site, b1, f1, r1, b2, await Asset(org.Site, r1, "AC R1"), await Asset(org.Site, b2, "AC B2"), await Asset(org.Site, null, "Site pump"),
            site2, l2, await Asset(site2, l2, "AC S2"));
    }

    private static object Wo(Tree t, Guid? loc, Guid? asset, string title = "Job") =>
        new { title, siteId = t.Site, locationId = loc, assetId = asset, type = "Corrective", priority = "Low" };

    private static async Task TransferAsync(Tree t, Guid asset, Guid to) =>
        await Ok(await t.Admin.PostAsJsonAsync($"/api/assets/{asset}/transfer", new { siteId = t.Site, locationId = to, reason = "moved" }));

    private static async Task AssertOnAssetAsync(HttpResponseMessage r, string message = Places.AssetNotHere)
    {
        var body = await Bad(r);
        Assert.Equal(message, System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("errors").GetProperty("assetId")[0].GetString());
    }

    [SkippableFact]
    public async Task Work_order_asset_outside_the_location_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        await AssertOnAssetAsync(await t.Admin.PostAsJsonAsync("/api/work-orders", Wo(t, t.B1, t.AssetB2)));
    }

    [SkippableFact]
    public async Task Asset_at_another_site_with_a_location_gets_one_message_on_the_asset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var body = await Bad(await t.Admin.PostAsJsonAsync("/api/work-orders", Wo(t, t.B1, t.AssetS2)));
        var messages = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("errors").GetProperty("assetId");
        Assert.Equal(1, messages.GetArrayLength());
        Assert.Equal("Asset must belong to the selected site.", messages[0].GetString());
    }

    [SkippableFact]
    public async Task Work_order_asset_below_the_location_is_accepted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        Assert.Equal(HttpStatusCode.Created, (await t.Admin.PostAsJsonAsync("/api/work-orders", Wo(t, t.B1, t.AssetR1))).StatusCode);
    }

    [SkippableFact]
    public async Task Asset_without_a_location_cannot_go_with_a_location()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        await AssertOnAssetAsync(await t.Admin.PostAsJsonAsync("/api/work-orders", Wo(t, t.B1, t.AssetSite)));
        Assert.Equal(HttpStatusCode.Created, (await t.Admin.PostAsJsonAsync("/api/work-orders", Wo(t, null, t.AssetSite))).StatusCode);
    }

    [SkippableFact]
    public async Task Old_work_order_saves_while_its_place_is_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var wo = Id(await Ok(await t.Admin.PostAsJsonAsync("/api/work-orders", Wo(t, t.R1, t.AssetR1))));
        await TransferAsync(t, t.AssetR1, t.B2);
        Assert.Equal(HttpStatusCode.OK, (await t.Admin.PutAsJsonAsync($"/api/work-orders/{wo}", Wo(t, t.R1, t.AssetR1, "New title"))).StatusCode);
        await AssertOnAssetAsync(await t.Admin.PutAsJsonAsync($"/api/work-orders/{wo}", Wo(t, t.F1, t.AssetR1, "New title")));
    }

    [SkippableFact]
    public async Task Request_asset_outside_the_location_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        await AssertOnAssetAsync(await t.Admin.PostAsJsonAsync("/api/work-requests", new { title = "Leak", siteId = t.Site, locationId = t.B1, assetId = t.AssetB2, priority = "Low", type = "Corrective" }));
    }

    [SkippableFact]
    public async Task Approving_a_request_whose_asset_moved_still_works()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var req = Id(await Ok(await t.Admin.PostAsJsonAsync("/api/work-requests", new { title = "Leak", siteId = t.Site, locationId = t.R1, assetId = t.AssetR1, priority = "Low", type = "Corrective" })));
        await TransferAsync(t, t.AssetR1, t.B2);
        var approved = await Ok(await t.Admin.PostAsJsonAsync($"/api/work-requests/{req}/approve", new { }));
        Assert.Equal(HttpStatusCode.OK, (await t.Admin.GetAsync($"/api/work-orders/{approved.GetProperty("workOrderId").GetGuid()}")).StatusCode);
    }

    [SkippableFact]
    public async Task Pm_schedule_asset_outside_the_location_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var task = Id(await Ok(await t.Admin.PostAsJsonAsync("/api/pm-tasks", new { code = "C1", name = "Clean", steps = new[] { "Clean" } })));
        object Schedule(Guid loc, Guid asset, string name) => new
        {
            name, siteId = t.Site, locationId = loc, assetId = asset, priority = "Medium", pmTaskId = task, type = "FixedInterval", basis = "Scheduled",
            frequency = 1, unit = "Month", workPeriodDays = 2, wholeMonth = false, leadDays = 0, startDate = Iso(Today), timeBased = false, extraTasks = Array.Empty<object>(),
        };
        await AssertOnAssetAsync(await t.Admin.PostAsJsonAsync("/api/pm-schedules", Schedule(t.B1, t.AssetB2, "Wrong")));
        var id = Id(await Ok(await t.Admin.PostAsJsonAsync("/api/pm-schedules", Schedule(t.R1, t.AssetR1, "Right"))));
        await TransferAsync(t, t.AssetR1, t.B2);
        Assert.Equal(HttpStatusCode.OK, (await t.Admin.PutAsJsonAsync($"/api/pm-schedules/{id}", Schedule(t.R1, t.AssetR1, "Renamed"))).StatusCode);
        await AssertOnAssetAsync(await t.Admin.PutAsJsonAsync($"/api/pm-schedules/{id}", Schedule(t.F1, t.AssetR1, "Renamed")));
    }

    [SkippableFact]
    public async Task Parent_asset_at_another_site_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var body = await Bad(await t.Admin.PostAsJsonAsync("/api/assets", new { name = "Child", siteId = t.Site, locationId = t.B1, parentAssetId = t.AssetS2, status = "Active", criticality = "Low", warrantyType = "None" }));
        Assert.Equal(Places.ParentElsewhere, System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("errors").GetProperty("parentAssetId")[0].GetString());
    }

    [SkippableFact]
    public async Task Branch_limited_person_saves_with_only_an_asset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var (c, _) = await SiteAccessTests.UserAsync(fx, t.Admin, "Maintenance Manager", locationIds: [t.B1]);
        var made = await Ok(await c.PostAsJsonAsync("/api/work-orders", Wo(t, null, t.AssetR1)));
        var got = await Ok(await c.GetAsync($"/api/work-orders/{Id(made)}"));
        Assert.Equal(t.R1, got.GetProperty("locationId").GetGuid());
    }

    [SkippableFact]
    public async Task Place_messages_have_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/work-orders") { Content = JsonContent.Create(Wo(t, t.B1, t.AssetB2)) };
        req.Headers.Add("Accept-Language", "ar");
        await AssertOnAssetAsync(await t.Admin.SendAsync(req), "الأصل ليس في هذا المكان ولا فيما تحته.");
    }
}
