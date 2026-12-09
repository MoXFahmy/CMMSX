using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>
/// A practice copy (0.45.0, D20) sends nothing to anyone: no e-mail, no push, no order to a supplier, whatever the event, and e-mail or push
/// queued before it was marked is failed instead of sent. It is otherwise a normal organization: its automatic jobs (PM work) still run.
/// </summary>
public class PracticeCopyTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string ThirdText = "This is a practice copy: nothing is sent to anyone.";
    private const string NotSent = "Practice copy: not sent.";

    private EmailSenderService MailSender => fx.Factory!.Services.GetRequiredService<EmailSenderService>();
    private PushSenderService PushSender => fx.Factory!.Services.GetRequiredService<PushSenderService>();

    private async Task SetPracticeAsync(Guid tenant, bool practice = true)
    {
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.Practice, practice)));
        SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<IMemoryCache>(), tenant);
    }

    private Task<int> EmailRowsAsync(Guid tenant) => DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().CountAsync(e => e.TenantId == tenant));
    private Task<int> PushRowsAsync(Guid tenant) => DbAsync(fx, db => db.PushMessages.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenant));
    private Task<Tenant> TenantAsync(Guid tenant) => DbAsync(fx, db => db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenant));

    private Task<List<OperatorLogEntry>> LogAsync(Guid client) =>
        DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == client).OrderBy(e => e.At).ToListAsync());

    private async Task<HttpClient> ConsoleAsync(OperatorRole role = OperatorRole.Owner) => await SignedInAsync(fx, await OperatorAsync(fx, role));

    private static string Title(string body) => JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!;

    /// <summary>A technician with a CMX login, linked to an employee, whose phone registered <paramref name="token"/>.</summary>
    private async Task<Guid> TechWithPhoneAsync(Loop.Org org, string token)
    {
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var emp = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = $"T{Guid.NewGuid():N}"[..8], fullName = "Tech", userId = tech.Id, isContractor = false })));
        await Ok(await tech.Client.PostAsJsonAsync("/api/tech/push-token", new { token }));
        return emp;
    }

    private static Task<HttpResponseMessage> AssignAsync(Loop.Org org, Guid employee) =>
        org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Check chiller", siteId = org.Site, priority = "High", type = "Corrective", assigneeIds = new[] { employee } });

    /// <summary>Everything the app e-mails or pushes in an ordinary day: a job to a technician with a phone and an address, an invitation, a password reset.</summary>
    private async Task ActAsync(Loop.Org org, Guid employee)
    {
        await Ok(await AssignAsync(org, employee));
        var roles = await Ok(await org.Admin.GetAsync("/api/roles"));
        var roleId = roles.EnumerateArray().First(r => r.GetProperty("name").GetString() == "Technician").GetProperty("id").GetGuid();
        await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "New hire", email = Addr("invitee"), isActive = true, roleIds = new[] { roleId }, invite = true })); // no password: an invitation
        await Ok(await fx.Client().PostAsJsonAsync("/api/auth/forgot-password", new { email = org.AdminEmail }));
    }

    [SkippableFact]
    public async Task Nothing_is_queued_for_a_practice_copy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        // The same day in an ordinary organization queues e-mail and push (so the practice copy's silence is not an empty test).
        var normal = await OrgAsync(fx);
        var normalPhone = $"tok-{Guid.NewGuid():N}";
        var normalTech = await TechWithPhoneAsync(normal, normalPhone);
        await ActAsync(normal, normalTech);
        Assert.True(await EmailRowsAsync(normal.Tenant) >= 2);
        Assert.True(await PushRowsAsync(normal.Tenant) >= 1);

        var org = await OrgAsync(fx);
        var phone = $"tok-{Guid.NewGuid():N}";
        var tech = await TechWithPhoneAsync(org, phone);
        var before = await EmailRowsAsync(org.Tenant);
        await SetPracticeAsync(org.Tenant);

        await ActAsync(org, tech);
        // A test e-mail answers the third text too.
        Assert.Equal(ThirdText, Title(await Bad(await org.Admin.PostAsync("/api/email/test", null))));

        Assert.Equal(before, await EmailRowsAsync(org.Tenant));
        Assert.Equal(0, await PushRowsAsync(org.Tenant));
        await MailSender.RunOnceAsync();
        await PushSender.RunOnceAsync(CancellationToken.None);
        Assert.Empty(fx.Pushes.To(phone));
        Assert.Empty(fx.Emails.To(org.AdminEmail));
    }

    [SkippableFact]
    public async Task Rows_queued_before_are_not_sent()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (employee, address) = await EmployeeAsync(org.Admin, "EP");
        var phone = $"tok-{Guid.NewGuid():N}";
        var tech = await TechWithPhoneAsync(org, phone);
        await Ok(await AssignAsync(org, employee));
        await Ok(await AssignAsync(org, tech));
        var queuedMail = await RowsAsync(fx, address);
        Assert.Single(queuedMail);
        Assert.Equal(1, await PushRowsAsync(org.Tenant));

        await SetPracticeAsync(org.Tenant);
        await MailSender.RunOnceAsync();
        await PushSender.RunOnceAsync(CancellationToken.None);

        var mail = Assert.Single(await RowsAsync(fx, address));
        Assert.Equal((EmailStatus.Failed, NotSent), (mail.Status, mail.LastError));
        Assert.Empty(fx.Emails.To(address));
        // Push has its own sender: the same rule.
        var push = await DbAsync(fx, db => db.PushMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.TenantId == org.Tenant));
        Assert.Equal((EmailStatus.Failed, NotSent), (push.Status, push.LastError));
        Assert.Empty(fx.Pushes.To(phone));
    }

    [SkippableFact]
    public async Task Send_to_supplier_says_practice()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var address = Addr("supplier");
        var supplier = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/suppliers", new { code = $"S{Guid.NewGuid():N}"[..10], name = "Filters Ltd", email = address, isContractor = false })));
        var po = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/purchase-orders", new
        {
            siteId = org.Site, supplierId = supplier, lines = new[] { new { description = "Filter element", quantity = 2, unitPrice = 25, discountPercent = 0 } },
        })));
        await Ok(await org.Admin.PostAsync($"/api/purchase-orders/{po}/approve", null));
        await SetPracticeAsync(org.Tenant);

        Assert.Equal(ThirdText, Title(await Bad(await org.Admin.PostAsync($"/api/purchase-orders/{po}/send", null))));

        Assert.Empty(await RowsAsync(fx, address));
        await MailSender.RunOnceAsync();
        Assert.Empty(fx.Emails.To(address));
        Assert.Equal("Approved", (await Ok(await org.Admin.GetAsync($"/api/purchase-orders/{po}"))).GetProperty("status").GetString()); // not marked sent
    }

    [SkippableFact]
    public async Task Pm_work_still_happens_in_a_practice_copy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (employee, address) = await EmployeeAsync(org.Admin, "EQ");
        var asset = await AssetAsync(org.Admin, org.Site, "Pump");
        var body = Schedule(org.Site, await TemplateAsync(org.Admin, "W"), Today.AddDays(-7), asset, extra: new() { ["unit"] = "Week", ["assigneeIds"] = new[] { employee } });
        await SaveScheduleAsync(org.Admin, body);
        await SetPracticeAsync(org.Tenant);
        var scheduler = fx.Factory!.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PmSchedulerService>().Single();

        await scheduler.RunOnceAsync(default);

        // Practice is not a job filter: the work order is made, and nothing is mailed about it.
        Assert.True((await Ok(await org.Admin.GetAsync("/api/work-orders?type=Preventive"))).GetProperty("items").GetArrayLength() > 0);
        Assert.Empty(await RowsAsync(fx, address));
        Assert.Equal(0, await EmailRowsAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task Only_owners_mark_practice()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var url = $"/api/operator/clients/{org.Tenant}/practice";

        // Support reads only.
        Assert.Equal(HttpStatusCode.Forbidden, (await (await ConsoleAsync(OperatorRole.Support)).PutAsJsonAsync(url, new { practice = true })).StatusCode);
        Assert.False((await TenantAsync(org.Tenant)).Practice);

        // An Owner marks it: the flag, the operator log and the client view.
        await Ok(await owner.PutAsJsonAsync(url, new { practice = true }));
        Assert.True((await TenantAsync(org.Tenant)).Practice);
        Assert.Single(await LogAsync(org.Tenant), e => e.Action == "PracticeMarked");
        Assert.True((await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}"))).GetProperty("practice").GetBoolean());
        Assert.True((await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("subscription").GetProperty("practice").GetBoolean());

        // Marked again: nothing changes, nothing is logged twice.
        await Ok(await owner.PutAsJsonAsync(url, new { practice = true }));
        Assert.Single(await LogAsync(org.Tenant), e => e.Action == "PracticeMarked");

        await Ok(await owner.PutAsJsonAsync(url, new { practice = false }));
        Assert.False((await TenantAsync(org.Tenant)).Practice);
        Assert.Single(await LogAsync(org.Tenant), e => e.Action == "PracticeUnmarked");
        Assert.False((await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}"))).GetProperty("practice").GetBoolean());

        // A client in shadow sync can't be a practice copy.
        var shadow = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == shadow.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.ShadowSince, DateTimeOffset.UtcNow.AddDays(-1))));
        var refused = await owner.PutAsJsonAsync($"/api/operator/clients/{shadow.Tenant}/practice", new { practice = true });
        Assert.Equal("A client in shadow sync can't be a practice copy.", Title(await Bad(refused)));
        Assert.False((await TenantAsync(shadow.Tenant)).Practice);
        Assert.DoesNotContain(await LogAsync(shadow.Tenant), e => e.Action == "PracticeMarked");

        // Not a client, and no answer.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync($"/api/operator/clients/{Guid.NewGuid()}/practice", new { practice = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { })).StatusCode);
    }
}
