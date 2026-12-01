using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>The setup stage (0.29.7): from its first 4CSQL import until Go live an organization can be looked at but not changed, and its automatic jobs wait.</summary>
public class SetupStageTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Refusal = "CWorks is moving your data from 4CSQL, so nothing can be changed yet.";

    private async Task SetSetupAsync(Guid tenant, DateTimeOffset? since)
    {
        await DbAsync(fx, async db =>
        {
            (await db.Tenants.FirstAsync(t => t.Id == tenant)).SetupSince = since;
            await db.SaveChangesAsync();
            return 0;
        });
        SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<IMemoryCache>(), tenant);
    }

    private Task<Tenant> TenantAsync(Guid tenant) => DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenant));

    private async Task<HttpClient> OperatorClientAsync(OperatorRole role) => await SignedInAsync(fx, await OperatorAsync(fx, role));

    private static string GoLive(Guid id) => $"/api/operator/clients/{id}/data-import/go-live";

    private async Task<(Loop.Org Org, Guid Schedule)> ScheduledOrgAsync(int daysLate)
    {
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site, "Pump");
        var body = Schedule(org.Site, await TemplateAsync(org.Admin, "W"), Today.AddDays(-daysLate), asset, extra: new() { ["unit"] = "Week" });
        return (org, Id(await SaveScheduleAsync(org.Admin, body)));
    }

    private Task<PmSchedule> ScheduleRowAsync(Guid id) => DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == id));

    private async Task<int> PreventiveCountAsync(HttpClient admin) =>
        (await Ok(await admin.GetAsync("/api/work-orders?type=Preventive"))).GetProperty("items").GetArrayLength();

    private async Task RunSchedulerAsync() =>
        await fx.Factory!.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PmSchedulerService>().Single().RunOnceAsync(default);

    [SkippableFact]
    public async Task A_person_cannot_change_anything_during_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow);

        var refused = await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Leak", siteId = org.Site, type = "Corrective", priority = "Medium" });

        Assert.Equal((HttpStatusCode)423, refused.StatusCode);
        Assert.Equal("setup", refused.Headers.GetValues("X-Subscription").Single());
        var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("organization-setup", body.GetProperty("code").GetString());
        Assert.Equal(423, body.GetProperty("status").GetInt32());
        Assert.Equal(Refusal, body.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.GetAsync("/api/work-orders")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.PostAsync("/api/auth/logout", null)).StatusCode);
    }

    [SkippableFact]
    public async Task The_refusal_is_in_arabic_for_an_arabic_request()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/assets") { Content = JsonContent.Create(new { name = "Pump", siteId = org.Site }) };
        request.Headers.Add("Accept-Language", "ar");

        var refused = await org.Admin.SendAsync(request);

        Assert.Equal((HttpStatusCode)423, refused.StatusCode);
        Assert.Equal("تنقل CWorks بياناتك من 4CSQL، لذلك لا يمكن تغيير أي شيء بعد.", JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
    }

    [SkippableFact]
    public async Task The_clients_own_import_is_refused_during_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow);

        var refused = await org.Admin.PostAsync("/api/import/check", new MultipartFormDataContent());

        Assert.Equal((HttpStatusCode)423, refused.StatusCode);
    }

    [SkippableFact]
    public async Task Automatic_jobs_skip_organizations_being_set_up()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, _) = await ScheduledOrgAsync(daysLate: 7);
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow);

        await RunSchedulerAsync();

        Assert.Equal(0, await PreventiveCountAsync(org.Admin));
        await SetSetupAsync(org.Tenant, null);
        await RunSchedulerAsync();
        Assert.True(await PreventiveCountAsync(org.Admin) > 0);
    }

    [SkippableFact]
    public async Task Me_reports_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.False((await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("subscription").GetProperty("setup").GetBoolean());
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow);

        var me = await Ok(await org.Admin.GetAsync("/api/auth/me"));

        Assert.True(me.GetProperty("subscription").GetProperty("setup").GetBoolean());
        Assert.Equal("Active", me.GetProperty("subscription").GetProperty("state").GetString());
    }

    [SkippableFact]
    public async Task Read_only_wins_over_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow);
        await DbAsync(fx, async db => { (await db.Tenants.FirstAsync(t => t.Id == org.Tenant)).State = SubscriptionState.ReadOnly; await db.SaveChangesAsync(); return 0; });
        SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<IMemoryCache>(), org.Tenant);

        var refused = await org.Admin.PostAsJsonAsync("/api/assets", new { name = "Pump", siteId = org.Site });

        Assert.Equal("read-only", refused.Headers.GetValues("X-Subscription").Single());
    }

    [SkippableFact]
    public async Task Go_live_leaves_one_occurrence_due()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, pm) = await ScheduledOrgAsync(daysLate: 20);
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow.AddDays(-3));
        var owner = await OperatorClientAsync(OperatorRole.Owner);

        var done = await Ok(await owner.PostAsync(GoLive(org.Tenant), null));

        var after = await TenantAsync(org.Tenant);
        Assert.Null(after.SetupSince);
        Assert.NotNull(after.WentLiveAt);
        Assert.True(done.GetProperty("ok").GetBoolean());
        var schedule = await ScheduleRowAsync(pm);
        Assert.Equal(Today.AddDays(-6), schedule.NextDueDate);
        Assert.Equal(Today.AddDays(-13), schedule.LastDueDate);
        var skipped = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == org.Tenant && a.EntityId == pm && a.Action == "MissedOccurrencesSkipped").ToListAsync());
        Assert.Single(skipped);
        Assert.Contains("\"to\":2", skipped[0].Changes);
        // The organization writes again, and the next hourly run makes exactly one work order for the schedule.
        await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new { name = "After", siteId = org.Site, status = "Active", criticality = "High", warrantyType = "None" }));
        await RunSchedulerAsync();
        Assert.Equal(1, await PreventiveCountAsync(org.Admin));
        // Its activity line and the operator log both record it.
        Assert.Single(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == org.Tenant && a.EntityId == org.Tenant && a.Action == "WentLive").ToListAsync()));
        Assert.Single(await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == org.Tenant && e.Action == "WentLive").ToListAsync()));
    }

    [SkippableFact]
    public async Task Go_live_refused_while_an_import_waits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow);
        await DbAsync(fx, async db =>
        {
            db.LegacyImportJobs.Add(new LegacyImportJob
            {
                TenantId = org.Tenant, BackupId = Guid.NewGuid(), Kind = LegacyJobKind.Import, Status = LegacyJobStatus.Running, StartedBy = "Owner Person", CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
            return 0;
        });
        var owner = await OperatorClientAsync(OperatorRole.Owner);

        var refused = await owner.PostAsync(GoLive(org.Tenant), null);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("Wait for the running import to finish first.", JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        var after = await TenantAsync(org.Tenant);
        Assert.NotNull(after.SetupSince);
        Assert.Null(after.WentLiveAt);
    }

    [SkippableFact]
    public async Task Go_live_refused_when_not_in_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var owner = await OperatorClientAsync(OperatorRole.Owner);

        var refused = await owner.PostAsync(GoLive(org.Tenant), null);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("This client isn't being set up.", JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        Assert.Null((await TenantAsync(org.Tenant)).WentLiveAt);
    }

    [SkippableFact]
    public async Task Go_live_for_a_client_that_does_not_exist_is_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OperatorClientAsync(OperatorRole.Owner);

        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync(GoLive(Guid.NewGuid()), null)).StatusCode);
    }

    [SkippableFact]
    public async Task Support_cannot_go_live()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetSetupAsync(org.Tenant, DateTimeOffset.UtcNow);
        var support = await OperatorClientAsync(OperatorRole.Support);

        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync(GoLive(org.Tenant), null)).StatusCode);
        Assert.NotNull((await TenantAsync(org.Tenant)).SetupSince);
    }

    [SkippableFact]
    public async Task The_console_shows_which_clients_are_in_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        await SetSetupAsync(org.Tenant, since);
        var owner = await OperatorClientAsync(OperatorRole.Owner);

        var list = await Ok(await owner.GetAsync("/api/operator/clients"));
        var row = list.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == org.Tenant);
        var page = await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}"));

        Assert.True(row.GetProperty("setup").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, page.GetProperty("setupSince").ValueKind);
        Assert.Equal(JsonValueKind.Null, page.GetProperty("wentLiveAt").ValueKind);
        await Ok(await owner.PostAsync(GoLive(org.Tenant), null));
        var live = await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}"));
        Assert.Equal(JsonValueKind.Null, live.GetProperty("setupSince").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, live.GetProperty("wentLiveAt").ValueKind);
    }

    [SkippableFact]
    public async Task Stepping_stops_at_the_last_occurrence_on_or_before_today()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, pm) = await ScheduledOrgAsync(daysLate: 14); // weekly: -14, -7, today
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(org.Tenant, null, "CWorks", "CWorks"));

        var moved = await PmGenerator.LeaveOneDueAsync(db, Today, CancellationToken.None);

        Assert.Equal(2, Assert.Single(moved).Skipped);
        Assert.Equal(Today, (await ScheduleRowAsync(pm)).NextDueDate);
        Assert.Empty(await PmGenerator.LeaveOneDueAsync(db, Today, CancellationToken.None));
    }

    /// <summary>
    /// Go live saves the stage change, both log lines and the moved schedules in one save, under the client's row lock (so a deletion that
    /// starts meanwhile stops all of it): the schedules are moved without a save of their own.
    /// </summary>
    [SkippableFact]
    public async Task Go_live_moves_the_schedules_in_its_own_save()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, pm) = await ScheduledOrgAsync(daysLate: 14);
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(org.Tenant, null, "CWorks", "CWorks"));

        var moved = await PmGenerator.LeaveOneDueAsync(db, Today, CancellationToken.None, save: false);

        Assert.Equal(2, Assert.Single(moved).Skipped);
        Assert.Equal(Today.AddDays(-14), (await ScheduleRowAsync(pm)).NextDueDate); // nothing saved yet
        Assert.True(db.ChangeTracker.HasChanges());
        await db.SaveChangesAsync();
        Assert.Equal(Today, (await ScheduleRowAsync(pm)).NextDueDate);
    }
}
