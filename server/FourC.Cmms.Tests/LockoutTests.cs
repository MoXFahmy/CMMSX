using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.BilingualEditTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;
using static FourC.Cmms.Tests.SafetyRig;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.40.0 Task 9: lock-out on the phone (queued apply, check, removal and sign-off with their real times) and on the web through one shared
/// service, the job bundle's permits and locks, and safety signatures that can't be deleted (F27).
/// </summary>
public class LockoutTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Cairo = "Africa/Cairo";
    private const string RowGone = "This isolation point is no longer on the work order.";
    private const string CheckTooEarly = "The check can't be before the lock went on.";
    private const string RemovalTooEarly = "The removal can't be before the lock went on.";
    private const string SignOffTooEarly = "The sign-off can't be before the lock came off.";
    private const string NothingToSignOff = "There are no removed locks to sign off.";
    private const string SignatureKept = "This signature is part of a safety record and can't be deleted.";
    private const string AlreadyOff = "This lock is already off.";
    private const string ByAPerson = "A lock is put on by a person.";

    /// <summary>A 1×1 PNG: a drawn signature as the screens send it.</summary>
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static DateTimeOffset Ago(int minutes)
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        return new DateTimeOffset(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    private static async Task<Guid> WorkAsync(Loop.Org org, Guid[]? assignees = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Replace the motor", siteId = org.Site, locationId = org.Location, priority = "Medium", type = "Corrective", assigneeIds = assignees ?? [],
        })));

    private static ByteArrayContent Png()
    {
        var c = new ByteArrayContent(Pixel);
        c.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return c;
    }

    private static Task<JsonElement> ApplyAsync(HttpClient c, Guid wo, Guid row, string lockNumber, DateTimeOffset at, Guid? clientId = null) =>
        ActAsync(c, "lockout.apply", new { isolationId = row, lockNumber }, wo, clientId, at);

    private static Task<JsonElement> VerifyAsync(HttpClient c, Guid wo, Guid row, DateTimeOffset at) => ActAsync(c, "lockout.verify", new { isolationId = row }, wo, at: at);

    private static Task<JsonElement> RemoveAsync(HttpClient c, Guid wo, Guid row, DateTimeOffset at) => ActAsync(c, "lockout.remove", new { isolationId = row }, wo, at: at);

    /// <summary>The phone's sign-off: a drawn signature through /tech/files with kind=signature and purpose=isolations-removed, at the queued time.</summary>
    private static async Task<JsonElement> SignOffAsync(HttpClient c, Guid wo, DateTimeOffset at, string signedBy = "Admin")
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(Guid.NewGuid().ToString()), "clientId" }, { new StringContent(at.ToString("O")), "at" },
            { new StringContent(wo.ToString()), "workOrderId" }, { new StringContent("signature"), "kind" }, { new StringContent("isolations-removed"), "purpose" },
            { new StringContent(signedBy), "signedBy" },
        };
        form.Add(Png(), "file", "locks-removed.png");
        return await Ok(await c.PostAsync("/api/tech/files", form));
    }

    private static Task<HttpResponseMessage> WebAsync(HttpClient c, Guid wo, Guid row, string move, string? lockNumber = null) =>
        c.PostAsJsonAsync($"/api/work-orders/{wo}/isolations/{row}/{move}", new { lockNumber });

    private static Task<HttpResponseMessage> WebSignOffAsync(HttpClient c, Guid wo)
    {
        var form = new MultipartFormDataContent();
        form.Add(Png(), "file", "locks-removed.png");
        return c.PostAsync($"/api/work-orders/{wo}/isolations/sign-off", form);
    }

    /// <summary>A refusal's sentence (the problem's title), after checking its status.</summary>
    private static async Task<string> TitleAsync(HttpResponseMessage r, HttpStatusCode status = HttpStatusCode.BadRequest)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!;
    }

    private static string? MessageOf(JsonElement e) => e.GetProperty("message").ValueKind == JsonValueKind.String ? e.GetProperty("message").GetString() : null;

    private Task<WorkOrderIsolation> RowAsync(Guid row) => DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == row));

    private Task<int> SetStatusAsync(Guid wo, WorkOrderStatus status) =>
        DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, status)));

    private Task<List<Attachment>> SignaturesAsync(Guid wo) =>
        DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityType == "WorkOrder" && a.EntityId == wo && a.IsSignature).ToListAsync());

    /// <summary>"5 Dec 14:20" in Cairo, as the refusal says the time.</summary>
    private static string InCairo(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(Cairo)).ToString("d MMM HH:mm", CultureInfo.InvariantCulture);

    [SkippableFact]
    public async Task Locks_applied_and_checked_offline_land_with_their_queued_times()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        await RequireAsync(fx, wo, "HOT");
        await PermitAsync(fx, wo, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(7));
        var a = await IsolationAsync(fx, wo, "MCC-1");
        var b = await IsolationAsync(fx, wo, "MCC-2");
        var (applied, checkedAt, started) = (Ago(15), Ago(12), Ago(10));

        Assert.Equal("done", Status(await ApplyAsync(org.Admin, wo, a, "L-1", applied)));
        Assert.Equal("done", Status(await ApplyAsync(org.Admin, wo, b, "L-2", applied)));
        foreach (var row in new[] { a, b }) Assert.Equal("done", Status(await VerifyAsync(org.Admin, wo, row, checkedAt)));

        // The gate judges the queued start by the queued lock times: before the checks it can't start.
        var early = await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, wo, at: Ago(13));
        Assert.Equal(("rejected", "This work can't start until its locks are on and checked: MCC-1: not checked; MCC-2: not checked."), (Status(early), Message(early)));
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, wo, at: started)));

        foreach (var (row, number) in new[] { (a, "L-1"), (b, "L-2") })
        {
            var r = await RowAsync(row);
            Assert.Equal((number, (DateTimeOffset?)applied, (Guid?)org.AdminId, "Admin"), (r.LockNumber, r.AppliedAt, r.AppliedById, r.AppliedByName));
            Assert.Equal(((DateTimeOffset?)checkedAt, (Guid?)org.AdminId, "Admin"), (r.VerifiedAt, r.VerifiedById, r.VerifiedByName));
            Assert.Null(r.RemovedAt);
        }
        var detail = await Ok(await org.Admin.GetAsync($"/api/work-orders/{wo}"));
        Assert.Equal(("InProgress", started), (detail.GetProperty("status").GetString(), detail.GetProperty("startedAt").GetDateTimeOffset()));
    }

    [SkippableFact]
    public async Task Apply_rules()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = Cairo);
        var sami = await UserAsync(fx, org.Admin, "Technician", name: "Sami");
        var wo = await WorkAsync(org);
        var row = await IsolationAsync(fx, wo, "MCC-7");

        // Closed, completed and cancelled work takes no lock (C18: applying needs Open, In progress or On hold work).
        foreach (var (status, said) in new[]
                 {
                     (WorkOrderStatus.Closed, "This work order is closed, so it can't be changed."),
                     (WorkOrderStatus.Cancelled, "This work order is cancelled, so it can't be changed."),
                     (WorkOrderStatus.Completed, "This work order is completed, so no lock can go on it."),
                 })
        {
            var done = await WorkAsync(org);
            var doneRow = await IsolationAsync(fx, done, "MCC-8");
            await SetStatusAsync(done, status);
            var refused = await ApplyAsync(org.Admin, done, doneRow, "L-8", Ago(5));
            Assert.Equal(("rejected", said), (Status(refused), Message(refused)));
            Assert.Null((await RowAsync(doneRow)).AppliedAt);
        }
        // On hold work takes one (a blocked reopen lands there, B1).
        var held = await WorkAsync(org);
        var heldRow = await IsolationAsync(fx, held, "MCC-6");
        await SetStatusAsync(held, WorkOrderStatus.OnHold);
        Assert.Equal("done", Status(await ApplyAsync(org.Admin, held, heldRow, "L-6", Ago(5))));

        // A lock's number is asked for, up to 30 characters.
        Assert.Equal("Enter the lock number.", Message(await ApplyAsync(org.Admin, wo, row, " ", Ago(25))));
        Assert.Equal("The lock number can be at most 30 characters.", Message(await ApplyAsync(org.Admin, wo, row, new string('7', 31), Ago(25))));

        // Sami's phone puts lock L-7 on; a second phone that queued its own lock is told who locked it, with which lock and when (the organization's time).
        var samiClient = Guid.NewGuid();
        var at = Ago(20);
        var first = await ApplyAsync(sami.Client, wo, row, "L-7", at, samiClient);
        Assert.Equal(("done", (string?)null), (Status(first), Message(first)));
        var second = await ApplyAsync(org.Admin, wo, row, "L-8", Ago(5));
        Assert.Equal(("rejected", $"Already locked by Sami with lock L-7 at {InCairo(at)}."), (Status(second), Message(second)));
        // Sami's phone sending the same change again gets its stored answer, not the refusal.
        Assert.Equal("done", Status(await ApplyAsync(sami.Client, wo, row, "L-7", at, samiClient)));
        var on = await RowAsync(row);
        Assert.Equal(("L-7", (DateTimeOffset?)at, (Guid?)sami.Id, "Sami"), (on.LockNumber, on.AppliedAt, on.AppliedById, on.AppliedByName));

        // A full cycle, then a new lock on the same row starts a new cycle: check, removal and sign-off are cleared.
        Assert.Equal("done", Status(await VerifyAsync(sami.Client, wo, row, Ago(18))));
        Assert.Equal("done", Status(await RemoveAsync(sami.Client, wo, row, Ago(10))));
        Assert.Equal("done", Status(await SignOffAsync(sami.Client, wo, Ago(8), "Sami")));
        // A lock queued while the last one was still on is refused in the same words.
        var whileOn = await ApplyAsync(org.Admin, wo, row, "L-9", Ago(12));
        Assert.Equal(("rejected", $"Already locked by Sami with lock L-7 at {InCairo(at)}."), (Status(whileOn), Message(whileOn)));
        var again = Ago(2);
        Assert.Equal("done", Status(await ApplyAsync(org.Admin, wo, row, "L-9", again)));
        var cycle = await RowAsync(row);
        Assert.Equal(("L-9", (DateTimeOffset?)again, (Guid?)org.AdminId, "Admin"), (cycle.LockNumber, cycle.AppliedAt, cycle.AppliedById, cycle.AppliedByName));
        Assert.All(new object?[] { cycle.VerifiedAt, cycle.VerifiedById, cycle.VerifiedByName, cycle.RemovedAt, cycle.RemovedById, cycle.RemovedByName,
            cycle.SignedOffAt, cycle.SignedOffById, cycle.SignedOffByName, cycle.SignOffAttachmentId }, Assert.Null);
    }

    [SkippableFact]
    public async Task Out_of_order_times_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        var row = await IsolationAsync(fx, wo, "MCC-1");
        var never = await IsolationAsync(fx, wo, "MCC-2");

        // A check or removal of a lock that never went on, or before it went on.
        Assert.Equal(("rejected", CheckTooEarly), (Status(await VerifyAsync(org.Admin, wo, never, Ago(5))), Message(await VerifyAsync(org.Admin, wo, never, Ago(5)))));
        Assert.Equal(RemovalTooEarly, Message(await RemoveAsync(org.Admin, wo, never, Ago(5))));
        Assert.Equal("done", Status(await ApplyAsync(org.Admin, wo, row, "L-1", Ago(10))));
        var check = await VerifyAsync(org.Admin, wo, row, Ago(11));
        Assert.Equal(("rejected", CheckTooEarly), (Status(check), Message(check)));
        Assert.Equal(RemovalTooEarly, Message(await RemoveAsync(org.Admin, wo, row, Ago(11))));
        var r = await RowAsync(row);
        Assert.Null(r.VerifiedAt);
        Assert.Null(r.RemovedAt);

        // A sign-off before the lock came off; and one with no lock off.
        Assert.Equal(("rejected", NothingToSignOff), (Status(await SignOffAsync(org.Admin, wo, Ago(4))), Message(await SignOffAsync(org.Admin, wo, Ago(4)))));
        Assert.Equal("done", Status(await RemoveAsync(org.Admin, wo, row, Ago(5))));
        var early = await SignOffAsync(org.Admin, wo, Ago(6));
        Assert.Equal(("rejected", SignOffTooEarly), (Status(early), Message(early)));
        Assert.Null((await RowAsync(row)).SignedOffAt);
        Assert.Empty(await SignaturesAsync(wo)); // a refused sign-off keeps no picture

        // A step done again in the same cycle changes nothing.
        var removed = (await RowAsync(row)).RemovedAt;
        Assert.Equal("done", Status(await RemoveAsync(org.Admin, wo, row, Ago(1))));
        Assert.Equal(removed, (await RowAsync(row)).RemovedAt);
    }

    [SkippableFact]
    public async Task Checks_removals_and_sign_offs_are_recorded_on_any_status()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (on, check, off, signed) = (Ago(60), Ago(30), Ago(10), Ago(9));
        var closed = await WorkAsync(org);
        var closedRow = await IsolationAsync(fx, closed, "MCC-1", applied: on, verified: on.AddMinutes(1));
        await SetStatusAsync(closed, WorkOrderStatus.Closed);
        var cancelled = await WorkAsync(org);
        var cancelledRow = await IsolationAsync(fx, cancelled, "MCC-2", applied: on);
        var unused = await IsolationAsync(fx, cancelled, "MCC-3");
        await SetStatusAsync(cancelled, WorkOrderStatus.Cancelled);

        Assert.Equal("done", Status(await RemoveAsync(org.Admin, closed, closedRow, off)));
        Assert.Equal("done", Status(await SignOffAsync(org.Admin, closed, signed)));
        Assert.Equal("done", Status(await VerifyAsync(org.Admin, cancelled, cancelledRow, check)));
        Assert.Equal("done", Status(await RemoveAsync(org.Admin, cancelled, cancelledRow, off)));
        Assert.Equal("done", Status(await SignOffAsync(org.Admin, cancelled, signed)));
        foreach (var row in new[] { closedRow, cancelledRow })
        {
            var r = await RowAsync(row);
            Assert.Equal(((DateTimeOffset?)off, (DateTimeOffset?)signed), (r.RemovedAt, r.SignedOffAt));
        }
        Assert.Equal((DateTimeOffset?)check, (await RowAsync(cancelledRow)).VerifiedAt);
        // Applying still needs open work.
        Assert.Equal("rejected", Status(await ApplyAsync(org.Admin, cancelled, unused, "L-3", Ago(5))));
        Assert.Equal(("Closed", "Cancelled"), ((await Ok(await org.Admin.GetAsync($"/api/work-orders/{closed}"))).GetProperty("status").GetString(),
            (await Ok(await org.Admin.GetAsync($"/api/work-orders/{cancelled}"))).GetProperty("status").GetString()));
    }

    [SkippableFact]
    public async Task Sign_off_stamps_every_removed_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        var (applied, verified, earlier) = (Ago(60), Ago(59), Ago(25));
        var a = await IsolationAsync(fx, wo, "MCC-1", applied, verified, removed: Ago(20));
        var b = await IsolationAsync(fx, wo, "MCC-2", applied, verified, removed: Ago(15));
        var on = await IsolationAsync(fx, wo, "MCC-3", applied, verified);
        var signed = await IsolationAsync(fx, wo, "MCC-4", applied, verified, removed: Ago(30), signedOff: earlier);
        var at = Ago(10);

        Assert.Equal("done", Status(await SignOffAsync(org.Admin, wo, at)));
        var picture = Assert.Single(await SignaturesAsync(wo));
        Assert.Equal("Admin", picture.SignedBy);
        foreach (var row in new[] { a, b })
        {
            var r = await RowAsync(row);
            Assert.Equal(((DateTimeOffset?)at, (Guid?)picture.Id, (Guid?)org.AdminId, "Admin"), (r.SignedOffAt, r.SignOffAttachmentId, r.SignedOffById, r.SignedOffByName));
        }
        var still = await RowAsync(on);
        Assert.Null(still.SignedOffAt);
        Assert.Null(still.SignOffAttachmentId);
        var before = await RowAsync(signed);
        Assert.Equal(((DateTimeOffset?)earlier, (Guid?)null, "Rig"), (before.SignedOffAt, before.SignOffAttachmentId, before.SignedOffByName));
    }

    [SkippableFact]
    public async Task Shared_points_are_named()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        await PermitAsync(fx, wo, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(7)); // PTW-00001: this work order's own
        var row = await IsolationAsync(fx, wo, "MCC-9");
        var other = await WorkAsync(org);
        await IsolationAsync(fx, other, "MCC-9");
        await PermitAsync(fx, other, "HGT", PermitStatus.Requested); // PTW-00002: live, on the point
        var closed = await WorkAsync(org);
        await IsolationAsync(fx, closed, "MCC-9");
        await PermitAsync(fx, closed, "HOT", PermitStatus.Closed); // PTW-00003: not live
        var off = await WorkAsync(org);
        await IsolationAsync(fx, off, "MCC-9", applied: Ago(60), verified: Ago(59), removed: Ago(30));
        await PermitAsync(fx, off, "HOT", PermitStatus.Issued, Ago(60), DateTimeOffset.UtcNow.AddHours(7)); // PTW-00004: its lock is off the point

        var answer = await ApplyAsync(org.Admin, wo, row, "L-1", Ago(5));
        Assert.Equal(("done", "PTW-00002 also relies on this point."), (Status(answer), Message(answer)));

        // An Arabic phone hears it in Arabic.
        var fifth = await WorkAsync(org);
        var fifthRow = await IsolationAsync(fx, fifth, "MCC-9");
        var r = await SendAsync(org.Admin, HttpMethod.Post, "/api/tech/actions", "ar",
            new { clientId = Guid.NewGuid(), at = Ago(4), type = "lockout.apply", workOrderId = fifth, payload = new { isolationId = fifthRow, lockNumber = "L-2" } });
        var arabic = await Ok(r);
        Assert.Equal(("done", "PTW-00001, PTW-00002 يعتمد أيضًا على هذه النقطة."), (Status(arabic), Message(arabic)));
    }

    [SkippableFact]
    public async Task A_removed_row_rejects_queued_events()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        var kept = await IsolationAsync(fx, wo, "MCC-1", applied: Ago(60));
        var gone = await IsolationAsync(fx, wo, "MCC-2");
        var elsewhere = await IsolationAsync(fx, await WorkAsync(org), "MCC-3");
        var before = await RowAsync(kept);

        // The office takes the planned point off while the phone is offline.
        var removed = await org.Admin.DeleteAsync($"/api/work-orders/{wo}/isolations/{gone}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        foreach (var answer in new[]
                 {
                     await ApplyAsync(org.Admin, wo, gone, "L-2", Ago(10)), await VerifyAsync(org.Admin, wo, gone, Ago(9)), await RemoveAsync(org.Admin, wo, gone, Ago(8)),
                     await ApplyAsync(org.Admin, wo, elsewhere, "L-3", Ago(7)), // a row of another work order is not on this one
                 })
            Assert.Equal(("rejected", RowGone), (Status(answer), Message(answer)));

        var after = await RowAsync(kept);
        Assert.Equal((before.AppliedAt, before.VerifiedAt, before.RemovedAt, before.LockNumber), (after.AppliedAt, after.VerifiedAt, after.RemovedAt, after.LockNumber));
        Assert.Null((await RowAsync(elsewhere)).AppliedAt);
        Assert.Equal(1, await DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().CountAsync(i => i.WorkOrderId == wo)));
        Assert.Equal("Open", (await Ok(await org.Admin.GetAsync($"/api/work-orders/{wo}"))).GetProperty("status").GetString());
    }

    [SkippableFact]
    public async Task The_web_routes_use_the_same_rules()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = Cairo);
        var wo = await WorkAsync(org);
        var a = await IsolationAsync(fx, wo, "MCC-1");
        var b = await IsolationAsync(fx, wo, "MCC-2");
        var other = await WorkAsync(org);
        await IsolationAsync(fx, other, "MCC-1");
        await PermitAsync(fx, other, "HOT", PermitStatus.Requested); // PTW-00001

        var applied = await Ok(await WebAsync(org.Admin, wo, a, "apply", "L-1"));
        Assert.Equal("PTW-00001 also relies on this point.", MessageOf(applied));
        var on = await RowAsync(a);
        Assert.True(on.AppliedAt > DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal(("L-1", (Guid?)org.AdminId, "Admin"), (on.LockNumber, on.AppliedById, on.AppliedByName));
        Assert.Equal($"Already locked by Admin with lock L-1 at {InCairo(on.AppliedAt!.Value)}.", await TitleAsync(await WebAsync(org.Admin, wo, a, "apply", "L-2")));
        Assert.Equal("Enter the lock number.", await TitleAsync(await WebAsync(org.Admin, wo, b, "apply")));
        Assert.Equal("The lock number can be at most 30 characters.", await TitleAsync(await WebAsync(org.Admin, wo, b, "apply", new string('9', 31))));
        Assert.Equal(CheckTooEarly, await TitleAsync(await WebAsync(org.Admin, wo, b, "verify")));
        Assert.Equal(RemovalTooEarly, await TitleAsync(await WebAsync(org.Admin, wo, b, "remove")));
        Assert.Equal(RowGone, await TitleAsync(await WebAsync(org.Admin, wo, Guid.NewGuid(), "verify")));

        Assert.Null(MessageOf(await Ok(await WebAsync(org.Admin, wo, a, "verify"))));
        var verified = (await RowAsync(a)).VerifiedAt;
        await Ok(await WebAsync(org.Admin, wo, a, "verify")); // again: no change
        Assert.Equal(verified, (await RowAsync(a)).VerifiedAt);
        Assert.Equal(NothingToSignOff, await TitleAsync(await WebSignOffAsync(org.Admin, wo)));
        await Ok(await WebAsync(org.Admin, wo, a, "remove"));
        var signOff = await Ok(await WebSignOffAsync(org.Admin, wo));
        Assert.Equal(1, signOff.GetProperty("signedOff").GetInt32());
        var picture = Assert.Single(await SignaturesAsync(wo));
        var done = await RowAsync(a);
        Assert.Equal(((Guid?)picture.Id, (Guid?)org.AdminId, "Admin"), (done.SignOffAttachmentId, done.SignedOffById, done.SignedOffByName));
        Assert.True(done.SignedOffAt >= done.RemovedAt);
        Assert.Null((await RowAsync(b)).AppliedAt);

        // Checks, removals and sign-offs on closed work (C18); a new lock needs open work.
        var closed = await WorkAsync(org);
        var closedRow = await IsolationAsync(fx, closed, "MCC-3", applied: Ago(60), verified: Ago(59));
        var unused = await IsolationAsync(fx, closed, "MCC-4");
        await SetStatusAsync(closed, WorkOrderStatus.Closed);
        await Ok(await WebAsync(org.Admin, closed, closedRow, "remove"));
        await Ok(await WebSignOffAsync(org.Admin, closed));
        Assert.NotNull((await RowAsync(closedRow)).SignedOffAt);
        Assert.Equal("This work order is closed, so no lock can go on it.", await TitleAsync(await WebAsync(org.Admin, closed, unused, "apply", "L-4")));

        // Lock-out needs "Execute work orders"; a work order the person can't see is not found.
        var role = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Viewers", description = (string?)null, permissions = new[] { "workorders.view" } })));
        var email = Addr("viewer");
        await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Viewer", email, isActive = true, roleIds = new[] { role }, password = Password, siteIds = Array.Empty<Guid>() }));
        var viewer = fx.Client();
        await Ok(await viewer.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        Assert.Equal(HttpStatusCode.Forbidden, (await WebAsync(viewer, wo, b, "apply", "L-5")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await WebSignOffAsync(viewer, wo)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WebAsync(org.Admin, Guid.NewGuid(), b, "apply", "L-5")).StatusCode);
    }

    [SkippableFact]
    public async Task The_bundle_carries_permits_and_locks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var me = (await EmployeeAsync(org.Admin, $"ME{Guid.NewGuid():N}"[..8], userId: org.AdminId)).Id;
        var wo = await WorkAsync(org, [me]);
        await RequireAsync(fx, wo, "HGT");
        await RequireAsync(fx, wo, "HOT");
        var (issuedAt, validTo) = (Ago(60), Ago(-420));
        var permit = await PermitAsync(fx, wo, "HOT", PermitStatus.Issued, issuedAt, validTo); // PTW-00001
        await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).ExecuteUpdateAsync(s => s.SetProperty(p => p.HolderName, "Ahmed Welder")));
        var a = await IsolationAsync(fx, wo, "MCC-1");
        var b = await IsolationAsync(fx, wo, "MCC-2");
        var lockedAt = Ago(15);
        Assert.Equal("done", Status(await ApplyAsync(org.Admin, wo, a, "L-1", lockedAt)));
        var other = await WorkAsync(org);
        await IsolationAsync(fx, other, "MCC-1");
        await PermitAsync(fx, other, "HGT", PermitStatus.Approved); // PTW-00002

        var bundle = await Ok(await org.Admin.GetAsync("/api/tech/bundle"));
        Assert.True(bundle.GetProperty("can").GetProperty("lockout").GetBoolean());
        var job = bundle.GetProperty("jobs").EnumerateArray().Single(j => Id(j) == wo);
        var p = Assert.Single(job.GetProperty("permits").EnumerateArray());
        Assert.Equal((permit, "PTW-00001", "Hot work", "Issued", "Ahmed Welder"),
            (Id(p), p.GetProperty("number").GetString(), p.GetProperty("typeName").GetString(), p.GetProperty("status").GetString(), p.GetProperty("holderName").GetString()));
        Assert.Equal((issuedAt, validTo), (p.GetProperty("issuedAt").GetDateTimeOffset(), p.GetProperty("validTo").GetDateTimeOffset()));
        var hot = await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == "HOT").Select(t => t.Id).SingleAsync());
        Assert.Equal([(hot, "Hot work"), (await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == "HGT").Select(t => t.Id).SingleAsync()), "Work at height")],
            job.GetProperty("requiredPermitTypes").EnumerateArray().Select(t => (Id(t), t.GetProperty("name").GetString())));
        var locks = job.GetProperty("isolations").EnumerateArray().ToList();
        Assert.Equal([a, b], locks.Select(Id));
        var first = locks[0];
        Assert.Equal(("MCC-1", "Panel MCC-1", "Electrical", "BreakerLock", "TryStart", "L-1", "Admin"),
            (first.GetProperty("code").GetString(), first.GetProperty("where").GetString(), first.GetProperty("energyType").GetString(), first.GetProperty("lockType").GetString(),
             first.GetProperty("verifyMethod").GetString(), first.GetProperty("lockNumber").GetString(), first.GetProperty("appliedByName").GetString()));
        Assert.Equal(lockedAt, first.GetProperty("appliedAt").GetDateTimeOffset());
        foreach (var field in new[] { "verifiedAt", "removedAt", "signedOffAt" }) Assert.Equal(JsonValueKind.Null, first.GetProperty(field).ValueKind);
        Assert.Equal(["PTW-00002"], first.GetProperty("sharedWith").EnumerateArray().Select(s => s.GetString()));
        Assert.Empty(locks[1].GetProperty("sharedWith").EnumerateArray());

        // In the phone's language.
        var ar = (await GetAsync(org.Admin, "/api/tech/bundle", "ar")).GetProperty("jobs").EnumerateArray().Single(j => Id(j) == wo);
        Assert.Equal("أعمال ساخنة", Assert.Single(ar.GetProperty("permits").EnumerateArray()).GetProperty("typeName").GetString());
        Assert.Equal(["أعمال ساخنة", "العمل على ارتفاع"], ar.GetProperty("requiredPermitTypes").EnumerateArray().Select(t => t.GetProperty("name").GetString()));

        // Someone who can only look at work can't do lock-out on the phone.
        var role = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Viewers", description = (string?)null, permissions = new[] { "workorders.view" } })));
        var email = Addr("viewer");
        var viewerId = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Viewer", email, isActive = true, roleIds = new[] { role }, password = Password, siteIds = Array.Empty<Guid>() })));
        await EmployeeAsync(org.Admin, $"VW{Guid.NewGuid():N}"[..8], userId: viewerId);
        var viewer = fx.Client();
        await Ok(await viewer.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        Assert.False((await Ok(await viewer.GetAsync("/api/tech/bundle"))).GetProperty("can").GetProperty("lockout").GetBoolean());
    }

    [SkippableFact]
    public async Task Safety_signatures_cant_be_deleted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        await IsolationAsync(fx, wo, "MCC-1", applied: Ago(60), verified: Ago(59), removed: Ago(20));
        Assert.Equal("done", Status(await SignOffAsync(org.Admin, wo, Ago(10))));
        var lockPicture = Assert.Single(await SignaturesAsync(wo)).Id;

        // An issued work-at-height permit (no approval, no gas test): the issuer's and receiver's signatures are pictures of the permit.
        var hgt = await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == "HGT").Select(t => t.Id).SingleAsync());
        var permit = Id(await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/permits", new { permitTypeId = hgt, description = "Fix the gutter", holderName = "Ahmed Welder" })));
        var issue = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new[] { "Yes", "Yes", "Yes" })), "answers" }, { Png(), "issuer", "issuer.png" }, { Png(), "receiver", "receiver.png" },
        };
        await Ok(await org.Admin.PostAsync($"/api/permits/{permit}/issue", issue));
        var issuerPicture = await DbAsync(fx, db => db.PermitSignatures.IgnoreQueryFilters().Where(s => s.PermitId == permit && s.Role == PermitSignatureRole.Issuer)
            .Select(s => s.AttachmentId!.Value).SingleAsync());
        var issuerFile = await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == issuerPicture));
        Assert.Equal(("Signature — Admin", Attachment.PermitSignature), (issuerFile.Description, issuerFile.SafetyRecord)); // a permit signature keeps its caption

        foreach (var picture in new[] { lockPicture, issuerPicture })
        {
            Assert.Equal(SignatureKept, await TitleAsync(await org.Admin.DeleteAsync($"/api/attachments/{picture}"), HttpStatusCode.Conflict));
            Assert.Equal("هذا التوقيع جزء من سجل سلامة ولا يمكن حذفه.",
                await TitleAsync(await SendAsync(org.Admin, HttpMethod.Delete, $"/api/attachments/{picture}", "ar"), HttpStatusCode.Conflict));
            // The row and the file stay.
            Assert.True(await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().AnyAsync(x => x.Id == picture)));
            Assert.Equal(HttpStatusCode.OK, (await org.Admin.GetAsync($"/api/attachments/{picture}/content")).StatusCode);
        }
        Assert.Equal(lockPicture, (await DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().SingleAsync(i => i.WorkOrderId == wo))).SignOffAttachmentId);

        // The lock goes on again: a new cycle, and its row no longer names the old sign-off. The old picture is still part of the record.
        var row = (await DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().SingleAsync(i => i.WorkOrderId == wo))).Id;
        Assert.Equal("done", Status(await ApplyAsync(org.Admin, wo, row, "L-9", Ago(5))));
        Assert.Null((await RowAsync(row)).SignOffAttachmentId);
        Assert.Equal(SignatureKept, await TitleAsync(await org.Admin.DeleteAsync($"/api/attachments/{lockPicture}"), HttpStatusCode.Conflict));
        Assert.True(await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().AnyAsync(x => x.Id == lockPicture)));

        // A plain photo of the same work order still deletes.
        using var form = new MultipartFormDataContent { { new StringContent("WorkOrder"), "entityType" }, { new StringContent(wo.ToString()), "entityId" } };
        form.Add(Png(), "file", "photo.png");
        var photo = Id((await Ok(await org.Admin.PostAsync("/api/attachments", form)))[0]); // the upload answers the list of files it saved
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/attachments/{photo}")).StatusCode);
    }

    [SkippableFact]
    public async Task Web_lock_moves_refuse_api_keys()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        var row = await IsolationAsync(fx, wo, "MCC-1");
        var off = await IsolationAsync(fx, wo, "MCC-2", applied: Ago(60), verified: Ago(59), removed: Ago(20));
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new
        {
            name = "Lock robot", description = "", permissions = new[] { "workorders.view", "workorders.execute", "permits.manage" },
        }));
        var key = KeyClient(fx, (await KeyAsync(org.Admin, await ServiceAccountAsync(org.Admin, "Robot", "Lock robot"))).Key);

        // A key acts for a service account: it can't put a lock on, check it, take it off or sign for it.
        Assert.Equal(ByAPerson, await TitleAsync(await WebAsync(key, wo, row, "apply", "L-1")));
        Assert.Equal(ByAPerson, await TitleAsync(await WebAsync(key, wo, row, "verify")));
        Assert.Equal(ByAPerson, await TitleAsync(await WebAsync(key, wo, row, "remove")));
        Assert.Equal(ByAPerson, await TitleAsync(await WebSignOffAsync(key, wo)));
        Assert.Null((await RowAsync(row)).AppliedAt);
        Assert.Null((await RowAsync(off)).SignedOffAt);
        Assert.Empty(await SignaturesAsync(wo));
        // Planning stays open to keys: a point that wasn't needed comes off the plan.
        Assert.Equal(HttpStatusCode.NoContent, (await key.DeleteAsync($"/api/work-orders/{wo}/isolations/{row}")).StatusCode);
    }

    [SkippableFact]
    public async Task A_lock_that_came_off_cant_be_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        var (on, off) = (Ago(60), Ago(20));
        var phone = await IsolationAsync(fx, wo, "MCC-1", applied: on, removed: off);
        var web = await IsolationAsync(fx, wo, "MCC-2", applied: on, removed: Ago(5));
        var unchecked_ = await IsolationAsync(fx, wo, "MCC-3", applied: on);

        // A check after the removal, from the phone's queue or the web, is refused.
        var late = await VerifyAsync(org.Admin, wo, phone, Ago(10));
        Assert.Equal(("rejected", AlreadyOff), (Status(late), Message(late)));
        Assert.Equal(AlreadyOff, await TitleAsync(await WebAsync(org.Admin, wo, web, "verify")));
        Assert.Null((await RowAsync(web)).VerifiedAt);
        // A check queued offline before the removal still lands, at its own time.
        var queued = Ago(30);
        Assert.Equal("done", Status(await VerifyAsync(org.Admin, wo, phone, queued)));
        Assert.Equal((DateTimeOffset?)queued, (await RowAsync(phone)).VerifiedAt);
        // A removal without a check stays allowed.
        Assert.Equal("done", Status(await RemoveAsync(org.Admin, wo, unchecked_, Ago(2))));
        Assert.NotNull((await RowAsync(unchecked_)).RemovedAt);
    }

    [SkippableFact]
    public async Task Two_people_putting_a_lock_on_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = Cairo);
        var wo = await WorkAsync(org);
        var row = await IsolationAsync(fx, wo, "MCC-1");
        var theirs = Ago(1);
        // Sami's lock lands between this apply reading the row and writing it.
        var touch = new TouchOnce(() => DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().Where(i => i.Id == row).ExecuteUpdateAsync(x => x
            .SetProperty(i => i.LockNumber, "L-1").SetProperty(i => i.AppliedAt, theirs).SetProperty(i => i.AppliedByName, "Sami"))));
        var c = await FlakyOnce.HostAsync(fx, touch, org.AdminEmail, "Passw0rd!x");
        touch.Arm("UPDATE [WorkOrderIsolations]");
        Assert.Equal($"Already locked by Sami with lock L-1 at {InCairo(theirs)}.", await TitleAsync(await WebAsync(c, wo, row, "apply", "L-2")));
        Assert.True(touch.Fired);
        var r = await RowAsync(row);
        Assert.Equal(("L-1", "Sami", (DateTimeOffset?)theirs), (r.LockNumber, r.AppliedByName, r.AppliedAt));
    }

    [SkippableFact]
    public async Task No_lock_on_finished_work_reads_in_arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        foreach (var status in new[] { WorkOrderStatus.Completed, WorkOrderStatus.Closed, WorkOrderStatus.Cancelled })
        {
            var wo = await WorkAsync(org);
            var row = await IsolationAsync(fx, wo, "MCC-1");
            await SetStatusAsync(wo, status);
            var title = await TitleAsync(await SendAsync(org.Admin, HttpMethod.Post, $"/api/work-orders/{wo}/isolations/{row}/apply", "ar", new { lockNumber = "L-1" }));
            Assert.StartsWith("أمر العمل هذا", title);
            Assert.Empty(ArabicCoverageTests.EnglishLeft(title));
        }
    }

    [SkippableFact]
    public async Task Lock_sign_off_pictures_are_marked_and_captioned()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var me = (await EmployeeAsync(org.Admin, $"ME{Guid.NewGuid():N}"[..8], userId: org.AdminId)).Id;
        var phone = await WorkAsync(org, [me]);
        await IsolationAsync(fx, phone, "MCC-1", applied: Ago(60), verified: Ago(59), removed: Ago(20));
        var web = await WorkAsync(org);
        await IsolationAsync(fx, web, "MCC-2", applied: Ago(60), verified: Ago(59), removed: Ago(20));

        Assert.Equal("done", Status(await SignOffAsync(org.Admin, phone, Ago(10))));
        await Ok(await WebSignOffAsync(org.Admin, web));
        foreach (var wo in new[] { phone, web })
        {
            var picture = Assert.Single(await SignaturesAsync(wo));
            Assert.Equal(("Locks removed — signed by Admin", Attachment.LockSignOff), (picture.Description, picture.SafetyRecord));
            // Stored in English, shown in the reader's language.
            var listed = Assert.Single((await Ok(await org.Admin.GetAsync($"/api/attachments?entityType=WorkOrder&entityId={wo}"))).EnumerateArray());
            Assert.Equal(("Locks removed — signed by Admin", "lock-sign-off"), (listed.GetProperty("description").GetString(), listed.GetProperty("safetyRecord").GetString()));
            var arabic = Assert.Single((await GetAsync(org.Admin, $"/api/attachments?entityType=WorkOrder&entityId={wo}", "ar")).EnumerateArray());
            Assert.Equal("أُزيلت الأقفال — اعتمدها Admin", arabic.GetProperty("description").GetString());
        }
        // The phone knows the picture by its mark, never by its file name.
        var job = (await Ok(await org.Admin.GetAsync("/api/tech/bundle"))).GetProperty("jobs").EnumerateArray().Single(j => Id(j) == phone);
        Assert.Equal("lock-sign-off", Assert.Single(job.GetProperty("files").EnumerateArray()).GetProperty("safetyRecord").GetString());
    }
}
