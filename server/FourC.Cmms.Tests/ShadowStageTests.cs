using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Migration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>
/// The shadow stage (0.45.0, D19): while a client's data is copied from 4CSQL every night, its people can look at everything and change nothing,
/// except the people side (users, roles, invitations, sign-outs, e-mail opt-outs, and linking a login to an employee).
/// </summary>
public class ShadowStageTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string First = "Changes open in CMX on switch day. Keep working in 4CSQL for now.";
    private const string FirstArabic = "ستُتاح التعديلات في CMX يوم الانتقال. واصل العمل في 4CSQL حالياً.";

    private async Task SetShadowAsync(Guid tenant, DateTimeOffset? shadow, DateTimeOffset? setup = null)
    {
        await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.FirstAsync(x => x.Id == tenant);
            t.ShadowSince = shadow;
            t.SetupSince = setup;
            await db.SaveChangesAsync();
            return 0;
        });
        SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<IMemoryCache>(), tenant);
    }

    private static async Task<JsonElement> Refusal(HttpResponseMessage r, string header, string code)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == (HttpStatusCode)423, $"expected 423, got {(int)r.StatusCode}: {body}");
        Assert.Equal(header, r.Headers.GetValues("X-Subscription").Single());
        var json = JsonDocument.Parse(body).RootElement.Clone();
        Assert.Equal(code, json.GetProperty("code").GetString());
        Assert.Equal(423, json.GetProperty("status").GetInt32());
        return json;
    }

    private static object WorkOrder(Guid site) => new { title = "Leak", siteId = site, type = "Corrective", priority = "Medium" };

    private Task AddSyncAsync(Guid tenant, LegacyJobStatus status, DateTimeOffset finished, LegacyReport? report = null) => DbAsync(fx, async db =>
    {
        db.LegacyImportJobs.Add(new LegacyImportJob
        {
            TenantId = tenant, LinkId = Guid.NewGuid(), Kind = LegacyJobKind.Sync, Status = status, StartedBy = "Nightly sync", CreatedAt = finished.AddMinutes(-5),
            StartedAt = finished.AddMinutes(-4), FinishedAt = finished,
            ReportJson = report is null ? null : JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        });
        await db.SaveChangesAsync();
        return 0;
    });

    [SkippableFact]
    public async Task A_shadow_organization_refuses_work_changes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        var json = await Refusal(await org.Admin.PostAsJsonAsync("/api/work-orders", WorkOrder(org.Site)), "shadow", "organization-shadow");

        Assert.Equal(First, json.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.GetAsync("/api/work-orders")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.PostAsync("/api/auth/logout", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Shadow_never_answers_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        var refused = await org.Admin.PostAsJsonAsync("/api/tech/actions", new { actions = Array.Empty<object>() });

        Assert.Equal((HttpStatusCode)423, refused.StatusCode);
        Assert.Equal("shadow", refused.Headers.GetValues("X-Subscription").Single());
        Assert.DoesNotContain("setup", refused.Headers.GetValues("X-Subscription"));
    }

    [SkippableFact]
    public async Task Shadow_without_setup_is_still_look_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, setup: null);

        await Refusal(await org.Admin.PostAsJsonAsync("/api/assets", new { name = "Pump", siteId = org.Site }), "shadow", "organization-shadow");
    }

    [SkippableFact]
    public async Task Admins_manage_people_in_shadow()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (employee, _) = await EmployeeAsync(org.Admin, "SH1");
        var roles = (await Ok(await org.Admin.GetAsync("/api/roles"))).EnumerateArray().ToList();
        var technician = Id(roles.First(r => r.GetProperty("name").GetString() == "Technician"));
        var requester = Id(roles.First(r => r.GetProperty("name").GetString() == "Requester"));
        var email = Addr("shadow");
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        var create = await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Shadow Tech", email, isActive = true, roleIds = new[] { technician }, password = Password, siteIds = new[] { org.Site } });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var user = Id(JsonDocument.Parse(await create.Content.ReadAsStringAsync()).RootElement);

        await Ok(await org.Admin.PutAsJsonAsync($"/api/users/{user}", new { fullName = "Shadow Tech", email, isActive = true, roleIds = new[] { technician, requester }, siteIds = new[] { org.Site } }));
        await Ok(await org.Admin.PostAsync($"/api/users/{user}/invite", null));
        Assert.Contains(await RowsAsync(fx, email), r => r.EventKey == "user.reset.admin"); // the invitation of a person who already has a password is a reset link

        var phone = fx.Client();
        await Ok(await phone.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        var device = (await Ok(await org.Admin.GetAsync($"/api/users/{user}/devices"))).EnumerateArray().First();
        await Ok(await org.Admin.PostAsync($"/api/users/{user}/devices/{Id(device)}/sign-out", null));
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/auth/me")).StatusCode);

        await Ok(await org.Admin.PutAsJsonAsync("/api/auth/me/email-opt-outs", new[] { "workorder.assigned" }));

        var link = await org.Admin.PutAsJsonAsync($"/api/employees/{employee}/login", new { userId = user });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        Assert.Equal(user, (await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().AsNoTracking().FirstAsync(e => e.Id == employee))).UserId);
    }

    [SkippableFact]
    public async Task A_login_linked_elsewhere_cannot_be_linked_again()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var someone = await UserAsync(fx, org.Admin, "Technician");
        var (first, _) = await EmployeeAsync(org.Admin, "LK1", userId: someone.Id);
        var (second, _) = await EmployeeAsync(org.Admin, "LK2");
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        var refused = await org.Admin.PutAsJsonAsync($"/api/employees/{second}/login", new { userId = someone.Id });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("This login is already linked to another person.", await refused.Content.ReadAsStringAsync());
        Assert.Null((await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().AsNoTracking().FirstAsync(e => e.Id == second))).UserId);
        // Linking it to the same person again, and unlinking, are fine.
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.PutAsJsonAsync($"/api/employees/{first}/login", new { userId = someone.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.PutAsJsonAsync($"/api/employees/{first}/login", new { userId = (Guid?)null })).StatusCode);
        Assert.Null((await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().AsNoTracking().FirstAsync(e => e.Id == first))).UserId);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PutAsJsonAsync($"/api/employees/{Guid.NewGuid()}/login", new { userId = someone.Id })).StatusCode);
        // Without the right to manage people nothing changes.
        Assert.Equal(HttpStatusCode.Forbidden, (await someone.Client.PutAsJsonAsync($"/api/employees/{second}/login", new { userId = someone.Id })).StatusCode);
    }

    [SkippableFact]
    public async Task The_full_employee_edit_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (employee, _) = await EmployeeAsync(org.Admin, "FE1");
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        var refused = await org.Admin.PutAsJsonAsync($"/api/employees/{employee}", new { code = "FE1", fullName = "Renamed", isContractor = false });

        await Refusal(refused, "shadow", "organization-shadow");
    }

    [SkippableFact]
    public async Task Arabic_refusal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/assets") { Content = JsonContent.Create(new { name = "Pump", siteId = org.Site }) };
        request.Headers.Add("Accept-Language", "ar");

        var json = await Refusal(await org.Admin.SendAsync(request), "shadow", "organization-shadow");

        Assert.Equal(FirstArabic, json.GetProperty("title").GetString());
    }

    [SkippableFact]
    public async Task Read_only_wins_over_shadow()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.State, SubscriptionState.ReadOnly)));
        SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<IMemoryCache>(), org.Tenant);

        await Refusal(await org.Admin.PostAsJsonAsync("/api/assets", new { name = "Pump", siteId = org.Site }), "read-only", "subscription-read-only");
    }

    [SkippableFact]
    public async Task Automatic_jobs_skip_shadow_organizations()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        // The PM job: a schedule a week late.
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site, "Pump");
        var body = Schedule(org.Site, await TemplateAsync(org.Admin, "W"), Today.AddDays(-7), asset, extra: new() { ["unit"] = "Week" });
        await SaveScheduleAsync(org.Admin, body);
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, setup: null);
        var scheduler = fx.Factory!.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PmSchedulerService>().Single();

        await scheduler.RunOnceAsync(default);

        Assert.Equal(0, (await Ok(await org.Admin.GetAsync("/api/work-orders?type=Preventive"))).GetProperty("items").GetArrayLength());
        await SetShadowAsync(org.Tenant, null);
        await scheduler.RunOnceAsync(default);
        Assert.True((await Ok(await org.Admin.GetAsync("/api/work-orders?type=Preventive"))).GetProperty("items").GetArrayLength() > 0);

        // The overdue notifier: a job due two hours ago, e-mail on.
        var mail = await OrgAsync(fx);
        var tech = await EmployeeAsync(mail.Admin, "T1");
        var late = Id(await Ok(await mail.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Late job", siteId = mail.Site, locationId = mail.Location, priority = "High", type = "Corrective", assigneeIds = new[] { tech.Id }, dueAt = DateTimeOffset.UtcNow.AddHours(-2),
        })));
        await SetShadowAsync(mail.Tenant, DateTimeOffset.UtcNow, setup: null);
        var notifier = fx.Factory!.Services.GetRequiredService<OverdueNotifier>();

        Assert.Equal(0, await notifier.RunOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None, mail.Tenant));

        Assert.DoesNotContain(await RowsAsync(fx, tech.Email), r => r.EventKey == EmailEvents.WorkOrderOverdue);
        Assert.Null(await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == late).Select(w => w.OverdueNotifiedFor).FirstAsync()));
    }

    [SkippableFact]
    public async Task Me_reports_shadow()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var before = (await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("subscription");
        Assert.False(before.GetProperty("shadow").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("lastCopyAt").ValueKind);
        // A copy that finished before shadow was never started is not reported until shadow is.
        var older = DateTimeOffset.UtcNow.AddHours(-30);
        var newest = DateTimeOffset.UtcNow.AddHours(-6);
        await AddSyncAsync(org.Tenant, LegacyJobStatus.Done, older);
        await AddSyncAsync(org.Tenant, LegacyJobStatus.Done, newest);
        await AddSyncAsync(org.Tenant, LegacyJobStatus.Failed, DateTimeOffset.UtcNow.AddHours(-1));
        Assert.Equal(JsonValueKind.Null, (await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("subscription").GetProperty("lastCopyAt").ValueKind);
        await SetShadowAsync(org.Tenant, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        var me = (await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("subscription");

        Assert.True(me.GetProperty("shadow").GetBoolean());
        Assert.False(me.GetProperty("practice").GetBoolean());
        Assert.True(me.GetProperty("setup").GetBoolean());
        Assert.Equal(newest.ToUnixTimeSeconds(), me.GetProperty("lastCopyAt").GetDateTimeOffset().ToUnixTimeSeconds());
    }

    [SkippableFact]
    public async Task Client_admins_see_the_syncs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var since = DateTimeOffset.UtcNow.AddDays(-3);
        await SetShadowAsync(org.Tenant, since, since);
        const string secret = "cmms/legacy-link/SECRET-NAME-123";
        await DbAsync(fx, async db =>
        {
            db.LegacyLinks.Add(new LegacyLink { TenantId = org.Tenant, SecretName = secret, SavedAt = since, SavedBy = "Some Operator" });
            await db.SaveChangesAsync();
            return 0;
        });
        var report = new LegacyReport { Mirror = true };
        report.Comparison.Add(new LegacyComparisonRow("assets", 10, 10, true));
        report.Comparison.Add(new LegacyComparisonRow("parts", 7, 6, false));
        report.StockDiffCount = 3;
        report.Removed("Asset", 2);
        report.Hold("Part", 40, MirrorHold.TooMany);
        report.Warn("A table was skipped (SQL error 208).");
        var finished = DateTimeOffset.UtcNow.AddHours(-5);
        await AddSyncAsync(org.Tenant, LegacyJobStatus.Done, finished, report);

        var answer = await Ok(await org.Admin.GetAsync("/api/import/legacy"));

        Assert.Equal(since.ToUnixTimeSeconds(), answer.GetProperty("shadow").GetProperty("since").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal(finished.ToUnixTimeSeconds(), answer.GetProperty("shadow").GetProperty("lastCopyAt").GetDateTimeOffset().ToUnixTimeSeconds());
        var sync = Assert.Single(answer.GetProperty("jobs").EnumerateArray(), j => j.GetProperty("kind").GetString() == "Sync");
        Assert.Equal("Done", sync.GetProperty("status").GetString());
        var rows = sync.GetProperty("comparison").EnumerateArray().ToList();
        Assert.Equal(["assets", "parts"], rows.Select(r => r.GetProperty("key").GetString()!).ToArray());
        Assert.False(rows[1].GetProperty("matches").GetBoolean());
        Assert.Equal(3, sync.GetProperty("stockDiffCount").GetInt32());
        Assert.Equal(2, sync.GetProperty("removed").GetInt32());
        Assert.Equal("Part", Assert.Single(sync.GetProperty("held").EnumerateArray()).GetProperty("kind").GetString());
        // Nothing of the link is in the answer: no secret name, no login or server, no link id.
        var text = answer.GetRawText();
        Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain("SECRET-NAME", text);
        foreach (var word in new[] { "server", "password", "login", "secret", "linkId" })
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        // Outside shadow the answer says so, and still lists the jobs.
        await SetShadowAsync(org.Tenant, null);
        Assert.Equal(JsonValueKind.Null, (await Ok(await org.Admin.GetAsync("/api/import/legacy"))).GetProperty("shadow").ValueKind);
    }
}
