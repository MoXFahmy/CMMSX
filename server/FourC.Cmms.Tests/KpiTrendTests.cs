using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Dashboards;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.36.0 KPI trends: each KPI's figure for a month is what its report shows when run for exactly that month, for the same sites.
/// One organization with two sites and three months of work (two months back and this one) is seeded once for the class.
/// </summary>
public class KpiTrendTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly string[] AllDays = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    /// <summary>Who asks: the admin on every site, the admin choosing site B, and a manager limited to site A.</summary>
    private sealed record Caller(string Who, HttpClient Client, Guid UserId, Guid[]? Sites, Guid? SiteId);

    private sealed record Seed(Guid Tenant, Guid SiteA, Guid SiteB, DateOnly[] Months, HttpClient Admin, Guid AdminId, List<Caller> Callers);

    private static Task<Seed>? seeded;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private async Task<Seed> SeedAsync()
    {
        await Gate.WaitAsync();
        try { return await (seeded ??= BuildAsync()); }
        finally { Gate.Release(); }
    }

    private static async Task<Guid> AssetAsync(HttpClient c, Guid site, string name, decimal hoursPerDay) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = site, status = "Active", criticality = "High", warrantyType = "None", runsHoursPerDay = hoursPerDay, runsOn = AllDays })));

    /// <summary>A PM schedule that starts a year ahead, so nothing is generated from it; the test writes its work itself.</summary>
    private static async Task<Guid> ScheduleAsync(HttpClient c, Guid site, Guid asset, Guid task) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/pm-schedules", new
        {
            name = "Monthly check", siteId = site, assetId = asset, priority = "Medium", pmTaskId = task, type = "FixedInterval", basis = "Scheduled", frequency = 1, unit = "Month",
            workPeriodDays = 1, wholeMonth = false, leadDays = 0, startDate = Iso(Today.AddYears(1)), timeBased = false, extraTasks = Array.Empty<object>(), assigneeIds = Array.Empty<Guid>(),
        })));

    private static DateOnly LastDay(DateOnly month) => month.AddMonths(1).AddDays(-1);

    private async Task<Seed> BuildAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var siteA = org.Site;
        var siteB = Id(await Ok(await admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Site B", isActive = true })));
        var press = await AssetAsync(admin, siteA, "Press", 24);
        var kiln = await AssetAsync(admin, siteB, "Kiln", 8);
        var task = Id(await Ok(await admin.PostAsJsonAsync("/api/pm-tasks", new { code = "KPI1", name = "Check", steps = new[] { "Look" } })));
        var pmA = await ScheduleAsync(admin, siteA, press, task);
        var pmB = await ScheduleAsync(admin, siteB, kiln, task);
        var (e1, _) = await EmployeeAsync(admin, "E1");
        var (e2, _) = await EmployeeAsync(admin, "E2");
        var (e3, _) = await EmployeeAsync(admin, "E3");

        var m0 = new DateOnly(Today.Year, Today.Month, 1);
        var (ma, mb) = (m0.AddMonths(-2), m0.AddMonths(-1));
        static DateTimeOffset At(DateOnly month, int day, int hour = 9, int minute = 0, int second = 0) => new(month.Year, month.Month, day, hour, minute, second, TimeSpan.Zero);
        var endB = new DateTimeOffset(m0.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero); // the instant month b ends and this month starts

        await DbAsync(fx, async db =>
        {
            WorkOrder W(Guid site, DateTimeOffset created, WorkOrderStatus status, DateTimeOffset? done = null, DateOnly? due = null, Guid? pm = null, DateOnly? pmDue = null, Guid? asset = null)
            {
                var w = new WorkOrder
                {
                    TenantId = org.Tenant, Number = $"K-{Guid.NewGuid():N}"[..20], Title = "Work", SiteId = site, Status = status, CreatedAt = created, CompletedAt = done,
                    ClosedAt = status == WorkOrderStatus.Closed ? done?.AddHours(1) : null, DueDate = due, PmScheduleId = pm, PmDueDate = pmDue, AssetId = asset,
                };
                db.WorkOrders.Add(w);
                return w;
            }
            // Throughput and backlog.
            var w1 = W(siteA, At(ma, 5), WorkOrderStatus.Completed, At(ma, 8), ma.AddDays(9));                                // on time
            var w2 = W(siteA, At(ma, 12), WorkOrderStatus.Closed, At(mb, 3), ma.AddDays(19));                                 // late, done next month: open at the end of a
            var w3 = W(siteB, At(ma, 14), WorkOrderStatus.Completed, At(ma, 25), ma.AddDays(23));                             // late
            var w4 = W(siteB, At(mb, 5), WorkOrderStatus.Cancelled);                                                          // cancelled on b6
            var w5 = W(siteA, At(mb, 10), WorkOrderStatus.Open, due: mb.AddDays(14));
            var w6 = W(siteB, At(mb, 20), WorkOrderStatus.InProgress);
            W(siteA, At(mb, 22), WorkOrderStatus.Completed, At(mb, 24));                                                      // no due date
            var w8 = W(siteA, endB, WorkOrderStatus.OnHold);                                                                  // raised the instant this month starts
            W(siteB, endB.AddSeconds(-1), WorkOrderStatus.Completed, endB, LastDay(mb));                                      // raised in b, done the instant b ends
            W(siteA, At(ma, 8), WorkOrderStatus.Completed);                                                                   // imported: completed, no time
            // PM work (two schedules, one per site).
            W(siteA, At(ma, 1), WorkOrderStatus.Completed, At(ma, 11), pm: pmA, pmDue: ma.AddDays(9), asset: press);          // late
            W(siteA, At(ma, 1, 10), WorkOrderStatus.Completed, At(ma, 20, 23), pm: pmA, pmDue: ma.AddDays(19), asset: press); // on time (23:00 UTC on the due day)
            W(siteB, At(ma, 1), WorkOrderStatus.Open, pm: pmB, pmDue: ma.AddDays(11), asset: kiln);                           // missed
            var p4 = W(siteA, At(mb, 1), WorkOrderStatus.Cancelled, pm: pmA, pmDue: mb.AddDays(13), asset: press);            // skipped
            W(siteB, At(mb, 1, 10), WorkOrderStatus.Completed, At(mb, 5, 8), pm: pmB, pmDue: mb.AddDays(4), asset: kiln);     // on time
            W(siteA, endB.AddHours(1), WorkOrderStatus.Open, pm: pmA, pmDue: m0.AddDays(20), asset: press);                   // not yet due, or missed after the 21st
            W(siteB, endB.AddHours(2), WorkOrderStatus.Completed, endB.AddHours(3), pm: pmB, pmDue: m0.AddDays(24), asset: kiln); // done early: on time
            // Work the old way: "asset was down" with hours typed and no stop. The kiln's counts; the press's falls inside a stop, so it doesn't.
            var t1 = W(siteB, At(mb, 20, 8), WorkOrderStatus.Completed, At(mb, 20, 10), asset: kiln);
            t1.AssetWasDown = true; t1.DowntimeHours = 3;
            var t2 = W(siteA, At(ma, 8, 9), WorkOrderStatus.Completed, At(ma, 8, 15), asset: press);
            t2.AssetWasDown = true; t2.DowntimeHours = 5;
            await db.SaveChangesAsync();

            void Cancel(WorkOrder w, DateTimeOffset at) => db.WorkOrderStatusChanges.Add(new WorkOrderStatusChange
                { TenantId = org.Tenant, WorkOrderId = w.Id, FromStatus = WorkOrderStatus.Open, ToStatus = WorkOrderStatus.Cancelled, ChangedAt = at });
            Cancel(w4, At(mb, 6));
            Cancel(p4, At(mb, 15));

            void Stop(Guid asset, DateTimeOffset from, DateTimeOffset to) =>
                db.DowntimeEvents.Add(new DowntimeEvent { TenantId = org.Tenant, AssetId = asset, StartedAt = from, EndedAt = to, Source = DowntimeSource.Manual });
            Stop(press, At(ma, 8, 10), At(ma, 8, 14));
            Stop(kiln, At(ma, 25, 6), At(ma, 25, 20));                                  // longer than the kiln's 8 running hours that day
            Stop(press, At(ma, LastDay(ma).Day, 20), At(mb, 1, 6));                     // across the month end
            Stop(kiln, At(mb, 12, 8), At(mb, 12, 10));

            void Labour(WorkOrder w, Guid employee, DateOnly day, decimal hours, decimal overtime = 0) => db.WorkOrderLabor.Add(new WorkOrderLabor
                { TenantId = org.Tenant, WorkOrderId = w.Id, EmployeeId = employee, WorkDate = day, Hours = hours, OvertimeHours = overtime, Rate = 10, OvertimeRate = 15 });
            Labour(w1, e1, ma.AddDays(7), 3, 1);
            Labour(w5, e1, mb.AddDays(10), 2.5m);
            Labour(w6, e2, mb.AddDays(20), 4);
            Labour(w3, e3, ma.AddDays(24), 6);                                          // E3 is deleted below
            Labour(w2, e1, LastDay(ma), 1.25m);
            Labour(w8, e2, m0, 2);

            void Cost(WorkOrder w, DateTimeOffset at, decimal unit, decimal quantity = 1) => db.WorkOrderCosts.Add(new WorkOrderCost
                { TenantId = org.Tenant, WorkOrderId = w.Id, Description = "Hire", Quantity = quantity, UnitCost = unit, CreatedAt = at });
            Cost(w1, At(ma, 9, 12), 50, 2);
            Cost(w6, endB, 11.11m, 3);
            Cost(w5, endB.AddSeconds(-1), 12.5m);
            await db.SaveChangesAsync();

            var gone = await db.Employees.IgnoreQueryFilters().FirstAsync(x => x.Id == e3);
            gone.IsDeleted = true;
            gone.DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return true;
        });

        var manager = await UserAsync(fx, admin, "Maintenance Manager", [siteA]);
        return new Seed(org.Tenant, siteA, siteB, [ma, mb, m0], admin, org.AdminId,
        [
            new("admin, every site", admin, org.AdminId, null, null),
            new("admin, site B", admin, org.AdminId, null, siteB),
            new("manager of site A", manager.Client, manager.Id, [siteA], null),
        ]);
    }

    private static List<decimal?> Values(JsonElement series) =>
        series.GetProperty("values").EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? (decimal?)null : v.GetDecimal()).ToList();

    /// <summary>The trend of <paramref name="keys"/> over the last three months, as the caller gets it.</summary>
    private static async Task<JsonElement> TrendAsync(HttpClient client, string keys, Guid? siteId = null, int months = 3) =>
        await Ok(await client.GetAsync($"/api/kpis/trend?keys={keys}&months={months}" + (siteId is { } s ? $"&siteId={s}" : "")));

    /// <summary>A report's summary figure for one calendar month, run the way a job runs it: on a context fixed to the caller's organization and sites.</summary>
    private async Task<decimal?> SummaryAsync(Seed s, Caller c, string report, string label, DateOnly month)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(s.Tenant, c.UserId, siteIds: c.Sites));
        var choices = new ReportChoices(null, month, LastDay(month), c.SiteId, null, null, null, null, null, null, null);
        var outcome = await new ReportRunner(db, fx.Factory.Services.GetRequiredService<PermissionService>()).RunAsync(c.UserId, report, choices, CancellationToken.None);
        var value = Assert.IsType<ReportOutcome.Ok>(outcome).Result.Summary.Single(k => k.Label == label).Value;
        return value is null ? null : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    /// <summary>For every caller and each of the three months, the KPI equals the report's figure. Some figure must be above zero, so the check isn't empty.</summary>
    private async Task AgreesAsync(string kpi, string report, string label)
    {
        var s = await SeedAsync();
        var seen = new List<decimal?>();
        foreach (var c in s.Callers)
        {
            var trend = await TrendAsync(c.Client, kpi, c.SiteId);
            Assert.Equal(s.Months.Select(m => m.ToString("yyyy-MM", CultureInfo.InvariantCulture)), trend.GetProperty("months").EnumerateArray().Select(m => m.GetString()));
            var series = Assert.Single(trend.GetProperty("series").EnumerateArray());
            Assert.Equal(kpi, series.GetProperty("key").GetString());
            var values = Values(series);
            for (var i = 0; i < s.Months.Length; i++)
            {
                var expected = await SummaryAsync(s, c, report, label, s.Months[i]);
                Assert.True(expected == values[i], $"{kpi}, {s.Months[i]:yyyy-MM}, {c.Who}: the {report} report shows {expected?.ToString() ?? "nothing"}, the trend {values[i]?.ToString() ?? "nothing"}.");
            }
            seen.AddRange(values);
        }
        Assert.Contains(seen, v => v > 0);
    }

    [SkippableFact]
    public async Task Kpi_wo_raised_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("wo-raised", "wo-throughput", "Raised");
    }

    [SkippableFact]
    public async Task Kpi_wo_completed_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("wo-completed", "wo-throughput", "Completed");
    }

    [SkippableFact]
    public async Task Kpi_wo_on_time_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("wo-on-time", "wo-throughput", "On time");
    }

    [SkippableFact]
    public async Task Kpi_pm_compliance_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("pm-compliance", "pm-compliance", "PM compliance");
    }

    [SkippableFact]
    public async Task Kpi_breakdowns_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("breakdowns", "reliability", "Breakdowns");
    }

    [SkippableFact]
    public async Task Kpi_mttr_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("mttr", "reliability", "Overall MTTR (h)");
    }

    [SkippableFact]
    public async Task Kpi_downtime_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("downtime", "downtime", "Total hours");
    }

    [SkippableFact]
    public async Task Kpi_maintenance_cost_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("maintenance-cost", "maintenance-costs", "Total cost");
    }

    [SkippableFact]
    public async Task Kpi_labour_hours_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await AgreesAsync("labour-hours", "labor-hours", "Total hours");
    }

    /// <summary>The backlog report has no period: it is today's open work. So this month's figure equals its "Open work orders" for each caller.</summary>
    [SkippableFact]
    public async Task Kpi_backlog_end_equals_its_report_for_each_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        foreach (var c in s.Callers)
        {
            var values = Values(Assert.Single((await TrendAsync(c.Client, "backlog-end", c.SiteId)).GetProperty("series").EnumerateArray()));
            var open = await SummaryAsync(s, c, "wo-backlog", "Open work orders", s.Months[^1]);
            Assert.True(open == values[^1], $"backlog-end this month, {c.Who}: the backlog report shows {open}, the trend {values[^1]}.");
            Assert.True(open > 0);
        }
    }

    /// <summary>
    /// Earlier months: work raised before the month's end instant (the report's End(last day)) and not yet completed, closed or cancelled by then.
    /// Raised the instant the month ends is the next month's; done the instant it ends still counts as open at its end. Completed work with no
    /// completion time (imported history) is never counted.
    /// </summary>
    [SkippableFact]
    public async Task Backlog_end_counts_open_at_month_end_with_report_boundaries()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        // At the end of month a: W2 (site A, done in b) and the missed PM (site B). At the end of b: W5 (A); W6, W9 (done the instant b ends) and the missed PM (B).
        var expected = new Dictionary<string, decimal?[]> { ["admin, every site"] = [2, 4], ["admin, site B"] = [1, 3], ["manager of site A"] = [1, 1] };
        foreach (var c in s.Callers)
        {
            var values = Values(Assert.Single((await TrendAsync(c.Client, "backlog-end", c.SiteId)).GetProperty("series").EnumerateArray()));
            Assert.Equal(expected[c.Who], values.Take(2).ToArray());
        }
    }

    [SkippableFact]
    public async Task Eleven_keys_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var all = string.Join(",", KpiCatalog.All.Select(k => k.Key));
        Assert.Equal(10, KpiCatalog.All.Count);
        var ten = Values((await TrendAsync(s.Admin, all)).GetProperty("series")[9]);
        Assert.Equal(3, ten.Count);
        var body = await Bad(await s.Admin.GetAsync($"/api/kpis/trend?keys={all},wo-raised&months=3"));
        Assert.Contains("Choose from 1 to 10 KPIs.", body);
        await Bad(await s.Admin.GetAsync("/api/kpis/trend?keys=&months=3"));
        Assert.Contains("Choose from 3 to 24 months.", await Bad(await s.Admin.GetAsync("/api/kpis/trend?keys=wo-raised&months=2")));
        await Bad(await s.Admin.GetAsync("/api/kpis/trend?keys=wo-raised&months=25"));
        Assert.Contains("Choose KPIs from the list.", await Bad(await s.Admin.GetAsync("/api/kpis/trend?keys=wo-raised,no-such-kpi&months=3")));
        // Twelve months when none is given.
        Assert.Equal(12, (await Ok(await s.Admin.GetAsync("/api/kpis/trend?keys=wo-raised"))).GetProperty("months").GetArrayLength());
    }

    [SkippableFact]
    public async Task Hidden_key_is_forbidden()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        await Ok(await s.Admin.PostAsJsonAsync("/api/roles", new { name = "Work reader", description = "", permissions = new[] { "reports.view", "workorders.view" } }));
        var reader = await UserAsync(fx, s.Admin, "Work reader");
        var listed = (await Ok(await reader.Client.GetAsync("/api/kpis"))).EnumerateArray().Select(k => k.GetProperty("key").GetString()).ToList();
        Assert.Equal(KpiCatalog.All.Where(k => k.Key != "pm-compliance").Select(k => k.Key), listed);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Client.GetAsync("/api/kpis/trend?keys=pm-compliance&months=3")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Client.GetAsync("/api/kpis/trend?keys=wo-raised,pm-compliance&months=3")).StatusCode);
        await Ok(await reader.Client.GetAsync("/api/kpis/trend?keys=wo-raised&months=3"));
        // Both routes need reports.view.
        var tech = await UserAsync(fx, s.Admin, "Technician");
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.GetAsync("/api/kpis")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.GetAsync("/api/kpis/trend?keys=wo-raised&months=3")).StatusCode);
        // The admin's list is all ten, named and with their units.
        var mine = (await Ok(await s.Admin.GetAsync("/api/kpis"))).EnumerateArray().ToList();
        Assert.Equal(KpiCatalog.All.Select(k => (k.Key, k.Name, k.Unit)), mine.Select(k => (k.GetProperty("key").GetString()!, k.GetProperty("name").GetString()!, k.GetProperty("unit").GetString()!)));
    }

    [SkippableFact]
    public async Task Site_limited_caller_gets_only_their_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var manager = s.Callers.Single(c => c.Sites is not null);
        var all = string.Join(",", KpiCatalog.All.Select(k => k.Key));
        var theirs = (await TrendAsync(manager.Client, all)).GetProperty("series").EnumerateArray().Select(Values).ToList();
        var siteA = (await TrendAsync(s.Admin, all, s.SiteA)).GetProperty("series").EnumerateArray().Select(Values).ToList();
        var everySite = (await TrendAsync(s.Admin, all)).GetProperty("series").EnumerateArray().Select(Values).ToList();
        for (var i = 0; i < KpiCatalog.All.Count; i++) Assert.Equal(siteA[i], theirs[i]);
        Assert.NotEqual(everySite[0], theirs[0]);
        // Choosing a site they can't see shows nothing, not that site.
        Assert.All(Values((await TrendAsync(manager.Client, "wo-raised", s.SiteB)).GetProperty("series")[0]), v => Assert.Equal(0m, v));
    }

    /// <summary>Counts the commands a context sends to the database.</summary>
    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count;
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        { Interlocked.Increment(ref Count); return result; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Interlocked.Increment(ref Count); return ValueTask.FromResult(result); }
        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        { Interlocked.Increment(ref Count); return result; }
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        { Interlocked.Increment(ref Count); return ValueTask.FromResult(result); }
    }

    [SkippableFact]
    public async Task Second_call_within_five_minutes_hits_cache()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Task<bool> RaiseAsync() => DbAsync(fx, async db =>
        {
            db.WorkOrders.Add(new WorkOrder { TenantId = org.Tenant, Number = $"N-{Guid.NewGuid():N}"[..20], Title = "New", SiteId = org.Site, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return true;
        });
        await RaiseAsync();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var counter = new CommandCounter();
        using var scope = fx.Factory!.Services.CreateScope();
        var options = new DbContextOptionsBuilder<CmmsDbContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>()).AddInterceptors(counter).Options;
        async Task<(decimal? ThisMonth, int Commands)> RunAsync(ITenantContext ctx, DateOnly today)
        {
            await using var db = new CmmsDbContext(options, ctx);
            var before = counter.Count;
            var trend = await new KpiService(db, cache, ctx).TrendAsync(["wo-raised"], 3, null, today, CancellationToken.None);
            return (Assert.Single(trend.Series).Values[^1], counter.Count - before);
        }

        var everySite = new FixedTenantContext(org.Tenant, org.AdminId);
        var first = await RunAsync(everySite, Today);
        Assert.Equal(1m, first.ThisMonth);
        Assert.True(first.Commands > 0);

        await RaiseAsync();
        var second = await RunAsync(everySite, Today);
        Assert.Equal(0, second.Commands);
        Assert.Equal(1m, second.ThisMonth); // the cached figure, without the new work order

        // A person limited to sites never shares an entry with one who sees every site, nor with one who sees none.
        var oneSite = await RunAsync(new FixedTenantContext(org.Tenant, org.AdminId, siteIds: [org.Site]), Today);
        Assert.True(oneSite.Commands > 0);
        Assert.Equal(2m, oneSite.ThisMonth);
        var noSite = await RunAsync(new FixedTenantContext(org.Tenant, org.AdminId, siteIds: []), Today);
        Assert.True(noSite.Commands > 0);
        Assert.Equal(0m, noSite.ThisMonth);
        // Another day computes again.
        Assert.True((await RunAsync(everySite, Today.AddDays(1))).Commands > 0);
        Assert.Equal(TimeSpan.FromMinutes(5), KpiService.CacheFor);
    }

    [SkippableFact]
    public async Task Cairo_month_edge_counts_in_the_cairo_month_and_equals_the_report()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        var press = await AssetAsync(org.Admin, org.Site, "Press", 24);
        var thisMonth = new DateOnly(Today.Year, Today.Month, 1);
        var lastDayBefore = thisMonth.AddDays(-1);
        // A one-hour stop from 22:30 UTC on the last day of last month: in Cairo (UTC+2 or +3) that is already the first of this month, so it is this month's.
        var from = new DateTimeOffset(lastDayBefore.Year, lastDayBefore.Month, lastDayBefore.Day, 22, 30, 0, TimeSpan.Zero);
        await DbAsync(fx, async db =>
        {
            db.DowntimeEvents.Add(new DowntimeEvent { TenantId = org.Tenant, AssetId = press, StartedAt = from, EndedAt = from.AddHours(1), Source = DowntimeSource.Manual });
            return await db.SaveChangesAsync();
        });

        var trend = await TrendAsync(org.Admin, "breakdowns,downtime");
        var months = trend.GetProperty("months").EnumerateArray().Select(m => DateOnly.ParseExact(m.GetString()! + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(thisMonth, months[^1]);
        var series = trend.GetProperty("series").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, Values);
        // The Cairo month, not the UTC one.
        Assert.Equal(0m, series["breakdowns"][^2]);
        Assert.Equal(1m, series["breakdowns"][^1]);
        Assert.Equal(0m, series["downtime"][^2]);
        Assert.True(series["downtime"][^1] > 0m);
        // Each month equals the report run for that month.
        foreach (var (kpi, report, label) in new[] { ("breakdowns", "reliability", "Breakdowns"), ("downtime", "downtime", "Total hours") })
            for (var i = 0; i < months.Length; i++)
            {
                var run = await Ok(await org.Admin.GetAsync($"/api/reports/{report}?from={months[i]:yyyy-MM-dd}&to={LastDay(months[i]):yyyy-MM-dd}"));
                var shown = run.GetProperty("summary").EnumerateArray().Single(k => k.GetProperty("label").GetString() == label).GetProperty("value").GetDecimal();
                Assert.True(shown == series[kpi][i], $"{kpi}, {months[i]:yyyy-MM}: the {report} report shows {shown}, the trend {series[kpi][i]}.");
            }
    }

    [Fact]
    public void Catalog_lists_ten_kpis_in_order_with_their_reports_permission()
    {
        Assert.Equal(["wo-raised", "wo-completed", "wo-on-time", "backlog-end", "pm-compliance", "breakdowns", "mttr", "downtime", "maintenance-cost", "labour-hours"],
            KpiCatalog.All.Select(k => k.Key));
        Assert.Equal(["count", "count", "percent", "count", "percent", "count", "hours", "hours", "money", "hours"], KpiCatalog.All.Select(k => k.Unit));
        Assert.Equal(["wo-throughput", "wo-throughput", "wo-throughput", "wo-backlog", "pm-compliance", "reliability", "reliability", "downtime", "maintenance-costs", "labor-hours"],
            KpiCatalog.All.Select(k => KpiCatalog.Report[k.Key]));
        foreach (var k in KpiCatalog.All)
            Assert.Equal(ReportEndpoints.Catalog.Single(r => r.Key == KpiCatalog.Report[k.Key]).Permission, k.Permission);
    }

    [Fact]
    public void Every_kpi_name_has_arabic()
    {
        foreach (var k in KpiCatalog.All) Assert.NotEqual(k.Name, Translator.T(k.Name, "ar"));
    }

    [Fact]
    public void Months_end_with_this_month()
    {
        Assert.Equal([(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)), (new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), (new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31))],
            KpiService.Months(new DateOnly(2026, 12, 4), 3));
        Assert.Equal((new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 31)), KpiService.Months(new DateOnly(2026, 12, 31), 24)[0]);
    }

    [Fact]
    public void Cache_key_keeps_scopes_apart()
    {
        var tenant = Guid.NewGuid();
        var (s1, s2) = (Guid.NewGuid(), Guid.NewGuid());
        var today = new DateOnly(2026, 12, 4);
        string Key(IReadOnlyList<Guid>? sites, IReadOnlyList<string>? branches = null, Guid? t = null, string kpi = "wo-raised", int months = 12, Guid? siteId = null, DateOnly? day = null) =>
            KpiService.CacheKey(t ?? tenant, sites, branches, kpi, months, siteId, day ?? today);
        Assert.NotEqual(Key(null), Key([]));                          // every site is not no site
        Assert.Equal(Key([s1, s2]), Key([s2, s1]));                    // the order sites come in doesn't matter
        Assert.NotEqual(Key([s1]), Key([s1, s2]));
        Assert.NotEqual(Key([s1]), Key([s1], ["/a/"]));                // a branch limit is another scope
        Assert.NotEqual(Key([s1], ["/a/"]), Key([s1], ["/b/"]));
        Assert.NotEqual(Key([s1], ["/a/"]), Key([s1], []));
        Assert.NotEqual(Key(null), Key(null, t: Guid.NewGuid()));
        Assert.NotEqual(Key(null), Key(null, kpi: "mttr"));
        Assert.NotEqual(Key(null), Key(null, months: 6));
        Assert.NotEqual(Key(null), Key(null, siteId: s1));
        Assert.NotEqual(Key(null), Key(null, day: today.AddDays(1)));
    }
}
