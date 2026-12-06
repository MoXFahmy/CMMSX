using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 6: the check on the other assignment paths. The edit checks the people it adds, and everyone when the job day moves; bulk "add
/// people" and a group's "add people" skip a row a permit type blocks and list the warnings; the board refuses a blocked drop, move or day move and
/// "Assign to me"; a PM schedule's save names the people generation would leave off. With nothing set up, every answer is as in 0.40.0.
/// </summary>
public class QualificationAssignTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateOnly EndedOn = new(2026, 12, 3);
    /// <summary>Ali's licence: valid from a year ago until ten days from today.</summary>
    private static readonly DateOnly AliEnds = Today.AddDays(10);
    private const string OmarBlocked = "Omar Nabil can't be put on this job. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026.";
    private const string SaraFork = "Sara Adel has no valid Forklift licence for this job: none recorded.";
    private const string OmarFork = "Omar Nabil has no valid Forklift licence for this job: none recorded.";
    private const string AliLeftOffToday = "Ali Hassan has no valid Electrical licence today and will be left off generated work until it is recorded.";

    private static string D(DateOnly d) => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    private static string AliBlocked => $"Ali Hassan can't be put on this job. Electrical work needs a valid Electrical licence: ended on {D(AliEnds)}.";

    // ---------------- Helpers ----------------

    private sealed record Person(Guid Id, Loop.User User);

    /// <summary>A person with a login of their own (a technician), for "Assign to me".</summary>
    private async Task<Person> PersonAsync(Loop.Org org, string code, string fullName)
    {
        var user = await UserAsync(fx, org.Admin, "Technician", name: fullName);
        var id = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code, fullName, email = Addr(code.ToLowerInvariant()), userId = user.Id })));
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

    private static Task<HttpResponseMessage> PlanAsync(HttpClient c, string path, params Guid[] types) =>
        c.PostAsJsonAsync(path, new { items = types.Select(t => new { permitTypeId = t, fromAi = false }).ToArray() });

    private sealed record Rig(Loop.Org Org, Guid Elec, Guid? Elic, Guid Fork, Person Ali, Person Sara, Person Omar);

    /// <summary>
    /// Ali, Sara and Omar, each with a login. A Forklift licence nobody holds. With <paramref name="setUp"/>, the ELEC permit type ("Electrical work")
    /// needs the Electrical licence: Ali's is valid until <see cref="AliEnds"/>, Sara's has no end, Omar's ended on 3 Dec 2026. Without it, the
    /// organization has no qualification at all.
    /// </summary>
    private async Task<Rig> RigAsync(bool setUp = true)
    {
        var org = await OrgAsync(fx, emailOn: false);
        var elec = await TypeIdAsync(org, "ELEC");
        var (ali, sara, omar) = (await PersonAsync(org, "ALI", "Ali Hassan"), await PersonAsync(org, "SARA", "Sara Adel"), await PersonAsync(org, "OMAR", "Omar Nabil"));
        Guid? elic = null;
        var fork = Guid.Empty;
        if (setUp)
        {
            elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
            fork = await QualificationAsync(org.Admin, "FORK", "Forklift licence");
            await SaveTypeAsync(org.Admin, elec, [elic.Value]);
            await RecordAsync(org.Admin, ali.Id, elic.Value, Today.AddYears(-1), AliEnds);
            await RecordAsync(org.Admin, sara.Id, elic.Value, Today.AddYears(-1), null);
            await RecordAsync(org.Admin, omar.Id, elic.Value, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        }
        return new Rig(org, elec, elic, fork, ali, sara, omar);
    }

    private static async Task<Guid> WorkAsync(Loop.Org org, Guid[]? assignees = null, DateOnly? plannedStart = null, DateOnly? due = null, Guid? template = null,
        Guid? location = null, string title = "Panel job") =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title, siteId = org.Site, locationId = location ?? org.Location, templateId = template, assigneeIds = assignees,
            plannedStart = plannedStart is { } p ? Iso(p) : null, dueDate = due is { } d ? Iso(d) : null, priority = "Medium", type = "Corrective",
        })));

    /// <summary>The edit page's body: the same place, priority and type, with these people and this planned day.</summary>
    private static object Edit(Loop.Org org, Guid[] assignees, DateOnly? plannedStart, string title = "Panel job") => new
    {
        title, siteId = org.Site, locationId = org.Location, assigneeIds = assignees, plannedStart = plannedStart is { } p ? Iso(p) : null,
        priority = "Medium", type = "Corrective",
    };

    /// <summary>The work order requires ELEC (written as another person would, after the people were put on it).</summary>
    private Task RequireElecAsync(Guid workOrder) => SafetyRig.RequireAsync(fx, workOrder, "ELEC");

    private static Task<HttpResponseMessage> OwnListAsync(HttpClient c, Guid workOrder, params Guid[] ids) =>
        c.PutAsJsonAsync($"/api/work-orders/{workOrder}/qualifications", new { qualificationIds = ids });

    private static async Task<string[]> ErrorsAsync(HttpResponseMessage r, string field)
    {
        var body = await Bad(r);
        return JsonDocument.Parse(body).RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(m => m.GetString()!).ToArray();
    }

    private static async Task<string?> TitleAsync(HttpResponseMessage r) => JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("title").GetString();

    private Task<List<Guid>> AssigneesAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderAssignees.IgnoreQueryFilters().Where(a => a.WorkOrderId == wo).Select(a => a.EmployeeId).ToListAsync());

    private Task<DateOnly?> PlannedAsync(Guid wo) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).Select(w => w.PlannedStart).SingleAsync());

    private Task<string> NumberAsync(Guid wo) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).Select(w => w.Number).SingleAsync());

    private Task<string> AssetNumberAsync(Guid asset) => DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == asset).Select(a => a.AssetNumber).SingleAsync());

    private static Task<HttpResponseMessage> MoveAsync(HttpClient c, Guid wo, DateOnly? day = null, Guid? from = null, Guid? to = null) =>
        c.PostAsJsonAsync("/api/planning/move", new { workOrderId = wo, day = day is { } d ? Iso(d) : null, fromEmployeeId = from, toEmployeeId = to });

    private static Task<HttpResponseMessage> BulkAddAsync(HttpClient c, Guid[] ids, params Guid[] people) =>
        c.PostAsJsonAsync("/api/work-orders/bulk", new { ids, addAssigneeIds = people });

    private static (Guid Id, string Number, string Reason)[] Entries(JsonElement list) =>
        list.EnumerateArray().Select(e => (e.GetProperty("id").GetGuid(), e.GetProperty("number").GetString()!, e.GetProperty("reason").GetString()!)).ToArray();

    private static string[] Names(JsonElement answer) => answer.EnumerateObject().Select(p => p.Name).ToArray();

    /// <summary>A group PM on <paramref name="assets"/> from <paramref name="template"/>, nobody on it, generated today: the group and its work orders by asset.</summary>
    private async Task<(Guid Group, Dictionary<Guid, Guid> ByAsset)> GroupAsync(Loop.Org org, Guid template, Guid[] assets, string code)
    {
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, assets: assets, extra: new() { ["code"] = code, ["multiAssetMode"] = "Group" })));
        var group = (await GenerateAsync(org.Admin, Today, pm)).EnumerateArray().Single().GetProperty("groupId").GetGuid();
        var children = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.GroupId == group).Select(w => new { w.Id, w.AssetId }).ToListAsync());
        return (group, children.ToDictionary(c => c.AssetId!.Value, c => c.Id));
    }

    private Task<bool> NewTablesEmptyAsync(Guid tenant) =>
        DbAsync(fx, async db =>
            !await db.Qualifications.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.EmployeeQualifications.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant));

    // ---------------- Tests ----------------

    /// <summary>8.1: without a qualification, every path answers as 0.40.0 did, with the new lists empty.</summary>
    [SkippableFact]
    public async Task Nothing_set_up_changes_nothing_on_assignment()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync(setUp: false);
        var (org, ali, sara, omar) = (r.Org, r.Ali, r.Sara, r.Omar);

        // The edit: the answer keeps its id and adds an empty list.
        var edited = await WorkAsync(org, [ali.Id], Today.AddDays(2));
        var put = await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{edited}", Edit(org, [ali.Id, sara.Id], Today.AddDays(5), "Panel job, moved")));
        Assert.Equal(["id", "qualificationWarnings"], Names(put));
        Assert.Equal(edited, Id(put));
        Assert.Empty(put.GetProperty("qualificationWarnings").EnumerateArray());
        Assert.Equal(new[] { ali.Id, sara.Id }.Order(), (await AssigneesAsync(edited)).Order());

        // Bulk: a cancelled row skipped as before, two updated, nothing held, no warnings.
        var one = await WorkAsync(org, title: "One");
        var two = await WorkAsync(org, [ali.Id], title: "Two");
        var cancelled = await WorkAsync(org, title: "Gone");
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{cancelled}/status", new { status = "Cancelled", cancelReasonId = await AnyCancelReasonAsync(org.Admin), note = "Not needed" }));
        var bulk = await Ok(await BulkAddAsync(org.Admin, [one, two, cancelled], omar.Id));
        Assert.Equal(["updated", "skipped", "held", "warnings"], Names(bulk));
        Assert.Equal(2, bulk.GetProperty("updated").GetInt32());
        Assert.Equal([(cancelled, await NumberAsync(cancelled), "Reopen it first.")], Entries(bulk.GetProperty("skipped")));
        Assert.Empty(bulk.GetProperty("held").EnumerateArray());
        Assert.Empty(bulk.GetProperty("warnings").EnumerateArray());

        // A group: a finished work order left alone as before; the new lists empty.
        var template = await TemplateAsync(org.Admin, "PLAIN", ["Look"]);
        var (a, b) = (await AssetAsync(org.Admin, org.Site, "Fan A"), await AssetAsync(org.Admin, org.Site, "Fan B"));
        var (group, byAsset) = await GroupAsync(org, template, [a, b], "PM-0001");
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{byAsset[b]}/status", new { status = "Completed", completionNotes = "Done" }));
        var assigned = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-groups/{group}/assign", new { employeeIds = new[] { sara.Id } }));
        Assert.Equal(["assigned", "leftAlone", "message", "skipped", "warnings"], Names(assigned));
        Assert.Equal(1, assigned.GetProperty("assigned").GetInt32());
        var finished = await NumberAsync(byAsset[b]);
        Assert.Equal([finished], assigned.GetProperty("leftAlone").EnumerateArray().Select(n => n.GetString()));
        Assert.Equal($"Left alone (finished or hours logged): {finished}.", assigned.GetProperty("message").GetString());
        Assert.Empty(assigned.GetProperty("skipped").EnumerateArray());
        Assert.Empty(assigned.GetProperty("warnings").EnumerateArray());

        // The board: a drop, a day move past the due date and "Assign to me" give the warnings they gave.
        var dropped = await WorkAsync(org, due: Today.AddDays(1), title: "Drop");
        Assert.Equal(JsonValueKind.Null, (await Ok(await MoveAsync(org.Admin, dropped, to: sara.Id))).GetProperty("warning").ValueKind);
        Assert.Equal($"Planned after its due date ({D(Today.AddDays(1))}).",
            (await Ok(await MoveAsync(org.Admin, dropped, day: Today.AddDays(3)))).GetProperty("warning").GetString());
        var free = await WorkAsync(org, title: "Free");
        Assert.Equal(JsonValueKind.Null, (await Ok(await ali.User.Client.PostAsJsonAsync("/api/planning/take", new { workOrderId = free }))).GetProperty("warning").ValueKind);
        Assert.Equal([ali.Id], await AssigneesAsync(free));

        // A PM's save: no warnings.
        var pm = await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, asset: a, extra: new() { ["code"] = "PM-0002", ["assigneeIds"] = new[] { ali.Id } }));
        Assert.Empty(pm.GetProperty("warnings").EnumerateArray());

        Assert.True(await NewTablesEmptyAsync(org.Tenant));
    }

    /// <summary>8.5: the edit checks only the people it adds, unless the planned day moves; then everyone, on the new day.</summary>
    [SkippableFact]
    public async Task PUT_checks_only_people_added_unless_the_day_moves()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        // Ali was put on before ELEC was required; on the planned day his licence has ended.
        var w = await WorkAsync(org, [r.Ali.Id], Today.AddDays(12));
        await RequireElecAsync(w);

        // Another field changes: he isn't checked again.
        var titled = await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{w}", Edit(org, [r.Ali.Id], Today.AddDays(12), "Panel job, renamed")));
        Assert.Empty(titled.GetProperty("qualificationWarnings").EnumerateArray());

        // Adding Omar: only Omar is checked, and refused.
        Assert.Equal([OmarBlocked], await ErrorsAsync(await org.Admin.PutAsJsonAsync($"/api/work-orders/{w}", Edit(org, [r.Ali.Id, r.Omar.Id], Today.AddDays(12))), "assigneeIds"));
        Assert.Equal([r.Ali.Id], await AssigneesAsync(w));

        // The day moves (still after his licence ends): everyone is checked on the new day, and the edit is refused.
        Assert.Equal([AliBlocked], await ErrorsAsync(await org.Admin.PutAsJsonAsync($"/api/work-orders/{w}", Edit(org, [r.Ali.Id], Today.AddDays(11))), "assigneeIds"));
        Assert.Equal(Today.AddDays(12), await PlannedAsync(w));

        // To a day his licence covers: saved; Sara added on it too.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{w}", Edit(org, [r.Ali.Id, r.Sara.Id], Today.AddDays(5))));
        Assert.Equal(Today.AddDays(5), await PlannedAsync(w));
        Assert.Equal(2, (await AssigneesAsync(w)).Count);
    }

    /// <summary>8.4: a warn-level gap of a person added is saved and named in the answer.</summary>
    [SkippableFact]
    public async Task PUT_answers_warnings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var w = await WorkAsync(r.Org);
        await Ok(await OwnListAsync(r.Org.Admin, w, r.Fork));

        var answer = await Ok(await r.Org.Admin.PutAsJsonAsync($"/api/work-orders/{w}", Edit(r.Org, [r.Sara.Id], null)));
        Assert.Equal([SaraFork], answer.GetProperty("qualificationWarnings").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal([r.Sara.Id], await AssigneesAsync(w));
    }

    /// <summary>The own list is returned as stored (<c>ownIds</c>): an id a required permit type also needs and an inactive id both survive a web-style PUT that adds a third.</summary>
    [SkippableFact]
    public async Task Own_list_keeps_masked_and_inactive_ids_when_the_web_adds_one()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var gone = await QualificationAsync(r.Org.Admin, "GONE", "Retired licence");
        var w = await WorkAsync(r.Org);
        await Ok(await OwnListAsync(r.Org.Admin, w, r.Elic!.Value, gone));
        await RequireElecAsync(w); // ELEC needs ELIC, so the own ELIC is shown as a permit-type need
        await DbAsync(fx, async db => { (await db.Qualifications.IgnoreQueryFilters().SingleAsync(q => q.Id == gone)).IsActive = false; await db.SaveChangesAsync(); return 0; });

        var detail = (await Ok(await r.Org.Admin.GetAsync($"/api/work-orders/{w}"))).GetProperty("qualifications");
        var own = detail.GetProperty("ownIds").EnumerateArray().Select(x => x.GetGuid()).ToList();
        Assert.Equivalent(new[] { r.Elic!.Value, gone }, own);

        await Ok(await OwnListAsync(r.Org.Admin, w, [.. own, r.Fork]));
        var after = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(x => x.Id == w).Select(x => x.QualificationIds).SingleAsync());
        Assert.Equivalent(new[] { r.Elic!.Value, gone, r.Fork }, after!);
    }

    /// <summary>8.2, 8.4: bulk "add people" skips the row a permit type blocks, with the sentence, updates the rest and lists their warnings.</summary>
    [SkippableFact]
    public async Task Bulk_skips_blocked_rows_and_lists_warnings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var lift = await TemplateAsync(org.Admin, "LIFT", ["Lift the pallet"], new() { ["qualificationIds"] = new[] { r.Fork } });
        var electrical = await WorkAsync(org, title: "Panel");
        await RequireElecAsync(electrical);
        var plain = await WorkAsync(org, title: "Plain");
        var forklift = await WorkAsync(org, template: lift, title: "Forklift");

        var answer = await Ok(await BulkAddAsync(org.Admin, [electrical, plain, forklift], r.Omar.Id));
        Assert.Equal(2, answer.GetProperty("updated").GetInt32());
        Assert.Equal([(electrical, await NumberAsync(electrical), OmarBlocked)], Entries(answer.GetProperty("skipped")));
        Assert.Empty(answer.GetProperty("held").EnumerateArray());
        Assert.Equal([(forklift, await NumberAsync(forklift), OmarFork)], Entries(answer.GetProperty("warnings")));
        Assert.Empty(await AssigneesAsync(electrical));
        Assert.Equal([r.Omar.Id], await AssigneesAsync(plain));
        Assert.Equal([r.Omar.Id], await AssigneesAsync(forklift));
    }

    /// <summary>8.2, 8.4: a group's "add people" skips the work order a permit type blocks and lists the warnings of those it adds to.</summary>
    [SkippableFact]
    public async Task Group_add_skips_blocked_work_orders()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var lift = await TemplateAsync(org.Admin, "LIFT", ["Lift the pallet"], new() { ["qualificationIds"] = new[] { r.Fork } });
        var switchboard = await AssetAsync(org.Admin, org.Site, "Switchboard");
        await Ok(await PlanAsync(org.Admin, $"/api/assets/{switchboard}/safety-items", r.Elec));
        var feeder = await AssetAsync(org.Admin, org.Site, "Feeder");
        var (group, byAsset) = await GroupAsync(org, lift, [switchboard, feeder], "PM-0001");

        var answer = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-groups/{group}/assign", new { employeeIds = new[] { r.Omar.Id } }));
        Assert.Equal(1, answer.GetProperty("assigned").GetInt32());
        Assert.Empty(answer.GetProperty("leftAlone").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("message").ValueKind);
        Assert.Equal([(byAsset[switchboard], await NumberAsync(byAsset[switchboard]), OmarBlocked)], Entries(answer.GetProperty("skipped")));
        Assert.Equal([(byAsset[feeder], await NumberAsync(byAsset[feeder]), OmarFork)], Entries(answer.GetProperty("warnings")));
        Assert.Empty(await AssigneesAsync(byAsset[switchboard]));
        Assert.Equal([r.Omar.Id], await AssigneesAsync(byAsset[feeder]));
    }

    /// <summary>8.2, 8.5: the board refuses a blocked drop, a day move past someone's licence and a move to a blocked person; a warning joins the text.</summary>
    [SkippableFact]
    public async Task The_board_refuses_a_blocked_drop_and_a_day_move()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;

        // A drop of Omar on the ELEC job: refused before any change.
        var drop = await WorkAsync(org, title: "Drop");
        await RequireElecAsync(drop);
        Assert.Equal(OmarBlocked, await TitleAsync(await MoveAsync(org.Admin, drop, to: r.Omar.Id)));
        Assert.Empty(await AssigneesAsync(drop));

        // Moving Ali's job to the day after his licence ends: refused, the day kept; within it: moved.
        var day = await WorkAsync(org, [r.Ali.Id], Today.AddDays(2), title: "Day");
        await RequireElecAsync(day);
        Assert.Equal(AliBlocked, await TitleAsync(await MoveAsync(org.Admin, day, day: AliEnds.AddDays(1))));
        Assert.Equal(Today.AddDays(2), await PlannedAsync(day));
        await Ok(await MoveAsync(org.Admin, day, day: AliEnds));
        Assert.Equal(AliEnds, await PlannedAsync(day));

        // Moving the job from Sara to Ali on a day his licence doesn't cover: refused, Sara stays.
        var swap = await WorkAsync(org, [r.Sara.Id], Today.AddDays(12), title: "Swap");
        await RequireElecAsync(swap);
        Assert.Equal(AliBlocked, await TitleAsync(await MoveAsync(org.Admin, swap, from: r.Sara.Id, to: r.Ali.Id)));
        Assert.Equal([r.Sara.Id], await AssigneesAsync(swap));

        // A warn-level gap: moved, the sentence after the due-date text.
        var fork = await WorkAsync(org, due: Today.AddDays(1), title: "Pallets");
        await Ok(await OwnListAsync(org.Admin, fork, r.Fork));
        var moved = await Ok(await MoveAsync(org.Admin, fork, day: Today.AddDays(3), to: r.Sara.Id));
        Assert.Equal($"Planned after its due date ({D(Today.AddDays(1))}). {SaraFork}", moved.GetProperty("warning").GetString());
        Assert.Equal([r.Sara.Id], await AssigneesAsync(fork));
    }

    /// <summary>8.2: "Assign to me" is refused for a person a permit type blocks; a warn-level gap is taken with the warning.</summary>
    [SkippableFact]
    public async Task Take_is_refused_for_a_blocked_person()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var job = await WorkAsync(r.Org, title: "Panel");
        await RequireElecAsync(job);

        Assert.Equal(OmarBlocked, await TitleAsync(await r.Omar.User.Client.PostAsJsonAsync("/api/planning/take", new { workOrderId = job })));
        Assert.Empty(await AssigneesAsync(job));
        await Ok(await r.Sara.User.Client.PostAsJsonAsync("/api/planning/take", new { workOrderId = job }));
        Assert.Equal([r.Sara.Id], await AssigneesAsync(job));

        var pallets = await WorkAsync(r.Org, title: "Pallets");
        await Ok(await OwnListAsync(r.Org.Admin, pallets, r.Fork));
        var taken = await Ok(await r.Sara.User.Client.PostAsJsonAsync("/api/planning/take", new { workOrderId = pallets }));
        Assert.Equal(SaraFork, taken.GetProperty("warning").GetString());
        Assert.Equal([r.Sara.Id], await AssigneesAsync(pallets));
    }

    /// <summary>
    /// 8.6: a planner limited to a branch is refused as anyone is, on the edit, bulk and the board; and the batch check reads the requirements of
    /// work outside their branch, which their own filter hides.
    /// </summary>
    [SkippableFact]
    public async Task The_lifted_load_holds_for_a_branch_planner()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var org = r.Org;
        var yard = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/locations",
            new { siteId = org.Site, code = "L2", name = "Yard", type = "Building", criticality = "Medium", isActive = true })));
        var inBranch = await WorkAsync(org, title: "In the hall");
        var outside = await WorkAsync(org, location: yard, title: "In the yard");
        await RequireElecAsync(inBranch);
        await RequireElecAsync(outside);
        var (planner, _) = await SiteAccessTests.UserAsync(fx, org.Admin, "Maintenance Manager", [org.Site], [org.Location]);

        Assert.Equal([OmarBlocked], await ErrorsAsync(await planner.PutAsJsonAsync($"/api/work-orders/{inBranch}", Edit(org, [r.Omar.Id], null)), "assigneeIds"));
        var bulk = await Ok(await BulkAddAsync(planner, [inBranch], r.Omar.Id));
        Assert.Equal([(inBranch, await NumberAsync(inBranch), OmarBlocked)], Entries(bulk.GetProperty("skipped")));
        Assert.Equal(OmarBlocked, await TitleAsync(await MoveAsync(planner, inBranch, to: r.Omar.Id)));
        Assert.Empty(await AssigneesAsync(inBranch));

        var branch = await DbAsync(fx, db => db.Locations.IgnoreQueryFilters().Where(l => l.Id == org.Location).Select(l => l.Path).SingleAsync());
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        await using var admin = new CmmsDbContext(options, new FixedTenantContext(org.Tenant, null, "Test"));
        await using var limited = new CmmsDbContext(options, new FixedTenantContext(org.Tenant, null, "Test", siteIds: [org.Site], branchPaths: [branch]));
        var works = await admin.WorkOrders.AsNoTracking().Include(w => w.Assignees).Where(w => w.Id == inBranch || w.Id == outside).ToListAsync();
        Assert.False(await limited.WorkOrderPermitRequirements.AnyAsync(x => x.WorkOrderId == outside));
        var checks = await QualificationCheck.ForManyAsync(limited, works.Select(w => new CheckJob(w, [r.Omar.Id])).ToList(), DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.All(new[] { inBranch, outside }, id => Assert.Equal([OmarBlocked], checks[id].Blocks.Select(p => p.BlockText())));
    }

    /// <summary>
    /// The batch check of bulk and group "add people" (per-record cost): with nothing set up, one question about qualifications and no
    /// DetectChanges pass, however many rows; set up, the same number of commands for one row as for three.
    /// </summary>
    [SkippableFact]
    public async Task The_batch_check_costs_the_same_for_any_number_of_rows()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var omar = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "OMAR", fullName = "Omar Nabil" })));
        var ids = new List<Guid>();
        for (var n = 0; n < 3; n++) ids.Add(await WorkAsync(org, title: $"Job {n}"));
        using var scope = fx.Factory!.Services.CreateScope();
        var baseOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var ct = CancellationToken.None;

        async Task<(int Qualifications, int All, int Detections, IReadOnlyDictionary<Guid, CheckResult> Result)> RunAsync(IReadOnlyList<Guid> rows)
        {
            var (marked, every) = (new CommandRecorder("[Qualifications]"), new CommandRecorder(""));
            var options = new DbContextOptionsBuilder<CmmsDbContext>(baseOptions).AddInterceptors(marked, every).Options;
            await using var db = new CmmsDbContext(options, new FixedTenantContext(org.Tenant, null, "Test"));
            var works = await db.WorkOrders.Include(w => w.Assignees).Where(w => rows.Contains(w.Id)).ToListAsync(ct);
            var detections = 0;
            db.ChangeTracker.DetectingAllChanges += (_, _) => detections++;
            var (before, beforeAll) = (marked.Seen.Count, every.Seen.Count);
            var result = await QualificationCheck.ForManyAsync(db, works.Select(w => new CheckJob(w, [omar])).ToList(), DateTimeOffset.UtcNow, ct);
            // Asked again in the same context: remembered.
            await QualificationCheck.ForManyAsync(db, works.Select(w => new CheckJob(w, [omar])).ToList(), DateTimeOffset.UtcNow, ct);
            return (marked.Seen.Count - before, every.Seen.Count - beforeAll, detections, result);
        }

        var nothing = await RunAsync(ids);
        Assert.Equal((1, 1, 0), (nothing.Qualifications, nothing.All, nothing.Detections));
        Assert.Empty(nothing.Result);

        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        await SaveTypeAsync(org.Admin, await TypeIdAsync(org, "ELEC"), [elic]);
        foreach (var id in ids) await RequireElecAsync(id);
        var one = await RunAsync(ids.Take(1).ToList());
        var three = await RunAsync(ids);
        Assert.Equal(0, three.Detections);
        Assert.Equal(one.All, three.All);
        Assert.All(ids, id => Assert.Equal(new[] { omar }, three.Result[id].Blocked));

        // A batch spans one organization's saved work: another organization's, or work not saved to one, is a programming error, not "nothing to check".
        await using var context = new CmmsDbContext(baseOptions, new FixedTenantContext(org.Tenant, null, "Test"));
        var saved = await context.WorkOrders.AsNoTracking().FirstAsync(w => w.Id == ids[0], ct);
        var elsewhere = new WorkOrder { Number = "X-1", Title = "Elsewhere", TenantId = Guid.NewGuid() };
        var unsaved = new WorkOrder { Number = "X-2", Title = "Not saved" };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            QualificationCheck.ForManyAsync(context, [new CheckJob(saved, [omar]), new CheckJob(elsewhere, [omar])], DateTimeOffset.UtcNow, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => QualificationCheck.ForManyAsync(context, [new CheckJob(unsaved, [omar])], DateTimeOffset.UtcNow, ct));
    }

    /// <summary>
    /// Spec "Exact values", F12: a PM's save names each assignee a permit type of its plan would leave off, on a single-asset PM and on rounds whose
    /// templates all have steps (both used to return early), after the no-steps warning when there is one; it saves. A gap of a template's list
    /// only warns (the person is kept on generated work).
    /// </summary>
    [SkippableFact]
    public async Task Schedule_edit_warns()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        var fork = await QualificationAsync(org.Admin, "FORK", "Forklift licence");
        var elec = await TypeIdAsync(org, "ELEC");
        await SaveTypeAsync(org.Admin, elec, [elic]);
        var ali = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan" })));
        var sara = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "SARA", fullName = "Sara Adel" })));
        await RecordAsync(org.Admin, ali, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        await RecordAsync(org.Admin, sara, elic, Today.AddYears(-1), null);
        var panel = await TemplateAsync(org.Admin, "PANEL", ["Open the panel"]);
        await Ok(await PlanAsync(org.Admin, $"/api/pm-tasks/{panel}/safety-items", elec));
        var (a, b) = (await AssetAsync(org.Admin, org.Site, "Switchboard"), await AssetAsync(org.Admin, org.Site, "Feeder"));
        Dictionary<string, object?> Extra(string code, Dictionary<string, object?>? more = null)
        {
            var extra = new Dictionary<string, object?> { ["code"] = code, ["assigneeIds"] = new[] { ali, sara } };
            foreach (var (k, v) in more ?? []) extra[k] = v;
            return extra;
        }

        // A single-asset PM: saved, Ali named; the edit names him again.
        var body = Schedule(org.Site, panel, Today, asset: a, extra: Extra("PM-0001"));
        var single = await SaveScheduleAsync(org.Admin, body);
        Assert.Equal([AliLeftOffToday], single.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        Assert.True(await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AnyAsync(s => s.Id == Id(single))));
        var edited = await Ok(await org.Admin.PutAsJsonAsync($"/api/pm-schedules/{Id(single)}", body));
        Assert.Equal([AliLeftOffToday], edited.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));

        // A round whose templates all have steps.
        var round = await SaveScheduleAsync(org.Admin, Schedule(org.Site, panel, Today, assets: [a, b], extra: Extra("PM-0002")));
        Assert.Equal([AliLeftOffToday], round.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));

        // A round asset's own template without steps: the no-steps warning first, then the qualification one.
        var empty = await TemplateAsync(org.Admin, "EMPTY", []);
        var stepless = await SaveScheduleAsync(org.Admin, Schedule(org.Site, panel, Today, assets: [a, b],
            extra: Extra("PM-0003", new() { ["assetTemplates"] = new[] { new { assetId = b, pmTaskId = (Guid?)empty } } })));
        Assert.Equal([$"These assets get no checklist steps: {await AssetNumberAsync(b)}.", AliLeftOffToday],
            stepless.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));

        // A round asset's own template lists the Forklift licence: Sara is kept on the work, so she is warned, not told she'll be left off.
        var lift = await TemplateAsync(org.Admin, "LIFT", ["Lift"], new() { ["qualificationIds"] = new[] { fork } });
        var listed = await SaveScheduleAsync(org.Admin, Schedule(org.Site, panel, Today, assets: [a, b],
            extra: Extra("PM-0004", new() { ["assetTemplates"] = new[] { new { assetId = b, pmTaskId = (Guid?)lift } } })));
        Assert.Equal([AliLeftOffToday, SaraFork], listed.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));

        // Only the assets generation covers: an inactive asset's own Forklift template adds nothing.
        var hoist = await AssetAsync(org.Admin, org.Site, "Hoist");
        await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(x => x.Id == hoist).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, AssetStatus.Inactive)));
        var uncovered = await SaveScheduleAsync(org.Admin, Schedule(org.Site, panel, Today, assets: [a, hoist],
            extra: Extra("PM-0005", new() { ["assetTemplates"] = new[] { new { assetId = hoist, pmTaskId = (Guid?)lift } } })));
        Assert.Equal([AliLeftOffToday], uncovered.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));

        // A group PM: each child copies its asset's plan, so a permit type only an asset's plan requires names Ali too.
        var plain = await TemplateAsync(org.Admin, "PLAIN", ["Look"]);
        var breaker = await AssetAsync(org.Admin, org.Site, "Breaker");
        await Ok(await PlanAsync(org.Admin, $"/api/assets/{breaker}/safety-items", elec));
        var group = await SaveScheduleAsync(org.Admin, Schedule(org.Site, plain, Today, assets: [breaker, b],
            extra: Extra("PM-0006", new() { ["multiAssetMode"] = "Group" })));
        Assert.Equal([AliLeftOffToday], group.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));

        // A group PM whose covered assets all have their own template: no child uses the PM template's plan, so nobody is named for it ...
        var allOwn = await SaveScheduleAsync(org.Admin, Schedule(org.Site, panel, Today, assets: [a, b], extra: Extra("PM-0007", new()
        {
            ["multiAssetMode"] = "Group",
            ["assetTemplates"] = new[] { new { assetId = a, pmTaskId = (Guid?)plain }, new { assetId = b, pmTaskId = (Guid?)plain } },
        })));
        Assert.Empty(allOwn.GetProperty("warnings").EnumerateArray());
        // ... while one asset without its own template takes the PM template, plan and all.
        var oneShared = await SaveScheduleAsync(org.Admin, Schedule(org.Site, panel, Today, assets: [a, b], extra: Extra("PM-0008", new()
        {
            ["multiAssetMode"] = "Group",
            ["assetTemplates"] = new[] { new { assetId = a, pmTaskId = (Guid?)plain } },
        })));
        Assert.Equal([AliLeftOffToday], oneShared.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
    }
}
