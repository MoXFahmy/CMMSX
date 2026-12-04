using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>0.36.0: the bulletin board, short posts for everyone, one site or some roles, shown while they run and managed with "bulletin.manage".</summary>
public class BulletinTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static object Post(string title, string body = "Hello", Guid? site = null, Guid[]? roles = null, DateTimeOffset? starts = null, DateTimeOffset? ends = null, bool pinned = false) =>
        new { title, body, siteId = site, roleIds = roles ?? [], startsAt = starts, endsAt = ends, pinned };

    private static async Task<Guid> PostAsync(HttpClient c, object body) => Id(await Ok(await c.PostAsJsonAsync("/api/bulletin", body)));
    private static async Task<List<string>> TitlesAsync(HttpClient c) => (await Ok(await c.GetAsync("/api/bulletin"))).EnumerateArray().Select(p => p.GetProperty("title").GetString()!).ToList();
    private static async Task<Guid> SiteAsync(HttpClient admin, string code) => Id(await Ok(await admin.PostAsJsonAsync("/api/sites", new { code, name = $"Site {code}", isActive = true })));

    [SkippableFact]
    public async Task Active_posts_only_started_not_ended()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        await PostAsync(org.Admin, Post("Running"));
        await PostAsync(org.Admin, Post("Running until tomorrow", starts: now.AddDays(-1), ends: now.AddDays(1)));
        await PostAsync(org.Admin, Post("Ended", starts: now.AddDays(-3), ends: now.AddDays(-1)));
        await PostAsync(org.Admin, Post("Starts tomorrow", starts: now.AddDays(1)));
        Assert.Equal(["Running", "Running until tomorrow"], (await TitlesAsync(org.Admin)).Order().ToArray());

        // The manager's own list keeps the expired and the coming ones.
        var all = await Ok(await org.Admin.GetAsync("/api/bulletin/all"));
        Assert.Equal(4, all.GetProperty("total").GetInt32());
        Assert.Equal(4, all.GetProperty("items").GetArrayLength());
    }

    [SkippableFact]
    public async Task Site_post_hidden_from_other_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var second = await SiteAsync(org.Admin, "S2");
        await PostAsync(org.Admin, Post("For everyone"));
        await PostAsync(org.Admin, Post("First site", site: org.Site));
        await PostAsync(org.Admin, Post("Second site", site: second));
        var atFirst = await UserAsync(fx, org.Admin, "Viewer", [org.Site]);
        var atSecond = await UserAsync(fx, org.Admin, "Viewer", [second]);
        var everywhere = await UserAsync(fx, org.Admin, "Viewer");

        Assert.Equal(["First site", "For everyone"], (await TitlesAsync(atFirst.Client)).Order().ToArray());
        Assert.Equal(["For everyone", "Second site"], (await TitlesAsync(atSecond.Client)).Order().ToArray());
        Assert.Equal(["First site", "For everyone", "Second site"], (await TitlesAsync(everywhere.Client)).Order().ToArray());

        var posts = (await Ok(await org.Admin.GetAsync("/api/bulletin"))).EnumerateArray().ToList();
        Assert.Equal("Site S2", posts.Single(p => p.GetProperty("title").GetString() == "Second site").GetProperty("siteName").GetString());
        Assert.Equal(JsonValueKind.Null, posts.Single(p => p.GetProperty("title").GetString() == "For everyone").GetProperty("siteName").ValueKind);
    }

    [SkippableFact]
    public async Task Role_limited_post_shown_only_to_those_roles()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var managerRole = await RoleAsync(org.Admin, "Maintenance Manager");
        await PostAsync(org.Admin, Post("Everyone"));
        await PostAsync(org.Admin, Post("Viewers", roles: [viewerRole]));
        await PostAsync(org.Admin, Post("Viewers and managers", roles: [viewerRole, managerRole]));
        await PostAsync(org.Admin, Post("Managers", roles: [managerRole]));
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");

        Assert.Equal(["Everyone", "Viewers", "Viewers and managers"], (await TitlesAsync(viewer.Client)).Order().ToArray());
        Assert.Equal(["Everyone", "Managers", "Viewers and managers"], (await TitlesAsync(manager.Client)).Order().ToArray());
        Assert.Equal(["Everyone"], await TitlesAsync(org.Admin)); // the administrator holds neither role

        // An unknown role is refused; one that is gone later does not stop an edit of the post.
        Assert.Contains("roleIds", await Bad(await org.Admin.PostAsJsonAsync("/api/bulletin", Post("Odd", roles: [Guid.NewGuid()]))));
        var gone = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Short lived", description = "", permissions = new[] { "dashboard.view" } })));
        var withGone = await PostAsync(org.Admin, Post("Soon orphaned", roles: [viewerRole, gone]));
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/roles/{gone}")).StatusCode);
        await Ok(await org.Admin.PutAsJsonAsync($"/api/bulletin/{withGone}", Post("Soon orphaned, edited", roles: [viewerRole, gone])));
        Assert.Contains("Soon orphaned, edited", await TitlesAsync(viewer.Client));
    }

    [SkippableFact]
    public async Task Pinned_first_then_newest()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        await PostAsync(org.Admin, Post("Old", starts: now.AddDays(-5)));
        await PostAsync(org.Admin, Post("Old pinned", starts: now.AddDays(-4), pinned: true));
        await PostAsync(org.Admin, Post("Newer", starts: now.AddDays(-1)));
        await PostAsync(org.Admin, Post("Newer pinned", starts: now.AddDays(-2), pinned: true));
        Assert.Equal(["Newer pinned", "Old pinned", "Newer", "Old"], await TitlesAsync(org.Admin));
    }

    [SkippableFact]
    public async Task Board_shows_at_most_twenty()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 22; i++) await PostAsync(org.Admin, Post($"Post {i:00}", starts: now.AddMinutes(-i)));
        var titles = await TitlesAsync(org.Admin);
        Assert.Equal(20, titles.Count);
        Assert.Equal("Post 00", titles[0]);
        var page = await Ok(await org.Admin.GetAsync("/api/bulletin/all?page=2&pageSize=20"));
        Assert.Equal(22, page.GetProperty("total").GetInt32());
        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
    }

    [SkippableFact]
    public async Task Site_limited_manager_cannot_post_for_everyone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var second = await SiteAsync(org.Admin, "S2");
        var limited = await UserAsync(fx, org.Admin, "Maintenance Manager", [org.Site]);

        Assert.Contains("siteId", await Bad(await limited.Client.PostAsJsonAsync("/api/bulletin", Post("For all"))));
        Assert.Contains("siteId", await Bad(await limited.Client.PostAsJsonAsync("/api/bulletin", Post("Elsewhere", site: second))));
        var own = await PostAsync(limited.Client, Post("Mine", site: org.Site));
        // Changing it to "everyone" or to a site they can't see is refused too.
        Assert.Contains("siteId", await Bad(await limited.Client.PutAsJsonAsync($"/api/bulletin/{own}", Post("Mine", site: null))));
        Assert.Contains("siteId", await Bad(await limited.Client.PutAsJsonAsync($"/api/bulletin/{own}", Post("Mine", site: second))));
        // A manager who sees every site may post for everyone, and the poster's name is shown.
        await PostAsync(org.Admin, Post("For all"));
        var shown = (await Ok(await limited.Client.GetAsync("/api/bulletin"))).EnumerateArray().ToList();
        Assert.Equal(["For all", "Mine"], shown.Select(p => p.GetProperty("title").GetString()!).Order().ToArray());
        Assert.Equal("Maintenance Manager", shown.Single(p => p.GetProperty("title").GetString() == "Mine").GetProperty("createdByName").GetString());
    }

    [SkippableFact]
    public async Task Site_limited_manager_cannot_edit_other_site_post()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var second = await SiteAsync(org.Admin, "S2");
        var limited = await UserAsync(fx, org.Admin, "Maintenance Manager", [org.Site]);
        var everyone = await PostAsync(org.Admin, Post("For all"));
        var elsewhere = await PostAsync(org.Admin, Post("Second site", site: second));
        var here = await PostAsync(org.Admin, Post("First site", site: org.Site));

        // A post for everyone, or for a site they can't see, is not theirs to change: they can't even see the second.
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.Client.PutAsJsonAsync($"/api/bulletin/{everyone}", Post("Changed", site: org.Site))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.Client.DeleteAsync($"/api/bulletin/{everyone}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await limited.Client.PutAsJsonAsync($"/api/bulletin/{elsewhere}", Post("Changed", site: org.Site))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await limited.Client.DeleteAsync($"/api/bulletin/{elsewhere}")).StatusCode);
        // Their own site's is.
        Assert.Equal(HttpStatusCode.OK, (await limited.Client.PutAsJsonAsync($"/api/bulletin/{here}", Post("First site, edited", site: org.Site))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await limited.Client.DeleteAsync($"/api/bulletin/{here}")).StatusCode);

        // Untouched, and the list of all posts follows the same limits.
        Assert.Equal(["For all", "Second site"], (await TitlesAsync(org.Admin)).Order().ToArray());
        var all = (await Ok(await limited.Client.GetAsync("/api/bulletin/all"))).GetProperty("items").EnumerateArray().Select(p => p.GetProperty("title").GetString()!).ToList();
        Assert.Equal(["For all"], all);
    }

    [SkippableFact]
    public async Task Ends_before_starts_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        Assert.Contains("endsAt", await Bad(await org.Admin.PostAsJsonAsync("/api/bulletin", Post("Backwards", starts: now.AddDays(2), ends: now.AddDays(1)))));
        Assert.Contains("endsAt", await Bad(await org.Admin.PostAsJsonAsync("/api/bulletin", Post("Same time", starts: now, ends: now))));
        // With no start the post starts now: an end in the past is before it.
        Assert.Contains("endsAt", await Bad(await org.Admin.PostAsJsonAsync("/api/bulletin", Post("Already over", ends: now.AddDays(-1)))));
        var id = await PostAsync(org.Admin, Post("Fine", starts: now, ends: now.AddDays(1)));
        Assert.Contains("endsAt", await Bad(await org.Admin.PutAsJsonAsync($"/api/bulletin/{id}", Post("Fine", starts: now, ends: now.AddHours(-1)))));
    }

    [SkippableFact]
    public async Task Body_over_2000_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Contains("body", await Bad(await org.Admin.PostAsJsonAsync("/api/bulletin", Post("Long", new string('x', 2001)))));
        Assert.Contains("body", await Bad(await org.Admin.PostAsJsonAsync("/api/bulletin", Post("Empty", "   "))));
        Assert.Contains("title", await Bad(await org.Admin.PostAsJsonAsync("/api/bulletin", Post(new string('t', 121)))));
        Assert.Contains("title", await Bad(await org.Admin.PostAsJsonAsync("/api/bulletin", Post(" "))));
        // The limits themselves are allowed, and the lines are kept.
        var id = await PostAsync(org.Admin, Post(new string('t', 120), new string('x', 1980) + "\nline two\nthree"));
        Assert.Contains("\nline two\n", (await Ok(await org.Admin.GetAsync("/api/bulletin/all"))).GetProperty("items").EnumerateArray().Single(p => Id(p) == id).GetProperty("body").GetString());
    }

    [SkippableFact]
    public async Task Needs_bulletin_manage_to_post()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var id = await PostAsync(org.Admin, Post("Notice"));
        var viewer = await UserAsync(fx, org.Admin, "Viewer");

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsJsonAsync("/api/bulletin", Post("Mine"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PutAsJsonAsync($"/api/bulletin/{id}", Post("Changed"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.DeleteAsync($"/api/bulletin/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync("/api/bulletin/all")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync("/api/bulletin/roles")).StatusCode);
        // Reading the board takes nothing but being signed in.
        Assert.Equal(["Notice"], await TitlesAsync(viewer.Client));
        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Client().GetAsync("/api/bulletin")).StatusCode);

        // A person with the permission and no other keeps their own posts on the board.
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Notice poster", description = "", permissions = new[] { "bulletin.manage" } }));
        var poster = await UserAsync(fx, org.Admin, "Notice poster");
        var mine = await PostAsync(poster.Client, Post("From the poster"));
        Assert.Equal(HttpStatusCode.NoContent, (await poster.Client.DeleteAsync($"/api/bulletin/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await poster.Client.DeleteAsync($"/api/bulletin/{mine}")).StatusCode);
        // The role picker for a poster who can't open the roles page.
        Assert.Contains("Viewer", (await Ok(await poster.Client.GetAsync("/api/bulletin/roles"))).EnumerateArray().Select(r => r.GetProperty("name").GetString()));
    }
}
