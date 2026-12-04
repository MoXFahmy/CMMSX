using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>0.37.0 Task 3: the health calculation: contributors from an asset's records, the stored trace, the daily job and Recalculate now.</summary>
public class AssetHealthServiceTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static DateOnly Local(string zone = "UTC") => Sla.LocalDay(DateTimeOffset.UtcNow, Sla.Zone(zone));
    private static DateTimeOffset DaysAgo(int days) => DateTimeOffset.UtcNow.AddDays(-days);

    private async Task<Guid> AssetNowAsync(Loop.Org o, string name, object? extra = null, int? yearsOld = null, Guid? category = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = name, ["siteId"] = o.Site, ["locationId"] = o.Location, ["categoryId"] = category, ["status"] = "Active", ["criticality"] = "High", ["warrantyType"] = "None",
            ["commissionedOn"] = yearsOld is { } y ? Iso(Local().AddYears(-y)) : null,
        };
        return Id(await Ok(await o.Admin.PostAsJsonAsync("/api/assets", body)));
    }

    private Task<T> InDbAsync<T>(Func<CmmsDbContext, Task<T>> work) => DbAsync(fx, work);

    private Task<AssetHealth?> RowAsync(Guid asset) => InDbAsync(db => db.AssetHealth.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(h => h.AssetId == asset));

    private static JsonElement Facts(AssetHealth row) => JsonDocument.Parse(row.Facts).RootElement;

    private async Task<WorkOrder> WorkAsync(Loop.Org o, Guid? asset, string number, WorkType type, WorkOrderStatus status, DateTimeOffset created, Action<WorkOrder>? more = null)
    {
        var w = new WorkOrder { TenantId = o.Tenant, Number = number, Title = number, SiteId = o.Site, AssetId = asset, Type = type, Status = status, CreatedAt = created };
        more?.Invoke(w);
        await InDbAsync(async db => { db.WorkOrders.Add(w); await db.SaveChangesAsync(); return 0; });
        return w;
    }

    private async Task<JsonElement> RecalcAsync(Loop.Org o) => await Ok(await o.Admin.PostAsync("/api/asset-health/recalculate", null));

    [SkippableFact]
    public async Task Scores_match_the_formulas_for_one_asset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var cat = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "PUMP", name = "Pump", isActive = true, expectedLifeYears = 12m })));
        var asset = await AssetNowAsync(o, "Pump A", yearsOld: 9, category: cat);
        var plain = await AssetNowAsync(o, "Plain");

        // 4 breakdowns, 3 of them in the last 182 days.
        await InDbAsync(async db =>
        {
            foreach (var d in new[] { 10, 50, 100, 250 })
                db.DowntimeEvents.Add(new DowntimeEvent { TenantId = o.Tenant, AssetId = asset, StartedAt = DaysAgo(d), EndedAt = DaysAgo(d).AddHours(2), Source = DowntimeSource.Manual });
            await db.SaveChangesAsync();
            return 0;
        });
        // 2 open corrective jobs, one raised 40 days ago.
        await WorkAsync(o, asset, "H-OLD", WorkType.Corrective, WorkOrderStatus.Open, DaysAgo(40));
        await WorkAsync(o, asset, "H-NEW", WorkType.Corrective, WorkOrderStatus.InProgress, DaysAgo(2));
        // One point whose latest reading is an alarm (an older, normal reading does not count) and one in alert.
        var (p1, p2) = (Id(await Ok(await o.Admin.PostAsJsonAsync("/api/measurement-points", Ck13.Point("P1")))), Id(await Ok(await o.Admin.PostAsJsonAsync("/api/measurement-points", Ck13.Point("P2")))));
        await InDbAsync(async db =>
        {
            db.MeasurementReadings.AddRange(
                new MeasurementReading { TenantId = o.Tenant, PointId = p1, AssetId = asset, SiteId = o.Site, Value = 10, ReadAt = DaysAgo(60), Level = MeasureLevel.Normal },
                new MeasurementReading { TenantId = o.Tenant, PointId = p1, AssetId = asset, SiteId = o.Site, Value = 99, ReadAt = DaysAgo(5), Level = MeasureLevel.AlarmHigh },
                new MeasurementReading { TenantId = o.Tenant, PointId = p2, AssetId = asset, SiteId = o.Site, Value = 40, ReadAt = DaysAgo(4), Level = MeasureLevel.AlertHigh });
            await db.SaveChangesAsync();
            return 0;
        });
        // 9 Ok and 1 Not OK answers (a Not applicable one is left out) on work completed this year.
        var done = await WorkAsync(o, asset, "H-DONE", WorkType.Preventive, WorkOrderStatus.Completed, DaysAgo(21), w => w.CompletedAt = DaysAgo(20));
        await InDbAsync(async db =>
        {
            for (var i = 0; i < 9; i++) db.WorkOrderTasks.Add(new WorkOrderTask { TenantId = o.Tenant, WorkOrderId = done.Id, Sequence = i, Description = $"Ok {i}", Answer = StepAnswer.Ok });
            db.WorkOrderTasks.Add(new WorkOrderTask { TenantId = o.Tenant, WorkOrderId = done.Id, Sequence = 20, Description = "Bad", Answer = StepAnswer.NotOk });
            db.WorkOrderTasks.Add(new WorkOrderTask { TenantId = o.Tenant, WorkOrderId = done.Id, Sequence = 21, Description = "Skipped", Answer = StepAnswer.NotApplicable });
            await db.SaveChangesAsync();
            return 0;
        });
        // Costs: 1,500 this year, 1,000 the year before.
        var costs = await WorkAsync(o, asset, "H-COST", WorkType.Corrective, WorkOrderStatus.Completed, DaysAgo(30));
        await InDbAsync(async db =>
        {
            db.WorkOrderCosts.Add(new WorkOrderCost { TenantId = o.Tenant, WorkOrderId = costs.Id, Description = "Now", Quantity = 1, UnitCost = 1500, CreatedAt = DaysAgo(30) });
            db.WorkOrderCosts.Add(new WorkOrderCost { TenantId = o.Tenant, WorkOrderId = costs.Id, Description = "Last year", Quantity = 1, UnitCost = 1000, CreatedAt = DaysAgo(400) });
            await db.SaveChangesAsync();
            return 0;
        });

        var run = await RecalcAsync(o);
        Assert.Equal(2, run.GetProperty("assets").GetInt32());
        Assert.True(run.TryGetProperty("scored", out _) && run.TryGetProperty("seconds", out _));

        var row = (await RowAsync(asset))!;
        Assert.Equal(new byte?[] { 70, 30, 60, 40, 80, 75 }, new[] { row.AgeScore, row.BreakdownsScore, row.BacklogScore, row.ReadingsScore, row.StepsScore, row.CostScore });
        Assert.Null(row.PmScore);
        Assert.Equal("3,2,3,2,1,2,1,1", row.Weights);
        byte?[] scores = [row.AgeScore, row.PmScore, row.BreakdownsScore, row.ReadingsScore, row.BacklogScore, row.DowntimeScore, row.CostScore, row.StepsScore];
        var combined = HealthMath.Combine(scores, [3, 2, 3, 2, 1, 2, 1, 1]);
        Assert.Equal(combined.Health, row.Health);
        Assert.Equal(HealthMath.LikelihoodFromHealth(row.Health), row.Likelihood);
        Assert.Equal((byte)4, row.Consequence); // High level, not assessed
        Assert.Equal(HealthMath.Risk(row.Consequence, row.Likelihood), row.Risk);
        Assert.Equal(Criticality.High, row.Criticality);
        Assert.Equal(row.Day, Local());

        var f = Facts(row);
        Assert.Equal((9.0m, 12.0m), (f.GetProperty("age").GetProperty("effectiveAge").GetDecimal(), f.GetProperty("age").GetProperty("expectedLife").GetDecimal()));
        Assert.Equal((4, 3, 1), (f.GetProperty("breakdowns").GetProperty("n").GetInt32(), f.GetProperty("breakdowns").GetProperty("last").GetInt32(), f.GetProperty("breakdowns").GetProperty("prev").GetInt32()));
        Assert.Equal((2, 1), (f.GetProperty("backlog").GetProperty("open").GetInt32(), f.GetProperty("backlog").GetProperty("old").GetInt32()));
        Assert.Equal((2, 1, 1), (f.GetProperty("readings").GetProperty("points").GetInt32(), f.GetProperty("readings").GetProperty("alarms").GetInt32(), f.GetProperty("readings").GetProperty("alerts").GetInt32()));
        Assert.Equal((9, 1), (f.GetProperty("steps").GetProperty("ok").GetInt32(), f.GetProperty("steps").GetProperty("notOk").GetInt32()));
        Assert.Equal((1500m, 1000m, 1500m), (f.GetProperty("cost").GetProperty("c1").GetDecimal(), f.GetProperty("cost").GetProperty("c0").GetDecimal(), f.GetProperty("c1").GetDecimal()));
        Assert.Equal((0, 0), (f.GetProperty("pm").GetProperty("counted").GetInt32(), f.GetProperty("pm").GetProperty("overdue").GetInt32()));
        Assert.True(f.GetProperty("downtime").GetProperty("planned").GetDecimal() > 0);
        Assert.Equal(JsonValueKind.Null, f.GetProperty("mrr").ValueKind); // no replacement cost or purchase price
        Assert.Equal(JsonValueKind.String, f.GetProperty("endOfLife").ValueKind);

        // The asset with no records: nothing to score down, so it is healthy where there is data and absent where there is none.
        var quiet = (await RowAsync(plain))!;
        Assert.Null(quiet.AgeScore);
        Assert.Equal((byte)100, quiet.BreakdownsScore);
        Assert.Equal((byte)100, quiet.BacklogScore);
        Assert.True(quiet.Health >= 90);
    }

    [SkippableFact]
    public async Task Pm_counts_work_on_the_asset_or_on_its_round()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetNowAsync(o, "Own");
        var b = await AssetNowAsync(o, "Round");
        var template = await TemplateAsync(o.Admin, "T1");
        var schedule = Id(await SaveScheduleAsync(o.Admin, Schedule(o.Site, template, Local().AddDays(300), asset: a)));
        var today = Local();
        // A's own PM was done on time; a round PM that covers both A and B is overdue and open; an old open PM before the window still counts as overdue.
        await WorkAsync(o, a, "PM-1", WorkType.Preventive, WorkOrderStatus.Completed, DaysAgo(60), w => { w.PmScheduleId = schedule; w.PmDueDate = today.AddDays(-30); w.CompletedAt = DaysAgo(31); });
        var round = await WorkAsync(o, null, "PM-2", WorkType.Preventive, WorkOrderStatus.Open, DaysAgo(20), w => { w.PmScheduleId = schedule; w.PmDueDate = today.AddDays(-10); });
        await WorkAsync(o, b, "PM-3", WorkType.Preventive, WorkOrderStatus.Open, DaysAgo(500), w => { w.PmScheduleId = schedule; w.PmDueDate = today.AddDays(-400); });
        await InDbAsync(async db =>
        {
            db.WorkOrderAssets.AddRange(new WorkOrderAsset { WorkOrderId = round.Id, AssetId = a, Sequence = 1 }, new WorkOrderAsset { WorkOrderId = round.Id, AssetId = b, Sequence = 2 });
            await db.SaveChangesAsync();
            return 0;
        });

        await RecalcAsync(o);

        var fa = Facts((await RowAsync(a))!).GetProperty("pm");
        Assert.Equal((2, 1, 1), (fa.GetProperty("counted").GetInt32(), fa.GetProperty("onTime").GetInt32(), fa.GetProperty("overdue").GetInt32())); // PM-1 on time, PM-2 missed
        var fb = Facts((await RowAsync(b))!).GetProperty("pm");
        Assert.Equal((1, 0, 2), (fb.GetProperty("counted").GetInt32(), fb.GetProperty("onTime").GetInt32(), fb.GetProperty("overdue").GetInt32())); // PM-2 missed; PM-2 and PM-3 overdue
        Assert.Equal((byte)30, (await RowAsync(a))!.PmScore); // 50 percent on time, less 20 for the one overdue
        Assert.Equal((byte)0, (await RowAsync(b))!.PmScore);  // 0 percent on time, less 40 for two overdue, floored
    }

    [SkippableFact]
    public async Task Running_twice_the_same_day_keeps_one_row_each()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var asset = await AssetNowAsync(o, "Once");
        await RecalcAsync(o);
        var first = (await RowAsync(asset))!;
        await RecalcAsync(o);
        var second = (await RowAsync(asset))!;
        Assert.Equal(first.Health, second.Health);
        Assert.NotEqual(first.Id, second.Id); // replaced, not added
        Assert.Equal((1, 1), await InDbAsync(async db => (await db.AssetHealth.IgnoreQueryFilters().CountAsync(h => h.AssetId == asset), await db.AssetHealthDays.IgnoreQueryFilters().CountAsync(h => h.AssetId == asset && h.Day == Local()))));
    }

    [SkippableFact]
    public async Task Disposed_spare_and_deleted_assets_get_no_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        Guid[] ids = [await AssetNowAsync(o, "Keep"), await AssetNowAsync(o, "Disposed"), await AssetNowAsync(o, "Spare"), await AssetNowAsync(o, "Deleted")];
        Assert.Equal(4, (await RecalcAsync(o)).GetProperty("assets").GetInt32());
        Assert.Equal(4, await InDbAsync(db => db.AssetHealth.IgnoreQueryFilters().CountAsync(h => ids.Contains(h.AssetId))));

        var part = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/parts", new
        {
            partNumber = "SP-1", name = "Spare part", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false, isSerialTracked = true, levels = Array.Empty<object>(),
        })));
        await InDbAsync(async db =>
        {
            await db.Assets.IgnoreQueryFilters().Where(a => a.Id == ids[1]).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AssetStatus.Disposed));
            await db.Assets.IgnoreQueryFilters().Where(a => a.Id == ids[2]).ExecuteUpdateAsync(s => s.SetProperty(a => a.PartId, part));
            await db.Assets.IgnoreQueryFilters().Where(a => a.Id == ids[3]).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
            return 0;
        });

        Assert.Equal(1, (await RecalcAsync(o)).GetProperty("assets").GetInt32());
        Assert.Equal([ids[0]], await InDbAsync(db => db.AssetHealth.IgnoreQueryFilters().Where(h => ids.Contains(h.AssetId)).Select(h => h.AssetId).ToListAsync()));
    }

    [SkippableFact]
    public async Task Organization_with_no_assets_runs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var run = await RecalcAsync(o);
        Assert.Equal((0, 0), (run.GetProperty("assets").GetInt32(), run.GetProperty("scored").GetInt32()));
    }

    [SkippableFact]
    public async Task Cairo_day_edge()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(o.Admin, s => s["timeZone"] = "Africa/Cairo");
        var asset = await AssetNowAsync(o, "Edge");
        var today = Local("Africa/Cairo");
        // 22:30 UTC on the UTC date 182 days before the local today: after local midnight, so the local date is 181 days back, inside the last 182 days.
        var at = new DateTimeOffset(today.AddDays(-182).ToDateTime(new TimeOnly(22, 30)), TimeSpan.Zero);
        await InDbAsync(async db =>
        {
            db.DowntimeEvents.Add(new DowntimeEvent { TenantId = o.Tenant, AssetId = asset, StartedAt = at, EndedAt = at.AddHours(1), Source = DowntimeSource.Manual });
            await db.SaveChangesAsync();
            return 0;
        });

        await RecalcAsync(o);

        var b = Facts((await RowAsync(asset))!).GetProperty("breakdowns");
        Assert.Equal((1, 1, 0), (b.GetProperty("n").GetInt32(), b.GetProperty("last").GetInt32(), b.GetProperty("prev").GetInt32()));
    }

    [SkippableFact]
    public async Task Daily_job_skips_an_org_already_done_today_and_trims_old_history()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var asset = await AssetNowAsync(o, "Daily");
        await InDbAsync(async db =>
        {
            db.AssetHealthDays.Add(new AssetHealthDay { TenantId = o.Tenant, AssetId = asset, Day = Local().AddDays(-1101), Health = 50, Likelihood = 3, Consequence = 3, Risk = 9 });
            db.AssetHealthDays.Add(new AssetHealthDay { TenantId = o.Tenant, AssetId = asset, Day = Local().AddDays(-1099), Health = 55, Likelihood = 3, Consequence = 3, Risk = 9 });
            await db.SaveChangesAsync();
            return 0;
        });
        using var scope = fx.Factory!.Services.CreateScope();
        var now = DateTimeOffset.UtcNow;

        Assert.True(await AssetHealthService.RunDayAsync(scope.ServiceProvider, o.Tenant, "UTC", now, default));

        var days = await InDbAsync(db => db.AssetHealthDays.IgnoreQueryFilters().Where(d => d.AssetId == asset).Select(d => d.Day).OrderBy(d => d).ToListAsync());
        Assert.Equal([Local().AddDays(-1099), Local()], days); // the 1,101 day old row is gone, the 1,099 day old one stays
        var stamp = (await RowAsync(asset))!.CalculatedAt;

        Assert.False(await AssetHealthService.RunDayAsync(scope.ServiceProvider, o.Tenant, "UTC", now, default)); // already done today
        Assert.Equal(stamp, (await RowAsync(asset))!.CalculatedAt);
    }

    [SkippableFact]
    public async Task Recalculate_needs_settings_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, o.Admin, "Technician");
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsync("/api/asset-health/recalculate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await o.Admin.PostAsync("/api/asset-health/recalculate", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Refresh_replaces_only_the_given_asset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetNowAsync(o, "A");
        var b = await AssetNowAsync(o, "B");
        await RecalcAsync(o);
        var old = DaysAgo(3);
        await InDbAsync(db => db.AssetHealth.IgnoreQueryFilters().Where(h => h.AssetId == a || h.AssetId == b).ExecuteUpdateAsync(s => s.SetProperty(h => h.CalculatedAt, old)));
        // A gets a failure: only A is refreshed, so B's row keeps its old figures; A's is new.
        await InDbAsync(async db =>
        {
            db.DowntimeEvents.Add(new DowntimeEvent { TenantId = o.Tenant, AssetId = a, StartedAt = DaysAgo(5), EndedAt = DaysAgo(5).AddHours(1), Source = DowntimeSource.Manual });
            await db.SaveChangesAsync();
            return 0;
        });
        using var scope = fx.Factory!.Services.CreateScope();

        var run = await AssetHealthService.RefreshAsync(scope.ServiceProvider, o.Tenant, [a], AssetHealthService.RefreshWait, default);

        Assert.Equal(1, run.Assets);
        var (ra, rb) = ((await RowAsync(a))!, (await RowAsync(b))!);
        Assert.True(ra.CalculatedAt > old.AddDays(1));
        Assert.True(Math.Abs((rb.CalculatedAt - old).TotalSeconds) < 1);
        Assert.Equal((byte)75, ra.BreakdownsScore); // one failure: 100 - 15, and 10 off because the last half is worse than the one before
        Assert.Equal((1, 1), await InDbAsync(async db => (await db.AssetHealthDays.IgnoreQueryFilters().CountAsync(d => d.AssetId == a && d.Day == Local()), await db.AssetHealthDays.IgnoreQueryFilters().CountAsync(d => d.AssetId == b && d.Day == Local()))));
        // Refreshing again upserts the day row rather than adding one.
        await AssetHealthService.RefreshAsync(scope.ServiceProvider, o.Tenant, [a], AssetHealthService.RefreshWait, default);
        Assert.Equal(1, await InDbAsync(db => db.AssetHealthDays.IgnoreQueryFilters().CountAsync(d => d.AssetId == a && d.Day == Local())));
    }

    [SkippableFact]
    public async Task Second_full_run_while_one_runs_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await AssetNowAsync(o, "Busy");
        using var scope = fx.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        AssetHealthService.HoldForTests = async (tenant, _) => { if (tenant != o.Tenant) return; holding.TrySetResult(); await release.Task; };
        try
        {
            var first = AssetHealthService.RecalculateOrgAsync(sp, o.Tenant, null, null, default);
            await holding.Task.WaitAsync(TimeSpan.FromSeconds(30));

            var refused = await Assert.ThrowsAsync<DomainException>(() => AssetHealthService.RecalculateOrgAsync(sp, o.Tenant, null, null, default));
            Assert.Equal("A recalculation is already running.", refused.Message);
            Assert.Equal(409, refused.Status);
            // Over HTTP the same refusal is a 409.
            var http = await o.Admin.PostAsync("/api/asset-health/recalculate", null);
            Assert.Equal(HttpStatusCode.Conflict, http.StatusCode);
            Assert.Contains("A recalculation is already running.", await http.Content.ReadAsStringAsync());

            release.SetResult();
            Assert.Equal(1, (await first).Assets);
        }
        finally { AssetHealthService.HoldForTests = null; release.TrySetResult(); }
        Assert.Equal(1, (await AssetHealthService.RecalculateOrgAsync(sp, o.Tenant, null, null, default)).Assets); // the lock is free again
    }

    [SkippableFact]
    public async Task A_refresh_does_not_stop_the_daily_run_from_scoring_the_rest()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetNowAsync(o, "A");
        var b = await AssetNowAsync(o, "B");
        using var scope = fx.Factory!.Services.CreateScope();
        await AssetHealthService.RefreshAsync(scope.ServiceProvider, o.Tenant, [a], AssetHealthService.RefreshWait, default);
        Assert.Null(await RowAsync(b));

        Assert.True(await AssetHealthService.RunDayAsync(scope.ServiceProvider, o.Tenant, "UTC", DateTimeOffset.UtcNow, default));

        Assert.NotNull(await RowAsync(b));
        Assert.Equal(1, await InDbAsync(db => db.AssetHealthDays.IgnoreQueryFilters().CountAsync(d => d.AssetId == b && d.Day == Local())));
    }

    [SkippableFact]
    public async Task The_daily_skip_follows_the_organizations_local_day()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(o.Admin, s => s["timeZone"] = "Africa/Cairo");
        await AssetNowAsync(o, "Cairo");
        using var scope = fx.Factory!.Services.CreateScope();
        var d = Local("Africa/Cairo");
        // 23:30 UTC the evening before is already local day D (Cairo is two or three hours ahead); 08:00 UTC is D too, on the next UTC date.
        var evening = new DateTimeOffset(d.AddDays(-1).ToDateTime(new TimeOnly(23, 30)), TimeSpan.Zero);
        var morning = new DateTimeOffset(d.ToDateTime(new TimeOnly(8, 0)), TimeSpan.Zero);

        Assert.True(await AssetHealthService.RunDayAsync(scope.ServiceProvider, o.Tenant, "Africa/Cairo", evening, default));
        Assert.False(await AssetHealthService.RunDayAsync(scope.ServiceProvider, o.Tenant, "Africa/Cairo", morning, default));
    }

    [SkippableFact]
    public async Task A_refresh_that_cannot_get_the_lock_gives_up_without_failing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetNowAsync(o, "Waits");
        using var scope = fx.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var wait = AssetHealthService.LockWait;
        AssetHealthService.HoldForTests = async (tenant, _) => { if (tenant != o.Tenant) return; holding.TrySetResult(); await release.Task; };
        try
        {
            var first = AssetHealthService.RecalculateOrgAsync(sp, o.Tenant, null, null, default);
            await holding.Task.WaitAsync(TimeSpan.FromSeconds(30));
            AssetHealthService.LockWait = TimeSpan.FromMilliseconds(200);
            Assert.Null(await AssetHealthService.RefreshAsync(sp, o.Tenant, [a], TimeSpan.FromMilliseconds(200), default));
            Assert.False(await AssetHealthService.RunDayAsync(sp, o.Tenant, "UTC", DateTimeOffset.UtcNow, default));
            release.SetResult();
            await first;
        }
        finally { AssetHealthService.HoldForTests = null; AssetHealthService.LockWait = wait; release.TrySetResult(); }
    }

    [Fact]
    public void Requests_wait_well_inside_the_60_second_proxy_timeout()
    {
        // R23: a save's refresh waits 15 s then answers, Calculate now 30 s then 409; only the nightly run waits 60 s.
        Assert.Equal((15, 30, 60), (AssetHealthService.SaveWait.TotalSeconds, AssetHealthService.RefreshWait.TotalSeconds, AssetHealthService.LockWait.TotalSeconds));
    }

    [SkippableFact]
    public async Task While_a_run_holds_the_lock_saves_answer_after_their_wait_and_calculate_now_says_so()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var (a, b) = (await AssetNowAsync(o, "Rated"), await AssetNowAsync(o, "Hand-set"));
        using var scope = fx.Factory!.Services.CreateScope();
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var (save, refresh) = (AssetHealthService.SaveWait, AssetHealthService.RefreshWait);
        AssetHealthService.HoldForTests = async (tenant, _) => { if (tenant != o.Tenant) return; holding.TrySetResult(); await release.Task; };
        try
        {
            var first = AssetHealthService.RecalculateOrgAsync(scope.ServiceProvider, o.Tenant, null, null, default);
            await holding.Task.WaitAsync(TimeSpan.FromSeconds(30));
            // Lowered stand-ins for 15 s and 30 s. The nightly 60 s is left as it is, so a request that waited on it would take a minute.
            (AssetHealthService.SaveWait, AssetHealthService.RefreshWait) = (TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(300));
            async Task<HttpResponseMessage> Quick(Task<HttpResponseMessage> request)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var response = await request;
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}: the request waited on the nightly 60 s");
                return response;
            }

            var rated = await Ok(await Quick(o.Admin.PutAsJsonAsync($"/api/assets/{a}/criticality", new { production = 4, likelihood = 3 })));
            Assert.Equal("High", rated.GetProperty("criticality").GetString()); // the save stands; its score waits for the next run
            await Ok(await Quick(o.Admin.PutAsJsonAsync($"/api/assets/{a}/health-inputs", new { replacementCost = 1000, ageAdjustYears = 1 })));
            await Ok(await Quick(o.Admin.PostAsJsonAsync("/api/assets/criticality/bulk", new { ids = new[] { a }, safety = 5, likelihood = 1 })));
            Assert.Equal(1, (await Ok(await Quick(o.Admin.PostAsJsonAsync("/api/assets/bulk", new { ids = new[] { b }, criticality = "Low" })))).GetProperty("updated").GetInt32());
            Assert.Null(await RowAsync(a));

            var busy = await Quick(o.Admin.PostAsync($"/api/assets/{a}/health/refresh", null));
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
            Assert.Contains("A recalculation is already running.", await busy.Content.ReadAsStringAsync());

            release.SetResult();
            await first;
        }
        finally
        {
            (AssetHealthService.SaveWait, AssetHealthService.RefreshWait) = (save, refresh);
            AssetHealthService.HoldForTests = null; release.TrySetResult();
        }
        Assert.Equal(1, (await Ok(await o.Admin.PostAsync($"/api/assets/{a}/health/refresh", null))).GetProperty("assets").GetInt32()); // free again
    }

    /// <summary>Saves the health settings with one matrix cell changed (the cell of consequence 4, likelihood 3).</summary>
    private static async Task<HttpResponseMessage> SaveCellAsync(HttpClient c, string level)
    {
        var current = await Ok(await c.GetAsync("/api/settings/health"));
        var matrix = current.GetProperty("matrix").EnumerateArray().Select(m => m.GetString()).ToArray();
        matrix[(3 - 1) * 5 + (4 - 1)] = level;
        return await c.PutAsJsonAsync("/api/settings/health", new
        {
            weights = current.GetProperty("weights").EnumerateArray().Select(w => w.GetInt32()).ToArray(), matrix, mrrFlagPercent = current.GetProperty("mrrFlagPercent").GetInt32(),
        });
    }

    [SkippableFact]
    public async Task A_settings_save_stands_when_its_recalculation_cannot_run()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetNowAsync(o, "Rated");
        await Ok(await o.Admin.PutAsJsonAsync($"/api/assets/{a}/criticality", new { production = 4, likelihood = 3 })); // High in the default matrix
        using var scope = fx.Factory!.Services.CreateScope();
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        try
        {
            // A recalculation already going: the save and the re-level stand, `recalculated` is empty.
            AssetHealthService.HoldForTests = async (tenant, _) => { if (tenant != o.Tenant) return; holding.TrySetResult(); await release.Task; };
            var first = AssetHealthService.RecalculateOrgAsync(scope.ServiceProvider, o.Tenant, null, null, default);
            await holding.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var busy = await Ok(await SaveCellAsync(o.Admin, "Critical"));
            Assert.Equal((1, JsonValueKind.Null), (busy.GetProperty("relevelled").GetInt32(), busy.GetProperty("recalculated").ValueKind));
            release.SetResult();
            await first;

            // A recalculation that fails for another reason: still 200, the save and the re-level stand, `recalculated` is empty.
            AssetHealthService.HoldForTests = (tenant, _) => tenant == o.Tenant ? throw new InvalidOperationException("The test breaks this run.") : Task.CompletedTask;
            var failed = await SaveCellAsync(o.Admin, "Medium");
            Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
            var body = JsonDocument.Parse(await failed.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal((1, JsonValueKind.Null), (body.GetProperty("relevelled").GetInt32(), body.GetProperty("recalculated").ValueKind));
        }
        finally { AssetHealthService.HoldForTests = null; release.TrySetResult(); }
        Assert.Equal("Medium", (await Ok(await o.Admin.GetAsync("/api/settings/health"))).GetProperty("matrix")[(3 - 1) * 5 + (4 - 1)].GetString());
        Assert.Equal(Criticality.Medium, await InDbAsync(db => db.Assets.IgnoreQueryFilters().Where(x => x.Id == a).Select(x => x.Criticality).SingleAsync()));
    }

    [SkippableFact]
    public async Task Loading_sample_data_never_fails_because_of_health()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        AssetHealthService.HoldForTests = (tenant, _) => tenant == o.Tenant ? throw new InvalidOperationException("The test breaks this run.") : Task.CompletedTask;
        try { await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null)); }
        finally { AssetHealthService.HoldForTests = null; }
        Assert.True(await InDbAsync(db => db.Assets.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant)) > 10);
        Assert.Equal(0, await InDbAsync(db => db.AssetHealth.IgnoreQueryFilters().CountAsync(h => h.TenantId == o.Tenant))); // the failed run wrote nothing; the nightly run catches up
    }

    [SkippableFact]
    public async Task A_tiny_replacement_cost_caps_the_ratio_instead_of_failing_the_run()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetNowAsync(o, "Cheap");
        await InDbAsync(db => db.Assets.IgnoreQueryFilters().Where(x => x.Id == a).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReplacementCost, 0.01m)));
        var w = await WorkAsync(o, a, "H-BIG", WorkType.Corrective, WorkOrderStatus.Completed, DaysAgo(10));
        await InDbAsync(async db =>
        {
            db.WorkOrderCosts.Add(new WorkOrderCost { TenantId = o.Tenant, WorkOrderId = w.Id, Description = "Big", Quantity = 1, UnitCost = 5000, CreatedAt = DaysAgo(10) });
            await db.SaveChangesAsync();
            return 0;
        });

        await RecalcAsync(o);

        Assert.Equal(99999.9m, (await RowAsync(a))!.Mrr);
    }
}
