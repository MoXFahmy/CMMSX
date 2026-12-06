using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Safety;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;
using static FourC.Cmms.Tests.Pm12;
using static FourC.Cmms.Tests.SafetyRig;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 5: cancel, delete and site rules (B3, B6), the hold helper (B2) and the gate on the work order's detail answer.</summary>
public class SafetyRulesTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string CancelBlocked = "Remove the locks and close the permit first.";
    private const string DeleteBlocked = "This work order has safety records. Cancel it instead.";
    private const string SiteLocked = "Remove its isolation points and close or cancel its permits before moving this work order to another site.";
    private const string NoPermit = "This work can't start until its permit is issued: Hot work: no permit requested.";
    private const string Breaker = "MCC-2 breaker 14";

    private static DateTimeOffset Ago(int minutes)
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        return new DateTimeOffset(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    private static async Task<Guid> WorkAsync(Loop.Org org, Guid? asset = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Weld the rail", siteId = org.Site, locationId = org.Location, assetId = asset, priority = "Medium", type = "Corrective",
        })));

    private static Task<HttpResponseMessage> MoveAsync(HttpClient c, Guid wo, object body) => c.PostAsJsonAsync($"/api/work-orders/{wo}/status", body);

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid wo) => await Ok(await c.GetAsync($"/api/work-orders/{wo}"));

    private static async Task<string> StatusAsync(HttpClient c, Guid wo) => (await DetailAsync(c, wo)).GetProperty("status").GetString()!;

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage r) => JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("errors").Clone();

    private static List<string?> Texts(JsonElement errors, string field) => errors.GetProperty(field).EnumerateArray().Select(m => m.GetString()).ToList();

    private static List<string?> Strings(JsonElement list) => list.EnumerateArray().Select(m => m.GetString()).ToList();

    private static object Cancel(Guid reason) => new { status = "Cancelled", cancelReasonId = reason };

    /// <summary>The cancel as the bulk screen sends it: the skip reason, or null when the work order was cancelled.</summary>
    private static async Task<string?> BulkCancelAsync(HttpClient c, Guid wo)
    {
        var answer = await Ok(await c.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { wo }, status = Cancel(await AnyCancelReasonAsync(c)) }));
        return answer.GetProperty("skipped").EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } skip ? skip.GetProperty("reason").GetString() : null;
    }

    private Task<Guid> OnAsync(Guid wo) => IsolationAsync(fx, wo, Breaker, applied: Ago(30), verified: Ago(20));

    private Task OffAsync(Guid row) =>
        DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().Where(i => i.Id == row)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.RemovedAt, Ago(10)).SetProperty(i => i.SignedOffAt, Ago(5))));

    private Task CloseAsync(Guid permit) =>
        DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PermitStatus.Closed)));

    [SkippableFact]
    public async Task Cancel_is_refused_while_a_lock_is_on_or_a_permit_is_issued_or_suspended()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var reason = await AnyCancelReasonAsync(org.Admin);
        var web = await WorkAsync(org);
        var phone = await WorkAsync(org);
        var bulk = await WorkAsync(org);
        var lockedRow = await OnAsync(web);
        var issued = await PermitAsync(fx, phone, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(7));
        var suspended = await PermitAsync(fx, bulk, "ELEC", PermitStatus.Suspended, Ago(60), DateTimeOffset.UtcNow.AddHours(7));

        Assert.Equal([CancelBlocked], Texts(await ErrorsAsync(await MoveAsync(org.Admin, web, Cancel(reason))), "safety"));
        var answer = await ActAsync(org.Admin, "status.change", Cancel(reason), phone);
        Assert.Equal(("rejected", CancelBlocked), (Status(answer), Message(answer)));
        Assert.Equal(CancelBlocked, await BulkCancelAsync(org.Admin, bulk));
        foreach (var wo in new[] { web, phone, bulk }) Assert.Equal("Open", await StatusAsync(org.Admin, wo));

        // The lock off and the permit closed: each cancels, by the same road it was refused on.
        await OffAsync(lockedRow);
        await CloseAsync(issued);
        await CloseAsync(suspended);
        Assert.Equal("Cancelled", (await Ok(await MoveAsync(org.Admin, web, Cancel(reason)))).GetProperty("status").GetString());
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", Cancel(reason), phone)));
        Assert.Null(await BulkCancelAsync(org.Admin, bulk));
        foreach (var wo in new[] { web, phone, bulk }) Assert.Equal("Cancelled", await StatusAsync(org.Admin, wo));
    }

    [SkippableFact]
    public async Task Cancelling_work_cancels_its_requested_and_approved_permits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var reason = await AnyCancelReasonAsync(org.Admin);
        var wo = await WorkAsync(org);
        await RequireAsync(fx, wo, "HOT");
        var requested = await PermitAsync(fx, wo, "HOT", PermitStatus.Requested);
        var approved = await PermitAsync(fx, wo, "ELEC", PermitStatus.Approved);
        var closed = await PermitAsync(fx, wo, "HGT", PermitStatus.Closed, Ago(120), Ago(60));

        await Ok(await MoveAsync(org.Admin, wo, Cancel(reason)));
        var permits = await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.WorkOrderId == wo).ToDictionaryAsync(p => p.Id));
        foreach (var id in new[] { requested, approved })
        {
            var p = permits[id];
            Assert.Equal((PermitStatus.Cancelled, "Work order cancelled", "Admin", org.AdminId), (p.Status, p.CancelReason, p.CancelledByName, p.CancelledById));
            Assert.NotNull(p.CancelledAt);
        }
        Assert.Equal((PermitStatus.Closed, null, null), (permits[closed].Status, permits[closed].CancelReason, permits[closed].CancelledByName));

        // Reopened, the work still requires its permit type, and no live permit is left to cover it.
        Assert.Equal(1, await DbAsync(fx, db => db.WorkOrderPermitRequirements.IgnoreQueryFilters().CountAsync(r => r.WorkOrderId == wo)));
        await Ok(await MoveAsync(org.Admin, wo, new { status = "Open" }));
        Assert.Equal([NoPermit], Texts(await ErrorsAsync(await MoveAsync(org.Admin, wo, new { status = "InProgress" })), "safety"));
        Assert.Equal("Open", await StatusAsync(org.Admin, wo));
    }

    [SkippableFact]
    public async Task Delete_is_refused_with_safety_records()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var applied = await WorkAsync(org);
        await OffAsync(await OnAsync(applied)); // applied and removed again: still a record
        var issued = await WorkAsync(org);
        await PermitAsync(fx, issued, "HOT", PermitStatus.Closed, Ago(120), Ago(60));
        var clean = await WorkAsync(org);
        await PermitAsync(fx, clean, "HOT", PermitStatus.Requested);
        await IsolationAsync(fx, clean, Breaker);

        foreach (var wo in new[] { applied, issued })
        {
            Assert.Contains(DeleteBlocked, await Bad(await org.Admin.DeleteAsync($"/api/work-orders/{wo}")));
            Assert.Equal("Open", await StatusAsync(org.Admin, wo));
        }

        Assert.Equal(204, (int)(await org.Admin.DeleteAsync($"/api/work-orders/{clean}")).StatusCode);
        Assert.Equal(404, (int)(await org.Admin.GetAsync($"/api/work-orders/{clean}")).StatusCode);
        // Its never-issued permit goes with it: the organization's own view no longer lists it, and the refused work order's permit stays.
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        await using var db = new CmmsDbContext(options, new FixedTenantContext(org.Tenant, org.AdminId, "Admin", "Test"));
        Assert.Equal(0, await db.Permits.CountAsync(p => p.WorkOrderId == clean));
        Assert.Equal(1, await db.Permits.CountAsync(p => p.WorkOrderId == issued));
    }

    private static Task<HttpResponseMessage> EditAsync(HttpClient c, Guid wo, Guid site, Guid? location, Guid? asset = null) =>
        c.PutAsJsonAsync($"/api/work-orders/{wo}", new { title = "Weld the rail", type = "Corrective", priority = "Medium", siteId = site, locationId = location, assetId = asset });

    [SkippableFact]
    public async Task The_site_cant_change_under_safety_rows()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        var withRow = await WorkAsync(org);
        await IsolationAsync(fx, withRow, Breaker);
        var withPermit = await WorkAsync(org);
        await PermitAsync(fx, withPermit, "HOT", PermitStatus.Suspended, Ago(60), DateTimeOffset.UtcNow.AddHours(7));
        var finished = await WorkAsync(org);
        await RequireAsync(fx, finished, "HOT");
        await PermitAsync(fx, finished, "HOT", PermitStatus.Closed, Ago(120), Ago(60));

        foreach (var wo in new[] { withRow, withPermit })
        {
            Assert.Equal([SiteLocked], Texts(await ErrorsAsync(await EditAsync(org.Admin, wo, other, null)), "siteId"));
            Assert.Equal(org.Site, (await DetailAsync(org.Admin, wo)).GetProperty("siteId").GetGuid());
        }
        // The same site stays editable, and so does a site change with nothing live (a closed permit and a requirement don't hold it).
        await Ok(await EditAsync(org.Admin, withRow, org.Site, org.Location));
        await Ok(await EditAsync(org.Admin, finished, other, null));
        Assert.Equal(other, (await DetailAsync(org.Admin, finished)).GetProperty("siteId").GetGuid());
    }

    [SkippableFact]
    public async Task An_asset_change_within_the_site_keeps_the_rows()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var first = await AssetAsync(org.Admin, org.Site, "Rail A", org.Location);
        var second = await AssetAsync(org.Admin, org.Site, "Rail B", org.Location);
        var wo = await WorkAsync(org, first);
        await RequireAsync(fx, wo, "HOT");
        var row = await IsolationAsync(fx, wo, Breaker);
        var permit = await PermitAsync(fx, wo, "HOT", PermitStatus.Requested);
        Task<(int Requirements, List<Guid> Rows, List<Guid> Permits)> StateAsync() => DbAsync(fx, async db =>
            (await db.WorkOrderPermitRequirements.IgnoreQueryFilters().CountAsync(r => r.WorkOrderId == wo),
             await db.WorkOrderIsolations.IgnoreQueryFilters().Where(i => i.WorkOrderId == wo).Select(i => i.Id).ToListAsync(),
             await db.Permits.IgnoreQueryFilters().Where(p => p.WorkOrderId == wo).Select(p => p.Id).ToListAsync()));
        var before = await StateAsync();

        await Ok(await EditAsync(org.Admin, wo, org.Site, org.Location, second));
        Assert.Equal(second, (await DetailAsync(org.Admin, wo)).GetProperty("assetId").GetGuid());
        var after = await StateAsync();
        Assert.Equal(1, after.Requirements);
        Assert.Equal([row], after.Rows);
        Assert.Equal([permit], after.Permits);
        Assert.Equal((before.Requirements, before.Rows.Single(), before.Permits.Single()), (after.Requirements, after.Rows.Single(), after.Permits.Single()));
    }

    /// <summary>Runs the hold helper as a person of the organization would reach it (a later task's permit code, or the sweep).</summary>
    private async Task<bool> HoldAsync(Loop.Org org, Guid wo, string note)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var ctx = new FixedTenantContext(org.Tenant, org.AdminId, "Admin", "Test");
        await using var db = new CmmsDbContext(options, ctx);
        var w = await db.WorkOrders.FirstAsync(x => x.Id == wo);
        return await SafetyHold.ApplyAsync(db, ctx, scope.ServiceProvider.GetRequiredService<EmailOutbox>(), w, note, CancellationToken.None);
    }

    private Task<List<(WorkOrderStatus To, HoldReason? Reason, string? Note)>> ChangesAsync(Guid wo) =>
        DbAsync(fx, async db => (await db.WorkOrderStatusChanges.IgnoreQueryFilters().Where(c => c.WorkOrderId == wo).OrderBy(c => c.ChangedAt)
            .Select(c => new { c.ToStatus, c.HoldReason, c.Note }).ToListAsync()).Select(c => (c.ToStatus, c.HoldReason, c.Note)).ToList());

    /// <summary>Work in progress that then gets a permit type it has no permit for.</summary>
    private async Task<Guid> RunningWithUnmetPermitAsync(Loop.Org org)
    {
        var wo = await WorkAsync(org);
        await Ok(await MoveAsync(org.Admin, wo, new { status = "InProgress" }));
        await RequireAsync(fx, wo, "HOT");
        return wo;
    }

    [SkippableFact]
    public async Task The_hold_helper_holds_running_work_only_when_the_gate_fails()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var failing = await RunningWithUnmetPermitAsync(org);
        Assert.True(await HoldAsync(org, failing, PermitGate.AddedHeld));
        var detail = await DetailAsync(org.Admin, failing);
        Assert.Equal(("OnHold", "WaitingForPermit"), (detail.GetProperty("status").GetString(), detail.GetProperty("holdReason").GetString()));
        Assert.Equal((WorkOrderStatus.OnHold, HoldReason.WaitingForPermit, PermitGate.AddedHeld), (await ChangesAsync(failing)).Last());

        // The gate passes: nothing changes.
        var covered = await RunningWithUnmetPermitAsync(org);
        await PermitAsync(fx, covered, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(7));
        var changes = await ChangesAsync(covered);
        Assert.False(await HoldAsync(org, covered, PermitGate.AddedHeld));
        Assert.Equal("InProgress", await StatusAsync(org.Admin, covered));
        Assert.Equal(changes, await ChangesAsync(covered));

        // Work that isn't running is left alone, whatever its gate says.
        var open = await WorkAsync(org);
        await RequireAsync(fx, open, "HOT");
        changes = await ChangesAsync(open);
        Assert.False(await HoldAsync(org, open, PermitGate.AddedHeld));
        Assert.Equal("Open", await StatusAsync(org.Admin, open));
        Assert.Equal(changes, await ChangesAsync(open));
    }

    /// <summary>The note of the work order's one move to On hold, as the reader of the history gets it.</summary>
    private static async Task<string?> HoldBodyAsync(HttpClient c, Guid wo) =>
        (await Ok(await c.GetAsync($"/api/work-orders/{wo}/activity"))).EnumerateArray()
            .Single(a => a.GetProperty("kind").GetString() == "status" && a.GetProperty("to").GetString() == "OnHold").GetProperty("body").GetString();

    /// <summary>The hold notes are stored in English, with the permit's number and the person's own words as written, and an Arabic reader gets them in Arabic.</summary>
    [SkippableFact]
    public async Task The_hold_notes_are_stored_in_english_and_shown_in_the_readers_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var reason = await AnyCancelReasonAsync(org.Admin);
        var notes = new[]
        {
            (Stored: PermitGate.AddedHeld, Arabic: "عُلّق العمل: أُضيف تصريح أو قفل أثناء تنفيذه."),
            (Stored: string.Format(PermitGate.SuspendedHeld, "PTW-00012", "Smoke seen"), Arabic: "أُوقف التصريح PTW-00012: Smoke seen"),
            (Stored: string.Format(PermitGate.ClosedHeld, "PTW-00012"), Arabic: "أُغلق التصريح PTW-00012"),
            // CMX's own reasons (the sweep's, a failed gas test's) are shown in Arabic too, the readings as written.
            (Stored: string.Format(PermitGate.SuspendedHeld, "PTW-00013", PermitNotices.ValidityEnded), Arabic: "أُوقف التصريح PTW-00013: انتهت مدة الصلاحية"),
            (Stored: string.Format(PermitGate.SuspendedHeld, "PTW-00014", string.Format(PermitRules.GasOutOfLimits, string.Format(PermitRules.GasFailure, "O2", "17", "%", "19.5"))),
                Arabic: "أُوقف التصريح PTW-00014: فحص الغاز خارج الحدود: O2 17 % (الحد 19.5)."),
        };
        var work = new List<Guid>();
        foreach (var (stored, _) in notes)
        {
            var wo = await RunningWithUnmetPermitAsync(org);
            Assert.True(await HoldAsync(org, wo, stored));
            work.Add(wo);
        }

        for (var i = 0; i < notes.Length; i++)
        {
            Assert.Equal(notes[i].Stored, (await ChangesAsync(work[i])).Last().Note);
            Assert.Equal(notes[i].Stored, await HoldBodyAsync(org.Admin, work[i]));
        }
        org.Admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");
        try
        {
            for (var i = 0; i < notes.Length; i++) Assert.Equal(notes[i].Arabic, await HoldBodyAsync(org.Admin, work[i]));

            // The cancel refusal reaches an Arabic reader in Arabic too.
            var locked = await WorkAsync(org);
            await OnAsync(locked);
            var refused = Texts(await ErrorsAsync(await MoveAsync(org.Admin, locked, Cancel(reason))), "safety");
            Assert.Equal(["أزل الأقفال وأغلق التصريح أولًا."], refused);
        }
        finally { org.Admin.DefaultRequestHeaders.AcceptLanguage.Clear(); }
    }

    [SkippableFact]
    public async Task The_detail_answer_carries_the_gate()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var plain = await WorkAsync(org);
        var none = (await DetailAsync(org.Admin, plain)).GetProperty("safety");
        Assert.Empty(none.GetProperty("gate").GetProperty("reasons").EnumerateArray());
        Assert.Empty(none.GetProperty("gate").GetProperty("completeReasons").EnumerateArray());
        Assert.Equal((0, false), (none.GetProperty("openItems").GetInt32(), none.GetProperty("siteLocked").GetBoolean()));

        var wo = await WorkAsync(org);
        await RequireAsync(fx, wo, "HOT");
        var permit = await PermitAsync(fx, wo, "HOT", PermitStatus.Requested);
        var number = await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).Select(p => p.Number).SingleAsync());
        await IsolationAsync(fx, wo, Breaker, applied: Ago(20)); // on, not checked
        var tenant = org.Tenant;
        await DbAsync(fx, async db =>
        {
            // One hazard step unanswered, one answered; a plain step doesn't count.
            db.WorkOrderTasks.AddRange(
                new WorkOrderTask { TenantId = tenant, WorkOrderId = wo, Sequence = 1, Description = "Sparks: wear a visor", BeforeStart = true, HazardId = Guid.NewGuid() },
                new WorkOrderTask { TenantId = tenant, WorkOrderId = wo, Sequence = 2, Description = "Noise: wear ear defenders", BeforeStart = true, HazardId = Guid.NewGuid(), IsDone = true },
                new WorkOrderTask { TenantId = tenant, WorkOrderId = wo, Sequence = 3, Description = "Grind", BeforeStart = false });
            return await db.SaveChangesAsync();
        });

        var safety = (await DetailAsync(org.Admin, wo)).GetProperty("safety");
        Assert.Equal(
        [
            $"This work can't start until its permit is issued: Hot work: {number} is requested, not issued.",
            $"This work can't start until its locks are on and checked: {Breaker}: not checked.",
        ], Strings(safety.GetProperty("gate").GetProperty("reasons")));
        Assert.Equal(
        [
            "This work needs its permit before it can be completed: Hot work.",
            $"Every lock must go on, be checked, come off and be signed off before the work is completed: {Breaker}: not checked.",
        ], Strings(safety.GetProperty("gate").GetProperty("completeReasons")));
        Assert.Equal((3, true), (safety.GetProperty("openItems").GetInt32(), safety.GetProperty("siteLocked").GetBoolean()));

        // An Arabic reader gets the reasons in Arabic, the permit's number and the lock's code as written.
        org.Admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");
        try
        {
            var arabic = (await DetailAsync(org.Admin, wo)).GetProperty("safety").GetProperty("gate");
            var reasons = Strings(arabic.GetProperty("reasons")).Concat(Strings(arabic.GetProperty("completeReasons"))).ToList();
            Assert.Equal(4, reasons.Count);
            Assert.All(reasons, m => Assert.Empty(ArabicCoverageTests.EnglishLeft((m ?? "").Replace(number, " ").Replace(Breaker, " ").Replace("Hot work", " "))));
        }
        finally { org.Admin.DefaultRequestHeaders.AcceptLanguage.Clear(); }
    }

    [SkippableFact]
    public async Task Finished_work_counts_no_missing_permit_as_open()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        await RequireAsync(fx, wo, "HOT");
        await PermitAsync(fx, wo, "HOT", PermitStatus.Closed, Ago(180), Ago(60));
        await IsolationAsync(fx, wo, Breaker, applied: Ago(170), verified: Ago(165), removed: Ago(70), signedOff: Ago(65));
        foreach (var status in new[] { WorkOrderStatus.Completed, WorkOrderStatus.Closed })
        {
            await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, status)));
            // Its permit was issued and properly closed and its lock signed off: nothing is open, though a restart would need a new permit.
            Assert.Equal(0, (await DetailAsync(org.Admin, wo)).GetProperty("safety").GetProperty("openItems").GetInt32());
        }
    }

    [Fact]
    public void A_long_reopen_note_is_cut_before_its_form()
    {
        const string items = "Hot work: no permit requested";
        const string form = " Reopened and put on hold: " + items + ".";
        var held = WorkOrderEndpoints.HoldNote(new string('n', 2500), items);
        Assert.Equal(2000, held.Length);
        Assert.Equal(new string('n', 2000 - form.Length) + form, held);
        Assert.Equal("Pump seized" + form, WorkOrderEndpoints.HoldNote("Pump seized", items));
        Assert.Equal(form.TrimStart(), WorkOrderEndpoints.HoldNote(null, items));
        // Items that alone fill the room leave the note out; the form is still the plain one.
        var many = WorkOrderEndpoints.HoldNote("Pump seized", new string('i', 1990));
        Assert.True(many.Length <= 2000);
        Assert.StartsWith("Reopened and put on hold: iii", many);
    }

    [SkippableFact]
    public async Task A_permit_issued_while_the_work_is_cancelled_stops_the_cancel()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var reason = await AnyCancelReasonAsync(org.Admin);
        Task<int> IssueNow(Guid permit) => DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PermitStatus.Issued).SetProperty(p => p.IssuedAt, Ago(1)).SetProperty(p => p.FirstIssuedAt, Ago(1))
                .SetProperty(p => p.ValidTo, DateTimeOffset.UtcNow.AddHours(4))));
        Task<PermitStatus> PermitStatusAsync(Guid permit) => DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).Select(p => p.Status).SingleAsync());

        // Issued after the safety rows were read and before the permits to cancel were: the cancel sees it and is refused.
        var early = await WorkAsync(org);
        var earlyPermit = await PermitAsync(fx, early, "HOT", PermitStatus.Requested);
        var touch = new TouchOnce(() => IssueNow(earlyPermit));
        var c = await FlakyOnce.HostAsync(fx, touch, org.AdminEmail, "Passw0rd!x");
        touch.Arm("FROM [WorkOrderIsolations]");
        Assert.Equal([CancelBlocked], Texts(await ErrorsAsync(await MoveAsync(c, early, Cancel(reason))), "safety"));
        Assert.True(touch.Fired);
        Assert.Equal(("Open", PermitStatus.Issued), (await StatusAsync(org.Admin, early), await PermitStatusAsync(earlyPermit)));

        // Issued just before the save: the permit's row version fails the save, and nothing is cancelled.
        var late = await WorkAsync(org);
        var latePermit = await PermitAsync(fx, late, "HOT", PermitStatus.Requested);
        var lateTouch = new TouchOnce(() => IssueNow(latePermit));
        var c2 = await FlakyOnce.HostAsync(fx, lateTouch, org.AdminEmail, "Passw0rd!x");
        lateTouch.Arm("UPDATE [Permits]");
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await MoveAsync(c2, late, Cancel(reason))).StatusCode);
        Assert.True(lateTouch.Fired);
        Assert.Equal(("Open", PermitStatus.Issued), (await StatusAsync(org.Admin, late), await PermitStatusAsync(latePermit)));
    }
}
