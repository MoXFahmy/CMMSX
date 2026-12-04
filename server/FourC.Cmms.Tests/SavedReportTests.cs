using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Core.Dashboards;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>0.36.0: a report with its choices saved under a name, kept to oneself or shared with roles, run with the viewer's own sites.</summary>
public class SavedReportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static object Body(string name, string key = "wo-throughput", object? choices = null, string[]? columns = null, Guid[]? roles = null) =>
        new { name, reportKey = key, choices = choices ?? new { preset = "last30" }, columns, sharedRoleIds = roles ?? [] };

    private static async Task<Guid> SaveAsync(HttpClient c, object body) => Id(await Ok(await c.PostAsJsonAsync("/api/saved-reports", body)));

    private static async Task<List<Guid>> ListedAsync(HttpClient c) => (await Ok(await c.GetAsync("/api/saved-reports"))).EnumerateArray().Select(Id).ToList();

    private static async Task<Guid> NewRoleAsync(HttpClient admin, string name, params string[] permissions) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/roles", new { name, description = "", permissions })));

    private static string Keys(JsonElement result, string what) => string.Join(",", result.GetProperty(what).EnumerateArray().Select(c => c.GetProperty("key").GetString()));

    private static async Task<Guid> AssetAsync(HttpClient c, Guid site, string name) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = site, status = "Active", criticality = "High", warrantyType = "None" })));

    [SkippableFact]
    public async Task Owner_saves_and_runs_with_preset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Leak", siteId = org.Site, locationId = org.Location, priority = "High", type = "Corrective" }));
        var id = await SaveAsync(org.Admin, Body("Monthly throughput"));

        var saved = await Ok(await org.Admin.GetAsync($"/api/saved-reports/{id}"));
        Assert.Equal("Monthly throughput", saved.GetProperty("name").GetString());
        Assert.Equal("wo-throughput", saved.GetProperty("reportKey").GetString());
        Assert.Equal("last30", saved.GetProperty("choices").GetProperty("preset").GetString());
        Assert.Equal(org.AdminId, saved.GetProperty("ownerUserId").GetGuid());

        // The run is the report for the saved choices: what the reports endpoint gives for the same preset.
        var run = await Ok(await org.Admin.GetAsync($"/api/saved-reports/{id}/run"));
        var direct = await Ok(await org.Admin.GetAsync("/api/reports/wo-throughput?preset=last30"));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(run.GetRawText()), JsonNode.Parse(direct.GetRawText())), "The saved report's run differs from the report.");
        Assert.True(run.GetProperty("rows").GetArrayLength() > 0);
    }

    [SkippableFact]
    public async Task Run_keeps_the_chosen_columns_in_the_chosen_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var all = (await Ok(await org.Admin.GetAsync("/api/reports/wo-throughput?preset=last30"))).GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()!).ToList();
        Assert.True(all.Count >= 3);
        var picked = new[] { all[2], all[0] };
        var id = await SaveAsync(org.Admin, Body("Two columns", columns: picked));
        var run = await Ok(await org.Admin.GetAsync($"/api/saved-reports/{id}/run"));
        Assert.Equal(string.Join(",", picked), Keys(run, "columns"));
        Assert.All(run.GetProperty("rows").EnumerateArray(), row => Assert.Equal(picked.Order(), row.EnumerateObject().Select(p => p.Name).Order()));
    }

    [SkippableFact]
    public async Task Unknown_columns_are_dropped_on_save()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var all = (await Ok(await org.Admin.GetAsync("/api/reports/wo-throughput?preset=last30"))).GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()!).ToList();
        var id = await SaveAsync(org.Admin, Body("Odd columns", columns: ["nope", all[1], "nope", all[0], all[1], "alsoNo"]));
        var saved = await Ok(await org.Admin.GetAsync($"/api/saved-reports/{id}"));
        Assert.Equal([all[1], all[0]], saved.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToArray());
        // No chosen columns means every column: stored as none.
        var whole = await SaveAsync(org.Admin, Body("All columns", columns: ["nope"]));
        Assert.Equal(JsonValueKind.Null, (await Ok(await org.Admin.GetAsync($"/api/saved-reports/{whole}"))).GetProperty("columns").ValueKind);
    }

    [SkippableFact]
    public async Task Shared_role_member_sees_it_others_do_not()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var shared = await SaveAsync(org.Admin, Body("For viewers", roles: [viewerRole]));
        var mine = await SaveAsync(org.Admin, Body("Only mine"));
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var other = await UserAsync(fx, org.Admin, "Maintenance Manager");

        Assert.Equal([shared], await ListedAsync(viewer.Client));
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync($"/api/saved-reports/{shared}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync($"/api/saved-reports/{shared}/run")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.Client.GetAsync($"/api/saved-reports/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.Client.GetAsync($"/api/saved-reports/{mine}/run")).StatusCode);

        Assert.Empty(await ListedAsync(other.Client));
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/saved-reports/{shared}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/saved-reports/{shared}/run")).StatusCode);
        Assert.Equal(new[] { shared, mine }.Order(), (await ListedAsync(org.Admin)).Order());

        // A person it is shared with may look, but not change or remove it; the owner and a settings manager may.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PutAsJsonAsync($"/api/saved-reports/{shared}", Body("Mine now", roles: [viewerRole]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.DeleteAsync($"/api/saved-reports/{shared}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.PutAsJsonAsync($"/api/saved-reports/{shared}", Body("Renamed", roles: [viewerRole]))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/saved-reports/{shared}")).StatusCode);
        Assert.Empty(await ListedAsync(viewer.Client));
    }

    [SkippableFact]
    public async Task Sharing_needs_dashboards_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        await NewRoleAsync(org.Admin, "Report maker", "reports.view", "workorders.view");
        var maker = await UserAsync(fx, org.Admin, "Report maker");

        // Keeping one to oneself needs only the report itself.
        var own = await SaveAsync(maker.Client, Body("Private"));
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.Client.PostAsJsonAsync("/api/saved-reports", Body("Shared", roles: [viewerRole]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.Client.PutAsJsonAsync($"/api/saved-reports/{own}", Body("Private", roles: [viewerRole]))).StatusCode);
        Assert.Equal([own], await ListedAsync(maker.Client));

        // With the permission it works, and the roles must exist.
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var shared = await SaveAsync(manager.Client, Body("Shared", roles: [viewerRole]));
        Assert.Equal(viewerRole, (await Ok(await manager.Client.GetAsync($"/api/saved-reports/{shared}"))).GetProperty("sharedRoleIds")[0].GetGuid());
        Assert.Contains("Choose roles from the list.", await Bad(await manager.Client.PostAsJsonAsync("/api/saved-reports", Body("Nobody", roles: [Guid.NewGuid()]))));
    }

    [SkippableFact]
    public async Task A_deleted_role_does_not_block_saving_again()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var gone = await NewRoleAsync(org.Admin, "Soon gone", "reports.view", "workorders.view");
        var kept = await NewRoleAsync(org.Admin, "Stays", "reports.view", "workorders.view");
        var id = await SaveAsync(org.Admin, Body("Shared twice", roles: [gone, kept]));
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/roles/{gone}")).StatusCode);

        // The row as the page got it still lists the deleted role; sending it back as it is saves, and the role is gone.
        var got = await Ok(await org.Admin.GetAsync($"/api/saved-reports/{id}"));
        Assert.Contains(gone, got.GetProperty("sharedRoleIds").EnumerateArray().Select(r => r.GetGuid()));
        var back = new { name = "Shared twice, renamed", reportKey = got.GetProperty("reportKey").GetString(), choices = new { preset = "last30" },
            sharedRoleIds = got.GetProperty("sharedRoleIds").EnumerateArray().Select(r => r.GetGuid()).ToArray() };
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.PutAsJsonAsync($"/api/saved-reports/{id}", back)).StatusCode);
        var after = await Ok(await org.Admin.GetAsync($"/api/saved-reports/{id}"));
        Assert.Equal([kept], after.GetProperty("sharedRoleIds").EnumerateArray().Select(r => r.GetGuid()).ToArray());

        // A role that never existed is still refused.
        Assert.Contains("Choose roles from the list.", await Bad(await org.Admin.PutAsJsonAsync($"/api/saved-reports/{id}", Body("Shared twice", roles: [kept, Guid.NewGuid()]))));
        // And so is the deleted one, once it is no longer on the row.
        Assert.Contains("Choose roles from the list.", await Bad(await org.Admin.PutAsJsonAsync($"/api/saved-reports/{id}", Body("Shared twice", roles: [kept, gone]))));
    }

    [SkippableFact]
    public async Task Share_roles_are_listed_for_dashboard_managers_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await NewRoleAsync(org.Admin, "Report maker", "reports.view");
        var maker = await UserAsync(fx, org.Admin, "Report maker");
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager"); // no "Manage users and roles", so no roles page: this list is how they choose
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.Client.GetAsync("/api/saved-reports/share-roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.Client.GetAsync("/api/roles")).StatusCode);
        var names = (await Ok(await manager.Client.GetAsync("/api/saved-reports/share-roles"))).EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToList();
        Assert.Contains("Viewer", names);
        Assert.Contains("Maintenance Manager", names);
    }

    [SkippableFact]
    public async Task Report_permission_hides_it_from_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var role = await NewRoleAsync(org.Admin, "Report reader", "reports.view", "assets.view");
        var reader = await UserAsync(fx, org.Admin, "Report reader");
        var stock = await SaveAsync(org.Admin, Body("Stock", "stock-valuation", new { }, roles: [role]));
        var assets = await SaveAsync(org.Admin, Body("Assets", "assets-by-category", new { }, roles: [role]));

        Assert.Equal([assets], await ListedAsync(reader.Client));
        Assert.Equal(HttpStatusCode.NotFound, (await reader.Client.GetAsync($"/api/saved-reports/{stock}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Client.GetAsync($"/api/saved-reports/{stock}/run")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.Client.GetAsync($"/api/saved-reports/{assets}/run")).StatusCode);
        // Saving a report one may not see is refused too.
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Client.PostAsJsonAsync("/api/saved-reports", Body("Mine", "stock-valuation", new { }))).StatusCode);
        Assert.Equal(2, (await ListedAsync(org.Admin)).Count);
    }

    [SkippableFact]
    public async Task Site_limited_viewer_gets_only_their_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var siteB = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        await AssetAsync(org.Admin, org.Site, "Here");
        await AssetAsync(org.Admin, siteB, "There");
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var limited = await UserAsync(fx, org.Admin, "Viewer", [org.Site]);

        var other = await SaveAsync(org.Admin, Body("Other site", "assets-by-category", new { siteId = siteB }, roles: [viewerRole]));
        var mine = await SaveAsync(org.Admin, Body("My site", "assets-by-category", new { siteId = org.Site }, roles: [viewerRole]));
        int Assets(JsonElement r) => r.GetProperty("summary").EnumerateArray().First(k => k.GetProperty("label").GetString() == "Assets").GetProperty("value").GetInt32();

        // The one who owns it sees the other site; the viewer limited to the first site sees nothing of it, and their own site's report is whole.
        Assert.Equal(1, Assets(await Ok(await org.Admin.GetAsync($"/api/saved-reports/{other}/run"))));
        var theirs = await Ok(await limited.Client.GetAsync($"/api/saved-reports/{other}/run"));
        Assert.Equal(0, Assets(theirs));
        Assert.Equal(0, theirs.GetProperty("rows").GetArrayLength());
        Assert.Equal(1, Assets(await Ok(await limited.Client.GetAsync($"/api/saved-reports/{mine}/run"))));
    }

    [SkippableFact]
    public async Task Hundred_and_first_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, async db =>
        {
            for (var i = 0; i < 100; i++)
                db.SavedReports.Add(new SavedReport { TenantId = org.Tenant, Name = $"Report {i}", ReportKey = "wo-throughput", Choices = new ReportChoices("last30", null, null, null, null, null, null, null, null, null, null), OwnerUserId = org.AdminId });
            await db.SaveChangesAsync();
            return 0;
        });
        Assert.Contains("100", await Bad(await org.Admin.PostAsJsonAsync("/api/saved-reports", Body("One too many"))));
        // Another person's own 100 are theirs: the limit is per owner.
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        await SaveAsync(manager.Client, Body("Fine"));
    }

    [SkippableFact]
    public async Task Checks_name_report_and_choices()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Contains("Give the report a name.", await Bad(await org.Admin.PostAsJsonAsync("/api/saved-reports", Body("  "))));
        Assert.Contains("80", await Bad(await org.Admin.PostAsJsonAsync("/api/saved-reports", Body(new string('x', 81)))));
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync("/api/saved-reports", Body("Nope", "no-such-report"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync("/api/saved-reports", Body("Nope", choices: new { preset = "nonsense" }))).StatusCode);
        // A report that needs an asset can't be saved without one.
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync("/api/saved-reports", Body("Nope", "asset-work-history", new { preset = "last30" }))).StatusCode);
    }

    [SkippableFact]
    public async Task Api_key_cannot_write_saved_reports()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var account = await ServiceAccountAsync(org.Admin, "BI", "Administrator");
        var key = KeyClient(fx, (await KeyAsync(org.Admin, account)).Key);
        var id = await SaveAsync(org.Admin, Body("Shared with BI", roles: [await RoleAsync(org.Admin, "Administrator")]));

        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsJsonAsync("/api/saved-reports", Body("From a key"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PutAsJsonAsync($"/api/saved-reports/{id}", Body("From a key"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.DeleteAsync($"/api/saved-reports/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await key.GetAsync("/api/saved-reports")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await key.GetAsync($"/api/saved-reports/{id}/run")).StatusCode);
        Assert.Equal(["Shared with BI"], (await Ok(await org.Admin.GetAsync("/api/saved-reports"))).EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToArray());
    }
}
