using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using FourC.Cmms.Api.Features.Safety;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.SafetyRig;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 8: the permit lifecycle (spec §1 Moves): request, approve, issue and re-issue, suspend, close, cancel and gas tests.</summary>
public class PermitTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Holder = "Ahmed Welder";
    private static readonly string[] AllYes = ["Yes", "Yes", "Yes"];

    /// <summary>A 1×1 PNG: a drawn signature as the screens send it.</summary>
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static DateTimeOffset Ago(int minutes)
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        return new DateTimeOffset(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    private static async Task<Guid> WorkAsync(HttpClient admin, Guid site, Guid? location = null, Guid[]? assignees = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Weld the rail", siteId = site, locationId = location, priority = "Medium", type = "Corrective", assigneeIds = assignees ?? [],
        })));

    private static Task<HttpResponseMessage> MoveAsync(HttpClient c, Guid wo, string status) => c.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status });

    private static async Task<(string Status, string? HoldReason)> StateAsync(HttpClient c, Guid wo)
    {
        var d = await Ok(await c.GetAsync($"/api/work-orders/{wo}"));
        return (d.GetProperty("status").GetString()!, d.GetProperty("holdReason").ValueKind == JsonValueKind.String ? d.GetProperty("holdReason").GetString() : null);
    }

    private Task<Guid> TypeIdAsync(Guid tenant, string code) =>
        DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == tenant && t.Code == code && !t.IsDeleted).Select(t => t.Id).SingleAsync());

    private static Task<HttpResponseMessage> RequestAsync(HttpClient c, Guid wo, Guid type, Guid? holderEmployee = null, Guid? holderCompany = null) =>
        c.PostAsJsonAsync($"/api/work-orders/{wo}/permits", new
        {
            permitTypeId = type, description = "Weld the bracket", holderEmployeeId = holderEmployee, holderCompanyId = holderCompany,
            holderName = holderEmployee is null ? Holder : null, holderPhone = "0100 000 0000",
        });

    private static async Task<Guid> RequestedAsync(HttpClient c, Guid wo, Guid type, Guid? holderEmployee = null) => Id(await Ok(await RequestAsync(c, wo, type, holderEmployee)));

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid permit) => await Ok(await c.GetAsync($"/api/permits/{permit}"));

    private static async Task<string> VersionAsync(HttpClient c, Guid permit) => (await DetailAsync(c, permit)).GetProperty("rowVersion").GetString()!;

    private static async Task<HttpResponseMessage> ApproveAsync(HttpClient c, Guid permit, string? version = null) =>
        await c.PostAsJsonAsync($"/api/permits/{permit}/approve", new { rowVersion = version ?? await VersionAsync(c, permit) });

    private static ByteArrayContent Png()
    {
        var c = new ByteArrayContent(Pixel);
        c.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return c;
    }

    private static object Gas(decimal lel = 0, params (string Name, decimal Value)[] more) => new
    {
        instrument = "Altair 4X",
        readings = new[] { new { name = "O₂", value = 20.9m }, new { name = "LEL", value = lel } }.Concat(more.Select(m => new { name = m.Name, value = m.Value })).ToArray(),
    };

    /// <summary>A gas test sent with an issue that says when it was taken.</summary>
    private static object GasAt(DateTimeOffset takenAt, decimal lel = 0) => new
    {
        instrument = "Altair 4X", takenAt,
        readings = new[] { new { name = "O₂", value = 20.9m }, new { name = "LEL", value = lel } },
    };

    /// <summary>The permit was asked for <paramref name="minutes"/> ago (a test may not be older than the request).</summary>
    private Task<int> RequestedAgoAsync(Guid permit, int minutes) =>
        DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).ExecuteUpdateAsync(s => s.SetProperty(p => p.RequestedAt, Ago(minutes))));

    /// <summary>An issue form: answers, an optional gas test (recorded at the issue time), valid until, and the issuer's, receiver's and extra signatures.</summary>
    private static MultipartFormDataContent IssueForm(string version, string[] answers, object? gas, string[] extras, DateTimeOffset? validTo = null, bool receiver = true)
    {
        var f = new MultipartFormDataContent
        {
            { new StringContent(version), "rowVersion" },
            { new StringContent(JsonSerializer.Serialize(answers)), "answers" },
            { Png(), "issuer", "issuer.png" },
        };
        if (gas is not null) f.Add(new StringContent(JsonSerializer.Serialize(gas)), "gasTest");
        if (validTo is { } v) f.Add(new StringContent(v.ToString("O")), "validTo");
        if (receiver) f.Add(Png(), "receiver", "receiver.png");
        for (var i = 0; i < extras.Length; i++)
        {
            f.Add(Png(), $"extra{i}", $"extra{i}.png");
            f.Add(new StringContent(extras[i]), $"extraName{i}");
        }
        return f;
    }

    private static async Task<HttpResponseMessage> IssueAsync(HttpClient c, Guid permit, string[] answers, object? gas, string[] extras, DateTimeOffset? validTo = null, bool receiver = true) =>
        await c.PostAsync($"/api/permits/{permit}/issue", IssueForm(await VersionAsync(c, permit), answers, gas, extras, validTo, receiver));

    private static async Task<HttpResponseMessage> CloseAsync(HttpClient c, Guid permit, bool signatures = true)
    {
        var f = new MultipartFormDataContent { { new StringContent(await VersionAsync(c, permit)), "rowVersion" }, { new StringContent("Area clean, hot work over"), "note" } };
        if (signatures)
        {
            f.Add(Png(), "handBack", "handback.png");
            f.Add(Png(), "issuer", "issuer.png");
        }
        return await c.PostAsync($"/api/permits/{permit}/close", f);
    }

    private static async Task<HttpResponseMessage> SuspendAsync(HttpClient c, Guid permit, string reason) =>
        await c.PostAsJsonAsync($"/api/permits/{permit}/suspend", new { reason, rowVersion = await VersionAsync(c, permit) });

    private static async Task<HttpResponseMessage> CancelAsync(HttpClient c, Guid permit, string? reason) =>
        await c.PostAsJsonAsync($"/api/permits/{permit}/cancel", new { reason, rowVersion = await VersionAsync(c, permit) });

    private static Task<HttpResponseMessage> GasTestAsync(HttpClient c, Guid permit, object gas, DateTimeOffset? takenAt = null)
    {
        var body = JsonSerializer.SerializeToElement(gas);
        var withTime = new Dictionary<string, object?> { ["instrument"] = body.GetProperty("instrument").GetString(), ["readings"] = body.GetProperty("readings"), ["takenAt"] = takenAt };
        return c.PostAsJsonAsync($"/api/permits/{permit}/gas-tests", withTime);
    }

    /// <summary>A refusal's sentence (the problem's title), after checking its status.</summary>
    private static async Task<string> TitleAsync(HttpResponseMessage r, HttpStatusCode status = HttpStatusCode.BadRequest)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!;
    }

    private Task<Permit> ReadAsync(Guid permit) => DbAsync(fx, db => db.Permits.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == permit));

    private Task<List<PermitSignature>> SignaturesAsync(Guid permit) =>
        DbAsync(fx, db => db.PermitSignatures.IgnoreQueryFilters().AsNoTracking().Where(s => s.PermitId == permit).OrderBy(s => s.Round).ThenBy(s => s.Role).ToListAsync());

    private Task<List<PermitGasTest>> GasTestsAsync(Guid permit) =>
        DbAsync(fx, db => db.PermitGasTests.IgnoreQueryFilters().AsNoTracking().Where(s => s.PermitId == permit).OrderBy(s => s.TakenAt).ToListAsync());

    private Task<List<FourC.Cmms.Core.Files.Attachment>> FilesAsync(Guid permit) =>
        DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityType == "Permit" && a.EntityId == permit).ToListAsync());

    private Task<List<WorkOrderPermitRequirement>> RequirementsAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderPermitRequirements.IgnoreQueryFilters().AsNoTracking().Where(r => r.WorkOrderId == wo).ToListAsync());

    private async Task<(HttpClient Client, Guid Id)> RoleUserAsync(HttpClient admin, string[] permissions, Guid[]? sites = null)
    {
        var role = Id(await Ok(await admin.PostAsJsonAsync("/api/roles", new { name = $"Role {Guid.NewGuid():N}"[..20], description = (string?)null, permissions })));
        var email = Addr("permits");
        var user = Id(await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = "Permit person", email, isActive = true, roleIds = new[] { role }, password = Password, siteIds = sites ?? [] })));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        return (c, user);
    }

    [SkippableFact]
    public async Task Requesting_numbers_the_permit_and_gates_the_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var hot = await TypeIdAsync(org.Tenant, "HOT");
        var wo = await WorkAsync(org.Admin, org.Site, org.Location);

        var made = await Ok(await RequestAsync(org.Admin, wo, hot));
        Assert.Equal(("PTW-00001", false), (made.GetProperty("number").GetString(), made.GetProperty("held").GetBoolean()));
        var p = await ReadAsync(Id(made));
        Assert.Equal((PermitStatus.Requested, 0, Holder, (Guid?)org.AdminId, org.Site), (p.Status, p.Round, p.HolderName, p.RequestedById, p.SiteId));
        Assert.Equal(SafetySource.Request, Assert.Single(await RequirementsAsync(wo)).Source);

        // The request gates the work at once.
        var errors = JsonDocument.Parse(await Bad(await MoveAsync(org.Admin, wo, "InProgress"))).RootElement.GetProperty("errors");
        Assert.Equal(["This work can't start until its permit is issued: Hot work: PTW-00001 is requested, not issued."],
            errors.GetProperty("safety").EnumerateArray().Select(m => m.GetString()));

        // One live permit of a type per work order.
        Assert.Equal("This work order already has a live Hot work permit: PTW-00001.", await TitleAsync(await RequestAsync(org.Admin, wo, hot)));

        // A request on running work holds it (B2).
        var running = await WorkAsync(org.Admin, org.Site);
        await Ok(await MoveAsync(org.Admin, running, "InProgress"));
        var held = await Ok(await RequestAsync(org.Admin, running, await TypeIdAsync(org.Tenant, "HGT")));
        Assert.Equal(("PTW-00002", true), (held.GetProperty("number").GetString(), held.GetProperty("held").GetBoolean()));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, running));

        // The holder's company must be a contractor.
        var shop = await DbAsync(fx, async db =>
        {
            var s = new Supplier { TenantId = org.Tenant, Code = "PARTS", Name = "Parts shop", IsContractor = false };
            db.Suppliers.Add(s);
            await db.SaveChangesAsync();
            return s.Id;
        });
        var other = await WorkAsync(org.Admin, org.Site);
        Assert.Equal("Choose a contractor company.", await TitleAsync(await RequestAsync(org.Admin, other, hot, holderCompany: shop)));

        // Closed work takes no request.
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == other).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WorkOrderStatus.Closed)));
        Assert.Equal("This work order is closed. Reopen it to make changes.", await TitleAsync(await RequestAsync(org.Admin, other, hot)));
        Assert.Equal(2, await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().CountAsync(x => x.TenantId == org.Tenant)));
        Assert.Empty(await RequirementsAsync(other));
    }

    [SkippableFact]
    public async Task The_full_hot_work_cycle()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (welder, _) = await EmployeeAsync(org.Admin, "W1");
        var wo = await WorkAsync(org.Admin, org.Site, org.Location, [welder]);
        var requester = await RoleUserAsync(org.Admin, ["workorders.view", "workorders.execute"]);
        var permit = await RequestedAsync(requester.Client, wo, await TypeIdAsync(org.Tenant, "HOT"));

        // Approve (another person), then issue with answers, a passing gas test, a validity and three signatures.
        await Ok(await ApproveAsync(org.Admin, permit));
        var validTo = DateTimeOffset.UtcNow.AddHours(6);
        validTo = new DateTimeOffset(validTo.Ticks - validTo.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        await Ok(await IssueAsync(org.Admin, permit, ["Yes", "Yes", "NotApplicable"], Gas(), ["Omar Watch"], validTo));
        var first = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Issued, 1, (DateTimeOffset?)validTo, (Guid?)org.AdminId), (first.Status, first.Round, first.ValidTo, first.ApprovedById));
        Assert.Equal(first.IssuedAt, first.FirstIssuedAt);
        Assert.Equal([PermitAnswer.Yes, PermitAnswer.Yes, PermitAnswer.NotApplicable], first.Answers.Select(a => a.Answer));
        var round1 = await SignaturesAsync(permit);
        Assert.Equal([(PermitSignatureRole.Issuer, "Admin"), (PermitSignatureRole.Receiver, Holder), (PermitSignatureRole.Extra, "Omar Watch")],
            round1.Select(s => (s.Role, s.SignedByName)));
        Assert.Equal("Fire watch", round1[2].RoleName);
        var files = await FilesAsync(permit);
        Assert.Equal(3, files.Count);
        Assert.All(files, f => Assert.True(f.IsSignature));
        Assert.Equal(round1.Select(s => s.AttachmentId).Order(), files.Select(f => (Guid?)f.Id).Order());
        Assert.True(Assert.Single(await GasTestsAsync(permit)).Passed);

        // The start passes.
        Assert.Equal("InProgress", (await Ok(await MoveAsync(org.Admin, wo, "InProgress"))).GetProperty("status").GetString());

        // Suspend: the work goes on hold and the welder hears.
        await Ok(await SuspendAsync(org.Admin, permit, "Smoke seen"));
        var suspended = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Suspended, "Smoke seen", 1), (suspended.Status, suspended.SuspendReason, suspended.TimesSuspended));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, wo));
        Assert.NotEmpty(await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.TenantId == org.Tenant && e.EventKey == EmailEvents.PermitSuspended).ToListAsync()));

        // Re-issue: round 2 with new signatures and a fresh test; the first issue time stays.
        await Ok(await IssueAsync(org.Admin, permit, AllYes, Gas(), ["Omar Watch"]));
        var again = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Issued, 2, first.FirstIssuedAt), (again.Status, again.Round, again.FirstIssuedAt));
        Assert.True(again.IssuedAt >= first.IssuedAt);
        Assert.Equal(again.IssuedAt!.Value.AddHours(8), again.ValidTo);
        Assert.Equal([1, 1, 1, 2, 2, 2], (await SignaturesAsync(permit)).Select(s => s.Round));
        Assert.Equal(2, (await GasTestsAsync(permit)).Count);

        // Resume passes.
        Assert.Equal("InProgress", (await Ok(await MoveAsync(org.Admin, wo, "InProgress"))).GetProperty("status").GetString());

        // Close with the hand-back: the permit leaves Issued, so the running work is held.
        await Ok(await CloseAsync(org.Admin, permit));
        var closed = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Closed, "Area clean, hot work over", "Admin"), (closed.Status, closed.CloseNote, closed.ClosedByName));
        Assert.Equal([(PermitSignatureRole.HandBack, Holder), (PermitSignatureRole.CloseIssuer, "Admin")],
            (await SignaturesAsync(permit)).Where(s => s.Role >= PermitSignatureRole.HandBack).Select(s => (s.Role, s.SignedByName)));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, wo));

        // The detail and the activity log name it "{Number} · {type name}".
        var detail = await DetailAsync(org.Admin, permit);
        Assert.Equal(("PTW-00001", "Closed", "HOT"), (detail.GetProperty("number").GetString(), detail.GetProperty("status").GetString(),
            detail.GetProperty("type").GetProperty("code").GetString()));
        Assert.Equal(8, detail.GetProperty("signatures").GetArrayLength());
        var activity = await Ok(await org.Admin.GetAsync($"/api/activity?entityType=Permit&entityId={permit}"));
        Assert.Contains(activity.GetProperty("items").EnumerateArray(), a => a.GetProperty("recordLabel").GetString() == "PTW-00001 · Hot work");
    }

    [SkippableFact]
    public async Task Four_eyes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (hot, hgt) = (await TypeIdAsync(org.Tenant, "HOT"), await TypeIdAsync(org.Tenant, "HGT"));
        var all = new[] { "workorders.view", "workorders.execute", "permits.approve", "permits.issue" };
        var a = await RoleUserAsync(org.Admin, all);

        // The requester can't approve their own request; someone else can.
        var own = await RequestedAsync(a.Client, await WorkAsync(org.Admin, org.Site), hot);
        Assert.Equal("You can't approve a permit you requested.", await TitleAsync(await ApproveAsync(a.Client, own)));
        Assert.Equal(PermitStatus.Requested, (await ReadAsync(own)).Status);
        Assert.False((await DetailAsync(a.Client, own)).GetProperty("canApprove").GetBoolean());
        Assert.True((await DetailAsync(org.Admin, own)).GetProperty("canApprove").GetBoolean());
        await Ok(await ApproveAsync(org.Admin, own));

        // The holder (by their employee's user) can't issue; another issuer, who also approved it, can.
        var holder = await RoleUserAsync(org.Admin, all);
        var (holderEmployee, _) = await EmployeeAsync(org.Admin, "H1", userId: holder.Id);
        var held = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), hot, holderEmployee);
        Assert.Equal("Tech H1", (await ReadAsync(held)).HolderName);
        await Ok(await ApproveAsync(a.Client, held));
        Assert.Equal("You can't issue a permit you hold.", await TitleAsync(await IssueAsync(holder.Client, held, AllYes, Gas(), ["Omar Watch"])));
        Assert.False((await DetailAsync(holder.Client, held)).GetProperty("canIssue").GetBoolean());
        Assert.Equal(PermitStatus.Approved, (await ReadAsync(held)).Status);
        await Ok(await IssueAsync(a.Client, held, AllYes, Gas(), ["Omar Watch"]));
        var issued = await ReadAsync(held);
        Assert.Equal((PermitStatus.Issued, (Guid?)a.Id, (Guid?)a.Id), (issued.Status, issued.ApprovedById, issued.IssuedById));

        // Closing is four-eyes too: the holder hands the permit back (their name on the hand-back), someone else closes it.
        Assert.Equal("You can't close a permit you hold.", await TitleAsync(await CloseAsync(holder.Client, held)));
        Assert.False((await DetailAsync(holder.Client, held)).GetProperty("canClose").GetBoolean());
        Assert.True((await DetailAsync(a.Client, held)).GetProperty("canClose").GetBoolean());
        Assert.Equal(PermitStatus.Issued, (await ReadAsync(held)).Status);
        await Ok(await CloseAsync(a.Client, held));
        Assert.Equal("Tech H1", Assert.Single(await SignaturesAsync(held), x => x.Role == PermitSignatureRole.HandBack).SignedByName);

        // The holder's employee deleted since still holds the permit: its user still can't issue it.
        var later = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), hot, holderEmployee);
        await Ok(await ApproveAsync(a.Client, later));
        await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == holderEmployee).ExecuteUpdateAsync(x => x.SetProperty(e => e.IsDeleted, true)));
        Assert.Equal("You can't issue a permit you hold.", await TitleAsync(await IssueAsync(holder.Client, later, AllYes, Gas(), ["Omar Watch"])));
        Assert.False((await DetailAsync(holder.Client, later)).GetProperty("canIssue").GetBoolean());
        Assert.Equal(PermitStatus.Approved, (await ReadAsync(later)).Status);

        // One person may request and issue a permit that needs no approval.
        var height = await RequestedAsync(a.Client, await WorkAsync(org.Admin, org.Site), hgt);
        Assert.True((await DetailAsync(a.Client, height)).GetProperty("canIssue").GetBoolean());
        await Ok(await IssueAsync(a.Client, height, AllYes, null, []));
        Assert.Equal(PermitStatus.Issued, (await ReadAsync(height)).Status);

        // A key acts for a service account, never a person: it reads, but can't approve, issue, suspend or close.
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Permit robot", description = (string?)null, permissions = all }));
        var key = KeyClient(fx, (await KeyAsync(org.Admin, await ServiceAccountAsync(org.Admin, "Robot", "Permit robot"))).Key);
        var waiting = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), hot);
        Assert.False((await DetailAsync(key, waiting)).GetProperty("canApprove").GetBoolean());
        Assert.Equal("A permit is signed by a person.", await TitleAsync(await ApproveAsync(key, waiting)));
        Assert.Equal("A permit is signed by a person.", await TitleAsync(await IssueAsync(key, height, AllYes, null, [])));
        Assert.Equal("A permit is signed by a person.", await TitleAsync(await SuspendAsync(key, height, "Wind")));
        Assert.Equal("A permit is signed by a person.", await TitleAsync(await CloseAsync(key, height)));
        Assert.Equal("A permit is signed by a person.", await TitleAsync(await GasTestAsync(key, waiting, Gas()))); // a test is signed for by who took it
        Assert.Equal((PermitStatus.Requested, PermitStatus.Issued), ((await ReadAsync(waiting)).Status, (await ReadAsync(height)).Status));
        Assert.Empty(await GasTestsAsync(waiting));
    }

    [SkippableFact]
    public async Task Issue_is_all_or_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        var permit = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), await TypeIdAsync(org.Tenant, "HOT"));
        await Ok(await ApproveAsync(approver.Client, permit));

        async Task NothingSavedAsync(int gasTests)
        {
            var p = await ReadAsync(permit);
            Assert.Equal((PermitStatus.Approved, 0, (DateTimeOffset?)null), (p.Status, p.Round, p.IssuedAt));
            Assert.Empty(await SignaturesAsync(permit));
            Assert.Empty(await FilesAsync(permit));
            Assert.Equal(gasTests, (await GasTestsAsync(permit)).Count);
        }

        Assert.Equal("Every question must be Yes or Not applicable: Fire extinguisher at the work?",
            await TitleAsync(await IssueAsync(org.Admin, permit, ["Yes", "No", "Yes"], Gas(), ["Omar Watch"])));
        await NothingSavedAsync(0);
        Assert.Equal("Add every signature: Receiver.", await TitleAsync(await IssueAsync(org.Admin, permit, AllYes, Gas(), ["Omar Watch"], receiver: false)));
        await NothingSavedAsync(0);
        Assert.Equal("Add every signature: Fire watch.", await TitleAsync(await IssueAsync(org.Admin, permit, AllYes, Gas(), [])));
        await NothingSavedAsync(0);
        Assert.Equal("Valid until can't be more than 8 hours after the issue.",
            await TitleAsync(await IssueAsync(org.Admin, permit, AllYes, Gas(), ["Omar Watch"], DateTimeOffset.UtcNow.AddHours(9))));
        await NothingSavedAsync(0);

        // A test recorded 61 minutes ago is too old to issue on, and so is one sent with the issue that says it was taken then.
        await RequestedAgoAsync(permit, 120);
        await Ok(await GasTestAsync(org.Admin, permit, Gas(), Ago(61)));
        Assert.Equal("Record a gas test taken in the last 60 minutes.", await TitleAsync(await IssueAsync(org.Admin, permit, AllYes, null, ["Omar Watch"])));
        await NothingSavedAsync(1);
        Assert.Equal("Record a gas test taken in the last 60 minutes.", await TitleAsync(await IssueAsync(org.Admin, permit, AllYes, GasAt(Ago(61)), ["Omar Watch"])));
        await NothingSavedAsync(1);
        // One taken 30 minutes ago keeps its time.
        var taken = Ago(30);
        await Ok(await IssueAsync(org.Admin, permit, AllYes, GasAt(taken), ["Omar Watch"]));
        Assert.Equal(taken, (await GasTestsAsync(permit)).Max(t => t.TakenAt));
    }

    [SkippableFact]
    public async Task An_empty_valid_until_is_the_cap()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        var permit = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), await TypeIdAsync(org.Tenant, "HOT"));
        await Ok(await ApproveAsync(approver.Client, permit));
        await Ok(await IssueAsync(org.Admin, permit, AllYes, Gas(), ["Omar Watch"]));
        var p = await ReadAsync(permit);
        Assert.Equal(p.IssuedAt!.Value.AddHours(8), p.ValidTo);
    }

    [SkippableFact]
    public async Task Gas_tests()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        var wo = await WorkAsync(org.Admin, org.Site);
        var permit = await RequestedAsync(org.Admin, wo, await TypeIdAsync(org.Tenant, "CSE"));
        await Ok(await ApproveAsync(approver.Client, permit));

        Assert.Equal("Enter every reading: CO.", await TitleAsync(await GasTestAsync(org.Admin, permit, Gas(0, ("H₂S", 0m)))));
        // At most six readings beyond the type's own.
        var extras = Enumerable.Range(1, 7).Select(i => ($"X{i}", 1m)).ToArray();
        Assert.Equal("A gas test can have at most 6 extra readings.",
            await TitleAsync(await GasTestAsync(org.Admin, permit, Gas(0, [("H₂S", 0m), ("CO", 0m), .. extras]))));
        Assert.Empty(await GasTestsAsync(permit));
        // A time more than two minutes ahead is refused.
        Assert.Equal("The test can't be in the future.",
            await TitleAsync(await GasTestAsync(org.Admin, permit, Gas(10, ("H₂S", 0m), ("CO", 25m)), DateTimeOffset.UtcNow.AddHours(2))));
        Assert.Empty(await GasTestsAsync(permit));

        // Limits are inclusive: LEL 10 passes, and the issue uses the recorded test. A time up to two minutes ahead (a phone clock running fast) counts as now.
        var exact = await Ok(await GasTestAsync(org.Admin, permit, Gas(10, ("H₂S", 0m), ("CO", 25m)), DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.Equal((true, false), (exact.GetProperty("passed").GetBoolean(), exact.GetProperty("suspended").GetBoolean()));
        Assert.True(Assert.Single(await GasTestsAsync(permit)).TakenAt <= DateTimeOffset.UtcNow);
        await Ok(await IssueAsync(org.Admin, permit, AllYes, null, ["Sara Attendant"]));
        await Ok(await MoveAsync(org.Admin, wo, "InProgress"));

        // Out of limits on an Issued permit: suspended at once, the running work held.
        var high = await Ok(await GasTestAsync(org.Admin, permit, Gas(12, ("H₂S", 0m), ("CO", 0m))));
        Assert.Equal((false, true), (high.GetProperty("passed").GetBoolean(), high.GetProperty("suspended").GetBoolean()));
        var p = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Suspended, "Gas test out of limits: LEL 12 %LEL (limit 10).", 1), (p.Status, p.SuspendReason, p.TimesSuspended));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, wo));
    }

    [SkippableFact]
    public async Task Cancelling_a_request_removes_its_requirement()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (hot, hgt) = (await TypeIdAsync(org.Tenant, "HOT"), await TypeIdAsync(org.Tenant, "HGT"));
        var wo = await WorkAsync(org.Admin, org.Site);
        await DbAsync(fx, async db =>
        {
            db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { TenantId = org.Tenant, WorkOrderId = wo, PermitTypeId = hot, Source = SafetySource.Template });
            return await db.SaveChangesAsync();
        });
        var fromTemplate = await RequestedAsync(org.Admin, wo, hot);
        var asked = await RequestedAsync(org.Admin, wo, hgt);
        Assert.Equal([(hot, SafetySource.Template), (hgt, SafetySource.Request)],
            (await RequirementsAsync(wo)).OrderBy(r => r.Source).Select(r => (r.PermitTypeId, r.Source)));

        Assert.Equal("Give a reason.", await TitleAsync(await CancelAsync(org.Admin, asked, " ")));
        await Ok(await CancelAsync(org.Admin, asked, "Not needed"));
        await Ok(await CancelAsync(org.Admin, fromTemplate, "Wrong job"));
        var p = await ReadAsync(asked);
        Assert.Equal((PermitStatus.Cancelled, "Not needed", "Admin"), (p.Status, p.CancelReason, p.CancelledByName));
        Assert.Equal([(hot, SafetySource.Template)], (await RequirementsAsync(wo)).Select(r => (r.PermitTypeId, r.Source)));

        // A cancelled permit is over.
        Assert.Equal("This permit is cancelled, so it can't be approved.", await TitleAsync(await ApproveAsync(org.Admin, asked)));
    }

    [SkippableFact]
    public async Task Inactive_types()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (exc, elec) = (await TypeIdAsync(org.Tenant, "EXC"), await TypeIdAsync(org.Tenant, "ELEC"));
        var required = await WorkAsync(org.Admin, org.Site);
        await RequireAsync(fx, required, "EXC");
        await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.Id == exc || t.Id == elec).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false)));

        await Ok(await RequestAsync(org.Admin, required, exc));
        var other = await WorkAsync(org.Admin, org.Site);
        Assert.Equal("Unknown permit type.", await TitleAsync(await RequestAsync(org.Admin, other, elec)));
        Assert.Equal("Unknown permit type.", await TitleAsync(await RequestAsync(org.Admin, other, Guid.NewGuid())));
        Assert.Empty(await RequirementsAsync(other));
    }

    [SkippableFact]
    public async Task Permissions_and_conflicts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var hgt = await TypeIdAsync(org.Tenant, "HGT");
        var viewer = await RoleUserAsync(org.Admin, ["workorders.view"]);
        var wo = await WorkAsync(org.Admin, org.Site);
        Assert.Equal(HttpStatusCode.Forbidden, (await RequestAsync(viewer.Client, wo, hgt)).StatusCode);
        var permit = await RequestedAsync(org.Admin, wo, await TypeIdAsync(org.Tenant, "HOT"));
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAsync(viewer.Client, permit)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelAsync(viewer.Client, permit, "Not mine")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GasTestAsync(viewer.Client, permit, Gas())).StatusCode);
        var shown = await DetailAsync(viewer.Client, permit);
        Assert.False(shown.GetProperty("canCancel").GetBoolean());

        // A stale row version: the permit changed since the screen read it.
        var before = await VersionAsync(org.Admin, permit);
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        await Ok(await ApproveAsync(approver.Client, permit, before));
        var stale = await org.Admin.PostAsJsonAsync($"/api/permits/{permit}/cancel", new { reason = "Late", rowVersion = before });
        Assert.Equal("This permit was changed by someone else. Reload to see the change.", await TitleAsync(stale, HttpStatusCode.Conflict));
        Assert.Equal(PermitStatus.Approved, (await ReadAsync(permit)).Status);

        // A person limited to the first site sees neither another site's permit nor its signatures.
        var site2 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second site", isActive = true })));
        var far = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, site2), hgt);
        await Ok(await IssueAsync(org.Admin, far, AllYes, null, []));
        var signature = (await DetailAsync(org.Admin, far)).GetProperty("signatures").EnumerateArray().First().GetProperty("attachmentId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.GetAsync($"/api/attachments/{signature}/content")).StatusCode);
        var limited = await RoleUserAsync(org.Admin, ["workorders.view", "permits.issue"], [org.Site]);
        Assert.Equal(HttpStatusCode.NotFound, (await limited.Client.GetAsync($"/api/permits/{far}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await limited.Client.GetAsync($"/api/attachments/{signature}/content")).StatusCode);
        var listed = await Ok(await limited.Client.GetAsync("/api/permits"));
        Assert.Equal([permit], listed.GetProperty("items").EnumerateArray().Select(Id));
        await Ok(await limited.Client.GetAsync($"/api/permits/{permit}"));
    }

    [SkippableFact]
    public async Task Waiting_for_me_lists_what_the_bell_counts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        // The issuer sees only the first site: a permit waiting at another site is neither counted nor listed.
        var issuer = await RoleUserAsync(org.Admin, ["workorders.view", "permits.issue"], [org.Site]);
        var site2 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second site", isActive = true })));

        async Task<Guid> PermitOnAsync(string type, PermitStatus status, Guid? requestedBy = null, Guid? site = null)
        {
            var permit = await PermitAsync(fx, await WorkAsync(org.Admin, site ?? org.Site), type, status);
            if (requestedBy is not null)
                await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).ExecuteUpdateAsync(s => s.SetProperty(p => p.RequestedById, requestedBy)));
            return permit;
        }
        var hot = await PermitOnAsync("HOT", PermitStatus.Requested);
        await PermitOnAsync("ELEC", PermitStatus.Requested, approver.Id);
        var hgt = await PermitOnAsync("HGT", PermitStatus.Requested);
        var exc = await PermitOnAsync("EXC", PermitStatus.Approved);
        await PermitOnAsync("CSE", PermitStatus.Issued);
        // An approved permit the issuer holds themselves: four eyes would refuse them, so it doesn't wait for them.
        var (issuerEmployee, _) = await EmployeeAsync(org.Admin, "IS1", userId: issuer.Id);
        var mine = await PermitOnAsync("ELEC", PermitStatus.Approved);
        await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == mine).ExecuteUpdateAsync(s => s.SetProperty(p => p.HolderEmployeeId, issuerEmployee)));
        await PermitOnAsync("EXC", PermitStatus.Approved, site: site2);

        foreach (var (client, expected) in new[] { (approver.Client, new[] { hot }), (issuer.Client, new[] { hgt, exc }) })
        {
            var bell = (await Ok(await client.GetAsync("/api/alerts"))).GetProperty("permitsWaitingForMe").GetInt32();
            var listed = (await Ok(await client.GetAsync("/api/permits?waiting=me"))).GetProperty("items").EnumerateArray().Select(Id).Order().ToList();
            Assert.Equal(expected.Order().ToList(), listed);
            Assert.Equal(bell, listed.Count);
        }
        Assert.Equal(7, (await Ok(await org.Admin.GetAsync("/api/permits"))).GetProperty("total").GetInt32());
        Assert.Equal([hgt], (await Ok(await org.Admin.GetAsync($"/api/permits?status=Requested&typeId={await TypeIdAsync(org.Tenant, "HGT")}")))
            .GetProperty("items").EnumerateArray().Select(Id));
    }

    [SkippableFact]
    public async Task Gas_test_times_are_bounded_and_a_failure_always_suspends()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        var permit = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), await TypeIdAsync(org.Tenant, "HOT"));
        await Ok(await ApproveAsync(approver.Client, permit));
        await RequestedAgoAsync(permit, 180);

        // Not before the permit was asked for, on its own route or sent with the issue.
        Assert.Equal("The test can't be before the permit was requested.", await TitleAsync(await GasTestAsync(org.Admin, permit, Gas(), Ago(200))));
        Assert.Equal("The test can't be before the permit was requested.", await TitleAsync(await IssueAsync(org.Admin, permit, AllYes, GasAt(Ago(200)), ["Omar Watch"])));
        Assert.Equal("The test can't be in the future.", await TitleAsync(await IssueAsync(org.Admin, permit, AllYes, GasAt(DateTimeOffset.UtcNow.AddMinutes(10)), ["Omar Watch"])));
        Assert.Empty(await GasTestsAsync(permit));
        var taken = Ago(170);
        await Ok(await GasTestAsync(org.Admin, permit, Gas(), taken));
        Assert.Equal(taken, Assert.Single(await GasTestsAsync(permit)).TakenAt);
        await Ok(await IssueAsync(org.Admin, permit, AllYes, Gas(), ["Omar Watch"]));

        // A failed reading taken before the issue, entered late, still suspends the Issued permit: the reading failed.
        var late = await Ok(await GasTestAsync(org.Admin, permit, Gas(12), Ago(20)));
        Assert.Equal((false, true), (late.GetProperty("passed").GetBoolean(), late.GetProperty("suspended").GetBoolean()));
        var p = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Suspended, "Gas test out of limits: LEL 12 %LEL (limit 10)."), (p.Status, p.SuspendReason));
    }

    [SkippableFact]
    public async Task A_failing_test_sent_with_the_issue_refuses_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        // Hot work that needs no gas test, but has readings: a test sent with the issue is still judged.
        var hot = await TypeIdAsync(org.Tenant, "HOT");
        await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.Id == hot).ExecuteUpdateAsync(x => x.SetProperty(t => t.GasTestRequired, false)));
        var permit = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), hot);
        await Ok(await ApproveAsync(approver.Client, permit));
        Assert.Equal("Gas test out of limits: LEL 12 %LEL (limit 10).", await TitleAsync(await IssueAsync(org.Admin, permit, AllYes, Gas(12), ["Omar Watch"])));
        var p = await ReadAsync(permit);
        Assert.Equal((PermitStatus.Approved, 0), (p.Status, p.Round));
        Assert.Empty(await GasTestsAsync(permit));
        Assert.Empty(await SignaturesAsync(permit));
        await Ok(await IssueAsync(org.Admin, permit, AllYes, null, ["Omar Watch"])); // none sent: none needed

        // A type with no readings has nothing to judge: a test sent with its issue is ignored.
        var height = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), await TypeIdAsync(org.Tenant, "HGT"));
        await Ok(await IssueAsync(org.Admin, height, AllYes, Gas(12), []));
        Assert.Equal(PermitStatus.Issued, (await ReadAsync(height)).Status);
        Assert.Empty(await GasTestsAsync(height));
    }

    [SkippableFact]
    public async Task Closed_or_cancelled_work_takes_no_permit_moves()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var approver = await RoleUserAsync(org.Admin, ["workorders.view", "permits.approve"]);
        const string Closed = "This work order is closed. Reopen it to make changes.";
        async Task<(Guid Work, Guid Permit)> OnAsync(string type)
        {
            var wo = await WorkAsync(org.Admin, org.Site);
            return (wo, await RequestedAsync(org.Admin, wo, await TypeIdAsync(org.Tenant, type)));
        }
        Task<int> SetAsync(Guid wo, WorkOrderStatus status) =>
            DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(x => x.SetProperty(w => w.Status, status)));

        var (closed, toApprove) = await OnAsync("HOT");
        await SetAsync(closed, WorkOrderStatus.Closed);
        Assert.Equal(Closed, await TitleAsync(await ApproveAsync(approver.Client, toApprove)));
        Assert.Equal(Closed, await TitleAsync(await GasTestAsync(org.Admin, toApprove, Gas())));
        var (cancelled, toIssue) = await OnAsync("HGT");
        await SetAsync(cancelled, WorkOrderStatus.Cancelled);
        Assert.Equal(Closed, await TitleAsync(await IssueAsync(org.Admin, toIssue, AllYes, null, [])));
        Assert.Equal((PermitStatus.Requested, PermitStatus.Requested), ((await ReadAsync(toApprove)).Status, (await ReadAsync(toIssue)).Status));
        Assert.Empty(await GasTestsAsync(toApprove));

        // Completed work still may: a permit is often closed out after the job.
        var (done, late) = await OnAsync("HOT");
        await SetAsync(done, WorkOrderStatus.Completed);
        await Ok(await ApproveAsync(approver.Client, late));
        await Ok(await GasTestAsync(org.Admin, late, Gas()));
        await Ok(await IssueAsync(org.Admin, late, AllYes, null, ["Omar Watch"]));
        Assert.Equal(PermitStatus.Issued, (await ReadAsync(late)).Status);
    }

    [Fact]
    public void Permit_texts_have_arabic()
    {
        const string S0 = "QZXSAMPLEA", S1 = "QZXSAMPLEB", S2 = "QZXSAMPLEC", S3 = "QZXSAMPLED";
        var texts = new[] { typeof(PermitRules), typeof(PermitEndpoints) }
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (Name: f.Name, Text: (string)f.GetRawConstantValue()!)).ToList();
        Assert.True(texts.Count >= 20, $"{texts.Count} texts");
        var missing = texts
            .Select(t => (t.Name, Arabic: Translator.T(string.Format(t.Text, S0, S1, S2, S3), "ar")))
            .Where(t => ArabicCoverageTests.EnglishLeft(t.Arabic.Replace(S0, " ").Replace(S1, " ").Replace(S2, " ").Replace(S3, " ")).Count > 0)
            .Select(t => $"{t.Name}: {t.Arabic}").ToList();
        Assert.True(missing.Count == 0, string.Join("\n", missing));

        // Each status and move word the wrong-status sentence is given.
        foreach (var word in new[] { "requested", "approved", "issued", "suspended", "closed", "cancelled", "re-issued" })
            Assert.Empty(ArabicCoverageTests.EnglishLeft(Translator.T(string.Format(PermitEndpoints.WrongStatus, word, word), "ar")));
        // A gas failure list reads in Arabic too.
        Assert.Empty(ArabicCoverageTests.EnglishLeft(Translator.T("Gas test out of limits: LEL 12 %LEL (limit 10); O₂ 18 %vol (limit 19.5).", "ar")
            .Replace("LEL", " ").Replace("%vol", " ").Replace("O₂", " ")));
    }

    [SkippableFact]
    public async Task A_wrong_move_answers_in_arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var permit = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), await TypeIdAsync(org.Tenant, "HOT"));
        Assert.Equal("This permit is requested, so it can't be closed.", await TitleAsync(await CloseAsync(org.Admin, permit, signatures: false)));
        org.Admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");
        try
        {
            var title = await TitleAsync(await CloseAsync(org.Admin, permit, signatures: false));
            Assert.Empty(ArabicCoverageTests.EnglishLeft(title));
        }
        finally { org.Admin.DefaultRequestHeaders.AcceptLanguage.Clear(); }
        Assert.Equal(PermitStatus.Requested, (await ReadAsync(permit)).Status);
    }

    [SkippableFact]
    public async Task Reasons_cmx_wrote_read_in_the_readers_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org.Admin, org.Site);
        var byWork = await RequestedAsync(org.Admin, wo, await TypeIdAsync(org.Tenant, "HOT"));
        var typed = await RequestedAsync(org.Admin, wo, await TypeIdAsync(org.Tenant, "HGT"));
        await Ok(await CancelAsync(org.Admin, typed, "Not needed"));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Cancelled", cancelReasonId = await AnyCancelReasonAsync(org.Admin) }));
        var expired = await RequestedAsync(org.Admin, await WorkAsync(org.Admin, org.Site), await TypeIdAsync(org.Tenant, "HOT"));
        await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == expired).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.Status, PermitStatus.Suspended).SetProperty(p => p.SuspendedAt, DateTimeOffset.UtcNow)
            .SetProperty(p => p.SuspendedByName, "CMX").SetProperty(p => p.SuspendReason, PermitNotices.ValidityEnded)));

        async Task<string?> ReasonAsync(Guid permit, string field) => (await DetailAsync(org.Admin, permit)).GetProperty("history").GetProperty(field).GetString();
        Assert.Equal(PermitGate.AutoCancelReason, await ReasonAsync(byWork, "cancelReason"));
        Assert.Equal("Not needed", await ReasonAsync(typed, "cancelReason"));
        Assert.Equal(PermitNotices.ValidityEnded, await ReasonAsync(expired, "suspendReason"));

        org.Admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");
        try
        {
            foreach (var (permit, field) in new[] { (byWork, "cancelReason"), (expired, "suspendReason") })
            {
                var shown = await ReasonAsync(permit, field);
                Assert.False(string.IsNullOrWhiteSpace(shown));
                Assert.Empty(ArabicCoverageTests.EnglishLeft(shown!));
            }
            Assert.Equal("Not needed", await ReasonAsync(typed, "cancelReason")); // a reason a person typed shows as written
        }
        finally { org.Admin.DefaultRequestHeaders.AcceptLanguage.Clear(); }
        Assert.Equal(PermitGate.AutoCancelReason, (await ReadAsync(byWork)).CancelReason); // stored in English
    }
}
