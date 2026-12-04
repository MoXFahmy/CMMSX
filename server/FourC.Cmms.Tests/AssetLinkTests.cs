using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Assets;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.37.0 Task 5: feeds / drives / backs-up links between assets, and what stops when an asset fails.</summary>
public class AssetLinkTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string SelfMessage = "An asset cannot be linked to itself.";
    private const string DuplicateMessage = "These assets are already linked that way.";
    private const string LimitMessage = "An asset can have up to 50 links.";

    private static async Task<Guid> AssetAsync(HttpClient c, Guid site, string name, string status = "Active") =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = site, status, criticality = "Low", warrantyType = "None" })));

    private static Task<HttpResponseMessage> LinkAsync(HttpClient c, Guid from, Guid to, string kind, string? note = null) =>
        c.PostAsJsonAsync($"/api/assets/{from}/links", new { toAssetId = to, kind, note });

    private static async Task<Guid> LinkOkAsync(HttpClient c, Guid from, Guid to, string kind) => Id(await Ok(await LinkAsync(c, from, to, kind)));

    private static async Task<JsonElement> LinksAsync(HttpClient c, Guid asset) => await Ok(await c.GetAsync($"/api/assets/{asset}/links"));

    private static string[] Names(JsonElement links, string list) => links.GetProperty(list).EnumerateArray().Select(i => i.GetProperty("name").GetString()!).OrderBy(n => n).ToArray();

    private static (string Name, int Depth)[] Stops(JsonElement links) =>
        links.GetProperty("stops").EnumerateArray().Select(s => (s.GetProperty("name").GetString()!, s.GetProperty("depth").GetInt32())).OrderBy(s => s.Item2).ThenBy(s => s.Item1).ToArray();

    private static async Task<Guid> SecondSiteAsync(HttpClient c) => Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));

    [SkippableFact]
    public async Task Links_of_each_kind_show_from_both_ends()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var b = await AssetAsync(o.Admin, o.Site, "B");
        var c = await AssetAsync(o.Admin, o.Site, "C");
        var d = await AssetAsync(o.Admin, o.Site, "D");
        await LinkOkAsync(o.Admin, a, b, "Feeds");
        await LinkOkAsync(o.Admin, a, c, "Drives");
        await LinkOkAsync(o.Admin, d, a, "BacksUp");

        var la = await LinksAsync(o.Admin, a);
        Assert.Equal(new[] { "B" }, Names(la, "feeds"));
        Assert.Equal(new[] { "C" }, Names(la, "drives"));
        Assert.Equal(new[] { "D" }, Names(la, "backedUpBy"));
        Assert.Empty(Names(la, "fedBy").Concat(Names(la, "drivenBy")).Concat(Names(la, "backsUp")));

        Assert.Equal(new[] { "A" }, Names(await LinksAsync(o.Admin, b), "fedBy"));
        Assert.Equal(new[] { "A" }, Names(await LinksAsync(o.Admin, c), "drivenBy"));
        Assert.Equal(new[] { "A" }, Names(await LinksAsync(o.Admin, d), "backsUp"));

        var item = la.GetProperty("feeds")[0];
        Assert.Equal(b, item.GetProperty("assetId").GetGuid());
        Assert.StartsWith("AST", item.GetProperty("assetNumber").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, item.GetProperty("consequence").GetInt32()); // a Low asset with nothing rated
        Assert.NotEqual(Guid.Empty, item.GetProperty("linkId").GetGuid());
    }

    [SkippableFact]
    public async Task Self_link_duplicate_and_51st_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var b = await AssetAsync(o.Admin, o.Site, "B");

        Assert.Contains(SelfMessage, await Bad(await LinkAsync(o.Admin, a, a, "Feeds")));
        await LinkOkAsync(o.Admin, a, b, "Feeds");
        Assert.Contains(DuplicateMessage, await Bad(await LinkAsync(o.Admin, a, b, "Feeds")));
        await LinkOkAsync(o.Admin, a, b, "Drives"); // another kind between the same two is fine
        await LinkOkAsync(o.Admin, b, a, "Feeds"); // and so is the other direction

        // a now has 3 links; 47 more reach 50, and the 51st is refused (links count at both ends).
        for (var i = 0; i < 47; i++) await LinkOkAsync(o.Admin, a, await AssetAsync(o.Admin, o.Site, $"X{i}"), "Feeds");
        var extra = await AssetAsync(o.Admin, o.Site, "Extra");
        Assert.Contains(LimitMessage, await Bad(await LinkAsync(o.Admin, a, extra, "Feeds")));
        Assert.Contains(LimitMessage, await Bad(await LinkAsync(o.Admin, extra, a, "BacksUp")));

        Assert.Contains("يمكن أن يحتوي الأصل على ما يصل إلى 50 رابطًا.", await Bad(await BilingualEditTests.SendAsync(o.Admin, HttpMethod.Post, $"/api/assets/{a}/links", "ar", new { toAssetId = extra, kind = "Feeds" })));
        Assert.Contains("لا يمكن ربط الأصل بنفسه.", await Bad(await BilingualEditTests.SendAsync(o.Admin, HttpMethod.Post, $"/api/assets/{a}/links", "ar", new { toAssetId = a, kind = "Feeds" })));
        Assert.Contains("هذان الأصلان مرتبطان بهذه الطريقة بالفعل.", await Bad(await BilingualEditTests.SendAsync(o.Admin, HttpMethod.Post, $"/api/assets/{a}/links", "ar", new { toAssetId = b, kind = "Feeds" })));
    }

    [SkippableFact]
    public async Task Link_to_an_asset_you_cannot_see_is_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var other = await SecondSiteAsync(o.Admin);
        var mine = await AssetAsync(o.Admin, o.Site, "Mine");
        var theirs = await AssetAsync(o.Admin, other, "Theirs");
        var limited = await UserAsync(fx, o.Admin, "Administrator", [o.Site]);

        Assert.Equal(HttpStatusCode.NotFound, (await LinkAsync(limited.Client, mine, theirs, "Feeds")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await LinkAsync(limited.Client, theirs, mine, "Feeds")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await LinkAsync(limited.Client, mine, Guid.NewGuid(), "Feeds")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await limited.Client.GetAsync($"/api/assets/{theirs}/links")).StatusCode);
        Assert.Empty(Names(await LinksAsync(o.Admin, mine), "feeds"));
    }

    [SkippableFact]
    public async Task Stops_follow_feeds_and_drives()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var b = await AssetAsync(o.Admin, o.Site, "B");
        var c = await AssetAsync(o.Admin, o.Site, "C");
        var unrelated = await AssetAsync(o.Admin, o.Site, "Unrelated");
        await LinkOkAsync(o.Admin, a, b, "Feeds");
        await LinkOkAsync(o.Admin, b, c, "Drives");
        await LinkOkAsync(o.Admin, c, unrelated, "BacksUp"); // a backup link is not a path

        var la = await LinksAsync(o.Admin, a);
        Assert.Equal([("B", 1), ("C", 2)], Stops(la));
        Assert.Equal(2, la.GetProperty("stops")[0].GetProperty("consequence").GetInt32());
        Assert.Equal([("C", 1)], Stops(await LinksAsync(o.Admin, b)));
        Assert.Empty(Stops(await LinksAsync(o.Admin, c)));
    }

    [SkippableFact]
    public async Task A_backup_means_nothing_stops()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var b = await AssetAsync(o.Admin, o.Site, "B");
        var c = await AssetAsync(o.Admin, o.Site, "C");
        var d = await AssetAsync(o.Admin, o.Site, "D");
        await LinkOkAsync(o.Admin, a, b, "Feeds");
        await LinkOkAsync(o.Admin, b, c, "Drives");
        await LinkOkAsync(o.Admin, d, a, "BacksUp");

        var live = await LinksAsync(o.Admin, a);
        Assert.Empty(Stops(live));
        Assert.Equal(new[] { "D" }, Names(live, "backedUpBy"));
        Assert.Equal("Active", live.GetProperty("backedUpBy")[0].GetProperty("status").GetString());

        await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(x => x.Id == d).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, AssetStatus.Disposed)));
        var gone = await LinksAsync(o.Admin, a);
        Assert.Equal([("B", 1), ("C", 2)], Stops(gone));
        Assert.Equal("Disposed", gone.GetProperty("backedUpBy")[0].GetProperty("status").GetString());
    }

    [SkippableFact]
    public async Task A_cycle_terminates()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var b = await AssetAsync(o.Admin, o.Site, "B");
        await LinkOkAsync(o.Admin, a, b, "Feeds");
        await LinkOkAsync(o.Admin, b, a, "Feeds");

        Assert.Equal([("B", 1)], Stops(await LinksAsync(o.Admin, a))); // never itself
        Assert.Equal([("A", 1)], Stops(await LinksAsync(o.Admin, b)));
    }

    [SkippableFact]
    public async Task The_walk_stops_at_depth_10()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var chain = new List<Guid>();
        for (var i = 0; i < 13; i++) chain.Add(await AssetAsync(o.Admin, o.Site, $"N{i:00}"));
        for (var i = 0; i < 12; i++) await LinkOkAsync(o.Admin, chain[i], chain[i + 1], i % 2 == 0 ? "Feeds" : "Drives");

        var stops = Stops(await LinksAsync(o.Admin, chain[0]));
        Assert.Equal(10, stops.Length);
        Assert.Equal(("N10", 10), stops[^1]);
    }

    [SkippableFact]
    public async Task Site_limited_user_does_not_see_a_link_to_the_other_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var other = await SecondSiteAsync(o.Admin);
        var mine = await AssetAsync(o.Admin, o.Site, "Mine");
        var near = await AssetAsync(o.Admin, o.Site, "Near");
        var theirs = await AssetAsync(o.Admin, other, "Theirs");
        await LinkOkAsync(o.Admin, mine, near, "Feeds");
        await LinkOkAsync(o.Admin, mine, theirs, "Drives");
        await LinkOkAsync(o.Admin, theirs, near, "Feeds");
        var limited = await UserAsync(fx, o.Admin, "Administrator", [o.Site]);

        var all = await LinksAsync(o.Admin, mine);
        Assert.Equal(new[] { "Theirs" }, Names(all, "drives"));
        Assert.Equal([("Near", 1), ("Theirs", 1)], Stops(all));

        var seen = await LinksAsync(limited.Client, mine);
        Assert.Equal(new[] { "Near" }, Names(seen, "feeds"));
        Assert.Empty(Names(seen, "drives"));
        Assert.Equal([("Near", 1)], Stops(seen));
        Assert.Empty(Names(await LinksAsync(limited.Client, near), "fedBy").Except(["Mine"]));
        Assert.DoesNotContain("Theirs", Names(await LinksAsync(limited.Client, near), "fedBy"));
    }

    [SkippableFact]
    public async Task Delete_soft_deletes_and_records_history()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var b = await AssetAsync(o.Admin, o.Site, "B");
        var link = await LinkOkAsync(o.Admin, a, b, "Feeds");

        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/asset-links/{link}")).StatusCode);
        Assert.Empty(Names(await LinksAsync(o.Admin, a), "feeds"));
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.DeleteAsync($"/api/asset-links/{link}")).StatusCode);

        var row = await DbAsync(fx, db => db.AssetLinks.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == link));
        Assert.True(row.IsDeleted);
        var actions = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(e => e.EntityType == "AssetLink" && e.EntityId == link).Select(e => e.Action).ToListAsync());
        Assert.Contains("Created", actions);
        Assert.Contains("Deleted", actions);

        await LinkOkAsync(o.Admin, a, b, "Feeds"); // the same link can be made again
    }

    [SkippableFact]
    public async Task Viewing_needs_assets_view_and_changing_needs_assets_edit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var b = await AssetAsync(o.Admin, o.Site, "B");
        var link = await LinkOkAsync(o.Admin, a, b, "Feeds");
        var viewer = await UserAsync(fx, o.Admin, "Viewer");

        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync($"/api/assets/{a}/links")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await LinkAsync(viewer.Client, b, a, "Feeds")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.DeleteAsync($"/api/asset-links/{link}")).StatusCode);
    }

    [SkippableFact]
    public async Task A_deleted_backup_no_longer_backs_up()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var b = await AssetAsync(o.Admin, o.Site, "B");
        var c = await AssetAsync(o.Admin, o.Site, "C");
        var d = await AssetAsync(o.Admin, o.Site, "D");
        await LinkOkAsync(o.Admin, a, b, "Feeds");
        await LinkOkAsync(o.Admin, b, c, "Drives");
        await LinkOkAsync(o.Admin, d, a, "BacksUp");
        Assert.Empty(Stops(await LinksAsync(o.Admin, a)));

        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/assets/{d}")).StatusCode);
        var after = await LinksAsync(o.Admin, a);
        Assert.Equal([("B", 1), ("C", 2)], Stops(after));
        Assert.Empty(Names(after, "backedUpBy"));
    }

    [SkippableFact]
    public async Task A_deleted_asset_is_not_in_what_stops()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var x = await AssetAsync(o.Admin, o.Site, "X");
        var b = await AssetAsync(o.Admin, o.Site, "B");
        var c = await AssetAsync(o.Admin, o.Site, "C");
        await LinkOkAsync(o.Admin, a, x, "Feeds");
        await LinkOkAsync(o.Admin, a, b, "Feeds");
        await LinkOkAsync(o.Admin, x, c, "Drives");
        Assert.Equal([("B", 1), ("X", 1), ("C", 2)], Stops(await LinksAsync(o.Admin, a)));

        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/assets/{x}")).StatusCode);
        var after = await LinksAsync(o.Admin, a);
        Assert.Equal([("B", 1)], Stops(after));
        Assert.Equal(new[] { "B" }, Names(after, "feeds"));
    }

    [SkippableFact]
    public async Task Links_to_deleted_assets_do_not_count_toward_the_50()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site, "A");
        var others = new List<Guid>();
        for (var i = 0; i < 50; i++) { var x = await AssetAsync(o.Admin, o.Site, $"X{i}"); others.Add(x); await LinkOkAsync(o.Admin, a, x, "Feeds"); }
        var extra = await AssetAsync(o.Admin, o.Site, "Extra");
        Assert.Contains(LimitMessage, await Bad(await LinkAsync(o.Admin, a, extra, "Feeds")));

        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/assets/{others[0]}")).StatusCode);
        await LinkOkAsync(o.Admin, a, extra, "Feeds");
    }
}
