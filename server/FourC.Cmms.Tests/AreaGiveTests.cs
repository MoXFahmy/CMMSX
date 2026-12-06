using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.42.0 Task 9: area give. The work-order bulk route takes <c>addTeamId</c> as a fourth "one change" choice: each job gets the crew and the members
/// who work at its site join under 0.41.0's rules (the blocked are left off and named in <c>warnings</c>); a job where every member is blocked, or
/// whose site the team doesn't belong to, is skipped and left as it was; people already on a job stay; only the people added are e-mailed.
/// </summary>
public class AreaGiveTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string KarimLeftOff = "Karim Fathy (Electrical licence: none recorded)";
    private const string NadaLeftOff = "Nada Samir (Electrical licence: none recorded)";
    private const string OtherSite = "Choose an active team of this site.";
    private const string NoMemberHere = "No team member works at this site.";

    // ---------------- Helpers ----------------

    private sealed record Person(Guid Id, string Email);

    private static async Task<Person> PersonAsync(Loop.Org org, string code, string fullName, Guid[]? sites = null)
    {
        var email = Addr(code.ToLowerInvariant());
        var id = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code, fullName, email, siteIds = sites, isActive = true })));
        return new Person(id, email);
    }

    private static async Task<Guid> TeamAsync(HttpClient c, string code, Guid[] members, Guid? site = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/teams", new { code, name = $"Team {code}", siteId = site, memberIds = members, isActive = true })));

    private static async Task<Guid> SiteAsync(HttpClient c, string code) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code, name = $"Site {code}", isActive = true })));

    /// <summary>A job on the organization's first site and location, or on <paramref name="site"/> without a location.</summary>
    private static async Task<Guid> WorkAsync(Loop.Org org, Guid? site = null, Guid? team = null, Guid[]? assignees = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Feeder job", siteId = site ?? org.Site, locationId = site is null ? org.Location : (Guid?)null, teamId = team, assigneeIds = assignees,
            priority = "Medium", type = "Corrective",
        })));

    private static Task<HttpResponseMessage> GiveAsync(HttpClient c, Guid team, params Guid[] ids) =>
        c.PostAsJsonAsync("/api/work-orders/bulk", new { ids, addTeamId = team });

    private Task<List<Guid>> AssigneesAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderAssignees.IgnoreQueryFilters().Where(a => a.WorkOrderId == wo).Select(a => a.EmployeeId).ToListAsync());

    private Task<Guid?> TeamOfAsync(Guid wo) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).Select(w => w.TeamId).SingleAsync());

    private Task<string> NumberAsync(Guid wo) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).Select(w => w.Number).SingleAsync());

    /// <summary>The work orders an "assigned" e-mail to <paramref name="to"/> was queued for.</summary>
    private Task<List<Guid?>> AssignedMailsAsync(string to) =>
        DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().Where(e => e.ToAddress == to && e.EventKey == EmailEvents.WorkOrderAssigned).Select(e => e.EntityId).ToListAsync());

    private static (Guid Id, string Number, string Reason)[] Entries(JsonElement list) =>
        list.EnumerateArray().Select(e => (e.GetProperty("id").GetGuid(), e.GetProperty("number").GetString()!, e.GetProperty("reason").GetString()!)).ToArray();

    private static string[] Names(JsonElement answer) => answer.EnumerateObject().Select(p => p.Name).ToArray();

    private static async Task<string?> TitleAsync(HttpResponseMessage r) => JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("title").GetString();

    private Task RequireElecAsync(Guid wo) => SafetyRig.RequireAsync(fx, wo, "ELEC");

    /// <summary>
    /// An organization with e-mail on. The ELEC permit type ("Electrical work") needs an Electrical licence: Mona holds a valid one; Karim and Nada
    /// have none (0.41.0 "block" on a job that requires ELEC).
    /// </summary>
    private sealed record Rig(Loop.Org Org, Person Mona, Person Karim, Person Nada);

    private async Task<Rig> RigAsync()
    {
        var org = await OrgAsync(fx);
        var elec = await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == "ELEC" && !t.IsDeleted).Select(t => t.Id).SingleAsync());
        var elic = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications",
            new { code = "ELIC", name = "Electrical licence", kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));
        var view = (await Ok(await org.Admin.GetAsync("/api/permit-types"))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == elec);
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(view.GetRawText())!;
        body["qualificationIds"] = new[] { elic };
        await Ok(await org.Admin.PutAsJsonAsync($"/api/permit-types/{elec}", body));
        var mona = await PersonAsync(org, "MONA", "Mona Adel");
        var karim = await PersonAsync(org, "KARIM", "Karim Fathy");
        var nada = await PersonAsync(org, "NADA", "Nada Samir");
        await Ok(await org.Admin.PostAsJsonAsync($"/api/employees/{mona.Id}/qualifications",
            new { qualificationId = elic, issuedOn = Iso(Today.AddYears(-1)), expiresOn = (string?)null }));
        return new Rig(org, mona, karim, nada);
    }

    // ---------------- Tests ----------------

    [SkippableFact]
    public async Task A_crew_is_given_with_its_members()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var team = await TeamAsync(r.Org.Admin, "ELT", [r.Mona.Id, r.Karim.Id], r.Org.Site);
        var one = await WorkAsync(r.Org);
        var two = await WorkAsync(r.Org);
        await RequireElecAsync(one);
        await RequireElecAsync(two);

        var answer = await Ok(await GiveAsync(r.Org.Admin, team, two, one));
        Assert.Equal(["updated", "skipped", "held", "warnings"], Names(answer));
        Assert.Equal(2, answer.GetProperty("updated").GetInt32());
        Assert.Empty(answer.GetProperty("skipped").EnumerateArray());
        Assert.Empty(answer.GetProperty("held").EnumerateArray());
        // One warning per job, in number order, naming the member left off.
        var reason = $"Added 1 of 2 team members. Left off: {KarimLeftOff}.";
        Assert.Equal([(one, await NumberAsync(one), reason), (two, await NumberAsync(two), reason)], Entries(answer.GetProperty("warnings")));
        foreach (var wo in new[] { one, two })
        {
            Assert.Equal(team, await TeamOfAsync(wo));
            Assert.Equal([r.Mona.Id], await AssigneesAsync(wo));
        }
        // One "assigned" e-mail per job, to Mona only.
        Assert.Equal(new Guid?[] { one, two }.Order(), (await AssignedMailsAsync(r.Mona.Email)).Order());
        Assert.Empty(await AssignedMailsAsync(r.Karim.Email));
    }

    [SkippableFact]
    public async Task All_members_blocked_skips_the_row_and_changes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var earlier = await TeamAsync(r.Org.Admin, "OLD", [r.Mona.Id]);
        var blocked = await TeamAsync(r.Org.Admin, "BLK", [r.Karim.Id, r.Nada.Id]);
        var wo = await WorkAsync(r.Org, team: earlier);
        await RequireElecAsync(wo);

        var answer = await Ok(await GiveAsync(r.Org.Admin, blocked, wo));
        Assert.Equal(0, answer.GetProperty("updated").GetInt32());
        Assert.Equal([(wo, await NumberAsync(wo), $"Added 0 of 2 team members. Left off: {KarimLeftOff}; {NadaLeftOff}.")], Entries(answer.GetProperty("skipped")));
        Assert.Empty(answer.GetProperty("warnings").EnumerateArray());
        Assert.Equal(earlier, await TeamOfAsync(wo));
        Assert.Empty(await AssigneesAsync(wo));
        Assert.Empty(await AssignedMailsAsync(r.Karim.Email));
        Assert.Empty(await AssignedMailsAsync(r.Nada.Email));
    }

    [SkippableFact]
    public async Task Another_sites_team_is_skipped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s2 = await SiteAsync(org.Admin, "S2");
        var omar = await PersonAsync(org, "OMAR", "Omar Nabil");
        var team = await TeamAsync(org.Admin, "S1T", [omar.Id], org.Site);
        var here = await WorkAsync(org);
        var there = await WorkAsync(org, s2);

        var answer = await Ok(await GiveAsync(org.Admin, team, here, there));
        Assert.Equal(1, answer.GetProperty("updated").GetInt32());
        Assert.Equal([(there, await NumberAsync(there), OtherSite)], Entries(answer.GetProperty("skipped")));
        Assert.Empty(answer.GetProperty("warnings").EnumerateArray());
        Assert.Equal(team, await TeamOfAsync(here));
        Assert.Equal([omar.Id], await AssigneesAsync(here));
        Assert.Null(await TeamOfAsync(there));
        Assert.Empty(await AssigneesAsync(there));

        // In Arabic, as every other skip reason.
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/work-orders/bulk") { Content = JsonContent.Create(new { ids = new[] { there }, addTeamId = team }) };
        request.Headers.Add("Accept-Language", "ar");
        Assert.Equal("اختر فريقًا نشطًا من هذا الموقع.", Entries((await Ok(await org.Admin.SendAsync(request))).GetProperty("skipped")).Single().Reason);
    }

    [SkippableFact]
    public async Task No_member_at_the_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s2 = await SiteAsync(org.Admin, "S2");
        var away = await PersonAsync(org, "AWAY", "Away Only", [s2]);
        var team = await TeamAsync(org.Admin, "FAR", [away.Id]);
        var wo = await WorkAsync(org);

        var answer = await Ok(await GiveAsync(org.Admin, team, wo));
        Assert.Equal(1, answer.GetProperty("updated").GetInt32());
        Assert.Empty(answer.GetProperty("skipped").EnumerateArray());
        Assert.Equal([(wo, await NumberAsync(wo), NoMemberHere)], Entries(answer.GetProperty("warnings")));
        Assert.Equal(team, await TeamOfAsync(wo));
        Assert.Empty(await AssigneesAsync(wo));

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/work-orders/bulk") { Content = JsonContent.Create(new { ids = new[] { wo }, addTeamId = team }) };
        request.Headers.Add("Accept-Language", "ar");
        Assert.Equal("لا يعمل أي عضو من الفريق في هذا الموقع.", Entries((await Ok(await org.Admin.SendAsync(request))).GetProperty("warnings")).Single().Reason);
    }

    [SkippableFact]
    public async Task One_change_and_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var omar = await PersonAsync(org, "OMAR", "Omar Nabil");
        var team = await TeamAsync(org.Admin, "ONE", [omar.Id]);
        var wo = await WorkAsync(org);

        // A fourth choice: with any other one it is refused.
        Assert.Equal("Choose one change to make.",
            await TitleAsync(await org.Admin.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { wo }, addTeamId = team, priority = "Low" })));
        Assert.Equal("Choose one change to make.",
            await TitleAsync(await org.Admin.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { wo }, addTeamId = team, addAssigneeIds = new[] { omar.Id } })));

        // 501 work orders: refused, nothing changed.
        var many = Enumerable.Range(0, 500).Select(_ => Guid.NewGuid()).Append(wo).ToArray();
        Assert.Equal("Select between 1 and 500 work orders.", await TitleAsync(await GiveAsync(org.Admin, team, many)));
        Assert.Null(await TeamOfAsync(wo));
        Assert.Empty(await AssigneesAsync(wo));

        // workorders.view and workorders.execute without workorders.edit (the Technician role): 403, nothing changed.
        var tech = await UserAsync(fx, org.Admin, "Technician");
        Assert.Equal(HttpStatusCode.Forbidden, (await GiveAsync(tech.Client, team, wo)).StatusCode);
        Assert.Null(await TeamOfAsync(wo));

        // Closed work is skipped as "add people" skips it; a missing id is not found.
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Completed", completionNotes = "Done" }));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Closed" }));
        var missing = Guid.NewGuid();
        var answer = await Ok(await GiveAsync(org.Admin, team, wo, missing));
        Assert.Equal(0, answer.GetProperty("updated").GetInt32());
        Assert.Equal([(wo, await NumberAsync(wo), "Reopen it first."), (missing, "", "Not found.")], Entries(answer.GetProperty("skipped")));
        Assert.Null(await TeamOfAsync(wo));
        Assert.Empty(await AssigneesAsync(wo));
    }

    [SkippableFact]
    public async Task Earlier_people_stay()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (pia, quinn, earlierMember) = (await PersonAsync(org, "PIA", "Pia Fares"), await PersonAsync(org, "QUINN", "Quinn Amer"),
            await PersonAsync(org, "ZAKI", "Zaki Badr"));
        var earlier = await TeamAsync(org.Admin, "OLD", [earlierMember.Id]);
        var team = await TeamAsync(org.Admin, "NEW", [pia.Id, quinn.Id]);
        // P is on the first job (with an earlier team); the second already has every member of the new team.
        var first = await WorkAsync(org, team: earlier, assignees: [pia.Id]);
        var second = await WorkAsync(org, assignees: [pia.Id, quinn.Id]);

        var answer = await Ok(await GiveAsync(org.Admin, team, first, second));
        Assert.Equal(2, answer.GetProperty("updated").GetInt32());
        Assert.Empty(answer.GetProperty("skipped").EnumerateArray());
        // Every member at the site is already on the second job: nothing to add, and no "No team member works at this site." either.
        Assert.Empty(answer.GetProperty("warnings").EnumerateArray());
        Assert.Equal(team, await TeamOfAsync(first));
        Assert.Equal(new[] { pia.Id, quinn.Id }.Order(), (await AssigneesAsync(first)).Order());
        Assert.Equal(team, await TeamOfAsync(second));
        Assert.Equal(new[] { pia.Id, quinn.Id }.Order(), (await AssigneesAsync(second)).Order());
    }

    [SkippableFact]
    public async Task Add_people_is_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var team = await TeamAsync(r.Org.Admin, "ELT", [r.Mona.Id]);
        var electrical = await WorkAsync(r.Org, team: team);
        await RequireElecAsync(electrical);
        var plain = await WorkAsync(r.Org);

        // Karim is blocked on the electrical job: skipped with the 0.41.0 sentence; the plain job gains him; no team is given.
        var answer = await Ok(await r.Org.Admin.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { electrical, plain }, addAssigneeIds = new[] { r.Karim.Id } }));
        Assert.Equal(["updated", "skipped", "held", "warnings"], Names(answer));
        Assert.Equal(1, answer.GetProperty("updated").GetInt32());
        Assert.Equal([(electrical, await NumberAsync(electrical),
            "Karim Fathy can't be put on this job. Electrical work needs a valid Electrical licence: none recorded.")], Entries(answer.GetProperty("skipped")));
        Assert.Empty(answer.GetProperty("warnings").EnumerateArray());
        Assert.Empty(await AssigneesAsync(electrical));
        Assert.Equal(team, await TeamOfAsync(electrical));
        Assert.Equal([r.Karim.Id], await AssigneesAsync(plain));
        Assert.Null(await TeamOfAsync(plain));
        Assert.Equal(new Guid?[] { plain }, await AssignedMailsAsync(r.Karim.Email));
    }

    /// <summary>
    /// Per-record cost: giving jobs to a crew in an organization with nothing set up (no qualification) adds no DetectChanges pass, however many
    /// jobs; the save at the end of the request is the bulk route's one, as before.
    /// </summary>
    [SkippableFact]
    public async Task Giving_a_crew_scans_no_tracked_graph()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var omar = await PersonAsync(org, "OMAR", "Omar Nabil");
        var team = await TeamAsync(org.Admin, "ONE", [omar.Id]);
        var ids = new List<Guid>();
        for (var n = 0; n < 3; n++) ids.Add(await WorkAsync(org));

        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(org.Tenant, null, "Test");
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
        var works = await db.WorkOrders.Include(w => w.Assignees).Where(w => ids.Contains(w.Id)).OrderBy(w => w.Number).ToListAsync();
        var detections = 0;
        db.ChangeTracker.DetectingAllChanges += (_, _) => detections++;
        var give = new WorkOrderEndpoints.CrewGive(db, ctx, scope.ServiceProvider.GetRequiredService<EmailOutbox>(), team);
        var warnings = new List<BulkSkip>();
        foreach (var w in works) Assert.Null(await give.RowAsync(w, warnings, CancellationToken.None));

        Assert.Equal(0, detections);
        Assert.Empty(warnings);
        Assert.All(works, w => Assert.Equal((omar.Id, (Guid?)team), (w.Assignees.Single().EmployeeId, w.TeamId)));
    }
}
