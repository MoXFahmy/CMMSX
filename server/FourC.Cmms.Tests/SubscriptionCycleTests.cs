using System.Net;
using System.Net.Http.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>The subscription cycle (0.29.4): dates move an organization along, a manual suspension holds, change-making jobs pause.</summary>
public class SubscriptionCycleTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static DateOnly Utc => DateOnly.FromDateTime(Now.UtcDateTime);

    private Task SetAsync(Guid tenant, Action<Tenant> change) => DbAsync(fx, async db =>
    {
        var t = await db.Tenants.FirstAsync(x => x.Id == tenant);
        change(t);
        await db.SaveChangesAsync();
        return 0;
    });

    private Task<Tenant> TenantAsync(Guid tenant) => DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenant));

    private async Task<SubscriptionState> ApplyAsync(Guid tenant)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        return await Subscriptions.ApplyAsync(scope.ServiceProvider, tenant, Now, "CMX", null, CancellationToken.None);
    }

    [SkippableFact]
    public async Task Ending_dates_move_an_organization_along()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var account = await ServiceAccountAsync(org.Admin, "Reader", "Viewer");
        var (_, key) = await ApiKeyTests.KeyAsync(org.Admin, account);
        await Ok(await ApiKeyTests.KeyClient(fx, key).GetAsync("/api/assets"));
        await Ok(await org.Admin.GetAsync("/api/auth/me"));
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-20));

        using (var scope = fx.Factory!.Services.CreateScope()) await Subscriptions.RunAsync(scope.ServiceProvider, Now, CancellationToken.None);

        var t = await TenantAsync(org.Tenant);
        Assert.Equal(SubscriptionState.Suspended, t.State);
        Assert.False(t.IsActive);
        Assert.NotNull(t.StateChangedAt);
        Assert.Equal(t.EndsOn!.Value.AddDays(14), t.SuspendedOn);
        var cookie = await org.Admin.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, cookie.StatusCode);
        Assert.Equal("1", cookie.Headers.GetValues("X-Session-Revoked").Single());
        Assert.Equal(HttpStatusCode.Unauthorized, (await ApiKeyTests.KeyClient(fx, key).GetAsync("/api/assets")).StatusCode);
    }

    [SkippableFact]
    public async Task Each_step_is_reached_and_a_later_end_date_brings_it_back()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(10));
        Assert.Equal(SubscriptionState.EndingSoon, await ApplyAsync(org.Tenant));
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2));
        Assert.Equal(SubscriptionState.ReadOnly, await ApplyAsync(org.Tenant));
        var readOnly = await TenantAsync(org.Tenant);
        Assert.True(readOnly.IsActive);
        Assert.Null(readOnly.SuspendedOn);
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-20));
        Assert.Equal(SubscriptionState.Suspended, await ApplyAsync(org.Tenant));
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-110));
        Assert.Equal(SubscriptionState.DueForDeletion, await ApplyAsync(org.Tenant));
        Assert.False((await TenantAsync(org.Tenant)).IsActive);

        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(365));

        Assert.Equal(SubscriptionState.Active, await ApplyAsync(org.Tenant));
        var back = await TenantAsync(org.Tenant);
        Assert.True(back.IsActive);
        Assert.Null(back.SuspendedOn);
    }

    [SkippableFact]
    public async Task Jumping_from_active_to_due_for_deletion_switches_it_off_and_ends_sessions()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.GetAsync("/api/auth/me"));
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-200));

        Assert.Equal(SubscriptionState.DueForDeletion, await ApplyAsync(org.Tenant));

        var t = await TenantAsync(org.Tenant);
        Assert.False(t.IsActive);
        var cookie = await org.Admin.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, cookie.StatusCode);
        Assert.Equal("1", cookie.Headers.GetValues("X-Session-Revoked").Single());
    }

    [SkippableFact]
    public async Task Manual_suspension_holds_when_dates_move()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => { t.SuspendedManually = true; t.SuspendedOn = Utc; t.EndsOn = Utc.AddYears(1); });

        Assert.Equal(SubscriptionState.Suspended, await ApplyAsync(org.Tenant));

        var t = await TenantAsync(org.Tenant);
        Assert.Equal(SubscriptionState.Suspended, t.State);
        Assert.False(t.IsActive);
        Assert.Equal(Utc, t.SuspendedOn);
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Internal_never_moves()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => { t.Kind = PlanKind.Internal; t.EndsOn = Utc.AddDays(-200); });

        Assert.Equal(SubscriptionState.Active, await ApplyAsync(org.Tenant));

        var t = await TenantAsync(org.Tenant);
        Assert.True(t.IsActive);
        Assert.Null(t.StateChangedAt);
        await Ok(await org.Admin.GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Pending_sign_ups_are_left_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => { t.EndsOn = Utc.AddDays(-200); t.SignUpPendingSince = Now.AddDays(-1); });

        using (var scope = fx.Factory!.Services.CreateScope()) await Subscriptions.RunAsync(scope.ServiceProvider, Now, CancellationToken.None);

        Assert.Equal(SubscriptionState.Active, (await TenantAsync(org.Tenant)).State);
    }

    [SkippableFact]
    public async Task Read_only_pauses_change_jobs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var paused = await PmOrgAsync();
        var active = await PmOrgAsync();
        await SetAsync(paused.Tenant, t => t.EndsOn = Utc.AddDays(-2));
        Assert.Equal(SubscriptionState.ReadOnly, await ApplyAsync(paused.Tenant));

        var scheduler = fx.Factory!.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PmSchedulerService>().Single();
        await scheduler.RunOnceAsync(default);

        Assert.Empty((await Ok(await paused.Admin.GetAsync("/api/work-orders?type=Preventive"))).GetProperty("items").EnumerateArray());
        Assert.NotEmpty((await Ok(await active.Admin.GetAsync("/api/work-orders?type=Preventive"))).GetProperty("items").EnumerateArray());
    }

    [SkippableFact]
    public async Task An_import_queued_before_read_only_waits_until_renewal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        // Read-only first, so the hosted import worker can never claim the job between its insert and the state change.
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2));
        await ApplyAsync(org.Tenant);
        var job = await DbAsync(fx, async db =>
        {
            var j = new ImportJob { TenantId = org.Tenant, FileName = "assets.xlsx", Status = ImportJobStatus.Queued, CreatedAt = DateTimeOffset.UtcNow };
            db.ImportJobs.Add(j);
            await db.SaveChangesAsync();
            return j.Id;
        });

        Assert.Null(await DbAsync(fx, db => ImportJobs.ClaimNextAsync(db, DateTimeOffset.UtcNow, default)));
        Assert.Equal(ImportJobStatus.Queued, (await DbAsync(fx, db => db.ImportJobs.IgnoreQueryFilters().AsNoTracking().FirstAsync(j => j.Id == job))).Status);

        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddYears(1));
        await ApplyAsync(org.Tenant);

        Assert.Equal(job, await DbAsync(fx, db => ImportJobs.ClaimNextAsync(db, DateTimeOffset.UtcNow, default)));
    }

    [SkippableFact]
    public async Task The_hourly_job_runs_the_cycle()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2));

        await fx.Factory!.Services.GetRequiredService<PlatformJobs>().RunHourlyAsync(DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(SubscriptionState.ReadOnly, (await TenantAsync(org.Tenant)).State);
    }

    /// <summary>An organization with a weekly PM schedule that started three weeks ago.</summary>
    private async Task<Loop.Org> PmOrgAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new { name = "Pump", siteId = org.Site, status = "Active", criticality = "High", warrantyType = "None" })));
        var task = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/pm-tasks", new { code = "W1", name = "Weekly check", steps = new[] { "Look" } })));
        await Ok(await org.Admin.PostAsJsonAsync("/api/pm-schedules", new
        {
            name = "Pump PM", siteId = org.Site, assetId = asset, priority = "Medium", pmTaskId = task, type = "FixedInterval", basis = "Scheduled", frequency = 1, unit = "Week",
            workPeriodDays = 2, wholeMonth = false, leadDays = 0, startDate = Iso(Today.AddDays(-21)), timeBased = false, extraTasks = Array.Empty<object>(),
        }));
        return org;
    }

    [SkippableFact]
    public async Task State_changes_are_logged_for_the_client_and_CWorks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2));

        await ApplyAsync(org.Tenant);
        await ApplyAsync(org.Tenant); // a second run changes nothing and logs nothing more

        var audit = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == org.Tenant && a.Action == "SubscriptionStateChanged").ToListAsync());
        var entry = Assert.Single(audit);
        Assert.Equal(("Tenant", org.Tenant, "CWorks"), (entry.EntityType, entry.EntityId, entry.UserName));
        Assert.Contains("ReadOnly", entry.Changes);
        Assert.Contains("Active", entry.Changes);
        var ops = await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(o => o.ClientId == org.Tenant && o.Action == "SubscriptionStateChanged").ToListAsync());
        var op = Assert.Single(ops);
        Assert.Equal("CMX", op.OperatorName);
        Assert.Null(op.OperatorId);
        Assert.Contains("ReadOnly", op.Changes);
    }
}
