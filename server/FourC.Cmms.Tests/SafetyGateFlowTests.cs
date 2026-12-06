using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Ck13;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;
using static FourC.Cmms.Tests.Pm12;
using static FourC.Cmms.Tests.SafetyRig;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 4: one start gate on every path, completion's gate, reopen holds (B1) and the lifted load (B5).</summary>
public class SafetyGateFlowTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string NoPermit = "This work can't start until its permit is issued: Hot work: no permit requested.";
    private const string ReopenNote = "Reopened and put on hold: Hot work: no permit requested.";
    private const string Breaker = "MCC-2 breaker 14";

    private static DateTimeOffset Ago(int minutes)
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        return new DateTimeOffset(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    private static async Task<Guid> WorkAsync(Loop.Org org, Guid? template = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Weld the rail", siteId = org.Site, locationId = org.Location, priority = "Medium", type = "Corrective", templateId = template,
        })));

    /// <summary>A work order that requires a hot-work permit.</summary>
    private async Task<Guid> HotWorkAsync(Loop.Org org, Guid? template = null)
    {
        var wo = await WorkAsync(org, template);
        await RequireAsync(fx, wo, "HOT");
        return wo;
    }

    private Task<Guid> IssueAsync(Guid wo) => PermitAsync(fx, wo, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(7));

    private static Task<HttpResponseMessage> MoveAsync(HttpClient c, Guid wo, object body) => c.PostAsJsonAsync($"/api/work-orders/{wo}/status", body);

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid wo) => await Ok(await c.GetAsync($"/api/work-orders/{wo}"));

    private static async Task<string> StatusAsync(HttpClient c, Guid wo) => (await DetailAsync(c, wo)).GetProperty("status").GetString()!;

    private static async Task CompleteAsync(HttpClient c, Guid wo) => await Ok(await MoveAsync(c, wo, new { status = "Completed", completionNotes = "Done" }));

    /// <summary>The 400's field errors.</summary>
    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage r) => JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("errors").Clone();

    private static List<string?> Texts(JsonElement errors, string field) => errors.GetProperty(field).EnumerateArray().Select(m => m.GetString()).ToList();

    private static async Task<bool> NotedAsync(HttpClient c, Guid wo, string note) =>
        (await Ok(await c.GetAsync($"/api/work-orders/{wo}/activity"))).EnumerateArray().Any(a => a.TryGetProperty("body", out var b) && b.GetString() == note);

    private Task<List<Guid>> StepIdsAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.WorkOrderId == wo).OrderBy(t => t.Sequence).Select(t => t.Id).ToListAsync());

    /// <summary>A group of two work orders generated today, each requiring hot work unless <paramref name="require"/> is false.</summary>
    private async Task<(Guid Group, List<Guid> Children)> HotGroupAsync(Loop.Org org, bool require = true)
    {
        var a = await AssetAsync(org.Admin, org.Site, "Rail A");
        var b = await AssetAsync(org.Admin, org.Site, "Rail B");
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, await TemplateAsync(org.Admin, $"G{Guid.NewGuid():N}"[..8]), Today, assets: [a, b],
            extra: new() { ["multiAssetMode"] = "Group", ["name"] = "Rails" })));
        var group = (await GenerateAsync(org.Admin, Today, pm)).EnumerateArray().Single().GetProperty("groupId").GetGuid();
        var children = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.GroupId == group).OrderBy(w => w.Number).Select(w => w.Id).ToListAsync());
        if (require) foreach (var child in children) await RequireAsync(fx, child, "HOT");
        return (group, children);
    }

    [SkippableFact]
    public async Task A_hot_work_job_is_refused_on_every_start_path_until_its_permit_is_issued()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["autoStartWork"] = true);
        var me = (await EmployeeAsync(org.Admin, $"ME{Guid.NewGuid():N}"[..8], userId: org.AdminId)).Id;
        var steps = await TypedTemplateAsync(org.Admin, "HW", [new { description = "Grind", type = "Check", followUp = "None" }, new { description = "Weld", type = "Check", followUp = "None" }]);
        var web = await HotWorkAsync(org);
        var phone = await HotWorkAsync(org);
        var bulk = await HotWorkAsync(org);
        var ticked = await HotWorkAsync(org, steps);
        var laboured = await HotWorkAsync(org);
        var (group, children) = await HotGroupAsync(org);

        var errors = await ErrorsAsync(await MoveAsync(org.Admin, web, new { status = "InProgress" }));
        Assert.Equal(["safety"], errors.EnumerateObject().Select(p => p.Name));
        Assert.Equal([NoPermit], Texts(errors, "safety"));
        var answer = await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, phone);
        Assert.Equal(("rejected", NoPermit), (Status(answer), Message(answer)));
        var bulked = await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { bulk }, status = new { status = "InProgress" } }));
        Assert.Equal(0, bulked.GetProperty("updated").GetInt32());
        Assert.Equal(NoPermit, Assert.Single(bulked.GetProperty("skipped").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Empty(bulked.GetProperty("held").EnumerateArray());
        var grouped = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-groups/{group}/status", new { status = "InProgress" }));
        Assert.Equal(0, grouped.GetProperty("changed").GetInt32());
        Assert.Equal([NoPermit, NoPermit], grouped.GetProperty("refused").EnumerateArray().Select(r => r.GetProperty("reason").GetString()));
        var stepIds = await StepIdsAsync(ticked);
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{ticked}/tasks/{stepIds[0]}", new { answer = "Ok" }));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{laboured}/labor", new { employeeId = me, workDate = Iso(Today), hours = 1, overtimeHours = 0 }));
        foreach (var wo in new[] { web, phone, bulk, ticked, laboured }.Concat(children)) Assert.Equal("Open", await StatusAsync(org.Admin, wo));

        // Issued an hour ago, valid for seven more: every path starts.
        foreach (var wo in new[] { web, phone, bulk, ticked, laboured }.Concat(children)) await IssueAsync(wo);
        Assert.Equal("InProgress", (await Ok(await MoveAsync(org.Admin, web, new { status = "InProgress" }))).GetProperty("status").GetString());
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, phone)));
        Assert.Equal(1, (await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { bulk }, status = new { status = "InProgress" } })))
            .GetProperty("updated").GetInt32());
        Assert.Equal(2, (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-groups/{group}/status", new { status = "InProgress" }))).GetProperty("changed").GetInt32());
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{ticked}/tasks/{stepIds[1]}", new { answer = "Ok" }));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{laboured}/labor", new { employeeId = me, workDate = Iso(Today), hours = 1, overtimeHours = 0 }));
        foreach (var wo in new[] { web, phone, bulk, ticked, laboured }.Concat(children)) Assert.Equal("InProgress", await StatusAsync(org.Admin, wo));
    }

    [SkippableFact]
    public async Task An_offline_start_queued_before_the_issue_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await HotWorkAsync(org);
        await PermitAsync(fx, wo, "HOT", PermitStatus.Issued, Ago(10), DateTimeOffset.UtcNow.AddHours(7));

        var early = await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, wo, at: Ago(15));
        Assert.Equal(("rejected", "This work can't start until its permit is issued: Hot work: PTW-00001 was issued after this start."), (Status(early), Message(early)));
        var at = Ago(5);
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, wo, at: at)));
        var detail = await DetailAsync(org.Admin, wo);
        Assert.Equal("InProgress", detail.GetProperty("status").GetString());
        Assert.Equal(at, detail.GetProperty("startedAt").GetDateTimeOffset());
    }

    [SkippableFact]
    public async Task An_expired_permit_is_refused_before_the_sweep_runs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await HotWorkAsync(org);
        await PermitAsync(fx, wo, "HOT", PermitStatus.Issued, Ago(8 * 60), Ago(1));
        var errors = await ErrorsAsync(await MoveAsync(org.Admin, wo, new { status = "InProgress" }));
        Assert.Equal(["This work can't start until its permit is issued: Hot work: PTW-00001 has expired."], Texts(errors, "safety"));
        Assert.Equal("Open", await StatusAsync(org.Admin, wo));
    }

    [SkippableFact]
    public async Task Locks_must_be_on_and_checked_at_the_start_time()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        await IsolationAsync(fx, wo, Breaker, applied: Ago(20), verified: Ago(10));

        var early = await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, wo, at: Ago(15));
        Assert.Equal(("rejected", "This work can't start until its locks are on and checked: MCC-2 breaker 14: not checked."), (Status(early), Message(early)));
        var at = Ago(5);
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, wo, at: at)));
        Assert.Equal(at, (await DetailAsync(org.Admin, wo)).GetProperty("startedAt").GetDateTimeOffset());
    }

    [SkippableFact]
    public async Task Completion_needs_the_permit_once_and_a_full_lock_cycle()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await HotWorkAsync(org);
        var row = await IsolationAsync(fx, wo, Breaker);
        var done = new { status = "Completed", completionNotes = "Rail welded" };

        var never = await ErrorsAsync(await MoveAsync(org.Admin, wo, done));
        Assert.Equal(
        [
            "This work needs its permit before it can be completed: Hot work.",
            "Every lock must go on, be checked, come off and be signed off before the work is completed: MCC-2 breaker 14: never applied.",
        ], Texts(never, "safety"));

        var t = Ago(120);
        await DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().Where(i => i.Id == row).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.AppliedAt, t).SetProperty(i => i.VerifiedAt, t.AddMinutes(5)).SetProperty(i => i.RemovedAt, t.AddMinutes(60))));
        var unsigned = await ErrorsAsync(await MoveAsync(org.Admin, wo, done));
        Assert.Contains("Every lock must go on, be checked, come off and be signed off before the work is completed: MCC-2 breaker 14: removal not signed off.", Texts(unsigned, "safety"));

        await DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().Where(i => i.Id == row).ExecuteUpdateAsync(s => s.SetProperty(i => i.SignedOffAt, t.AddMinutes(65))));
        Assert.Equal(["This work needs its permit before it can be completed: Hot work."], Texts(await ErrorsAsync(await MoveAsync(org.Admin, wo, done)), "safety"));

        // A permit issued once and closed since is enough.
        await PermitAsync(fx, wo, "HOT", PermitStatus.Closed, t, t.AddHours(1));
        await Ok(await MoveAsync(org.Admin, wo, done));
        Assert.Equal("Completed", await StatusAsync(org.Admin, wo));
    }

    [SkippableFact]
    public async Task Reopening_gated_work_lands_on_hold()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        // Completed, then a permit type is required: the reopen holds instead of refusing.
        var completed = await WorkAsync(org);
        await CompleteAsync(org.Admin, completed);
        await RequireAsync(fx, completed, "HOT");
        Assert.Equal("OnHold", (await Ok(await MoveAsync(org.Admin, completed, new { status = "InProgress" }))).GetProperty("status").GetString());
        var detail = await DetailAsync(org.Admin, completed);
        Assert.Equal(("OnHold", "WaitingForPermit", JsonValueKind.Null), (detail.GetProperty("status").GetString(), detail.GetProperty("holdReason").GetString(), detail.GetProperty("completedAt").ValueKind));
        Assert.True(await NotedAsync(org.Admin, completed, ReopenNote));

        // Closed (an administrator may reopen it) likewise.
        var closed = await WorkAsync(org);
        await CompleteAsync(org.Admin, closed);
        await Ok(await MoveAsync(org.Admin, closed, new { status = "Closed" }));
        await RequireAsync(fx, closed, "HOT");
        await Ok(await MoveAsync(org.Admin, closed, new { status = "InProgress" }));
        detail = await DetailAsync(org.Admin, closed);
        Assert.Equal(("OnHold", "WaitingForPermit", JsonValueKind.Null, JsonValueKind.Null),
            (detail.GetProperty("status").GetString(), detail.GetProperty("holdReason").GetString(), detail.GetProperty("completedAt").ValueKind, detail.GetProperty("closedAt").ValueKind));
        Assert.True(await NotedAsync(org.Admin, closed, ReopenNote));

        // An open 0.13.0 step still refuses the reopen.
        var stepped = await HotWorkAsync(org);
        await PermitAsync(fx, stepped, "HOT", PermitStatus.Closed, Ago(120), Ago(60));
        await CompleteAsync(org.Admin, stepped);
        var tenant = org.Tenant;
        await DbAsync(fx, async db =>
        {
            db.WorkOrderTasks.Add(new WorkOrderTask { TenantId = tenant, WorkOrderId = stepped, Sequence = 1, Description = "Lock out", BeforeStart = true });
            return await db.SaveChangesAsync();
        });
        var refused = await ErrorsAsync(await MoveAsync(org.Admin, stepped, new { status = "InProgress" }));
        Assert.Equal(["Answer the safety steps first: #1 Lock out."], Texts(refused, "tasks"));
        Assert.Equal("Completed", await StatusAsync(org.Admin, stepped));

        // A person can't choose Completed → On hold.
        var other = await WorkAsync(org);
        await CompleteAsync(org.Admin, other);
        await Bad(await MoveAsync(org.Admin, other, new { status = "OnHold", holdReason = "WaitingForPermit" }));
        Assert.Equal("Completed", await StatusAsync(org.Admin, other));

        // On hold → In progress later passes the full gate.
        Assert.Equal([NoPermit], Texts(await ErrorsAsync(await MoveAsync(org.Admin, completed, new { status = "InProgress" })), "safety"));
        Assert.Equal("OnHold", await StatusAsync(org.Admin, completed));
    }

    [SkippableFact]
    public async Task Bulk_and_group_status_list_reopened_gated_work_as_held()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        await CompleteAsync(org.Admin, wo);
        await RequireAsync(fx, wo, "HOT");
        var bulk = await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { wo }, status = new { status = "InProgress" } }));
        Assert.Equal(0, bulk.GetProperty("updated").GetInt32());
        Assert.Empty(bulk.GetProperty("skipped").EnumerateArray());
        var held = Assert.Single(bulk.GetProperty("held").EnumerateArray());
        Assert.Equal((wo, ReopenNote), (held.GetProperty("id").GetGuid(), held.GetProperty("reason").GetString()));
        Assert.False(string.IsNullOrEmpty(held.GetProperty("number").GetString()));
        Assert.Equal("OnHold", await StatusAsync(org.Admin, wo));

        var (group, children) = await HotGroupAsync(org, require: false);
        foreach (var child in children)
        {
            await CompleteAsync(org.Admin, child);
            await RequireAsync(fx, child, "HOT");
        }
        var grouped = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-groups/{group}/status", new { status = "InProgress" }));
        Assert.Equal(0, grouped.GetProperty("changed").GetInt32());
        Assert.Empty(grouped.GetProperty("refused").EnumerateArray());
        Assert.Equal(children.Order(), grouped.GetProperty("held").EnumerateArray().Select(h => h.GetProperty("id").GetGuid()).Order());
        Assert.All(grouped.GetProperty("held").EnumerateArray(), h => Assert.Equal(ReopenNote, h.GetProperty("reason").GetString()));
        foreach (var child in children) Assert.Equal("OnHold", await StatusAsync(org.Admin, child));
    }

    [SkippableFact]
    public async Task A_requesters_refusal_of_gated_work_puts_it_on_hold()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var tech = await EmployeeAsync(org.Admin, "T1");
        var requester = await UserAsync(fx, org.Admin, "Requester", name: "Rana");
        var request = Id(await Ok(await requester.Client.PostAsJsonAsync("/api/work-requests", new
        {
            title = "Light flickers", siteId = org.Site, locationId = org.Location, priority = "Low", type = "Corrective",
        })));
        var wo = (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { assigneeIds = new[] { tech.Id } }))).GetProperty("workOrderId").GetGuid();
        await CompleteAsync(org.Admin, wo);
        await RequireAsync(fx, wo, "HOT");

        await Ok(await requester.Client.PostAsJsonAsync($"/api/work-requests/{request}/feedback", new { accepted = false, rating = 2, comment = "Still flickers" }));
        var detail = await DetailAsync(org.Admin, wo);
        Assert.Equal(("OnHold", "WaitingForPermit"), (detail.GetProperty("status").GetString(), detail.GetProperty("holdReason").GetString()));
        Assert.True(await NotedAsync(org.Admin, wo, "Refused by Rana: Still flickers Reopened and put on hold: Hot work: no permit requested."));
        Assert.Contains(await RowsAsync(fx, tech.Email), e => e.EventKey == EmailEvents.RequestRefused);
        Assert.Contains(await RowsAsync(fx, org.AdminEmail), e => e.EventKey == EmailEvents.RequestRefused);
    }

    [SkippableFact]
    public async Task A_branch_limited_requesters_refusal_sees_every_safety_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elsewhere = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/locations", new { siteId = org.Site, code = "L2", name = "Yard", type = "Building", criticality = "Medium", isActive = true })));
        var (requester, _) = await SiteAccessTests.UserAsync(fx, org.Admin, "Requester", locationIds: [org.Location]);

        // Work raised in the requester's branch, finished, then moved outside it.
        async Task<(Guid Request, Guid Wo)> FinishedAsync()
        {
            var request = Id(await Ok(await requester.PostAsJsonAsync("/api/work-requests", new
            {
                title = "Gate sticks", siteId = org.Site, locationId = org.Location, priority = "Low", type = "Corrective",
            })));
            var wo = (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { }))).GetProperty("workOrderId").GetGuid();
            await CompleteAsync(org.Admin, wo);
            await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.LocationId, elsewhere)));
            return (request, wo);
        }
        var refusal = new { accepted = false, rating = 2, comment = "Still sticks" };

        var (gated, gatedWo) = await FinishedAsync();
        await RequireAsync(fx, gatedWo, "HOT");
        await Ok(await requester.PostAsJsonAsync($"/api/work-requests/{gated}/feedback", refusal));
        var detail = await DetailAsync(org.Admin, gatedWo);
        Assert.Equal(("OnHold", "WaitingForPermit"), (detail.GetProperty("status").GetString(), detail.GetProperty("holdReason").GetString()));

        var (stepped, steppedWo) = await FinishedAsync();
        var tenant = org.Tenant;
        await DbAsync(fx, async db =>
        {
            db.WorkOrderTasks.Add(new WorkOrderTask { TenantId = tenant, WorkOrderId = steppedWo, Sequence = 1, Description = "Lock out", BeforeStart = true });
            return await db.SaveChangesAsync();
        });
        Assert.Contains("Answer the safety steps first: #1 Lock out.", await Bad(await requester.PostAsJsonAsync($"/api/work-requests/{stepped}/feedback", refusal)));
        Assert.Equal("Completed", await StatusAsync(org.Admin, steppedWo));
    }

    [SkippableFact]
    public async Task Arabic_reader_gets_every_gate_reason_in_arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await HotWorkAsync(org);
        var permit = await PermitAsync(fx, wo, "HOT", PermitStatus.Requested);
        var number = await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).Select(p => p.Number).SingleAsync());
        await IsolationAsync(fx, wo, Breaker, applied: Ago(20));
        string Bare(string? text) => (text ?? "").Replace(number, " ").Replace(Breaker, " ");

        org.Admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");
        try
        {
            var safety = Texts(await ErrorsAsync(await MoveAsync(org.Admin, wo, new { status = "InProgress" })), "safety");
            Assert.Equal(2, safety.Count);
            Assert.All(safety, m => Assert.Empty(ArabicCoverageTests.EnglishLeft(Bare(m))));
            Assert.Contains(safety, m => m!.Contains(number));
            Assert.Contains(safety, m => m!.Contains(Breaker));

            var answer = await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, wo);
            Assert.Equal("rejected", Status(answer));
            Assert.Empty(ArabicCoverageTests.EnglishLeft(Bare(Message(answer))));
            Assert.Contains(number, Message(answer));
            Assert.Contains(Breaker, Message(answer));
        }
        finally { org.Admin.DefaultRequestHeaders.AcceptLanguage.Clear(); }
        Assert.Equal("Open", await StatusAsync(org.Admin, wo));
    }

    /// <summary>The note of the work order's one move to On hold, as stored.</summary>
    private Task<string?> StoredHoldNoteAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderStatusChanges.IgnoreQueryFilters().Where(c => c.WorkOrderId == wo && c.ToStatus == WorkOrderStatus.OnHold).Select(c => c.Note).SingleAsync());

    /// <summary>The same note in the work order's history, as the client's reader gets it.</summary>
    private static async Task<string?> HoldBodyAsync(HttpClient c, Guid wo) =>
        (await Ok(await c.GetAsync($"/api/work-orders/{wo}/activity"))).EnumerateArray()
            .Single(a => a.GetProperty("kind").GetString() == "status" && a.GetProperty("to").GetString() == "OnHold").GetProperty("body").GetString();

    /// <summary>
    /// Review fix (Task 4, Important 1): the reopen hold note is stored in English whatever the language of the reopen (the types' English names), and
    /// an Arabic reader gets the whole line in Arabic in the history and the group's held list, with and without the note the reopen came with in front.
    /// </summary>
    [SkippableFact]
    public async Task A_reopen_hold_is_stored_in_english_and_shown_in_the_readers_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var plain = await WorkAsync(org);
        await CompleteAsync(org.Admin, plain);
        await RequireAsync(fx, plain, "HOT");
        var permit = await PermitAsync(fx, plain, "HOT", PermitStatus.Requested);
        var number = await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).Select(p => p.Number).SingleAsync());
        await IsolationAsync(fx, plain, Breaker);
        var noted = await WorkAsync(org);
        await CompleteAsync(org.Admin, noted);
        await RequireAsync(fx, noted, "HOT");
        var (group, children) = await HotGroupAsync(org, require: false);
        foreach (var child in children)
        {
            await CompleteAsync(org.Admin, child);
            await RequireAsync(fx, child, "HOT");
        }
        const string Heading = "أُعيد فتحه وعُلّق: ";
        const string NoPermitAr = "Hot work: لم يُطلب تصريح.";

        org.Admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");
        try
        {
            Assert.Equal("OnHold", (await Ok(await MoveAsync(org.Admin, plain, new { status = "InProgress" }))).GetProperty("status").GetString());
            Assert.Equal("OnHold", (await Ok(await MoveAsync(org.Admin, noted, new { status = "InProgress", note = "Still flickers" }))).GetProperty("status").GetString());
            var grouped = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-groups/{group}/status", new { status = "InProgress", note = "Rail cracked" }));

            // Stored in English, the type by its English name, though the reopen was made in Arabic.
            Assert.Equal($"Reopened and put on hold: Hot work: {number} is requested, not issued; {Breaker}: not applied.", await StoredHoldNoteAsync(plain));
            Assert.Equal("Still flickers " + ReopenNote, await StoredHoldNoteAsync(noted));
            foreach (var child in children) Assert.Equal("Rail cracked " + ReopenNote, await StoredHoldNoteAsync(child));

            // Shown in Arabic: names, numbers, codes and typed words as written, nothing else in English.
            var shown = await HoldBodyAsync(org.Admin, plain);
            Assert.StartsWith(Heading, shown);
            Assert.Contains(number, shown);
            Assert.Contains(Breaker, shown);
            Assert.Empty(ArabicCoverageTests.EnglishLeft(shown!.Replace("Hot work", " ").Replace(number, " ").Replace(Breaker, " ")));
            Assert.Equal("Still flickers " + Heading + NoPermitAr, await HoldBodyAsync(org.Admin, noted));
            Assert.Equal(children.Order(), grouped.GetProperty("held").EnumerateArray().Select(h => h.GetProperty("id").GetGuid()).Order());
            Assert.All(grouped.GetProperty("held").EnumerateArray(), h => Assert.Equal("Rail cracked " + Heading + NoPermitAr, h.GetProperty("reason").GetString()));
        }
        finally { org.Admin.DefaultRequestHeaders.AcceptLanguage.Clear(); }

        // An English reader gets the line as stored.
        Assert.Equal("Still flickers " + ReopenNote, await HoldBodyAsync(org.Admin, noted));
    }

    /// <summary>Review ruling (Task 4, Minor 1): only a reopen that went On hold clears the finish dates; an ordinary hold keeps what a row has (an imported one included).</summary>
    [SkippableFact]
    public async Task An_ordinary_hold_keeps_the_dates_a_row_has()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        await Ok(await MoveAsync(org.Admin, wo, new { status = "InProgress" }));
        var (completedAt, closedAt) = (Ago(90), Ago(30));
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.CompletedAt, completedAt).SetProperty(w => w.ClosedAt, closedAt)));

        await Ok(await MoveAsync(org.Admin, wo, new { status = "OnHold", holdReason = "WaitingForParts" }));
        var detail = await DetailAsync(org.Admin, wo);
        Assert.Equal(("OnHold", completedAt, closedAt),
            (detail.GetProperty("status").GetString(), detail.GetProperty("completedAt").GetDateTimeOffset(), detail.GetProperty("closedAt").GetDateTimeOffset()));
    }

    [Fact]
    public void Gate_texts_have_arabic()
    {
        const string S0 = "QZXSAMPLEA", S1 = "QZXSAMPLEB";
        var texts = typeof(PermitGate).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (Name: f.Name, Text: (string)f.GetRawConstantValue()!)).ToList();
        Assert.True(texts.Count >= 25, $"{texts.Count} texts");
        var missing = texts
            .Select(t => (t.Name, Arabic: Translator.T(string.Format(t.Text, S0, S1), "ar")))
            .Where(t => ArabicCoverageTests.EnglishLeft(t.Arabic.Replace(S0, " ").Replace(S1, " ")).Count > 0)
            .Select(t => $"{t.Name}: {t.Arabic}").ToList();
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    [Fact]
    public void Translator_translates_each_listed_item()
    {
        var listed = Translator.T(string.Format(PermitGate.PermitStart, "Hot work: no permit requested; Cold work: PTW-00002 is suspended"), "ar");
        Assert.Contains("Hot work", listed);
        Assert.Contains("Cold work", listed);
        Assert.Contains("PTW-00002", listed);
        Assert.Empty(ArabicCoverageTests.EnglishLeft(listed.Replace("Hot work", " ").Replace("Cold work", " ").Replace("PTW-00002", " ")));
        Assert.Contains(Translator.T("Hot work: no permit requested", "ar"), listed);
        Assert.Contains(Translator.T("Cold work: PTW-00002 is suspended", "ar"), listed);

        // An existing "; " text inside another template still translates whole.
        const string Store = "Only 3 in the store; the rest is on the store keeper's list.";
        var whole = Translator.T(Store, "ar");
        Assert.Empty(ArabicCoverageTests.EnglishLeft(whole));
        var nested = Translator.T($"Line 4: {Store}", "ar");
        Assert.Contains(whole, nested);
        Assert.Empty(ArabicCoverageTests.EnglishLeft(nested));
    }

    [SkippableFact]
    public async Task Bulk_refusals_reach_an_arabic_reader_in_arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var gated = await HotWorkAsync(org);
        var cancelled = await WorkAsync(org);
        await Ok(await MoveAsync(org.Admin, cancelled, new { status = "Cancelled", cancelReasonId = await AnyCancelReasonAsync(org.Admin) }));
        var missing = Guid.NewGuid();

        org.Admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");
        try
        {
            var bulked = await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { gated, cancelled, missing }, status = new { status = "InProgress" } }));
            var reasons = bulked.GetProperty("skipped").EnumerateArray().ToDictionary(s => s.GetProperty("id").GetGuid(), s => s.GetProperty("reason").GetString()!);
            Assert.StartsWith("لا يمكن بدء هذا العمل قبل إصدار تصريحه: ", reasons[gated]);
            Assert.Equal("لا يمكن نقله من ملغى إلى قيد التنفيذ.", reasons[cancelled]);
            Assert.Equal("غير موجود.", reasons[missing]);
            // The type's name as the organization wrote it; nothing else in English.
            Assert.All(reasons.Values, r => Assert.Empty(ArabicCoverageTests.EnglishLeft(r.Replace("Hot work", " "))));
        }
        finally { org.Admin.DefaultRequestHeaders.AcceptLanguage.Clear(); }
    }
}
