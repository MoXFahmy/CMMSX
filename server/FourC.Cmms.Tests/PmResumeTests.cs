using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Tenancy;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>PM after a pause (0.29.4): schedules restart from today instead of making work for every occurrence missed while the organization was read-only.</summary>
public class PmResumeTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private async Task<T> AsTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant, null, "CWorks", "CWorks"));
        return await work(db);
    }

    private Task<IReadOnlyList<(Guid ScheduleId, string Code, int Skipped)>> SkipAsync(Guid tenant) =>
        AsTenantAsync(tenant, db => PmGenerator.SkipMissedAsync(db, Today, CancellationToken.None));

    private Task<List<WorkOrderCount>> WorkOrdersAsync(Guid pm) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.PmScheduleId == pm)
        .Select(w => new WorkOrderCount(w.PmDueDate)).ToListAsync());

    private sealed record WorkOrderCount(DateOnly? Due);

    [SkippableFact]
    public async Task Missed_occurrences_are_skipped_not_generated()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site, "Pump");
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, await TemplateAsync(org.Admin, "M"), Today.AddMonths(-5), asset)));

        var skipped = await SkipAsync(org.Tenant);

        var entry = Assert.Single(skipped);
        Assert.Equal(pm, entry.ScheduleId);
        Assert.Equal(5, entry.Skipped);
        var after = await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == pm));
        Assert.True(after.NextDueDate >= Today);
        Assert.Equal(Today.AddMonths(-1), after.LastDueDate);
        Assert.Empty(await WorkOrdersAsync(pm));
        // Again: nothing is late any more, so nothing moves and no second entry is written.
        Assert.Empty(await SkipAsync(org.Tenant));
        Assert.Single(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == org.Tenant && a.EntityId == pm && a.Action == "MissedOccurrencesSkipped").ToListAsync()));
        // Normal generation then makes at most today's occurrence.
        await GenerateAsync(org.Admin, Today, pm);
        Assert.True((await WorkOrdersAsync(pm)).Count <= 1);
        Assert.All(await WorkOrdersAsync(pm), w => Assert.Equal(Today, w.Due));
    }

    [SkippableFact]
    public async Task Spread_schedules_move_their_block_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var assets = new[] { await AssetAsync(org.Admin, org.Site, "A"), await AssetAsync(org.Admin, org.Site, "B") };
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, await TemplateAsync(org.Admin, "S"), Today.AddMonths(-3), assets: assets,
            extra: new() { ["spreadParts"] = 2 })));

        var skipped = await SkipAsync(org.Tenant);

        Assert.True(Assert.Single(skipped).Skipped >= 4);
        var after = await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == pm));
        Assert.True(after.NextDueDate >= Today);
        Assert.True(after.CycleStart <= after.NextDueDate);
        Assert.InRange(after.SpreadIndex, 0, 1);
        Assert.Equal(0, after.GenerationCount);
        Assert.Empty(await WorkOrdersAsync(pm));
    }

    [SkippableFact]
    public async Task A_meter_schedule_with_a_time_basis_is_skipped_like_any_dated_one()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site, "Truck");
        var meter = await MeterAsync(org.Admin, asset, "PH");
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, await TemplateAsync(org.Admin, "H"), Today.AddMonths(-4), asset, extra: new()
        {
            ["type"] = "Meter", ["meterId"] = meter, ["meterTrigger"] = "Incremental", ["meterInterval"] = 100, ["timeBased"] = true,
        })));

        var skipped = await SkipAsync(org.Tenant);

        Assert.Equal(pm, Assert.Single(skipped).ScheduleId);
        Assert.True((await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == pm))).NextDueDate >= Today);
        Assert.Empty(await WorkOrdersAsync(pm));
    }

    [SkippableFact]
    public async Task Schedules_that_are_not_late_or_not_scheduled_by_date_are_left_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site, "Fan");
        var task = await TemplateAsync(org.Admin, "L");
        var future = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, task, Today.AddDays(10), asset)));
        var late = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, task, Today.AddMonths(-2), asset)));
        var actual = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, task, Today.AddMonths(-2), asset, extra: new() { ["basis"] = "Actual" })));
        var before = await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().Where(s => s.Id == future || s.Id == actual).ToListAsync());

        var skipped = await SkipAsync(org.Tenant);

        Assert.Equal([late], skipped.Select(s => s.ScheduleId));
        var after = await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().Where(s => s.Id == future || s.Id == actual).ToListAsync());
        Assert.Equal(before.OrderBy(s => s.Id).Select(s => s.NextDueDate), after.OrderBy(s => s.Id).Select(s => s.NextDueDate));
    }

    [SkippableFact]
    public async Task Return_to_active_runs_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site, "Boiler");
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, await TemplateAsync(org.Admin, "R"), Today.AddMonths(-5), asset)));
        await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.FirstAsync(x => x.Id == org.Tenant);
            t.State = SubscriptionState.ReadOnly; t.EndsOn = Today.AddDays(-2);
            await db.SaveChangesAsync();
            return 0;
        });
        await DbAsync(fx, async db => { (await db.Tenants.FirstAsync(x => x.Id == org.Tenant)).EndsOn = Today.AddDays(365); await db.SaveChangesAsync(); return 0; });

        using (var scope = fx.Factory!.Services.CreateScope())
            Assert.Equal(SubscriptionState.Active, await Subscriptions.ApplyAsync(scope.ServiceProvider, org.Tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None));

        var log = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == org.Tenant && a.EntityId == pm && a.Action == "MissedOccurrencesSkipped").ToListAsync());
        var entry = Assert.Single(log);
        Assert.Equal(5, System.Text.Json.JsonDocument.Parse(entry.Changes!).RootElement.GetProperty("skipped").GetProperty("to").GetInt32());
        Assert.True((await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == pm))).NextDueDate >= Today);
        Assert.Empty(await WorkOrdersAsync(pm));
    }
}
