using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Dashboards;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>0.36.0: dashboards, boards of widgets kept under a name, shared with roles, each widget shown on the viewer's own permissions.</summary>
public class DashboardTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static object Body(string name, object[]? widgets = null, Guid[]? roles = null) => new { name, widgets = widgets ?? [Link("w1")], sharedRoleIds = roles ?? [] };

    private static object Link(string id = "link", string label = "Plant BI", string url = "https://bi.example.com/plant") => new { id, type = "link", width = "half", label, url };
    private static object Card(string card, string id = "card") => new { id, type = "card", width = "half", cardType = card };
    private static object Report(string key, string id = "report", string view = "table", object? choices = null) => new { id, type = "report", width = "full", reportKey = key, view, choices = choices ?? new { preset = "last30" } };

    private static async Task<Guid> SaveAsync(HttpClient c, object body) => Id(await Ok(await c.PostAsJsonAsync("/api/dashboards", body)));
    private static async Task<List<Guid>> ListedAsync(HttpClient c) => (await Ok(await c.GetAsync("/api/dashboards"))).EnumerateArray().Select(Id).ToList();
    private static async Task<Guid> NewRoleAsync(HttpClient admin, string name, params string[] permissions) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/roles", new { name, description = "", permissions })));
    private static async Task<JsonElement> GetAsync(HttpClient c, Guid id) => await Ok(await c.GetAsync($"/api/dashboards/{id}"));
    private static string[] Types(JsonElement d) => d.GetProperty("widgets").EnumerateArray().Select(w => w.GetProperty("type").GetString()!).ToArray();

    [SkippableFact]
    public async Task A_deleted_role_does_not_block_saving_again()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var gone = await NewRoleAsync(org.Admin, "Soon gone", "dashboard.view");
        var kept = await NewRoleAsync(org.Admin, "Stays", "dashboard.view");
        var id = await SaveAsync(org.Admin, Body("Shared twice", roles: [gone, kept]));
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/roles/{gone}")).StatusCode);

        // The board as the page got it still lists the deleted role; sending it back as it is saves, and the role is gone.
        var got = await GetAsync(org.Admin, id);
        var listed = got.GetProperty("sharedRoleIds").EnumerateArray().Select(r => r.GetGuid()).ToArray();
        Assert.Contains(gone, listed);
        var back = new { name = "Shared twice, renamed", widgets = got.GetProperty("widgets").EnumerateArray().Select(w => JsonSerializer.Deserialize<JsonElement>(w.GetRawText())).ToArray(), sharedRoleIds = listed };
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.PutAsJsonAsync($"/api/dashboards/{id}", back)).StatusCode);
        var after = await GetAsync(org.Admin, id);
        Assert.Equal("Shared twice, renamed", after.GetProperty("name").GetString());
        Assert.Equal([kept], after.GetProperty("sharedRoleIds").EnumerateArray().Select(r => r.GetGuid()).ToArray());

        // A role that never existed is still refused, and so is the deleted one once it is off the row.
        Assert.Contains("Choose roles from the list.", await Bad(await org.Admin.PutAsJsonAsync($"/api/dashboards/{id}", Body("Shared twice", roles: [kept, Guid.NewGuid()]))));
        Assert.Contains("Choose roles from the list.", await Bad(await org.Admin.PutAsJsonAsync($"/api/dashboards/{id}", Body("Shared twice", roles: [kept, gone]))));
    }

    [SkippableFact]
    public async Task Manager_builds_and_shares()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var savedReport = Id(await Ok(await manager.Client.PostAsJsonAsync("/api/saved-reports", new { name = "Monthly", reportKey = "wo-throughput", choices = new { preset = "last30" }, sharedRoleIds = Array.Empty<Guid>() })));

        var columns = (await Ok(await manager.Client.GetAsync("/api/reports/wo-throughput?preset=last30"))).GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()!).ToList();
        var widgets = new object[]
        {
            Card("late-work"),
            new { id = "r1", type = "report", title = "  Throughput  ", width = "full", reportKey = "wo-throughput", view = "chart", choices = new { preset = "last30" }, columns = new[] { "nope", columns[1], columns[0] } },
            new { id = "s1", type = "saved-report", width = "half", savedReportId = savedReport, view = "summary" },
            new { id = "k1", type = "kpi-trend", width = "full", kpiKeys = new[] { "wo-raised", "wo-completed", "wo-raised" }, months = 6, siteId = org.Site },
            new { id = "q1", type = "queue", width = "half", query = "view=overdue" },
            Link("l1"),
            new { id = "b1", type = "bulletin", width = "full" },
        };
        var id = await SaveAsync(manager.Client, Body("Plant board", widgets, [viewerRole]));

        var d = await GetAsync(manager.Client, id);
        Assert.Equal("Plant board", d.GetProperty("name").GetString());
        Assert.Equal(manager.Id, d.GetProperty("ownerUserId").GetGuid());
        Assert.True(d.GetProperty("mine").GetBoolean());
        Assert.True(d.GetProperty("canEdit").GetBoolean());
        Assert.Equal(viewerRole, d.GetProperty("sharedRoleIds")[0].GetGuid());
        Assert.Equal(["card", "report", "saved-report", "kpi-trend", "queue", "link", "bulletin"], Types(d));
        Assert.All(d.GetProperty("widgets").EnumerateArray(), w => Assert.True(w.GetProperty("available").GetBoolean()));
        var w = d.GetProperty("widgets").EnumerateArray().ToArray();
        Assert.Equal("late-work", w[0].GetProperty("cardType").GetString());
        Assert.Equal("Throughput", w[1].GetProperty("title").GetString());
        Assert.Equal("last30", w[1].GetProperty("choices").GetProperty("preset").GetString());
        // Unknown columns are dropped, the rest keep their order.
        Assert.Equal([columns[1], columns[0]], w[1].GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToArray());
        Assert.Equal(savedReport, w[2].GetProperty("savedReportId").GetGuid());
        Assert.Equal(["wo-raised", "wo-completed"], w[3].GetProperty("kpiKeys").EnumerateArray().Select(k => k.GetString()).ToArray());
        Assert.Equal(6, w[3].GetProperty("months").GetInt32());
        Assert.Equal("view=overdue", w[4].GetProperty("query").GetString());
        Assert.Equal("https://bi.example.com/plant", w[5].GetProperty("url").GetString());
        Assert.Equal("half", w[0].GetProperty("width").GetString());
        Assert.Equal("full", w[1].GetProperty("width").GetString());

        // The list tells who owns it and how many widgets it has, without the widgets.
        var listed = (await Ok(await manager.Client.GetAsync("/api/dashboards"))).EnumerateArray().Single();
        Assert.Equal(7, listed.GetProperty("widgetCount").GetInt32());
        Assert.Equal(manager.Id, listed.GetProperty("ownerUserId").GetGuid());
        Assert.False(listed.TryGetProperty("widgets", out _));

        // Renaming and replacing the widgets, and the roles it is shared with.
        await Ok(await manager.Client.PutAsJsonAsync($"/api/dashboards/{id}", Body("Plant board 2", [Link("only")], [])));
        d = await GetAsync(manager.Client, id);
        Assert.Equal("Plant board 2", d.GetProperty("name").GetString());
        Assert.Equal(["link"], Types(d));
        Assert.Empty(d.GetProperty("sharedRoleIds").EnumerateArray());
    }

    [SkippableFact]
    public async Task Viewer_in_role_sees_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var shared = await SaveAsync(org.Admin, Body("For viewers", [Card("late-work"), Report("wo-throughput"), Link()], [viewerRole]));
        var mine = await SaveAsync(org.Admin, Body("Only mine"));
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var tech = await UserAsync(fx, org.Admin, "Technician");

        Assert.Equal([shared], await ListedAsync(viewer.Client));
        var d = await GetAsync(viewer.Client, shared);
        Assert.False(d.GetProperty("mine").GetBoolean());
        Assert.False(d.GetProperty("canEdit").GetBoolean());
        Assert.All(d.GetProperty("widgets").EnumerateArray(), w => Assert.True(w.GetProperty("available").GetBoolean()));
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.Client.GetAsync($"/api/dashboards/{mine}")).StatusCode);

        // A person in another role sees nothing of it.
        Assert.Empty(await ListedAsync(tech.Client));
        Assert.Equal(HttpStatusCode.NotFound, (await tech.Client.GetAsync($"/api/dashboards/{shared}")).StatusCode);

        // Looking is not changing: a viewer has no "dashboards.manage".
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PutAsJsonAsync($"/api/dashboards/{shared}", Body("Mine now", [Link()], [viewerRole]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsJsonAsync("/api/dashboards", Body("New"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.DeleteAsync($"/api/dashboards/{shared}")).StatusCode);

        // Unshared, it is gone from their list; deleted, from everyone's.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/dashboards/{shared}", Body("For viewers", [Link()], [])));
        Assert.Empty(await ListedAsync(viewer.Client));
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/dashboards/{shared}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.GetAsync($"/api/dashboards/{shared}")).StatusCode);
    }

    [SkippableFact]
    public async Task Seventeen_widgets_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        object[] Links(int n) => Enumerable.Range(1, n).Select(i => Link($"l{i}")).ToArray();
        Assert.Contains("16", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Too many", Links(17)))));
        var ok = await SaveAsync(org.Admin, Body("Sixteen", Links(16)));
        Assert.Equal(16, (await GetAsync(org.Admin, ok)).GetProperty("widgets").GetArrayLength());
        Assert.Contains("16", await Bad(await org.Admin.PutAsJsonAsync($"/api/dashboards/{ok}", Body("Sixteen", Links(17)))));
        // An id that repeats or is odd is replaced, not refused.
        var odd = await SaveAsync(org.Admin, Body("Odd ids", [Link("a"), Link("a"), Link("bad id!"), Link("")]));
        var ids = (await GetAsync(org.Admin, odd)).GetProperty("widgets").EnumerateArray().Select(w => w.GetProperty("id").GetString()).ToList();
        Assert.Equal(4, ids.Distinct().Count());
        Assert.Equal("a", ids[0]);
    }

    [SkippableFact]
    public async Task Shortcuts_card_refused_in_widget()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Contains("Widget 2: choose a card from the list.", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Tiles", [Link(), Card("shortcuts")]))));
        // The dashboard card would need an id and show a dashboard inside a dashboard.
        Assert.Contains("choose a card from the list", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Nested", [Card("dashboard")]))));
        Assert.Contains("choose a card from the list", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Nothing", [Card("charts")]))));
        Assert.Contains("choose a card from the list", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Missing", [new { id = "c", type = "card", width = "half" }]))));
        // Every other card is fine.
        foreach (var card in new[] { "work-summary", "my-approvals", "quick-request", "location-tree", "bulletin" })
            await SaveAsync(org.Admin, Body($"Card {card}", [Card(card)]));
    }

    [SkippableFact]
    public async Task Link_must_be_https()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        foreach (var bad in new[] { "http://bi.example.com", "javascript:alert(1)", "//bi.example.com", "bi.example.com", "ftp://bi.example.com", "https://", "https://user:pw@bi.example.com", "https://bi.example.com/a b",
            "https://bi.example.com/" + new string('a', 500), "", "  " })
            Assert.Contains("secure web address", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Bad link", [Link(url: bad)]))));
        Assert.Contains("give the link a label", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("No label", [Link(label: " ")]))));
        Assert.Contains("give the link a label", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Long label", [Link(label: new string('x', 61))]))));
        // 500 characters exactly is fine, and so is a path with a query.
        var id = await SaveAsync(org.Admin, Body("Good links", [Link("a", url: "https://bi.example.com/" + new string('a', 500 - 23)), Link("b", url: "HTTPS://bi.example.com/dash?id=3&x=1#top")]));
        Assert.Equal(2, (await GetAsync(org.Admin, id)).GetProperty("widgets").GetArrayLength());
    }

    [SkippableFact]
    public async Task Queue_query_is_cleaned_to_known_params()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        async Task<string?> Stored(string? query)
        {
            var id = await SaveAsync(org.Admin, Body("Queue", [new { id = "q", type = "queue", width = "half", query }]));
            var q = (await GetAsync(org.Admin, id)).GetProperty("widgets")[0].GetProperty("query");
            return q.ValueKind == JsonValueKind.Null ? null : q.GetString();
        }
        var site = org.Site;
        Assert.Equal($"view=overdue&siteId={site}&tab=all", await Stored($"?evil=1&view=overdue&page=3&pageSize=500&siteId={site}&tab=all&view=mine&limit=9"));
        // A value the list doesn't take, an empty one and a long one are dropped.
        Assert.Equal("priority=High", await Stored("view=sideways&tab=&priority=High&search=" + new string('x', 101) + "&dir=up"));
        Assert.Equal("search=pump%20room%20%26%20co", await Stored("search=pump+room+%26+co"));
        Assert.Null(await Stored("page=2&pageSize=5&x=y"));
        Assert.Null(await Stored(null));
        Assert.Null(await Stored(""));
        Assert.Equal("view=mine&sort=dueSoonest&dir=asc", await Stored("view=mine&sort=dueSoonest&dir=asc"));
        Assert.Equal("view=overdue", QueueQuery.Clean("view=overdue&view=mine&"));
    }

    [SkippableFact]
    public async Task Report_widget_for_unseen_report_refused_on_save()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await NewRoleAsync(org.Admin, "Board maker", "dashboard.view", "dashboards.manage", "reports.view", "assets.view");
        var maker = await UserAsync(fx, org.Admin, "Board maker");

        // A report one may not see (stock needs inventory), a card, a KPI and a list one may not use: refused with the reason.
        var r = await maker.Client.PostAsJsonAsync("/api/dashboards", Body("Stock", [Report("stock-valuation", choices: new { })]));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Contains("Widget 1: you can't use that report.", await r.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.Client.PostAsJsonAsync("/api/dashboards", Body("Card", [Card("low-stock")]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.Client.PostAsJsonAsync("/api/dashboards", Body("Queue", [new { id = "q", type = "queue", width = "half" }]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.Client.PostAsJsonAsync("/api/dashboards", Body("Kpi", [new { id = "k", type = "kpi-trend", width = "half", kpiKeys = new[] { "wo-raised" }, months = 6 }]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.Client.PutAsJsonAsync($"/api/dashboards/{await SaveAsync(maker.Client, Body("Fine"))}", Body("Fine", [Report("stock-valuation", choices: new { })]))).StatusCode);
        Assert.Empty((await ListedAsync(maker.Client)).Skip(1));

        // A report one may see is fine; so is a saved report one can open, and one that isn't theirs or doesn't exist is refused the same way.
        await SaveAsync(maker.Client, Body("Assets", [Report("assets-by-category", choices: new { })]));
        var others = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/saved-reports", new { name = "Private", reportKey = "wo-throughput", choices = new { preset = "last30" }, sharedRoleIds = Array.Empty<Guid>() })));
        foreach (var missing in new[] { others, Guid.NewGuid() })
            Assert.Contains("choose a saved report you can open", await Bad(await maker.Client.PostAsJsonAsync("/api/dashboards", Body("Saved", [new { id = "s", type = "saved-report", width = "half", savedReportId = missing, view = "table" }]))));
    }

    [SkippableFact]
    public async Task Widgets_are_checked_for_their_settings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        async Task Refused(object widget, string message) => Assert.Contains(message, await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Checks", [widget]))));
        await Refused(new { id = "x", type = "gauge", width = "half" }, "Widget 1: choose a widget type from the list.");
        await Refused(new { id = "x", type = "link", width = "wide", label = "A", url = "https://a.example.com" }, "Widget 1: choose half or full width.");
        await Refused(new { id = "x", type = "bulletin", width = "half", title = new string('t', 61) }, "Widget 1: keep the title to 60 characters.");
        await Refused(Report("no-such-report"), "Widget 1: choose a report from the list.");
        await Refused(Report("wo-throughput", view: "pie"), "Widget 1: choose how to show the report.");
        await Refused(Report("wo-throughput", choices: new { preset = "nonsense" }), "");
        await Refused(Report("asset-work-history"), ""); // a report that needs an asset can't be placed without one
        await Refused(new { id = "x", type = "kpi-trend", width = "half", kpiKeys = Array.Empty<string>(), months = 6 }, "Choose from 1 to 10 KPIs.");
        await Refused(new { id = "x", type = "kpi-trend", width = "half", kpiKeys = new[] { "nope" }, months = 6 }, "Choose KPIs from the list.");
        await Refused(new { id = "x", type = "kpi-trend", width = "half", kpiKeys = new[] { "wo-raised" }, months = 2 }, "Choose from 3 to 24 months.");
        await Refused(new { id = "x", type = "kpi-trend", width = "half", kpiKeys = new[] { "wo-raised" }, months = 25 }, "Choose from 3 to 24 months.");
        await Refused(new { id = "x", type = "kpi-trend", width = "half", kpiKeys = KpiCatalog.All.Select(k => k.Key).Append("wo-raised").Concat(["x1"]).ToArray(), months = 6 }, "Choose from 1 to 10 KPIs.");
        await Refused(new { id = "x", type = "kpi-trend", width = "half", kpiKeys = new[] { "wo-raised" }, months = 6, siteId = Guid.NewGuid() }, "Widget 1: choose a site from the list.");
        await Refused(new { id = "x", type = "saved-report", width = "half", view = "table" }, "choose a saved report you can open");
        // Months left out means a year; and a name and sharing are checked as well.
        var id = await SaveAsync(org.Admin, Body("Defaults", [new { id = "k", type = "kpi-trend", width = "half", kpiKeys = KpiCatalog.All.Select(k => k.Key).ToArray() }]));
        Assert.Equal(12, (await GetAsync(org.Admin, id)).GetProperty("widgets")[0].GetProperty("months").GetInt32());
        Assert.Contains("Give the dashboard a name.", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body(" "))));
        Assert.Contains("80", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body(new string('x', 81)))));
        Assert.Contains("Choose roles from the list.", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("Nobody", roles: [Guid.NewGuid()]))));
        // No widgets is a board still to be filled.
        await SaveAsync(org.Admin, Body("Empty", []));
    }

    [SkippableFact]
    public async Task Viewer_without_report_permission_gets_unavailable_widget()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician"); // dashboard and work orders, no reports, no purchasing, no stock valuation
        var role = await RoleAsync(org.Admin, "Technician");
        var privateSaved = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/saved-reports", new { name = "Admin only", reportKey = "wo-throughput", choices = new { preset = "last30" }, sharedRoleIds = Array.Empty<Guid>() })));
        var id = await SaveAsync(org.Admin, Body("Mixed", new object[]
        {
            Link("l1"), Report("stock-valuation", "r1", choices: new { }), Card("late-work", "c1"), Card("my-approvals", "c2"),
            new { id = "s1", type = "saved-report", width = "half", savedReportId = privateSaved, view = "table" },
            new { id = "k1", type = "kpi-trend", width = "half", kpiKeys = new[] { "maintenance-cost" }, months = 6 },
            new { id = "q1", type = "queue", width = "full", query = "view=mine" },
            new { id = "b1", type = "bulletin", width = "half" },
        }, [role]));

        var widgets = (await GetAsync(tech.Client, id)).GetProperty("widgets").EnumerateArray().ToDictionary(w => w.GetProperty("id").GetString()!);
        Assert.Equal(8, widgets.Count);
        foreach (var open in new[] { "l1", "c1", "q1", "b1" }) Assert.True(widgets[open].GetProperty("available").GetBoolean(), open);
        foreach (var closed in new[] { "r1", "c2", "s1", "k1" })
        {
            var w = widgets[closed];
            Assert.False(w.GetProperty("available").GetBoolean(), closed);
            // Only its place and size are left: no title or settings to leak.
            foreach (var setting in new[] { "title", "reportKey", "choices", "columns", "view", "savedReportId", "kpiKeys", "months", "siteId", "query", "label", "url", "cardType" })
                Assert.Equal(JsonValueKind.Null, w.GetProperty(setting).ValueKind);
        }
        Assert.Equal("full", widgets["r1"].GetProperty("width").GetString());
        Assert.Equal("report", widgets["r1"].GetProperty("type").GetString());
        Assert.Equal("https://bi.example.com/plant", widgets["l1"].GetProperty("url").GetString());
        // The owner still sees every one.
        Assert.All((await GetAsync(org.Admin, id)).GetProperty("widgets").EnumerateArray(), w => Assert.True(w.GetProperty("available").GetBoolean()));
    }

    [SkippableFact]
    public async Task My_work_card_needs_a_technician_record()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var role = await RoleAsync(org.Admin, "Technician");
        var id = await SaveAsync(org.Admin, Body("My work", [Card("my-work")], [role]));
        Assert.False((await GetAsync(tech.Client, id)).GetProperty("widgets")[0].GetProperty("available").GetBoolean());
        await EmployeeAsync(org.Admin, "T1", userId: tech.Id);
        Assert.True((await GetAsync(tech.Client, id)).GetProperty("widgets")[0].GetProperty("available").GetBoolean());
    }

    [SkippableFact]
    public async Task Site_limited_manager_cannot_pick_another_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var siteB = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var limited = await UserAsync(fx, org.Admin, "Maintenance Manager", [org.Site]);
        object Kpi(Guid site) => new { id = "k", type = "kpi-trend", width = "half", kpiKeys = new[] { "wo-raised" }, months = 6, siteId = site };

        Assert.Contains("choose a site from the list", await Bad(await limited.Client.PostAsJsonAsync("/api/dashboards", Body("Other site", [Kpi(siteB)]))));
        await SaveAsync(limited.Client, Body("Own site", [Kpi(org.Site)]));
        // The administrator, who sees both, may.
        await SaveAsync(org.Admin, Body("Other site", [Kpi(siteB)]));
        // A report's own site choice is held to the same limit.
        Assert.Equal(HttpStatusCode.BadRequest, (await limited.Client.PostAsJsonAsync("/api/dashboards", Body("Report on other", [Report("assets-by-category", choices: new { siteId = siteB })]))).StatusCode);
        await SaveAsync(limited.Client, Body("Report on own", [Report("assets-by-category", choices: new { siteId = org.Site })]));
    }

    [SkippableFact]
    public async Task Copy_makes_an_owned_private_copy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var managerRole = await RoleAsync(org.Admin, "Maintenance Manager");
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        await NewRoleAsync(org.Admin, "Board maker", "dashboard.view", "dashboards.manage"); // may build, may not see reports
        var original = await SaveAsync(org.Admin, Body("Shared board", [Link("l1"), Report("wo-throughput", "r1"), Card("late-work", "c1")], [managerRole, viewerRole]));
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");

        var copy = await Ok(await manager.Client.PostAsync($"/api/dashboards/{original}/copy", null));
        Assert.Equal(0, copy.GetProperty("dropped").GetInt32());
        var made = await GetAsync(manager.Client, Id(copy));
        Assert.Equal("Shared board (copy)", made.GetProperty("name").GetString());
        Assert.Equal(manager.Id, made.GetProperty("ownerUserId").GetGuid());
        Assert.True(made.GetProperty("mine").GetBoolean());
        Assert.Empty(made.GetProperty("sharedRoleIds").EnumerateArray());
        Assert.Equal(["link", "report", "card"], Types(made));
        // Private: the people the original is shared with don't see the copy, and the original is untouched.
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        Assert.Equal([original], await ListedAsync(viewer.Client));
        Assert.Equal(2, (await GetAsync(org.Admin, original)).GetProperty("sharedRoleIds").GetArrayLength());
        // A copy can be changed by its owner, as any of theirs.
        await Ok(await manager.Client.PutAsJsonAsync($"/api/dashboards/{Id(copy)}", Body("Mine", [Link()], [])));

        // The ones copied from someone who may see more get only the widgets the copier may use.
        var maker = await UserAsync(fx, org.Admin, "Board maker");
        var role = await RoleAsync(org.Admin, "Board maker");
        await Ok(await org.Admin.PutAsJsonAsync($"/api/dashboards/{original}", Body("Shared board", [Link("l1"), Report("wo-throughput", "r1"), Card("late-work", "c1")], [managerRole, viewerRole, role])));
        var thin = await Ok(await maker.Client.PostAsync($"/api/dashboards/{original}/copy", null));
        Assert.Equal(2, thin.GetProperty("dropped").GetInt32());
        Assert.Equal(["link"], Types(await GetAsync(maker.Client, Id(thin))));

        // Not for a viewer (no "dashboards.manage"), not for someone it isn't shared with, and a very long name still fits.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsync($"/api/dashboards/{original}/copy", null)).StatusCode);
        var hidden = await SaveAsync(org.Admin, Body(new string('N', 80)));
        Assert.Equal(HttpStatusCode.NotFound, (await manager.Client.PostAsync($"/api/dashboards/{hidden}/copy", null)).StatusCode);
        var longCopy = await Ok(await org.Admin.PostAsync($"/api/dashboards/{hidden}/copy", null));
        var longName = (await GetAsync(org.Admin, Id(longCopy))).GetProperty("name").GetString()!;
        Assert.Equal(80, longName.Length);
        Assert.EndsWith(" (copy)", longName);
    }

    [SkippableFact]
    public async Task Only_owner_or_settings_manager_edits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var managerRole = await RoleAsync(org.Admin, "Maintenance Manager");
        var owner = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var other = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var id = await SaveAsync(owner.Client, Body("Owner's board", [Link()], [managerRole]));
        var privateOne = await SaveAsync(owner.Client, Body("Private board"));

        // Another manager may look but not change or remove it; one it isn't shared with can't tell it exists.
        Assert.Equal(HttpStatusCode.OK, (await other.Client.GetAsync($"/api/dashboards/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.PutAsJsonAsync($"/api/dashboards/{id}", Body("Taken", [Link()], [managerRole]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync($"/api/dashboards/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/dashboards/{privateOne}", Body("Taken"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"/api/dashboards/{privateOne}")).StatusCode);
        Assert.False((await GetAsync(other.Client, id)).GetProperty("canEdit").GetBoolean());
        Assert.Equal("Owner's board", (await GetAsync(owner.Client, id)).GetProperty("name").GetString());

        // The owner changes it; so does the one who manages settings (the administrator), who needn't have it shared.
        await Ok(await owner.Client.PutAsJsonAsync($"/api/dashboards/{id}", Body("Renamed", [Link()], [managerRole])));
        Assert.True((await GetAsync(owner.Client, id)).GetProperty("canEdit").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.PutAsJsonAsync($"/api/dashboards/{privateOne}", Body("Admin's edit"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/dashboards/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/dashboards/{privateOne}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PutAsJsonAsync($"/api/dashboards/{id}", Body("Gone"))).StatusCode);

        // Another organization's dashboard is not there at all.
        var elsewhere = await OrgAsync(fx, emailOn: false);
        var theirs = await SaveAsync(elsewhere.Admin, Body("Elsewhere"));
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.GetAsync($"/api/dashboards/{theirs}")).StatusCode);
    }

    [SkippableFact]
    public async Task Thirty_first_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, async db =>
        {
            for (var i = 0; i < 30; i++) db.Dashboards.Add(new Dashboard { TenantId = org.Tenant, Name = $"Board {i}", OwnerUserId = org.AdminId });
            await db.SaveChangesAsync();
            return 0;
        });
        Assert.Contains("30", await Bad(await org.Admin.PostAsJsonAsync("/api/dashboards", Body("One too many"))));
        var first = (await ListedAsync(org.Admin))[0];
        Assert.Contains("30", await Bad(await org.Admin.PostAsync($"/api/dashboards/{first}/copy", null)));
        // The limit is per owner: another person's own 30 are theirs.
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        await SaveAsync(manager.Client, Body("Fine"));
        // Deleting one makes room.
        await Ok(await org.Admin.DeleteAsync($"/api/dashboards/{first}"));
        await SaveAsync(org.Admin, Body("Now fine"));
    }

    [SkippableFact]
    public async Task Api_key_can_read_not_write()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var account = await ServiceAccountAsync(org.Admin, "BI", "Administrator");
        var key = KeyClient(fx, (await KeyAsync(org.Admin, account)).Key);
        var id = await SaveAsync(org.Admin, Body("Shared with BI", roles: [await RoleAsync(org.Admin, "Administrator")]));

        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsJsonAsync("/api/dashboards", Body("From a key"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PutAsJsonAsync($"/api/dashboards/{id}", Body("From a key"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.DeleteAsync($"/api/dashboards/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsync($"/api/dashboards/{id}/copy", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await key.GetAsync("/api/dashboards")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await key.GetAsync($"/api/dashboards/{id}")).StatusCode);
        Assert.Equal(["Shared with BI"], (await Ok(await org.Admin.GetAsync("/api/dashboards"))).EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToArray());
    }

    [SkippableFact]
    public async Task Widget_pinned_to_unseen_site_is_unavailable_and_dropped_from_copy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var siteB = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var limited = await UserAsync(fx, org.Admin, "Maintenance Manager", [org.Site]);
        var viewerRole = await RoleAsync(org.Admin, "Maintenance Manager");
        var widgets = new object[]
        {
            new { id = "k", type = "kpi-trend", width = "half", kpiKeys = new[] { "wo-raised" }, months = 6, siteId = siteB },
            Report("assets-by-category", "r", choices: new { siteId = siteB }),
            new { id = "k2", type = "kpi-trend", width = "half", kpiKeys = new[] { "wo-raised" }, months = 6, siteId = org.Site },
            Link("l"),
        };
        var id = await SaveAsync(org.Admin, Body("Both sites", widgets, [viewerRole]));

        var seen = (await GetAsync(limited.Client, id)).GetProperty("widgets").EnumerateArray().Select(w => w.GetProperty("available").GetBoolean()).ToArray();
        Assert.Equal([false, false, true, true], seen);
        // The administrator sees both sites, so every widget is available.
        Assert.All((await GetAsync(org.Admin, id)).GetProperty("widgets").EnumerateArray(), w => Assert.True(w.GetProperty("available").GetBoolean()));

        var copy = await Ok(await limited.Client.PostAsync($"/api/dashboards/{id}/copy", null));
        Assert.Equal(2, copy.GetProperty("dropped").GetInt32());
        var copyId = copy.GetProperty("id").GetGuid();
        var d = await GetAsync(limited.Client, copyId);
        Assert.Equal(["kpi-trend", "link"], Types(d));
        // The copy re-saves for the person who made it.
        await Ok(await limited.Client.PutAsJsonAsync($"/api/dashboards/{copyId}", new { name = "Own copy", widgets = d.GetProperty("widgets"), sharedRoleIds = Array.Empty<Guid>() }));
    }

    [SkippableFact]
    public async Task Shared_with_lists_only_what_a_role_holds_and_needs_user_management()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var techRole = await RoleAsync(org.Admin, "Technician");
        var forViewers = await SaveAsync(org.Admin, Body("For viewers", roles: [viewerRole]));
        var forBoth = await SaveAsync(org.Admin, Body("For both", roles: [viewerRole, techRole]));
        await SaveAsync(org.Admin, Body("For technicians", roles: [techRole]));
        await SaveAsync(org.Admin, Body("Only mine"));
        var elsewhere = await OrgAsync(fx, emailOn: false);
        await SaveAsync(elsewhere.Admin, Body("Another organization's", roles: [await RoleAsync(elsewhere.Admin, "Viewer")]));

        var listed = (await Ok(await org.Admin.GetAsync($"/api/dashboards/shared-with/{viewerRole}"))).EnumerateArray().ToList();
        Assert.Equal(["For both", "For viewers"], listed.Select(d => d.GetProperty("name").GetString()).ToList());
        Assert.Equal([forBoth, forViewers], listed.Select(Id).ToList());
        Assert.Empty((await Ok(await org.Admin.GetAsync($"/api/dashboards/shared-with/{Guid.NewGuid()}"))).EnumerateArray());

        // It is for the people who edit roles, as the role home save is, whether or not they could see the dashboards themselves.
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.Client.GetAsync($"/api/dashboards/shared-with/{viewerRole}")).StatusCode);
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync($"/api/dashboards/shared-with/{viewerRole}")).StatusCode);
    }

    [SkippableFact]
    public async Task Access_helper_says_who_may_open_one()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var shared = await SaveAsync(org.Admin, Body("Shared", roles: [viewerRole]));
        var mine = await SaveAsync(org.Admin, Body("Mine"));
        var viewer = await UserAsync(fx, org.Admin, "Viewer");

        async Task<T> InOrg<T>(Func<CmmsDbContext, Task<T>> work)
        {
            using var scope = fx.Factory!.Services.CreateScope();
            await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(org.Tenant));
            return await work(db);
        }
        Assert.True(await InOrg(db => DashboardAccess.CanSeeAsync(db, viewer.Id, shared)));
        Assert.False(await InOrg(db => DashboardAccess.CanSeeAsync(db, viewer.Id, mine)));
        Assert.True(await InOrg(db => DashboardAccess.CanSeeAsync(db, org.AdminId, mine)));
        Assert.False(await InOrg(db => DashboardAccess.CanSeeAsync(db, viewer.Id, Guid.NewGuid())));
        await org.Admin.DeleteAsync($"/api/dashboards/{shared}");
        Assert.False(await InOrg(db => DashboardAccess.CanSeeAsync(db, viewer.Id, shared)));
    }
}
