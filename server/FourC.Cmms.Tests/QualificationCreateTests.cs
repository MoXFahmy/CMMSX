using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 5: the check at creation. In person (the web form, a request approved by hand) a person without a permit type's qualification is
/// refused and nothing is saved or queued; in the background (PM generation, group PMs, a checklist follow-up, automatic approval, the phone) they
/// are left off, the creation note says so, and they get neither the "New job" nor the "team given" message (B1).
/// </summary>
public class QualificationCreateTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateOnly EndedOn = new(2026, 12, 3);
    private const string AliBlocked = "Ali Hassan can't be put on this job. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026.";
    private const string AliLeftOff = "Left off this work: Ali Hassan. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026.";
    /// <summary>The same as an item of a creation note: no full stop of its own.</summary>
    private const string AliItem = "Left off this work: Ali Hassan. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026";
    /// <summary>
    /// The left-off sentence said to an Arabic phone: its words and its date in Arabic, each name in Arabic where it has one (the standard ELEC
    /// permit type does; this licence and the person don't).
    /// </summary>
    private const string AliLeftOffAr = "استُبعد من هذا العمل: Ali Hassan. يلزم لـأعمال كهربائية وجود صلاحية سارية لـElectrical licence: انتهت الصلاحية في 3 ديسمبر 2026.";
    /// <summary>The item shown in Arabic: the item's words in Arabic, the names and the date as written.</summary>
    private const string AliItemAr = "استُبعد من هذا العمل: Ali Hassan. يلزم لـElectrical work وجود صلاحية سارية لـElectrical licence: انتهت الصلاحية في 3 Dec 2026";
    private const string SaraWarnItem = "Sara Adel has no valid Forklift licence for this job: none recorded";
    private const string SaraWarnItemAr = "لا توجد صلاحية سارية لـForklift licence لدى Sara Adel لهذا العمل: لا يوجد سجل";
    private const string AliBlockedAr = "لا يمكن إضافة Ali Hassan إلى هذا العمل. يلزم لـأعمال كهربائية وجود صلاحية سارية لـرخصة كهربائية: انتهت الصلاحية في 3 ديسمبر 2026.";
    private const string OmarBlockedAr = "لا يمكن إضافة Omar Nabil إلى هذا العمل. يلزم لـأعمال كهربائية وجود صلاحية سارية لـرخصة كهربائية: انتهت الصلاحية في 3 ديسمبر 2026.";

    // ---------------- Helpers ----------------

    private sealed record Person(Guid Id, Guid User, string Email);

    /// <summary>A person with a login, their own e-mail address and a phone that registered for push.</summary>
    private async Task<Person> PersonAsync(Loop.Org org, string code, string fullName)
    {
        var user = await UserAsync(fx, org.Admin, "Technician", name: fullName);
        var email = Addr(code.ToLowerInvariant());
        var id = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code, fullName, email, userId = user.Id })));
        await Ok(await user.Client.PostAsJsonAsync("/api/tech/push-token", new { token = $"{code}-{Guid.NewGuid():N}" }));
        return new Person(id, user.Id, email);
    }

    private static async Task<Guid> QualificationAsync(HttpClient c, string code, string name, string? nameAr = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/qualifications", new { code, name, nameAr, kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));

    private static async Task RecordAsync(HttpClient c, Guid employee, Guid qualification, DateOnly issued, DateOnly? expires) =>
        await Ok(await c.PostAsJsonAsync($"/api/employees/{employee}/qualifications",
            new { qualificationId = qualification, issuedOn = Iso(issued), expiresOn = expires is { } e ? Iso(e) : null }));

    private Task<Guid> TypeIdAsync(Loop.Org org, string code) =>
        DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == code && !t.IsDeleted).Select(t => t.Id).SingleAsync());

    /// <summary>Saves the permit type as the screen shows it, needing <paramref name="qualificationIds"/>, with <paramref name="nameAr"/> when given.</summary>
    private static async Task SaveTypeAsync(HttpClient c, Guid type, Guid[] qualificationIds, string? nameAr = null)
    {
        var view = (await Ok(await c.GetAsync("/api/permit-types"))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == type);
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(view.GetRawText())!;
        body["qualificationIds"] = qualificationIds;
        if (nameAr is not null) body["nameAr"] = nameAr;
        await Ok(await c.PutAsJsonAsync($"/api/permit-types/{type}", body));
    }

    private static Task<HttpResponseMessage> PlanAsync(HttpClient c, string path, params Guid[] types) =>
        c.PostAsJsonAsync(path, new { items = types.Select(t => new { permitTypeId = t, fromAi = false }).ToArray() });

    private sealed record Rig(Loop.Org Org, Guid Elec, Guid? Elic, Guid Template, Guid Asset, Person Ali, Person Sara, Person Omar, Guid Team);

    /// <summary>
    /// A work template and an asset whose safety plans require the ELEC permit type ("Electrical work"). With <paramref name="setUp"/>, ELEC needs
    /// the Electrical licence, which Ali held until 3 Dec 2026 and Sara holds. Ali and Omar are the members of a team; everyone has a phone.
    /// </summary>
    private async Task<Rig> RigAsync(bool setUp = true, bool emailOn = true)
    {
        var org = await OrgAsync(fx, emailOn);
        var elec = await TypeIdAsync(org, "ELEC");
        var template = await TemplateAsync(org.Admin, "PANEL", ["Open the panel"]);
        await Ok(await PlanAsync(org.Admin, $"/api/pm-tasks/{template}/safety-items", elec));
        var asset = await AssetAsync(org.Admin, org.Site, "Switchboard");
        await Ok(await PlanAsync(org.Admin, $"/api/assets/{asset}/safety-items", elec));
        var (ali, sara, omar) = (await PersonAsync(org, "ALI", "Ali Hassan"), await PersonAsync(org, "SARA", "Sara Adel"), await PersonAsync(org, "OMAR", "Omar Nabil"));
        var team = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/teams", new { code = "ELT", name = "Electricians", memberIds = new[] { ali.Id, omar.Id } })));
        Guid? elic = null;
        if (setUp)
        {
            elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
            await SaveTypeAsync(org.Admin, elec, [elic.Value]);
            await RecordAsync(org.Admin, ali.Id, elic.Value, EndedOn.AddYears(-3).AddDays(1), EndedOn);
            await RecordAsync(org.Admin, sara.Id, elic.Value, Today.AddYears(-1), null);
        }
        return new Rig(org, elec, elic, template, asset, ali, sara, omar, team);
    }

    private static object Work(Rig r, Guid[]? assignees, Guid? template = null, Guid? asset = null, Guid? team = null, DateOnly? plannedStart = null,
        string title = "Panel job") => new
    {
        title, siteId = r.Org.Site, locationId = asset is null ? r.Org.Location : (Guid?)null, assetId = asset, templateId = template, assigneeIds = assignees, teamId = team,
        plannedStart = plannedStart is { } p ? Iso(p) : null, priority = "Medium", type = "Corrective",
    };

    private static async Task<string[]> ErrorsAsync(HttpResponseMessage r, string field)
    {
        var body = await Bad(r);
        return JsonDocument.Parse(body).RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(m => m.GetString()!).ToArray();
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient c, HttpMethod method, string url, object body, string language)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Accept-Language", language);
        return c.SendAsync(request);
    }

    private Task<string?> NoteAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderStatusChanges.IgnoreQueryFilters().Where(c => c.WorkOrderId == wo).OrderBy(c => c.ChangedAt).Select(c => c.Note).FirstAsync());

    private Task<List<Guid>> AssigneesAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderAssignees.IgnoreQueryFilters().Where(a => a.WorkOrderId == wo).Select(a => a.EmployeeId).ToListAsync());

    private Task<Guid> TitledAsync(Loop.Org org, string title) =>
        DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == org.Tenant && w.Title == title).Select(w => w.Id).SingleAsync());

    private Task<int> WorkOrderCountAsync(Loop.Org org) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().CountAsync(w => w.TenantId == org.Tenant));

    /// <summary>Every e-mail and push row of the organization (to see that a refused create queued nothing).</summary>
    private Task<(int Mail, int Push)> QueuedAsync(Loop.Org org) => DbAsync(fx, async db =>
        (await db.OutboundEmails.IgnoreQueryFilters().CountAsync(e => e.TenantId == org.Tenant), await db.PushMessages.IgnoreQueryFilters().CountAsync(p => p.TenantId == org.Tenant)));

    /// <summary>
    /// The work order was made with <paramref name="note"/> as its creation note, <paramref name="assigned"/> on it, and exactly <paramref name="told"/>
    /// queued a phone message and an e-mail about it.
    /// </summary>
    private async Task MadeAsync(Guid wo, string? note, Person[] assigned, Person[] told)
    {
        Assert.Equal(note, await NoteAsync(wo));
        Assert.Equal(assigned.Select(p => p.Id).Order(), (await AssigneesAsync(wo)).Order());
        Assert.Equal(told.Select(p => p.User).Order(), (await DbAsync(fx, db => db.PushMessages.IgnoreQueryFilters().Where(p => p.EntityId == wo).Select(p => p.UserId).ToListAsync())).Order());
        Assert.Equal(told.Select(p => p.Email).Order(), (await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().Where(e => e.EntityId == wo).Select(e => e.ToAddress).ToListAsync())).Order());
    }

    private Task<bool> NewTablesEmptyAsync(Guid tenant) =>
        DbAsync(fx, async db =>
            !await db.Qualifications.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.EmployeeQualifications.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.CrewTypes.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.PmTaskTools.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.WorkOrderTools.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.ToolCheckouts.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant));

    private static async Task<Guid> RequestAsync(Rig r, string title = "Panel trips") =>
        Id(await Ok(await r.Org.Admin.PostAsJsonAsync("/api/work-requests", new { title, siteId = r.Org.Site, assetId = r.Asset, priority = "Low", type = "Corrective" })));

    /// <summary>A request of a type approved automatically; returns the work order it became.</summary>
    private async Task<Guid> AutoApprovedAsync(Rig r, Guid? team = null)
    {
        var trade = Id(await Ok(await r.Org.Admin.PostAsJsonAsync("/api/trades", new { code = "ELE", name = "Electrical", isActive = true })));
        var type = Id(await Ok(await r.Org.Admin.PostAsJsonAsync("/api/request-types",
            new { code = "AUTO", name = "Straight to work", isActive = true, autoApprove = true, defaultTradeId = trade, teamId = team })));
        var request = Id(await Ok(await r.Org.Admin.PostAsJsonAsync("/api/work-requests",
            new { title = "Breaker hot", siteId = r.Org.Site, assetId = r.Asset, priority = "Low", type = "Corrective", requestTypeId = type })));
        return await DbAsync(fx, db => db.WorkRequests.IgnoreQueryFilters().Where(x => x.Id == request).Select(x => x.WorkOrderId!.Value).SingleAsync());
    }

    /// <summary>A work order from a template whose only step raises a follow-up work order from the PANEL template; returns the follow-up.</summary>
    private async Task<(Guid FollowUp, string SourceNumber)> FollowUpAsync(Rig r)
    {
        var check = await Ck13.TypedTemplateAsync(r.Org.Admin, "CHK", [new { description = "Breaker", type = "Check", followUp = "WorkOrder", followUpTemplateId = r.Template }]);
        var source = Id(await Ok(await r.Org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, null, template: check, asset: r.Asset, title: "Round"))));
        var step = await DbAsync(fx, db => db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.WorkOrderId == source).Select(t => t.Id).SingleAsync());
        await Ok(await r.Org.Admin.PutAsJsonAsync($"/api/work-orders/{source}/tasks/{step}", new { answer = "NotOk" }));
        var followUp = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.SourceWorkOrderId == source).Select(w => w.Id).SingleAsync());
        var number = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == source).Select(w => w.Number).SingleAsync());
        return (followUp, number);
    }

    private Dictionary<string, object?> PmFor(Rig r, string code, Guid[] assignees, Guid? team, Guid[]? assets = null, string? mode = null)
    {
        var extra = new Dictionary<string, object?> { ["code"] = code, ["assigneeIds"] = assignees, ["teamId"] = team, ["managesTeam"] = true };
        if (mode is not null) extra["multiAssetMode"] = mode;
        return Schedule(r.Org.Site, r.Template, Today, asset: assets is null ? r.Asset : null, assets: assets, extra: extra);
    }

    private static async Task<Guid> GeneratedAsync(HttpClient c, Guid schedule) =>
        (await GenerateAsync(c, Today, schedule)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();

    /// <summary>A group PM's children and the group's number.</summary>
    private async Task<(List<Guid> Children, string Group)> GroupAsync(HttpClient c, Guid schedule)
    {
        var groupId = (await GenerateAsync(c, Today, schedule)).EnumerateArray().Single().GetProperty("groupId").GetGuid();
        var children = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.GroupId == groupId).Select(w => w.Id).ToListAsync());
        return (children, await DbAsync(fx, db => db.WorkOrderGroups.IgnoreQueryFilters().Where(g => g.Id == groupId).Select(g => g.Number).SingleAsync()));
    }

    // ---------------- Tests ----------------

    /// <summary>8.1: without a qualification, every creation path gives the assignees, notes, answers and messages of 0.40.0.</summary>
    [SkippableFact]
    public async Task Nothing_set_up_changes_nothing_on_create()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync(setUp: false);
        var (org, ali, sara, omar) = (r.Org, r.Ali, r.Sara, r.Omar);

        // The web form: both on it, the team's other member told, no warnings.
        var web = await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, [ali.Id, sara.Id], template: r.Template, team: r.Team)));
        Assert.Empty(web.GetProperty("qualificationWarnings").EnumerateArray());
        await MadeAsync(Id(web), null, [ali, sara], [ali, sara, omar]);

        // A request approved by hand, and one approved automatically (nobody assigned; the type's team told).
        var request = await RequestAsync(r);
        var approval = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve",
            new { assigneeIds = new[] { ali.Id, sara.Id }, teamId = r.Team }));
        Assert.Empty(approval.GetProperty("qualificationWarnings").EnumerateArray());
        await MadeAsync(approval.GetProperty("workOrderId").GetGuid(), "Created from work request", [ali, sara], [ali, sara, omar]);
        await MadeAsync(await AutoApprovedAsync(r, r.Team), "Created from work request", [], [ali, omar]);

        // PM generation: a single asset, a round and a group.
        var single = await GeneratedAsync(org.Admin, Id(await SaveScheduleAsync(org.Admin, PmFor(r, "PM-0001", [ali.Id, sara.Id], r.Team))));
        await MadeAsync(single, "Generated from PM PM-0001", [ali, sara], [ali, sara, omar]);
        var second = await AssetAsync(org.Admin, org.Site, "Feeder");
        var round = await GeneratedAsync(org.Admin, Id(await SaveScheduleAsync(org.Admin, PmFor(r, "PM-0002", [ali.Id, sara.Id], r.Team, [r.Asset, second]))));
        await MadeAsync(round, "Generated from PM PM-0002", [ali, sara], [ali, sara, omar]);
        var (children, group) = await GroupAsync(org.Admin, Id(await SaveScheduleAsync(org.Admin, PmFor(r, "PM-0003", [ali.Id, sara.Id], r.Team, [r.Asset, second], "Group"))));
        Assert.Equal(2, children.Count);
        foreach (var child in children) await MadeAsync(child, $"Generated from PM PM-0003 (group {group})", [ali, sara], [ali, sara, omar]);

        // A checklist follow-up and the phone.
        var (followUp, source) = await FollowUpAsync(r);
        await MadeAsync(followUp, $"Follow-up of {source}", [], []);
        var phoned = await Phone.ActAsync(org.Admin, "workorder.create", new { title = "Breaker noise", assetId = r.Asset, priority = "High" });
        Assert.Equal(("done", (string?)null), (Phone.Status(phoned), Phone.Message(phoned)));
        await MadeAsync(await TitledAsync(org, "Breaker noise"), "Created on the phone", [], []);

        Assert.True(await NewTablesEmptyAsync(org.Tenant));
    }

    /// <summary>8.2: the web form and an approval by hand refuse a person whose licence ended, and nothing is saved or queued.</summary>
    [SkippableFact]
    public async Task An_ended_licence_is_refused_on_person_paths()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var before = await QueuedAsync(r.Org);

        var refused = await r.Org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, [r.Ali.Id, r.Sara.Id], template: r.Template, team: r.Team));
        Assert.Equal([AliBlocked], await ErrorsAsync(refused, "assigneeIds"));
        Assert.Equal(0, await WorkOrderCountAsync(r.Org));
        Assert.Equal(before, await QueuedAsync(r.Org));

        var request = await RequestAsync(r);
        before = await QueuedAsync(r.Org);
        var approve = await r.Org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { assigneeIds = new[] { r.Ali.Id } });
        Assert.Equal([AliBlocked], await ErrorsAsync(approve, "assigneeIds"));
        Assert.Equal(WorkRequestStatus.New, await DbAsync(fx, db => db.WorkRequests.IgnoreQueryFilters().Where(x => x.Id == request).Select(x => x.Status).SingleAsync()));
        Assert.Equal(0, await WorkOrderCountAsync(r.Org));
        Assert.Equal(before, await QueuedAsync(r.Org));
    }

    /// <summary>8.2: validity is judged on the job day (the planned start), not today.</summary>
    [SkippableFact]
    public async Task The_job_day_decides()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync(emailOn: false);
        var start = Today.AddDays(4);
        // Omar's licence ends the day before the planned start; a newer one of Ali's ends on it.
        await RecordAsync(r.Org.Admin, r.Omar.Id, r.Elic!.Value, Today.AddYears(-1), start.AddDays(-1));
        await RecordAsync(r.Org.Admin, r.Ali.Id, r.Elic!.Value, Today.AddDays(-1), start);

        var ended = start.AddDays(-1).ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        Assert.Equal([$"Omar Nabil can't be put on this job. Electrical work needs a valid Electrical licence: ended on {ended}."],
            await ErrorsAsync(await r.Org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, [r.Omar.Id], template: r.Template, plannedStart: start)), "assigneeIds"));
        Assert.Equal(0, await WorkOrderCountAsync(r.Org));
        // The day before, it is still valid.
        var earlier = Id(await Ok(await r.Org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, [r.Omar.Id], template: r.Template, plannedStart: start.AddDays(-1)))));
        Assert.Equal([r.Omar.Id], await AssigneesAsync(earlier));
        // A licence that ends on the job day is valid on it.
        var onTheDay = Id(await Ok(await r.Org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, [r.Ali.Id], template: r.Template, plannedStart: start))));
        Assert.Equal([r.Ali.Id], await AssigneesAsync(onTheDay));

        // A renewal recorded: Omar is let on.
        await RecordAsync(r.Org.Admin, r.Omar.Id, r.Elic!.Value, start.AddDays(-1), start.AddYears(3));
        var renewed = Id(await Ok(await r.Org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, [r.Omar.Id], template: r.Template, plannedStart: start))));
        Assert.Equal([r.Omar.Id], await AssigneesAsync(renewed));
    }

    /// <summary>8.2, 8.11: made in the background, the person is left off, the note says why, and they hear nothing about the work.</summary>
    [SkippableFact]
    public async Task Background_paths_leave_the_person_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var (org, ali, sara, omar) = (r.Org, r.Ali, r.Sara, r.Omar);

        // A PM with Ali and Sara, given to the team Ali is in: Sara on it; Sara and the team's other member told; Ali neither.
        var single = await GeneratedAsync(org.Admin, Id(await SaveScheduleAsync(org.Admin, PmFor(r, "PM-0001", [ali.Id, sara.Id], r.Team))));
        var note = $"Generated from PM PM-0001 Qualifications: {AliItem}.";
        await MadeAsync(single, note, [sara], [sara, omar]);
        Assert.Equal($"أُنشئ من الصيانة الوقائية PM-0001 المؤهلات: {AliItemAr}.", StoredText.Show(note, "ar"));

        // Each child of a group PM.
        var second = await AssetAsync(org.Admin, org.Site, "Feeder");
        var (children, group) = await GroupAsync(org.Admin, Id(await SaveScheduleAsync(org.Admin, PmFor(r, "PM-0002", [ali.Id, sara.Id], r.Team, [r.Asset, second], "Group"))));
        Assert.Equal(2, children.Count);
        var childNote = $"Generated from PM PM-0002 (group {group}) Qualifications: {AliItem}.";
        foreach (var child in children) await MadeAsync(child, childNote, [sara], [sara, omar]);
        Assert.Equal($"أُنشئ من الصيانة الوقائية PM-0002 (المجموعة {group}) المؤهلات: {AliItemAr}.", StoredText.Show(childNote, "ar"));

        // A checklist follow-up and an automatic approval put nobody on the work, so nobody is left off and nothing is refused, though the
        // plan's permit type needs the licence. Team members who are not assignees aren't checked (spec §1): the type's team is the one Ali is
        // in, and he still hears that it was given to his team, as Omar does.
        var (followUp, source) = await FollowUpAsync(r);
        await MadeAsync(followUp, $"Follow-up of {source}", [], []);
        await MadeAsync(await AutoApprovedAsync(r, r.Team), "Created from work request", [], [ali, omar]);
    }

    /// <summary>8.2: the phone's create (made in the background) leaves "me" off and says why in its answer.</summary>
    [SkippableFact]
    public async Task The_phone_create_is_made_without_me()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        var elec = await TypeIdAsync(org, "ELEC");
        await SaveTypeAsync(org.Admin, elec, [elic]);
        var asset = await AssetAsync(org.Admin, org.Site, "Switchboard");
        await Ok(await PlanAsync(org.Admin, $"/api/assets/{asset}/safety-items", elec));
        var me = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan", userId = org.AdminId })));
        await RecordAsync(org.Admin, me, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);

        var answer = await Phone.ActAsync(org.Admin, "workorder.create", new { title = "Panel trip", assetId = asset, priority = "High" });
        Assert.Equal(("done", AliLeftOff), (Phone.Status(answer), Phone.Message(answer)));
        var wo = await TitledAsync(org, "Panel trip");
        Assert.Empty(await AssigneesAsync(wo));
        Assert.Equal($"Created on the phone Qualifications: {AliItem}.", await NoteAsync(wo));
    }

    /// <summary>
    /// Review fix 1: made in the background for an Arabic reader (a phone, a PM run started from an Arabic page), the stored note is English
    /// throughout, its date too, and is shown in Arabic through its form; the phone's answer is the Arabic sentence with an Arabic date.
    /// </summary>
    [SkippableFact]
    public async Task An_Arabic_request_stores_the_note_in_English()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        var elec = await TypeIdAsync(org, "ELEC");
        await SaveTypeAsync(org.Admin, elec, [elic]);
        var asset = await AssetAsync(org.Admin, org.Site, "Switchboard");
        await Ok(await PlanAsync(org.Admin, $"/api/assets/{asset}/safety-items", elec));
        var me = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan", userId = org.AdminId })));
        await RecordAsync(org.Admin, me, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);

        // The phone, in Arabic.
        var answer = await Ok(await SendAsync(org.Admin, HttpMethod.Post, "/api/tech/actions",
            new { clientId = Guid.NewGuid(), at = DateTimeOffset.UtcNow, type = "workorder.create", payload = new { title = "Panel trip", assetId = asset, priority = "High" } }, "ar"));
        Assert.Equal(("done", AliLeftOffAr), (Phone.Status(answer), Phone.Message(answer)));
        var phoned = await TitledAsync(org, "Panel trip");
        Assert.Empty(await AssigneesAsync(phoned));
        var note = $"Created on the phone Qualifications: {AliItem}.";
        Assert.Equal(note, await NoteAsync(phoned));
        Assert.Equal($"أُنشئ من الهاتف المؤهلات: {AliItemAr}.", StoredText.Show(note, "ar"));

        // A PM run started from an Arabic page.
        var template = await TemplateAsync(org.Admin, "PANEL", ["Open the panel"]);
        var schedule = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, asset: asset, extra: new() { ["code"] = "PM-0001", ["assigneeIds"] = new[] { me } })));
        var run = await Ok(await SendAsync(org.Admin, HttpMethod.Post, "/api/pm/generate", new { until = Iso(Today), scheduleIds = new[] { schedule } }, "ar"));
        var generated = run.GetProperty("results").EnumerateArray().Single().GetProperty("workOrderId").GetGuid();
        Assert.Empty(await AssigneesAsync(generated));
        var pmNote = $"Generated from PM PM-0001 Qualifications: {AliItem}.";
        Assert.Equal(pmNote, await NoteAsync(generated));
        Assert.Equal($"أُنشئ من الصيانة الوقائية PM-0001 المؤهلات: {AliItemAr}.", StoredText.Show(pmNote, "ar"));
    }

    /// <summary>F1: the creation note's forms are tried before the history notes of equal fixed length, so neither takes the other's lines.</summary>
    [Fact]
    public void The_stored_forms_do_not_swallow_each_other()
    {
        // (a) The note alone.
        Assert.Equal($"المؤهلات: {AliItemAr}.", StoredText.Show($"Qualifications: {AliItem}.", "ar"));
        // (b) After the PM's note: both parts in Arabic, the PM's number kept.
        Assert.Equal($"أُنشئ من الصيانة الوقائية PM-0001 المؤهلات: {AliItemAr}.", StoredText.Show($"Generated from PM PM-0001 Qualifications: {AliItem}.", "ar"));
        Assert.Equal($"أُنشئ من الهاتف المؤهلات: {AliItemAr}.", StoredText.Show($"Created on the phone Qualifications: {AliItem}.", "ar"));
        // (c) After the skipped points' note, which follows the PM's note: Arabic throughout.
        Assert.Equal($"أُنشئ من الصيانة الوقائية PM-0001 2 من نقاط العزل في الخطة في موقع آخر ولم تُضَف. المؤهلات: {AliItemAr}.",
            StoredText.Show($"Generated from PM PM-0001 2 isolation points of the plan are on another site and were left out. Qualifications: {AliItem}.", "ar"));
        // Several items, each on its own.
        Assert.Equal($"المؤهلات: {AliItemAr}; {SaraWarnItemAr}.", StoredText.Show($"Qualifications: {AliItem}; {SaraWarnItem}.", "ar"));
        // The PM's note alone is as before.
        Assert.Equal("أُنشئ من الصيانة الوقائية PM-0001", StoredText.Show("Generated from PM PM-0001", "ar"));
    }

    /// <summary>F13: a refusal reads in the reader's language, each sentence translated once.</summary>
    [SkippableFact]
    public async Task A_refusal_is_translated_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence", "رخصة كهربائية");
        var elec = await TypeIdAsync(org, "ELEC");
        await SaveTypeAsync(org.Admin, elec, [elic], "أعمال كهربائية");
        var asset = await AssetAsync(org.Admin, org.Site, "Switchboard");
        await Ok(await PlanAsync(org.Admin, $"/api/assets/{asset}/safety-items", elec));
        var ali = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan" })));
        var omar = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "OMAR", fullName = "Omar Nabil" })));
        await RecordAsync(org.Admin, ali, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        await RecordAsync(org.Admin, omar, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);

        // Through the form: one message per person, each the Arabic sentence.
        var refused = await SendAsync(org.Admin, HttpMethod.Post, "/api/work-orders",
            new { title = "Panel", siteId = org.Site, assetId = asset, assigneeIds = new[] { ali, omar }, priority = "Medium", type = "Corrective" }, "ar");
        Assert.Equal([AliBlockedAr, OmarBlockedAr], await ErrorsAsync(refused, "assigneeIds"));

        // Uncaught, through the general handler: the two sentences each translated on its own, joined by a space; not the whole text at once.
        using (Translator.Use("ar"))
        {
            var state = string.Format(QualificationRules.EndedOn, Translator.Date(EndedOn));
            var blocked = new QualificationBlockedException([
                string.Format(QualificationRules.Block, "Ali Hassan", "أعمال كهربائية", "رخصة كهربائية", state),
                string.Format(QualificationRules.Block, "Omar Nabil", "أعمال كهربائية", "رخصة كهربائية", state),
            ]);
            Assert.Equal($"{AliBlockedAr} {OmarBlockedAr}", blocked.Message);
            Assert.NotEqual(blocked.Message, Translator.T(string.Join(" ", blocked.Messages)));
            var http = new DefaultHttpContext();
            http.Response.Body = new MemoryStream();
            Assert.True(await new ApiExceptionHandler(NullLogger<ApiExceptionHandler>.Instance).TryHandleAsync(http, blocked, CancellationToken.None));
            http.Response.Body.Position = 0;
            var answer = JsonDocument.Parse(http.Response.Body).RootElement;
            Assert.Equal((400, $"{AliBlockedAr} {OmarBlockedAr}"), (http.Response.StatusCode, answer.GetProperty("title").GetString()));
        }
    }

    /// <summary>
    /// F14: a refused approval by a person commits nothing of the work order, not even its number (the transaction rolls back); the request waits and
    /// can still be approved.
    /// </summary>
    [SkippableFact]
    public async Task A_refused_approval_leaves_no_work_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var request = await RequestAsync(r);
        var before = await QueuedAsync(r.Org);
        // Every number sequence of the organization, summed: a number taken and kept by the refusal would show here.
        Task<long> NumbersAsync() => DbAsync(fx, db => db.Database
            .SqlQuery<long>($"SELECT ISNULL(SUM(NextValue), 0) AS Value FROM NumberSequences WHERE TenantId = {r.Org.Tenant}").SingleAsync());
        var numbers = await NumbersAsync();

        Assert.Equal([AliBlocked], await ErrorsAsync(
            await r.Org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { assigneeIds = new[] { r.Ali.Id, r.Sara.Id }, teamId = r.Team }), "assigneeIds"));
        var waiting = await DbAsync(fx, db => db.WorkRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == request));
        Assert.Equal((WorkRequestStatus.New, null, null, null), (waiting.Status, waiting.WorkOrderId, waiting.DecidedAt, waiting.DecisionNote));
        Assert.False(await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().AnyAsync(w => w.WorkRequestId == request)));
        Assert.Equal(before, await QueuedAsync(r.Org));
        Assert.Equal(numbers, await NumbersAsync());

        // Approved without him: made, Sara and the team's members other than her told.
        var approval = await Ok(await r.Org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { assigneeIds = new[] { r.Sara.Id }, teamId = r.Team }));
        // A work order made from a request has no qualification list of its own (no template), so its approval can't warn; the answer still says so.
        Assert.Empty(approval.GetProperty("qualificationWarnings").EnumerateArray());
        var approved = approval.GetProperty("workOrderId").GetGuid();
        await MadeAsync(approved, "Created from work request", [r.Sara], [r.Sara, r.Ali, r.Omar]);
        Assert.Equal(1, await WorkOrderCountAsync(r.Org));

        // A refused form leaves no work order row either, and no number used up.
        numbers = await NumbersAsync();
        Assert.Equal([AliBlocked], await ErrorsAsync(await r.Org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, [r.Ali.Id], asset: r.Asset)), "assigneeIds"));
        Assert.Equal(1, await WorkOrderCountAsync(r.Org));
        Assert.Equal(numbers, await NumbersAsync());
    }

    /// <summary>8.4: a template's qualifications only warn: the work is made with the person on it, the form's answer and the PM's note name the gap.</summary>
    [SkippableFact]
    public async Task Template_warnings_never_refuse()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync(setUp: false);
        var fork = await QualificationAsync(r.Org.Admin, "FORK", "Forklift licence");
        var lift = await TemplateAsync(r.Org.Admin, "LIFT", ["Lift the pallet"], new() { ["qualificationIds"] = new[] { fork } });

        var web = await Ok(await r.Org.Admin.PostAsJsonAsync("/api/work-orders", Work(r, [r.Sara.Id], template: lift)));
        Assert.Equal([$"{SaraWarnItem}."], web.GetProperty("qualificationWarnings").EnumerateArray().Select(w => w.GetString()));
        await MadeAsync(Id(web), null, [r.Sara], [r.Sara]);

        var pm = Schedule(r.Org.Site, lift, Today, asset: r.Asset, extra: new() { ["code"] = "PM-0001", ["assigneeIds"] = new[] { r.Sara.Id } });
        var generated = await GeneratedAsync(r.Org.Admin, Id(await SaveScheduleAsync(r.Org.Admin, pm)));
        await MadeAsync(generated, $"Generated from PM PM-0001 Qualifications: {SaraWarnItem}.", [r.Sara], [r.Sara]);
    }

    /// <summary>Review focus 5: an Arabic reader is refused in Arabic: the names in Arabic where they have one, the words and the date in Arabic.</summary>
    [SkippableFact]
    public async Task An_Arabic_reader_is_refused_in_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence", "رخصة كهربائية");
        var elec = await TypeIdAsync(org, "ELEC");
        await SaveTypeAsync(org.Admin, elec, [elic], "أعمال كهربائية");
        var template = await TemplateAsync(org.Admin, "PANEL", ["Open the panel"]);
        await Ok(await PlanAsync(org.Admin, $"/api/pm-tasks/{template}/safety-items", elec));
        var ali = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan" })));
        await RecordAsync(org.Admin, ali, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);

        var refused = await SendAsync(org.Admin, HttpMethod.Post, "/api/work-orders",
            new { title = "Panel", siteId = org.Site, locationId = org.Location, templateId = template, assigneeIds = new[] { ali }, priority = "Medium", type = "Corrective" }, "ar");
        var message = Assert.Single(await ErrorsAsync(refused, "assigneeIds"));
        Assert.Equal(AliBlockedAr, message);
        Assert.DoesNotMatch("[A-Za-z]", message.Replace("Ali Hassan", ""));
    }

    /// <summary>
    /// Per-record cost (controller ruling 2): in an organization with no active qualification, creation asks "anything set up?" once for the life of
    /// the context, not once per work order, and adds no DetectChanges pass (4 per work order, the count before 0.41.0; never raise it). A
    /// qualification made in the same context is seen: the question is asked again, once. Counted with an EF command interceptor on the context's
    /// own options (every command that reads or writes [Qualifications]) and the change tracker's DetectingAllChanges event.
    /// </summary>
    [SkippableFact]
    public async Task Creation_asks_once_a_context_whether_anything_is_set_up()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        const int Baseline = 4;
        var org = await OrgAsync(fx, emailOn: false);
        var template = await TemplateAsync(org.Admin, "RUN1", ["Look", "Grease"]);
        var asset = await AssetAsync(org.Admin, org.Site, "Run A");
        var ali = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan" })));
        var schedule = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, asset: asset, extra: new() { ["assigneeIds"] = new[] { ali } })));

        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(org.Tenant, null, "PM scheduler");
        var recorder = new CommandRecorder("[Qualifications]");
        var options = new DbContextOptionsBuilder<CmmsDbContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>()).AddInterceptors(recorder).Options;
        await using var db = new CmmsDbContext(options, ctx);
        var s = await db.PmSchedules.Include(x => x.ExtraTasks).Include(x => x.Asset).Include(x => x.Assets).Include(x => x.Calendars).Include(x => x.ExtraMeters)
            .AsSplitQuery().FirstAsync(x => x.Id == schedule);
        var task = await db.PmTasks.AsNoTracking().Include(t => t.Steps).FirstAsync(t => t.Id == template);
        var ct = CancellationToken.None;
        for (var i = 0; i < 5; i++) await PmGenerator.CreateWorkOrderAsync(db, ctx, s, task, Today.AddDays(-i - 1), null, ct); // the run's earlier work
        var detections = 0;
        db.ChangeTracker.DetectingAllChanges += (_, _) => detections++;

        for (var i = 0; i < 3; i++)
        {
            detections = 0;
            var w = await PmGenerator.CreateWorkOrderAsync(db, ctx, s, task, Today.AddDays(i), null, ct);
            Assert.Equal(Baseline, detections);
            Assert.Equal([ali], w.Assignees.Select(a => a.EmployeeId));
        }
        detections = 0;
        var input = new WorkOrderEndpoints.WorkOrderInput("From a template", null, WorkType.Corrective, WorkPriority.Medium, org.Site, null, asset, null, [ali], null, null, null, null,
            TemplateId: template);
        await WorkOrderEndpoints.CreateAsync(db, ctx, input, null, ct, check: CheckMode.Person);
        Assert.Equal(Baseline, detections);
        // Nine work orders, one question.
        Assert.Single(recorder.Seen);

        // A qualification made in this context: asked again on the next work order, then remembered.
        db.Qualifications.Add(new Qualification { Code = "IDLE", Name = "Idle licence", Kind = QualificationKind.Licence });
        await db.SaveChangesAsync(ct);
        var seen = recorder.Seen.Count;
        await PmGenerator.CreateWorkOrderAsync(db, ctx, s, task, Today.AddDays(3), null, ct);
        Assert.Equal(seen + 1, recorder.Seen.Count);
        Assert.True(await QualificationCheck.AnySetUpAsync(db, ct));
        await PmGenerator.CreateWorkOrderAsync(db, ctx, s, task, Today.AddDays(4), null, ct);
        Assert.Equal(seen + 1, recorder.Seen.Count);
        Assert.True(db.ChangeTracker.AutoDetectChangesEnabled);
    }
}
