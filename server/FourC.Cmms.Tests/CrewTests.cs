using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 9: crews. A team has a lead (one of its active members) and a crew type (its qualifications warn per member); a whole team's
/// members are added to work with the qualification check (the blocked are left off and named); a PM schedule can add its team's members at
/// generation; hours are logged once for several people at each person's own rate; the lead logs for the crew on the phone.
/// </summary>
public class CrewTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateOnly EndedOn = new(2026, 12, 3);
    private const string AliLeftOff = "Ali Hassan (Electrical licence: ended on 3 Dec 2026)";
    private const string Closed = "This work order is closed. Reopen it to make changes.";

    // ---------------- Helpers ----------------

    private sealed record Person(Guid Id, Loop.User? User);

    private async Task<Person> PersonAsync(Loop.Org org, string code, string fullName, decimal? rate = null, Guid[]? sites = null, bool login = false, bool active = true)
    {
        var user = login ? await UserAsync(fx, org.Admin, "Technician", name: fullName) : null;
        var id = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees",
            new { code, fullName, email = Addr(code.ToLowerInvariant()), userId = user?.Id, hourlyRate = rate, overtimeRate = rate, siteIds = sites, isActive = active })));
        return new Person(id, user);
    }

    private static async Task<Guid> QualificationAsync(HttpClient c, string code, string name) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/qualifications", new { code, name, kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));

    private static async Task RecordAsync(HttpClient c, Guid employee, Guid qualification, DateOnly issued, DateOnly? expires) =>
        await Ok(await c.PostAsJsonAsync($"/api/employees/{employee}/qualifications",
            new { qualificationId = qualification, issuedOn = Iso(issued), expiresOn = expires is { } e ? Iso(e) : null }));

    private Task<Guid> TypeIdAsync(Loop.Org org, string code) =>
        DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == code && !t.IsDeleted).Select(t => t.Id).SingleAsync());

    private static async Task SaveTypeAsync(HttpClient c, Guid type, Guid[] qualificationIds)
    {
        var view = (await Ok(await c.GetAsync("/api/permit-types"))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == type);
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(view.GetRawText())!;
        body["qualificationIds"] = qualificationIds;
        await Ok(await c.PutAsJsonAsync($"/api/permit-types/{type}", body));
    }

    private static Task<HttpResponseMessage> PostTeamAsync(HttpClient c, string code, Guid[] members, Guid? lead = null, Guid? crewType = null, bool manages = true, Guid? site = null) =>
        c.PostAsJsonAsync("/api/teams", new { code, name = $"Team {code}", siteId = site, memberIds = members, isActive = true, leadEmployeeId = lead, crewTypeId = crewType, managesCrew = manages });

    private static async Task<Guid> TeamAsync(HttpClient c, string code, Guid[] members, Guid? lead = null, Guid? crewType = null) =>
        Id(await Ok(await PostTeamAsync(c, code, members, lead, crewType)));

    private static async Task<Guid> CrewTypeAsync(HttpClient c, string code, string name, params Guid[] qualifications) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/crew-types", new { code, name, qualificationIds = qualifications, isActive = true })));

    private static async Task<string[]> ErrorsAsync(HttpResponseMessage r, string field) =>
        JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(m => m.GetString()!).ToArray();

    private static async Task<string?> TitleAsync(HttpResponseMessage r) => JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("title").GetString();

    private Task<List<Guid>> AssigneesAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderAssignees.IgnoreQueryFilters().Where(a => a.WorkOrderId == wo).Select(a => a.EmployeeId).ToListAsync());

    private Task<Guid?> TeamOfAsync(Guid wo) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).Select(w => w.TeamId).SingleAsync());

    private Task<List<(Guid Employee, decimal Hours, decimal Rate)>> LaborAsync(Guid wo) => DbAsync(fx, async db =>
        (await db.WorkOrderLabor.IgnoreQueryFilters().Where(l => l.WorkOrderId == wo).Select(l => new { l.EmployeeId, l.Hours, l.Rate }).ToListAsync())
        .Select(l => (l.EmployeeId, l.Hours, l.Rate)).ToList());

    private static async Task<Guid> WorkAsync(Loop.Org org, Guid? team = null, Guid[]? assignees = null, DateOnly? plannedStart = null, Guid? asset = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Panel job", siteId = org.Site, locationId = asset is null ? org.Location : (Guid?)null, assetId = asset, teamId = team, assigneeIds = assignees,
            plannedStart = plannedStart is { } p ? Iso(p) : null, priority = "Medium", type = "Corrective",
        })));

    /// <summary>The ELEC permit type ("Electrical work") needs an Electrical licence: Ali's ended on 3 Dec 2026, Sara's and Omar's and Hoda's are valid.</summary>
    private sealed record Rig(Loop.Org Org, Guid Elic, Guid Other, Person Ali, Person Sara, Person Omar, Person Hoda);

    private async Task<Rig> RigAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        var other = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second site", isActive = true })));
        var elec = await TypeIdAsync(org, "ELEC");
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        await SaveTypeAsync(org.Admin, elec, [elic]);
        var ali = await PersonAsync(org, "ALI", "Ali Hassan");
        var sara = await PersonAsync(org, "SARA", "Sara Adel");
        var omar = await PersonAsync(org, "OMAR", "Omar Nabil");
        var hoda = await PersonAsync(org, "HODA", "Hoda Samy", sites: [other]);
        await RecordAsync(org.Admin, ali.Id, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        foreach (var p in new[] { sara, omar, hoda }) await RecordAsync(org.Admin, p.Id, elic, Today.AddYears(-1), null);
        return new Rig(org, elic, other, ali, sara, omar, hoda);
    }

    // ---------------- Tests ----------------

    [SkippableFact]
    public async Task The_lead_must_be_an_active_member()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var ali = await PersonAsync(org, "ALI", "Ali Hassan");
        var sara = await PersonAsync(org, "SARA", "Sara Adel");
        var gone = await PersonAsync(org, "GONE", "Gone Away", active: false);
        const string Message = "The lead must be a member of the team.";

        // Not a member of the team; a member who is inactive.
        Assert.Equal([Message], await ErrorsAsync(await PostTeamAsync(org.Admin, "T1", [ali.Id], lead: sara.Id), "leadEmployeeId"));
        Assert.Equal([Message], await ErrorsAsync(await PostTeamAsync(org.Admin, "T2", [ali.Id, gone.Id], lead: gone.Id), "leadEmployeeId"));

        // An active member: saved, with the lead named in the list.
        var team = Id(await Ok(await PostTeamAsync(org.Admin, "T3", [ali.Id, sara.Id], lead: ali.Id)));
        var listed = (await Ok(await org.Admin.GetAsync("/api/teams"))).EnumerateArray().Single(t => Id(t) == team);
        Assert.Equal((ali.Id, "Ali Hassan"), (listed.GetProperty("leadEmployeeId").GetGuid(), listed.GetProperty("leadName").GetString()));
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("crewTypeId").ValueKind);

        // A page from before 0.41.0 (no managesCrew) saves the team and keeps the lead; managing it clears it.
        var edit = new { code = "T3", name = "Renamed", memberIds = new[] { ali.Id, sara.Id }, isActive = true };
        var saved = await Ok(await org.Admin.PutAsJsonAsync($"/api/teams/{team}", edit));
        Assert.Empty(saved.GetProperty("warnings").EnumerateArray());
        listed = (await Ok(await org.Admin.GetAsync("/api/teams"))).EnumerateArray().Single(t => Id(t) == team);
        Assert.Equal(ali.Id, listed.GetProperty("leadEmployeeId").GetGuid());
        await Ok(await org.Admin.PutAsJsonAsync($"/api/teams/{team}", new { edit.code, edit.name, edit.memberIds, edit.isActive, managesCrew = true }));
        listed = (await Ok(await org.Admin.GetAsync("/api/teams"))).EnumerateArray().Single(t => Id(t) == team);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("leadEmployeeId").ValueKind);
    }

    [SkippableFact]
    public async Task A_crew_type_warns_per_member()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var ali = await PersonAsync(org, "ALI", "Ali Hassan");
        var sara = await PersonAsync(org, "SARA", "Sara Adel");
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        await RecordAsync(org.Admin, ali.Id, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        await RecordAsync(org.Admin, sara.Id, elic, Today.AddYears(-1), null);
        var type = await CrewTypeAsync(org.Admin, "ELEC", "Electrical crew", elic);

        // Saved, with one warning for the member who lacks it (never a refusal).
        var created = await Ok(await PostTeamAsync(org.Admin, "ELT", [ali.Id, sara.Id], crewType: type));
        Assert.Equal(["Ali Hassan has no valid Electrical licence, which this crew type needs: ended on 3 Dec 2026."],
            created.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToArray());
        var team = Id(created);
        var listed = (await Ok(await org.Admin.GetAsync("/api/teams"))).EnumerateArray().Single(t => Id(t) == team);
        Assert.Equal(type, listed.GetProperty("crewTypeId").GetGuid());

        // The same on an edit; a team of a type nobody lacks has none.
        var edited = await Ok(await org.Admin.PutAsJsonAsync($"/api/teams/{team}", new { code = "ELT", name = "Electricians", memberIds = new[] { ali.Id, sara.Id }, isActive = true }));
        Assert.Single(edited.GetProperty("warnings").EnumerateArray());
        var fine = await Ok(await PostTeamAsync(org.Admin, "SRA", [sara.Id], crewType: type));
        Assert.Empty(fine.GetProperty("warnings").EnumerateArray());

        // The crew types page lists Ali under "missing".
        var row = (await Ok(await org.Admin.GetAsync("/api/crew-types"))).EnumerateArray().Single(t => Id(t) == type);
        var missing = row.GetProperty("missing").EnumerateArray().Single();
        Assert.Equal((ali.Id, "Electrical licence"), (missing.GetProperty("employeeId").GetGuid(), missing.GetProperty("qualification").GetString()));
    }

    [SkippableFact]
    public async Task TeamId_alone_adds_nobody()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var team = await TeamAsync(r.Org.Admin, "ELT", [r.Ali.Id, r.Sara.Id]);

        var wo = await WorkAsync(r.Org, team);
        Assert.Equal(team, await TeamOfAsync(wo));
        Assert.Empty(await AssigneesAsync(wo));

        // An edit giving the team to other work adds nobody either.
        var other = await WorkAsync(r.Org);
        await Ok(await r.Org.Admin.PutAsJsonAsync($"/api/work-orders/{other}", new
        {
            title = "Panel job", siteId = r.Org.Site, locationId = r.Org.Location, teamId = team, managesTeam = true, priority = "Medium", type = "Corrective",
        }));
        Assert.Equal(team, await TeamOfAsync(other));
        Assert.Empty(await AssigneesAsync(other));
    }

    [SkippableFact]
    public async Task Adding_a_team_leaves_off_and_names_blocked_members()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var team = await TeamAsync(org.Admin, "ELT", [r.Ali.Id, r.Sara.Id, r.Omar.Id, r.Hoda.Id]);

        var wo = await WorkAsync(org);
        await SafetyRig.RequireAsync(fx, wo, "ELEC");
        var added = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/team-members", new { teamId = team }));
        Assert.Equal((2, 3), (added.GetProperty("added").GetInt32(), added.GetProperty("eligible").GetInt32()));
        Assert.Equal($"Added 2 of 3 team members. Left off: {AliLeftOff}.", added.GetProperty("message").GetString());
        Assert.Equal([AliLeftOff], added.GetProperty("leftOff").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal(new[] { r.Sara.Id, r.Omar.Id }.Order(), (await AssigneesAsync(wo)).Order());
        Assert.Equal(team, await TeamOfAsync(wo));

        // Again: nobody new, nobody added twice, the same one still left off.
        var again = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/team-members", new { teamId = team }));
        Assert.Equal(0, again.GetProperty("added").GetInt32());
        Assert.Equal(2, (await AssigneesAsync(wo)).Count);

        // The same from the planning board, with a day: the day is set first (as a move), then the members added.
        var day = Today.AddDays(3);
        var boarded = await WorkAsync(org);
        await SafetyRig.RequireAsync(fx, boarded, "ELEC");
        var onBoard = await Ok(await org.Admin.PostAsJsonAsync("/api/planning/team", new { workOrderId = boarded, teamId = team, day = Iso(day) }));
        Assert.Equal($"Added 2 of 3 team members. Left off: {AliLeftOff}.", onBoard.GetProperty("message").GetString());
        Assert.Equal(new[] { r.Sara.Id, r.Omar.Id }.Order(), (await AssigneesAsync(boarded)).Order());
        Assert.Equal(day, await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == boarded).Select(w => w.PlannedStart).SingleAsync()));
        Assert.Equal(team, await TeamOfAsync(boarded));
    }

    [SkippableFact]
    public async Task Adding_a_team_says_who_was_left_off_in_arabic_and_asks_for_a_team()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var team = await TeamAsync(org.Admin, "ELT", [r.Ali.Id, r.Sara.Id]);
        var wo = await WorkAsync(org);
        await SafetyRig.RequireAsync(fx, wo, "ELEC");

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/work-orders/{wo}/team-members") { Content = JsonContent.Create(new { teamId = team }) };
        request.Headers.Add("Accept-Language", "ar");
        var arabic = await Ok(await org.Admin.SendAsync(request));
        Assert.Equal("أُضيف 1 من 2 من أعضاء الفريق. استُبعد: Ali Hassan (Electrical licence: انتهت الصلاحية في 3 ديسمبر 2026).", arabic.GetProperty("message").GetString());

        // No team: asked to choose one (in the reader's language too).
        Assert.Equal(["Choose a team to add its members."], await ErrorsAsync(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/team-members", new { }), "teamId"));
        var again = new HttpRequestMessage(HttpMethod.Post, $"/api/work-orders/{wo}/team-members") { Content = JsonContent.Create(new { }) };
        again.Headers.Add("Accept-Language", "ar");
        Assert.Equal(["اختر فريقًا لإضافة أعضائه."], await ErrorsAsync(await org.Admin.SendAsync(again), "teamId"));
    }

    [SkippableFact]
    public async Task AddTeamMembers_takes_members_at_generation_time()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var elec = await TypeIdAsync(org, "ELEC");
        var template = await TemplateAsync(org.Admin, "PANEL", ["Open the panel"]);
        await Ok(await org.Admin.PostAsJsonAsync($"/api/pm-tasks/{template}/safety-items", new { items = new[] { new { permitTypeId = elec, fromAi = false } } }));
        var asset = await AssetAsync(org.Admin, org.Site, "Switchboard");
        var team = await TeamAsync(org.Admin, "ELT", [r.Ali.Id, r.Sara.Id]);

        Dictionary<string, object?> Pm(string code, bool? add) => Schedule(org.Site, template, Today, asset: asset,
            extra: new() { ["code"] = code, ["teamId"] = team, ["managesTeam"] = true, ["addTeamMembers"] = add });

        // On without a team: asked to choose one.
        var noTeam = Pm("PM-0000", true);
        noTeam["teamId"] = null;
        Assert.Equal(["Choose a team to add its members."], await ErrorsAsync(await org.Admin.PostAsJsonAsync("/api/pm-schedules", noTeam), "addTeamMembers"));

        var schedule = Id(await SaveScheduleAsync(org.Admin, Pm("PM-0001", true)));
        Assert.True((await Ok(await org.Admin.GetAsync($"/api/pm-schedules/{schedule}"))).GetProperty("addTeamMembers").GetBoolean());

        // Omar joins the team after the PM was saved: he is on the next work order. Ali's licence ended, so he is left off with the note.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/teams/{team}", new { code = "ELT", name = "Team ELT", memberIds = new[] { r.Ali.Id, r.Sara.Id, r.Omar.Id }, isActive = true }));
        var generated = (await GenerateAsync(org.Admin, Today, schedule)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();
        Assert.Equal(new[] { r.Sara.Id, r.Omar.Id }.Order(), (await AssigneesAsync(generated)).Order());
        var note = await DbAsync(fx, db => db.WorkOrderStatusChanges.IgnoreQueryFilters().Where(c => c.WorkOrderId == generated).OrderBy(c => c.ChangedAt).Select(c => c.Note).FirstAsync());
        Assert.Equal("Generated from PM PM-0001 Qualifications: Left off this work: Ali Hassan. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026.", note);

        // Left out of an edit, the option stays; set off, a team's members are no longer added.
        var body = Pm("PM-0001", null);
        await Ok(await org.Admin.PutAsJsonAsync($"/api/pm-schedules/{schedule}", body));
        Assert.True((await Ok(await org.Admin.GetAsync($"/api/pm-schedules/{schedule}"))).GetProperty("addTeamMembers").GetBoolean());
        await Ok(await org.Admin.PutAsJsonAsync($"/api/pm-schedules/{schedule}", Pm("PM-0001", false)));
        Assert.False((await Ok(await org.Admin.GetAsync($"/api/pm-schedules/{schedule}"))).GetProperty("addTeamMembers").GetBoolean());
    }

    [SkippableFact]
    public async Task A_group_PM_adds_the_teams_members_to_each_work_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var template = await TemplateAsync(org.Admin, "PANEL", ["Open the panel"]);
        var (one, two) = (await AssetAsync(org.Admin, org.Site, "Board A"), await AssetAsync(org.Admin, org.Site, "Board B"));
        var team = await TeamAsync(org.Admin, "ELT", [r.Sara.Id, r.Omar.Id, r.Hoda.Id]);
        var schedule = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, assets: [one, two],
            extra: new() { ["multiAssetMode"] = "Group", ["teamId"] = team, ["managesTeam"] = true, ["addTeamMembers"] = true })));
        var groupId = (await GenerateAsync(org.Admin, Today, schedule)).EnumerateArray().Single().GetProperty("groupId").GetGuid();
        var children = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.GroupId == groupId).Select(w => w.Id).ToListAsync());
        Assert.Equal(2, children.Count);
        // Hoda works at another site: she isn't added.
        foreach (var child in children) Assert.Equal(new[] { r.Sara.Id, r.Omar.Id }.Order(), (await AssigneesAsync(child)).Order());
    }

    /// <summary>
    /// Per-record cost: a schedule that adds its team's members reads the team once for all the work it generates in a run, one that doesn't reads it
    /// never; neither adds a DetectChanges pass to creation (4 per work order, the count before 0.41.0; never raise it).
    /// </summary>
    [SkippableFact]
    public async Task Generation_reads_the_team_once_and_never_when_the_option_is_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        const int Baseline = 4;
        var org = await OrgAsync(fx, emailOn: false);
        var template = await TemplateAsync(org.Admin, "RUN1", ["Look", "Grease"]);
        var asset = await AssetAsync(org.Admin, org.Site, "Run A");
        var (ali, sara) = (await PersonAsync(org, "ALI", "Ali Hassan"), await PersonAsync(org, "SARA", "Sara Adel"));
        var team = await TeamAsync(org.Admin, "ELT", [ali.Id, sara.Id]);
        var off = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, asset: asset, extra: new() { ["teamId"] = team, ["managesTeam"] = true, ["code"] = "PM-OFF" })));
        var on = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, asset: asset,
            extra: new() { ["teamId"] = team, ["managesTeam"] = true, ["addTeamMembers"] = true, ["code"] = "PM-ON" })));

        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(org.Tenant, null, "PM scheduler");
        var recorder = new CommandRecorder("FROM [Teams]");
        var options = new DbContextOptionsBuilder<CmmsDbContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>()).AddInterceptors(recorder).Options;
        await using var db = new CmmsDbContext(options, ctx);
        async Task<Core.Pm.PmSchedule> LoadAsync(Guid id) => await db.PmSchedules.Include(x => x.ExtraTasks).Include(x => x.Asset).Include(x => x.Assets).Include(x => x.Calendars)
            .Include(x => x.ExtraMeters).AsSplitQuery().FirstAsync(x => x.Id == id);
        var task = await db.PmTasks.AsNoTracking().Include(t => t.Steps).FirstAsync(t => t.Id == template);
        var ct = CancellationToken.None;
        var detections = 0;
        db.ChangeTracker.DetectingAllChanges += (_, _) => detections++;

        var sOff = await LoadAsync(off);
        await PmGenerator.CreateWorkOrderAsync(db, ctx, sOff, task, Today.AddDays(-9), null, ct); // the run's earlier work
        var before = recorder.Seen.Count;
        for (var i = 0; i < 3; i++)
        {
            detections = 0;
            var w = await PmGenerator.CreateWorkOrderAsync(db, ctx, sOff, task, Today.AddDays(i), null, ct);
            Assert.Equal(Baseline, detections);
            Assert.Empty(w.Assignees);
        }
        Assert.Equal(before, recorder.Seen.Count); // the option off: the team isn't read for any of them

        var sOn = await LoadAsync(on);
        await PmGenerator.CreateWorkOrderAsync(db, ctx, sOn, task, Today.AddDays(-9), null, ct);
        before = recorder.Seen.Count;
        for (var i = 0; i < 3; i++)
        {
            detections = 0;
            var w = await PmGenerator.CreateWorkOrderAsync(db, ctx, sOn, task, Today.AddDays(i), null, ct);
            Assert.Equal(Baseline, detections);
            Assert.Equal(new[] { ali.Id, sara.Id }.Order(), w.Assignees.Select(a => a.EmployeeId).Order());
        }
        Assert.Equal(before, recorder.Seen.Count); // read for the run's first work order, not again
    }

    [SkippableFact]
    public async Task Crew_hours_land_at_each_persons_rate()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (a, b, c) = (await PersonAsync(org, "A", "Ann", rate: 100), await PersonAsync(org, "B", "Bob", rate: 120), await PersonAsync(org, "C", "Cy", rate: 80));
        var outside = await PersonAsync(org, "OUT", "Out Sider", rate: 50);
        var team = await TeamAsync(org.Admin, "CRW", [b.Id, c.Id]);
        var asset = await AssetAsync(org.Admin, org.Site, "Lift 1");
        var wo = await WorkAsync(org, team, [a.Id], asset: asset);

        // A row outside the crew: refused, and nothing is saved (not even for the people who are in it).
        var refused = await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/labor/crew",
            new { workDate = Iso(Today), hours = 6, overtimeHours = 0, rows = new[] { new { employeeId = a.Id }, new { employeeId = outside.Id } } });
        Assert.Equal(["Choose people from this job's crew."], await ErrorsAsync(refused, "rows"));
        Assert.Empty(await LaborAsync(wo));

        // Three people, 6 h each: three rows at their own rates.
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/labor/crew",
            new { workDate = Iso(Today), hours = 6, overtimeHours = 0, rows = new[] { new { employeeId = a.Id }, new { employeeId = b.Id }, new { employeeId = c.Id } }, notes = "Rewired" }));
        var rows = await LaborAsync(wo);
        Assert.Equal(new[] { (a.Id, 6m, 100m), (b.Id, 6m, 120m), (c.Id, 6m, 80m) }.OrderBy(x => x.Item1), rows.OrderBy(x => x.Employee));
        // The response counts once for the whole entry (hours logged are the work's first action).
        Assert.NotNull(await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).Select(w => w.RespondedAt).SingleAsync()));

        // The cost figures: the maintenance costs report's labour is 6 × 100 + 6 × 120 + 6 × 80.
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s
            .SetProperty(w => w.Status, WorkOrderStatus.Completed).SetProperty(w => w.CompletedAt, DateTimeOffset.UtcNow).SetProperty(w => w.Type, WorkType.Breakdown)));
        var report = await Ok(await org.Admin.GetAsync($"/api/reports/maintenance-costs?from={Today.Year}-01-01&to={Today.Year}-12-31"));
        Assert.Equal(1800m, report.GetProperty("rows").EnumerateArray().Sum(x => x.GetProperty("labor").GetDecimal()));
    }

    [SkippableFact]
    public async Task A_rows_own_hours_win_and_a_bad_row_saves_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (a, b) = (await PersonAsync(org, "A", "Ann", rate: 100), await PersonAsync(org, "B", "Bob", rate: 120));
        var wo = await WorkAsync(org, assignees: [a.Id, b.Id]);

        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/labor/crew",
            new { workDate = Iso(Today), hours = 6, overtimeHours = 0, rows = new object[] { new { employeeId = a.Id, hours = 2.5, overtimeHours = 1 }, new { employeeId = b.Id } } }));
        var saved = await DbAsync(fx, db => db.WorkOrderLabor.IgnoreQueryFilters().Where(l => l.WorkOrderId == wo).Select(l => new { l.EmployeeId, l.Hours, l.OvertimeHours }).ToListAsync());
        Assert.Equal((2.5m, 1m), (saved.Single(l => l.EmployeeId == a.Id).Hours, saved.Single(l => l.EmployeeId == a.Id).OvertimeHours));
        Assert.Equal((6m, 0m), (saved.Single(l => l.EmployeeId == b.Id).Hours, saved.Single(l => l.EmployeeId == b.Id).OvertimeHours));

        // One row with more than 24 hours of its own: its error is under its row (rows[1].hours), and nothing is saved for anyone.
        var wo2 = await WorkAsync(org, assignees: [a.Id, b.Id]);
        var tooMuch = await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo2}/labor/crew",
            new { workDate = Iso(Today), hours = 6, overtimeHours = 0, rows = new object[] { new { employeeId = a.Id }, new { employeeId = b.Id, hours = 30 } } });
        Assert.Equal(["More than 24 hours in one entry."], await ErrorsAsync(tooMuch, "rows[1].hours"));
        Assert.Empty(await LaborAsync(wo2));
        // Shared hours that are wrong answer once under "hours", however many rows use them.
        var shared = await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo2}/labor/crew",
            new { workDate = Iso(Today), hours = 30, overtimeHours = 0, rows = new object[] { new { employeeId = a.Id }, new { employeeId = b.Id } } });
        Assert.Equal(["More than 24 hours in one entry."], await ErrorsAsync(shared, "hours"));
        Assert.Empty(await LaborAsync(wo2));
        // No rows at all.
        Assert.Equal(["Choose people from this job's crew."], await ErrorsAsync(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo2}/labor/crew",
            new { workDate = Iso(Today), hours = 6, overtimeHours = 0, rows = Array.Empty<object>() }), "rows"));
    }

    [SkippableFact]
    public async Task The_lead_logs_crew_hours_on_the_phone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var lead = await PersonAsync(org, "LEAD", "Lena Lead", rate: 90, login: true);
        var mate = await PersonAsync(org, "MATE", "Mo Mate", rate: 70, login: true);
        var (m1, m2) = (await PersonAsync(org, "M1", "Ann", rate: 120), await PersonAsync(org, "M2", "Bob", rate: 80));
        var outsider = await PersonAsync(org, "OUT", "Out Sider", rate: 50);
        var team = await TeamAsync(org.Admin, "CRW", [lead.Id, mate.Id, m1.Id, m2.Id], lead: lead.Id);
        var wo = await WorkAsync(org, team);

        // The lead has no "log for others" permission and logs for two members: done, each at their own rate.
        Assert.Equal("done", Status(await ActAsync(lead.User!.Client, "labor.add", new { hours = 2, overtimeHours = 0, employeeId = m1.Id }, wo)));
        Assert.Equal("done", Status(await ActAsync(lead.User.Client, "labor.add", new { hours = 3, overtimeHours = 0, employeeId = m2.Id }, wo)));
        Assert.Equal(new[] { (m1.Id, 2m, 120m), (m2.Id, 3m, 80m) }.OrderBy(x => x.Item1), (await LaborAsync(wo)).OrderBy(x => x.Employee));

        // A member who isn't the lead may not; nor may the lead for a person outside the team and the job.
        Assert.Equal("rejected", Status(await ActAsync(mate.User!.Client, "labor.add", new { hours = 1, overtimeHours = 0, employeeId = m1.Id }, wo)));
        Assert.Equal("rejected", Status(await ActAsync(lead.User.Client, "labor.add", new { hours = 1, overtimeHours = 0, employeeId = outsider.Id }, wo)));
        Assert.Equal(2, (await LaborAsync(wo)).Count);

        // Someone put on the job by name is in its crew too.
        var job = await WorkAsync(org, team, [outsider.Id]);
        Assert.Equal("done", Status(await ActAsync(lead.User.Client, "labor.add", new { hours = 1, overtimeHours = 0, employeeId = outsider.Id }, job)));
        // A member's own hours still need nothing more.
        Assert.Equal("done", Status(await ActAsync(mate.User.Client, "labor.add", new { hours = 1, overtimeHours = 0 }, wo)));
    }

    [SkippableFact]
    public async Task Crew_routes_refuse_closed_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var team = await TeamAsync(org.Admin, "ELT", [r.Sara.Id, r.Omar.Id]);
        var wo = await WorkAsync(org, team, [r.Sara.Id]);
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WorkOrderStatus.Closed)));

        Assert.Equal(Closed, await TitleAsync(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/team-members", new { teamId = team })));
        Assert.Equal(Closed, await TitleAsync(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/labor/crew",
            new { workDate = Iso(Today), hours = 2, overtimeHours = 0, rows = new[] { new { employeeId = r.Sara.Id } } })));
        Assert.Equal([r.Sara.Id], await AssigneesAsync(wo));
        Assert.Empty(await LaborAsync(wo));
    }

    [SkippableFact]
    public async Task The_bundle_marks_the_lead()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var lead = await PersonAsync(org, "LEAD", "Lena Lead", login: true);
        var mate = await PersonAsync(org, "MATE", "Mo Mate", login: true);
        var team = await TeamAsync(org.Admin, "CRW", [lead.Id, mate.Id], lead: lead.Id);
        var wo = await WorkAsync(org, team);
        var plain = await WorkAsync(org, assignees: [mate.Id]);

        var leadBundle = await Ok(await lead.User!.Client.GetAsync("/api/tech/bundle"));
        var job = leadBundle.GetProperty("jobs").EnumerateArray().Single(j => j.GetProperty("id").GetGuid() == wo);
        Assert.Equal(lead.Id, job.GetProperty("crewLeadId").GetGuid());
        Assert.True(leadBundle.GetProperty("can").GetProperty("logCrew").GetBoolean());

        // A member who isn't the lead sees who leads, but can't log for the crew; work without a team has no lead.
        var mateBundle = await Ok(await mate.User!.Client.GetAsync("/api/tech/bundle"));
        Assert.Equal(lead.Id, mateBundle.GetProperty("jobs").EnumerateArray().Single(j => j.GetProperty("id").GetGuid() == wo).GetProperty("crewLeadId").GetGuid());
        Assert.Equal(JsonValueKind.Null, mateBundle.GetProperty("jobs").EnumerateArray().Single(j => j.GetProperty("id").GetGuid() == plain).GetProperty("crewLeadId").ValueKind);
        Assert.False(mateBundle.GetProperty("can").GetProperty("logCrew").GetBoolean());

        // The administrator who may log for others can.
        var admin = await PersonAsync(org, "ADM", "Admin Person");
        await Ok(await org.Admin.PutAsJsonAsync($"/api/employees/{admin.Id}", new { code = "ADM", fullName = "Admin Person", userId = org.AdminId, isActive = true, isContractor = false }));
        Assert.True((await Ok(await org.Admin.GetAsync("/api/tech/bundle"))).GetProperty("can").GetProperty("logCrew").GetBoolean());
    }

    // ---------------- Fix round 1 ----------------

    [SkippableFact]
    public async Task An_executor_without_log_for_others_logs_crew_hours_on_the_web()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await PersonAsync(org, "TECH", "Tia Tech", rate: 60, login: true);
        var mate = await PersonAsync(org, "MATE", "Mo Mate", rate: 70);
        var team = await TeamAsync(org.Admin, "CRW", [tech.Id, mate.Id]);
        var wo = await WorkAsync(org, team, [tech.Id]);

        await Ok(await tech.User!.Client.PostAsJsonAsync($"/api/work-orders/{wo}/labor/crew",
            new { workDate = Iso(Today), hours = 2, overtimeHours = 0, rows = new[] { new { employeeId = tech.Id }, new { employeeId = mate.Id } } }));
        Assert.Equal(2, (await LaborAsync(wo)).Count);

        // The same person twice, and too many rows, are refused.
        var twice = new { workDate = Iso(Today), hours = 1, overtimeHours = 0, rows = new[] { new { employeeId = tech.Id }, new { employeeId = tech.Id } } };
        Assert.Equal(["Choose people from this job's crew."], await ErrorsAsync(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/labor/crew", twice), "rows"));
        var many = new { workDate = Iso(Today), hours = 1, overtimeHours = 0, rows = Enumerable.Range(0, 101).Select(_ => new { employeeId = Guid.NewGuid() }).ToArray() };
        Assert.Equal(["Choose at most 100 people."], await ErrorsAsync(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/labor/crew", many), "rows"));
        Assert.Equal(2, (await LaborAsync(wo)).Count);
    }

    [SkippableFact]
    public async Task A_team_dropped_with_a_day_rechecks_the_people_already_on_the_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var team = await TeamAsync(org.Admin, "ELT", [r.Sara.Id]);
        var wo = await WorkAsync(org, null, [r.Ali.Id]);
        await SafetyRig.RequireAsync(fx, wo, "ELEC");

        var refused = await org.Admin.PostAsJsonAsync("/api/planning/team", new { workOrderId = wo, teamId = team, day = Iso(Today.AddDays(3)) });
        Assert.Contains("Ali Hassan", await TitleAsync(refused));
        Assert.Null(await TeamOfAsync(wo)); // nothing changed
        Assert.Equal([r.Ali.Id], await AssigneesAsync(wo));

        // Planned after its due date: allowed, with the board's warning.
        var late = await WorkAsync(org, null, [r.Omar.Id]);
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == late).ExecuteUpdateAsync(s => s.SetProperty(w => w.DueDate, (DateOnly?)Today.AddDays(1))));
        var answered = await Ok(await org.Admin.PostAsJsonAsync("/api/planning/team", new { workOrderId = late, teamId = team, day = Iso(Today.AddDays(5)) }));
        Assert.Contains("Planned after its due date", answered.GetProperty("warning").GetString());
    }

    [SkippableFact]
    public async Task A_lead_loses_the_phone_right_with_an_inactive_team_or_an_inactive_lead()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var lead = await PersonAsync(org, "LEAD", "Lena Lead", login: true);
        var m1 = await PersonAsync(org, "M1", "Ann", rate: 120);
        var team = await TeamAsync(org.Admin, "CRW", [lead.Id, m1.Id], lead: lead.Id);
        var wo = await WorkAsync(org, team);
        object Hours() => new { hours = 1, overtimeHours = 0, employeeId = m1.Id };

        Assert.Equal("done", Status(await ActAsync(lead.User!.Client, "labor.add", Hours(), wo)));
        await DbAsync(fx, db => db.Teams.IgnoreQueryFilters().Where(t => t.Id == team).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false)));
        Assert.Equal("rejected", Status(await ActAsync(lead.User.Client, "labor.add", Hours(), wo)));
        Assert.False((await Ok(await lead.User.Client.GetAsync("/api/tech/bundle"))).GetProperty("can").GetProperty("logCrew").GetBoolean());

        await DbAsync(fx, db => db.Teams.IgnoreQueryFilters().Where(t => t.Id == team).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, true)));
        await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == lead.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.IsActive, false)));
        Assert.Equal("rejected", Status(await ActAsync(lead.User.Client, "labor.add", Hours(), wo)));
    }

    /// <summary>
    /// The bundle names a job's lead only while the server would let them log the crew's hours on sync: the team is active and the lead is one of its
    /// members (R2-I1). The lead is on the job too, so it stays in their bundle whatever the team.
    /// </summary>
    [SkippableFact]
    public async Task The_bundle_names_no_lead_for_an_inactive_team_or_a_lead_no_longer_in_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var lead = await PersonAsync(org, "LEAD", "Lena Lead", login: true);
        var m1 = await PersonAsync(org, "M1", "Ann", rate: 120);
        var team = await TeamAsync(org.Admin, "CRW", [lead.Id, m1.Id], lead: lead.Id);
        var wo = await WorkAsync(org, team, assignees: [lead.Id]);
        async Task<JsonElement> LeadAsync() => (await Ok(await lead.User!.Client.GetAsync("/api/tech/bundle"))).GetProperty("jobs").EnumerateArray()
            .Single(j => j.GetProperty("id").GetGuid() == wo).GetProperty("crewLeadId");
        Assert.Equal(lead.Id, (await LeadAsync()).GetGuid());

        await DbAsync(fx, db => db.Teams.IgnoreQueryFilters().Where(t => t.Id == team).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false)));
        Assert.Equal(JsonValueKind.Null, (await LeadAsync()).ValueKind);

        // Active again, but the lead is no longer a member (the team form refuses this; old data can hold it).
        var membersJson = $"[\"{m1.Id}\"]";
        await DbAsync(fx, db => db.Database.ExecuteSqlAsync($"UPDATE Teams SET IsActive = 1, MemberIds = {membersJson} WHERE Id = {team}"));
        Assert.Equal(JsonValueKind.Null, (await LeadAsync()).ValueKind);
        Assert.False((await Ok(await lead.User!.Client.GetAsync("/api/tech/bundle"))).GetProperty("can").GetProperty("logCrew").GetBoolean());
    }

    [SkippableFact]
    public async Task The_board_team_drop_refuses_closed_work_and_other_organizations_work_is_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var team = await TeamAsync(org.Admin, "ELT", [r.Sara.Id]);
        var wo = await WorkAsync(org, null);
        var other = await OrgAsync(fx, emailOn: false);
        var theirs = await WorkAsync(other);

        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsJsonAsync($"/api/work-orders/{theirs}/team-members", new { teamId = team })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsJsonAsync("/api/planning/team", new { workOrderId = theirs, teamId = team })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsJsonAsync($"/api/work-orders/{theirs}/labor/crew",
            new { workDate = Iso(Today), hours = 1, overtimeHours = 0, rows = new[] { new { employeeId = r.Sara.Id } } })).StatusCode);

        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WorkOrderStatus.Closed)));
        var refused = await org.Admin.PostAsJsonAsync("/api/planning/team", new { workOrderId = wo, teamId = team });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Empty(await AssigneesAsync(wo));
    }
}
