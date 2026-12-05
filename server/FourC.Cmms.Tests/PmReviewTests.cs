using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.39.0 Task 9: the PM review. Each fixed-interval PM's own year (visits, findings, breakdowns) suggests getting it done, a shorter or a longer interval.</summary>
public class PmReviewTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Stale = "This PM was changed since the review was worked out. Reload.";
    private const string GetDoneText = "Get the PMs done on time first: breakdowns go on while PMs are late or missed.";

    private enum Visit { OnTime, Late, Missed }

    // The test organizations keep the default time zone (UTC), so the organization's today is the UTC date.
    private static DateTimeOffset DaysAgo(int days) => DateTimeOffset.UtcNow.AddDays(-days);

    // ---------------- Seeding ----------------

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }

    private Task<Guid> AddAsync<TEntity>(Guid tenant, TEntity entity, Func<TEntity, Guid> id) where TEntity : class => InTenantAsync(tenant, async db =>
    {
        db.Add(entity);
        await db.SaveChangesAsync();
        return id(entity);
    });

    private Task<Guid> CategoryAsync(Guid tenant) =>
        AddAsync(tenant, new AssetCategory { TenantId = tenant, Code = $"PR{Guid.NewGuid():N}"[..10], Name = "Pumps" }, c => c.Id);

    private Task<Guid> CodeAsync(Guid tenant, string code) =>
        AddAsync(tenant, new FailureCode { TenantId = tenant, Code = $"{code}{Guid.NewGuid():N}"[..10], Name = code }, c => c.Id);

    private Task<Guid> AssetAsync(Guid tenant, Guid site, string number, Criticality criticality = Criticality.Medium) =>
        AddAsync(tenant, new Asset { TenantId = tenant, AssetNumber = number, Name = number, SiteId = site, Status = AssetStatus.Active, Criticality = criticality }, a => a.Id);

    private Task<Guid> TemplateAsync(Guid tenant, string name = "Pump service") =>
        AddAsync(tenant, new PmTask { TenantId = tenant, Code = $"T{Guid.NewGuid():N}"[..10], Name = name }, t => t.Id);

    /// <summary>A failure mode whose task points at <paramref name="template"/>, with the cause codes given.</summary>
    private async Task<Guid> LinkAsync(Guid tenant, Guid template, string name = "Bearing seizure", byte severity = 7, params Guid[] codes)
    {
        var category = await CategoryAsync(tenant);
        return await InTenantAsync(tenant, async db =>
        {
            var m = new FailureMode { TenantId = tenant, AssetCategoryId = category, Name = name, Severity = severity, Occurrence = 5, Detection = 5, Source = FailureModeSource.Manual };
            foreach (var code in codes) m.Codes.Add(new FailureModeCode { TenantId = tenant, FailureCodeId = code });
            m.Tasks.Add(new FailureModeTask
            {
                FailureModeId = m.Id, Sequence = 1, Description = "Check the bearings", Strategy = FmeaStrategy.Inspect, Frequency = 1, Unit = FrequencyUnit.Month,
                StepsJson = FmeaSteps.Write([new FmeaStep("Listen", null, StepType.Check, null)]), PmTaskId = template,
            });
            db.FailureModes.Add(m);
            await db.SaveChangesAsync();
            return m.Id;
        });
    }

    private Task<Guid> PmAsync(Guid tenant, Guid site, Guid template, string code, Guid? asset = null, IEnumerable<Guid>? round = null, int frequency = 1,
        FrequencyUnit unit = FrequencyUnit.Month, int startedDaysAgo = 400, int createdDaysAgo = 400, PmScheduleType type = PmScheduleType.FixedInterval,
        bool active = true, MultiAssetMode mode = MultiAssetMode.Round, string? legacyRef = null, int? spreadParts = null) => InTenantAsync(tenant, async db =>
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var s = new PmSchedule
        {
            TenantId = tenant, Code = code, Name = $"Service {code}", SiteId = site, PmTaskId = template, AssetId = asset, Frequency = frequency, Unit = unit, Type = type,
            StartDate = today.AddDays(-startedDaysAgo), NextDueDate = today.AddDays(10), IsActive = active, MultiAssetMode = mode, CreatedAt = DaysAgo(createdDaysAgo),
            LegacyRef = legacyRef, SpreadParts = spreadParts,
        };
        var n = 0;
        foreach (var a in round ?? []) s.Assets.Add(new PmScheduleAsset { AssetId = a, Sequence = ++n });
        db.PmSchedules.Add(s);
        await db.SaveChangesAsync();
        return s.Id;
    });

    private static WorkOrder PmWork(Guid tenant, Guid site, Guid pm, Guid? asset, DateOnly due, Visit visit, Guid? group = null) => new()
    {
        TenantId = tenant, Number = $"PM-{Guid.NewGuid():N}"[..14], Title = "PM visit", SiteId = site, AssetId = asset, PmScheduleId = pm, PmDueDate = due, DueDate = due,
        Type = WorkType.Preventive, GroupId = group,
        Status = visit == Visit.Missed ? WorkOrderStatus.Open : WorkOrderStatus.Completed,
        CompletedAt = visit switch
        {
            Visit.OnTime => new DateTimeOffset(due.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero),
            Visit.Late => new DateTimeOffset(due.AddDays(3).ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero),
            _ => null,
        },
    };

    /// <summary>One work order per visit, due <c>today−15−30k</c> for the k-th visit (k from 0); answers their ids in that order.</summary>
    private Task<List<Guid>> VisitsAsync(Guid tenant, Guid site, Guid pm, Guid? asset, IEnumerable<Visit> visits, int firstDaysAgo = 15, int step = 30,
        bool assetDown = false) =>
        InTenantAsync(tenant, async db =>
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var made = visits.Select((v, k) => PmWork(tenant, site, pm, asset, today.AddDays(-firstDaysAgo - step * k), v)).ToList();
            foreach (var w in made) w.AssetWasDown = assetDown;
            db.WorkOrders.AddRange(made);
            await db.SaveChangesAsync();
            return made.Select(w => w.Id).ToList();
        });

    private static IEnumerable<Visit> Many(int onTime, int late = 0, int missed = 0) =>
        Enumerable.Repeat(Visit.OnTime, onTime).Concat(Enumerable.Repeat(Visit.Late, late)).Concat(Enumerable.Repeat(Visit.Missed, missed));

    private Task<Guid> BreakdownAsync(Guid tenant, Guid site, Guid asset, Guid? code, int daysAgo) =>
        AddAsync(tenant, new WorkOrder
        {
            TenantId = tenant, Number = $"WO-{Guid.NewGuid():N}"[..14], Title = "Pump stopped", SiteId = site, AssetId = asset, FailureCodeId = code, Type = WorkType.Breakdown,
            Status = WorkOrderStatus.Completed, CreatedAt = DaysAgo(daysAgo),
        }, w => w.Id);

    // ---------------- Calls ----------------

    private static async Task<JsonElement> ReviewAsync(HttpClient c, string query = "suggestion=all") => await Ok(await c.GetAsync($"/api/pm-review?{query}"));

    private static JsonElement Row(JsonElement review, Guid pm) => review.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("scheduleId").GetGuid() == pm);

    private static List<string> Reasons(JsonElement row) => row.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()!).ToList();

    private static string Suggestion(JsonElement row) => row.GetProperty("suggestion").GetString()!;

    private static Task<HttpResponseMessage> ApplyAsync(HttpClient c, Guid pm, int frequency, string unit, string? rowVersion) =>
        c.PostAsJsonAsync($"/api/pm-review/{pm}/apply", new { frequency, unit, rowVersion });

    private Task<(int Frequency, FrequencyUnit Unit, DateOnly? Next, string Name)> IntervalAsync(Guid tenant, Guid pm) => InTenantAsync(tenant, db =>
        db.PmSchedules.AsNoTracking().Where(s => s.Id == pm).Select(s => ValueTuple.Create(s.Frequency, s.Unit, s.NextDueDate, s.Name)).SingleAsync());

    // ---------------- Suggestions ----------------

    [SkippableFact]
    public async Task Shorten_when_linked_breakdowns_go_on_despite_good_compliance()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var code = await CodeAsync(o.Tenant, "BRG");
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var template = await TemplateAsync(o.Tenant);
        await LinkAsync(o.Tenant, template, "Bearing seizure", 7, code);
        var pm = await PmAsync(o.Tenant, o.Site, template, "PM-SH", asset: pump);
        await VisitsAsync(o.Tenant, o.Site, pm, pump, Many(onTime: 11, late: 1));
        foreach (var days in new[] { 20, 50, 100 }) await BreakdownAsync(o.Tenant, o.Site, pump, code, days);

        var row = Row(await ReviewAsync(o.Admin), pm);
        Assert.Equal("Shorten", Suggestion(row));
        Assert.Equal(15, row.GetProperty("suggestedFrequency").GetInt32());
        Assert.Equal("Day", row.GetProperty("suggestedUnit").GetString());
        Assert.Equal(3, row.GetProperty("linkedBreakdowns").GetInt32());
        Assert.Equal(12, row.GetProperty("completedVisits").GetInt32());
        Assert.Equal(11m / 12m, row.GetProperty("compliance").GetDecimal(), 6);
        Assert.Equal(1, row.GetProperty("assetsCovered").GetInt32());
        Assert.Equal("Pump service", row.GetProperty("templateName").GetString());
        Assert.Equal(
        [
            "3 breakdowns on PUMP-01 linked to Bearing seizure, which this PM's template addresses.",
            "11 of 12 PMs done on time (92%).",
            "Suggest every 15 days instead of every month.",
        ], Reasons(row));
    }

    [SkippableFact]
    public async Task Get_done_first_below_80_percent()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var code = await CodeAsync(o.Tenant, "BRG");
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var template = await TemplateAsync(o.Tenant);
        await LinkAsync(o.Tenant, template, "Bearing seizure", 7, code);
        var pm = await PmAsync(o.Tenant, o.Site, template, "PM-GD", asset: pump);
        await VisitsAsync(o.Tenant, o.Site, pm, pump, Many(onTime: 6, late: 2, missed: 2));
        await BreakdownAsync(o.Tenant, o.Site, pump, code, 30);
        await BreakdownAsync(o.Tenant, o.Site, pump, code, 90);

        var review = await ReviewAsync(o.Admin, "");
        var row = Row(review, pm);
        Assert.Equal("GetDone", Suggestion(row));
        Assert.Equal(JsonValueKind.Null, row.GetProperty("suggestedFrequency").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("suggestedUnit").ValueKind);
        Assert.Equal(8, row.GetProperty("completedVisits").GetInt32());
        Assert.Equal(
        [
            "2 breakdowns on PUMP-01 linked to Bearing seizure, which this PM's template addresses.",
            "6 of 10 PMs done on time (60%).",
            GetDoneText,
        ], Reasons(row));
        Assert.Equal(1, review.GetProperty("counts").GetProperty("getDone").GetInt32());
    }

    [SkippableFact]
    public async Task Lengthen_when_clean_and_on_time()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var template = await TemplateAsync(o.Tenant);
        var pm = await PmAsync(o.Tenant, o.Site, template, "PM-LE", asset: pump);
        await VisitsAsync(o.Tenant, o.Site, pm, pump, Many(onTime: 9, late: 1));

        var review = await ReviewAsync(o.Admin, "suggestion=lengthen");
        var row = Row(review, pm);
        Assert.Equal("Lengthen", Suggestion(row));
        Assert.Equal(45, row.GetProperty("suggestedFrequency").GetInt32());
        Assert.Equal("Day", row.GetProperty("suggestedUnit").GetString());
        Assert.Equal(["9 of 10 PMs done on time (90%).", "Suggest every 45 days instead of every month."], Reasons(row));
        Assert.Equal(1, review.GetProperty("total").GetInt32());
    }

    [SkippableFact]
    public async Task Never_lengthened_for_a_critical_asset_or_a_severe_mode()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var critical = await AssetAsync(o.Tenant, o.Site, "PUMP-01", Criticality.Critical);
        var onCritical = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-CR", asset: critical);
        await VisitsAsync(o.Tenant, o.Site, onCritical, critical, Many(onTime: 10));

        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-02");
        var severeTemplate = await TemplateAsync(o.Tenant, "Seal check");
        await LinkAsync(o.Tenant, severeTemplate, "Seal blows out", 9);
        var severe = await PmAsync(o.Tenant, o.Site, severeTemplate, "PM-SV", asset: pump);
        await VisitsAsync(o.Tenant, o.Site, severe, pump, Many(onTime: 10));

        var review = await ReviewAsync(o.Admin);
        foreach (var pm in new[] { onCritical, severe })
        {
            var row = Row(review, pm);
            Assert.Equal("None", Suggestion(row));
            Assert.Equal(JsonValueKind.Null, row.GetProperty("suggestedFrequency").ValueKind);
            Assert.Equal(["10 of 10 PMs done on time (100%)."], Reasons(row));
        }
        Assert.Equal(0, review.GetProperty("counts").GetProperty("lengthen").GetInt32());
        Assert.Equal(2, review.GetProperty("counts").GetProperty("none").GetInt32());
    }

    [SkippableFact]
    public async Task A_finding_blocks_lengthening()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var answered = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-NO", asset: pump);
        var answeredWork = await VisitsAsync(o.Tenant, o.Site, answered, pump, Many(onTime: 10));
        await InTenantAsync(o.Tenant, async db =>
        {
            db.WorkOrderTasks.Add(new WorkOrderTask { TenantId = o.Tenant, WorkOrderId = answeredWork[2], Sequence = 1, Description = "Bearing noise", Answer = StepAnswer.NotOk, IsDone = true });
            db.WorkOrderTasks.Add(new WorkOrderTask { TenantId = o.Tenant, WorkOrderId = answeredWork[2], Sequence = 2, Description = "Seal", Answer = StepAnswer.NotOk, IsDone = true });
            return await db.SaveChangesAsync();
        });

        var fan = await AssetAsync(o.Tenant, o.Site, "FAN-01");
        var followed = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant, "Fan service"), "PM-FU", asset: fan);
        var followedWork = await VisitsAsync(o.Tenant, o.Site, followed, fan, Many(onTime: 10));
        await AddAsync(o.Tenant, new WorkOrder
        {
            TenantId = o.Tenant, Number = $"FU-{Guid.NewGuid():N}"[..14], Title = "Replace the belt", SiteId = o.Site, Type = WorkType.Corrective, SourceWorkOrderId = followedWork[4],
        }, w => w.Id);

        var review = await ReviewAsync(o.Admin);
        foreach (var pm in new[] { answered, followed })
        {
            var row = Row(review, pm);
            Assert.Equal("None", Suggestion(row));
            Assert.Equal(1, row.GetProperty("findings").GetInt32());
            Assert.Equal(["10 of 10 PMs done on time (100%).", "1 PM found a problem."], Reasons(row));
        }
    }

    [SkippableFact]
    public async Task Unlinked_template_counts_every_breakdown_and_says_so()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var other = await AssetAsync(o.Tenant, o.Site, "PUMP-99");
        var pm = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-UL", asset: pump);
        await VisitsAsync(o.Tenant, o.Site, pm, pump, Many(onTime: 10));
        await BreakdownAsync(o.Tenant, o.Site, pump, await CodeAsync(o.Tenant, "ELEC"), 40);
        await BreakdownAsync(o.Tenant, o.Site, pump, null, 80);
        await BreakdownAsync(o.Tenant, o.Site, other, null, 80); // not on this PM's asset

        var row = Row(await ReviewAsync(o.Admin), pm);
        Assert.Equal("Shorten", Suggestion(row));
        Assert.Equal(2, row.GetProperty("linkedBreakdowns").GetInt32());
        Assert.Equal(
        [
            "2 breakdowns on its assets. No failure mode is linked to this PM's template, so every breakdown counts.",
            "10 of 10 PMs done on time (100%).",
            "Suggest every 15 days instead of every month.",
        ], Reasons(row));
    }

    [SkippableFact]
    public async Task Group_pm_counts_one_visit_per_occurrence_with_the_worst_outcome()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var assets = new List<Guid>();
        for (var n = 1; n <= 3; n++) assets.Add(await AssetAsync(o.Tenant, o.Site, $"PUMP-0{n}"));
        var template = await TemplateAsync(o.Tenant);
        var pm = await PmAsync(o.Tenant, o.Site, template, "PM-GR", round: assets, mode: MultiAssetMode.Group);
        Visit[][] occurrences =
        [
            [Visit.OnTime, Visit.OnTime, Visit.OnTime],
            [Visit.OnTime, Visit.Late, Visit.OnTime],
            [Visit.Missed, Visit.OnTime, Visit.Late],
        ];
        await InTenantAsync(o.Tenant, async db =>
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            for (var k = 0; k < occurrences.Length; k++)
            {
                var due = today.AddDays(-20 - 30 * k);
                var g = new WorkOrderGroup
                {
                    TenantId = o.Tenant, Number = $"G-{Guid.NewGuid():N}"[..12], Title = "Pumps", SiteId = o.Site, PmScheduleId = pm, PmTaskId = template, PmDueDate = due, DueDate = due,
                };
                db.WorkOrderGroups.Add(g);
                for (var a = 0; a < 3; a++) db.WorkOrders.Add(PmWork(o.Tenant, o.Site, pm, assets[a], due, occurrences[k][a], g.Id));
            }
            return await db.SaveChangesAsync();
        });

        var row = Row(await ReviewAsync(o.Admin), pm);
        Assert.Equal(3, row.GetProperty("assetsCovered").GetInt32());
        Assert.Equal(1m / 3m, row.GetProperty("compliance").GetDecimal(), 6);
        Assert.Equal(2, row.GetProperty("completedVisits").GetInt32());
        Assert.Equal("None", Suggestion(row));
        Assert.Equal(["1 of 3 PMs done on time (33%)."], Reasons(row));
    }

    [SkippableFact]
    public async Task The_window_starts_at_the_pms_own_start()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var code = await CodeAsync(o.Tenant, "BRG");
        var template = await TemplateAsync(o.Tenant);
        await LinkAsync(o.Tenant, template, "Bearing seizure", 7, code);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var fan = await AssetAsync(o.Tenant, o.Site, "FAN-01");
        // One PM started 100 days ago; the other is older on paper but was made 100 days ago.
        var started = await PmAsync(o.Tenant, o.Site, template, "PM-ST", asset: pump, startedDaysAgo: 100, createdDaysAgo: 400);
        var made = await PmAsync(o.Tenant, o.Site, template, "PM-MD", asset: fan, startedDaysAgo: 400, createdDaysAgo: 100);
        foreach (var (pm, asset) in new[] { (started, pump), (made, fan) })
        {
            // Visits due 15, 45 and 75 days ago fall inside; the older ones (missed) and the breakdowns before the start don't count.
            await VisitsAsync(o.Tenant, o.Site, pm, asset, Many(onTime: 3, missed: 6));
            await BreakdownAsync(o.Tenant, o.Site, asset, code, 150);
            await BreakdownAsync(o.Tenant, o.Site, asset, code, 200);
            await BreakdownAsync(o.Tenant, o.Site, asset, code, 101);
        }

        var review = await ReviewAsync(o.Admin);
        foreach (var pm in new[] { started, made })
        {
            var row = Row(review, pm);
            Assert.Equal(0, row.GetProperty("linkedBreakdowns").GetInt32());
            Assert.Equal(3, row.GetProperty("completedVisits").GetInt32());
            Assert.Equal(1m, row.GetProperty("compliance").GetDecimal());
            Assert.Equal(["3 of 3 PMs done on time (100%)."], Reasons(row));
        }
    }

    [SkippableFact]
    public async Task Too_new_shows_only_with_all()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var pm = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-TN", asset: pump, startedDaysAgo: 40, createdDaysAgo: 40);
        await VisitsAsync(o.Tenant, o.Site, pm, pump, Many(onTime: 1));

        var byDefault = await ReviewAsync(o.Admin, "");
        Assert.Empty(byDefault.GetProperty("rows").EnumerateArray());
        Assert.Equal(0, byDefault.GetProperty("total").GetInt32());
        Assert.Equal(1, byDefault.GetProperty("counts").GetProperty("tooNew").GetInt32());

        var all = await ReviewAsync(o.Admin);
        Assert.Equal(1, all.GetProperty("total").GetInt32());
        var row = Row(all, pm);
        Assert.Equal("TooNew", Suggestion(row));
        Assert.Contains("Too new to review: 1 PM due since it started.", Reasons(row));
        Assert.Equal("Too new to review: 1 PM due since it started.", Reasons(row).Last());
    }

    [SkippableFact]
    public async Task A_daily_pm_is_never_shortened()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var pm = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-DY", asset: pump, unit: FrequencyUnit.Day);
        await VisitsAsync(o.Tenant, o.Site, pm, pump, Many(onTime: 10), firstDaysAgo: 2, step: 1);
        await BreakdownAsync(o.Tenant, o.Site, pump, null, 3);
        await BreakdownAsync(o.Tenant, o.Site, pump, null, 6);

        var row = Row(await ReviewAsync(o.Admin), pm);
        Assert.Equal("None", Suggestion(row));
        Assert.Equal(JsonValueKind.Null, row.GetProperty("suggestedFrequency").ValueKind);
        Assert.Equal(
        [
            "2 breakdowns on its assets. No failure mode is linked to this PM's template, so every breakdown counts.",
            "10 of 10 PMs done on time (100%).",
            "This PM is already daily.",
        ], Reasons(row));
    }

    [SkippableFact]
    public async Task A_pm_longer_than_5_years_is_never_lengthened()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var sixYears = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-6Y", asset: pump, frequency: 6, unit: FrequencyUnit.Year);
        await VisitsAsync(o.Tenant, o.Site, sixYears, pump, Many(onTime: 5));
        var fan = await AssetAsync(o.Tenant, o.Site, "FAN-01");
        var fiveYears = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-5Y", asset: fan, frequency: 5, unit: FrequencyUnit.Year);
        await VisitsAsync(o.Tenant, o.Site, fiveYears, fan, Many(onTime: 5));

        var review = await ReviewAsync(o.Admin);
        var six = Row(review, sixYears);
        Assert.Equal("None", Suggestion(six));
        Assert.Equal(JsonValueKind.Null, six.GetProperty("suggestedFrequency").ValueKind);
        Assert.Equal(["5 of 5 PMs done on time (100%).", "This PM is already every 5 years or longer."], Reasons(six));
        var five = Row(review, fiveYears);
        Assert.Equal("None", Suggestion(five));
        Assert.Equal(["5 of 5 PMs done on time (100%).", "This PM is already every 5 years."], Reasons(five));
    }

    [SkippableFact]
    public async Task A_spread_pm_is_not_offered_an_interval_it_cannot_take()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var code = await CodeAsync(o.Tenant, "BRG");
        var template = await TemplateAsync(o.Tenant);
        await LinkAsync(o.Tenant, template, "Bearing seizure", 7, code);
        var pumps = new List<Guid>();
        for (var n = 1; n <= 5; n++) pumps.Add(await AssetAsync(o.Tenant, o.Site, $"PUMP-0{n}"));
        // A weekly round spread over 5 parts: half a week is 4 days, and 4 days can't give each of the 5 parts a day of its own.
        var pm = await PmAsync(o.Tenant, o.Site, template, "PM-SP", round: pumps, unit: FrequencyUnit.Week, spreadParts: 5);
        await VisitsAsync(o.Tenant, o.Site, pm, null, Many(onTime: 10), firstDaysAgo: 3, step: 7);
        await BreakdownAsync(o.Tenant, o.Site, pumps[0], code, 20);
        await BreakdownAsync(o.Tenant, o.Site, pumps[0], code, 40);

        var review = await ReviewAsync(o.Admin);
        var row = Row(review, pm);
        Assert.Equal("None", Suggestion(row));
        Assert.Equal(2, row.GetProperty("linkedBreakdowns").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("suggestedFrequency").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("suggestedUnit").ValueKind);
        Assert.Equal(
        [
            "2 breakdowns on PUMP-01 linked to Bearing seizure, which this PM's template addresses.",
            "10 of 10 PMs done on time (100%).",
            "Its work is spread over 5 parts, so the interval can't be made shorter.",
        ], Reasons(row));
        Assert.Equal(0, review.GetProperty("counts").GetProperty("shorten").GetInt32());
    }

    [SkippableFact]
    public async Task An_imported_pm_is_reviewed_on_its_imported_history()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        // Both PMs started two years ago and were saved today; only the imported one brought its history with it.
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var imported = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-IM", asset: pump, startedDaysAgo: 730, createdDaysAgo: 0, legacyRef: "pmschedule:PM-IM");
        await VisitsAsync(o.Tenant, o.Site, imported, pump, Many(onTime: 10));
        var fan = await AssetAsync(o.Tenant, o.Site, "FAN-01");
        var made = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-CX", asset: fan, startedDaysAgo: 730, createdDaysAgo: 0);
        await VisitsAsync(o.Tenant, o.Site, made, fan, Many(onTime: 10));

        var review = await ReviewAsync(o.Admin);
        var row = Row(review, imported);
        Assert.Equal("Lengthen", Suggestion(row));
        Assert.Equal(10, row.GetProperty("completedVisits").GetInt32());
        Assert.Equal(["10 of 10 PMs done on time (100%).", "Suggest every 45 days instead of every month."], Reasons(row));
        var own = Row(review, made);
        Assert.Equal("TooNew", Suggestion(own));
        Assert.Equal(["Too new to review: 0 PMs due since it started."], Reasons(own));
    }

    [SkippableFact]
    public async Task A_pm_visit_with_the_asset_down_is_not_a_breakdown()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        // One PM with no linked failure mode (every breakdown counts), one linked through a cause code its visits carry.
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var unlinked = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-DN", asset: pump);
        await VisitsAsync(o.Tenant, o.Site, unlinked, pump, Many(onTime: 9, late: 1), assetDown: true);

        var code = await CodeAsync(o.Tenant, "BRG");
        var fan = await AssetAsync(o.Tenant, o.Site, "FAN-01");
        var template = await TemplateAsync(o.Tenant, "Fan service");
        await LinkAsync(o.Tenant, template, "Bearing seizure", 7, code);
        var linked = await PmAsync(o.Tenant, o.Site, template, "PM-DL", asset: fan);
        var visits = await VisitsAsync(o.Tenant, o.Site, linked, fan, Many(onTime: 9, late: 1), assetDown: true);
        await InTenantAsync(o.Tenant, async db =>
        {
            foreach (var w in await db.WorkOrders.Where(w => visits.Contains(w.Id)).ToListAsync()) w.FailureCodeId = code;
            return await db.SaveChangesAsync();
        });

        var review = await ReviewAsync(o.Admin);
        foreach (var pm in new[] { unlinked, linked })
        {
            var row = Row(review, pm);
            Assert.Equal("Lengthen", Suggestion(row));
            Assert.Equal(0, row.GetProperty("linkedBreakdowns").GetInt32());
            Assert.Equal(["9 of 10 PMs done on time (90%).", "Suggest every 45 days instead of every month."], Reasons(row));
        }
    }

    // ---------------- Scope ----------------

    [SkippableFact]
    public async Task A_site_limited_person_sees_only_their_sites_pms()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var other = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Alex Plant", isActive = true })));
        var template = await TemplateAsync(o.Tenant);
        var here = await PmAsync(o.Tenant, o.Site, template, "PM-S1", asset: await AssetAsync(o.Tenant, o.Site, "PUMP-01"));
        var there = await PmAsync(o.Tenant, other, template, "PM-S2", asset: await AssetAsync(o.Tenant, other, "PUMP-02"));

        var planner = await UserAsync(fx, o.Admin, "Maintenance Manager", [other]);
        var seen = await ReviewAsync(planner.Client);
        Assert.Equal([there], seen.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("scheduleId").GetGuid()));
        Assert.Equal("Alex Plant", Row(seen, there).GetProperty("siteName").GetString());
        Assert.Equal(1, seen.GetProperty("counts").GetProperty("tooNew").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await ApplyAsync(planner.Client, here, 2, "Month", null)).StatusCode);

        var bySite = await ReviewAsync(o.Admin, $"suggestion=all&siteId={o.Site}");
        Assert.Equal([here], bySite.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("scheduleId").GetGuid()));
        Assert.Equal(2, (await ReviewAsync(o.Admin)).GetProperty("total").GetInt32());
    }

    [SkippableFact]
    public async Task Meter_and_inactive_pms_are_left_out()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var template = await TemplateAsync(o.Tenant);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var kept = await PmAsync(o.Tenant, o.Site, template, "PM-OK", asset: pump);
        var meter = await PmAsync(o.Tenant, o.Site, template, "PM-MT", asset: pump, type: PmScheduleType.Meter);
        var inactive = await PmAsync(o.Tenant, o.Site, template, "PM-IN", asset: pump, active: false);
        var monthly = await PmAsync(o.Tenant, o.Site, template, "PM-DM", asset: pump, type: PmScheduleType.DateOfMonth);
        foreach (var pm in new[] { kept, meter, inactive, monthly }) await VisitsAsync(o.Tenant, o.Site, pm, pump, Many(onTime: 10));

        var review = await ReviewAsync(o.Admin);
        Assert.Equal([kept], review.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("scheduleId").GetGuid()));
        var counts = review.GetProperty("counts");
        Assert.Equal(1, new[] { "getDone", "shorten", "lengthen", "none", "tooNew" }.Sum(k => counts.GetProperty(k).GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, (await o.Admin.GetAsync("/api/pm-review?suggestion=sooner")).StatusCode);
    }

    // ---------------- Apply ----------------

    [SkippableFact]
    public async Task Apply_changes_only_the_interval_and_keeps_the_next_due_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var pm = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-AP", asset: pump);
        var before = await IntervalAsync(o.Tenant, pm);
        var rowVersion = Row(await ReviewAsync(o.Admin), pm).GetProperty("rowVersion").GetString();

        Assert.Equal(pm, Id(await Ok(await ApplyAsync(o.Admin, pm, 15, "Day", rowVersion))));
        var after = await IntervalAsync(o.Tenant, pm);
        Assert.Equal((15, FrequencyUnit.Day), (after.Frequency, after.Unit));
        Assert.Equal(before.Next, after.Next);
        Assert.Equal(before.Name, after.Name);

        var history = (await Ok(await o.Admin.GetAsync($"/api/audit?entityType=PmSchedule&entityId={pm}"))).EnumerateArray().ToList();
        Assert.Contains(history, h => h.GetProperty("action").GetString() == "Updated" && (h.GetProperty("changes").GetString() ?? "").Contains("Frequency"));
    }

    [SkippableFact]
    public async Task Apply_with_a_stale_row_version_answers_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var pm = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-ST", asset: pump);
        var rowVersion = Row(await ReviewAsync(o.Admin), pm).GetProperty("rowVersion").GetString();
        await InTenantAsync(o.Tenant, async db =>
        {
            var s = await db.PmSchedules.SingleAsync(x => x.Id == pm);
            s.Name = "Renamed meanwhile";
            return await db.SaveChangesAsync();
        });

        var r = await ApplyAsync(o.Admin, pm, 15, "Day", rowVersion);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains(Stale, await r.Content.ReadAsStringAsync());
        var after = await IntervalAsync(o.Tenant, pm);
        Assert.Equal((1, FrequencyUnit.Month), (after.Frequency, after.Unit));
    }

    [SkippableFact]
    public async Task Apply_refuses_an_interval_above_1000()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var pm = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-BG", asset: pump);
        var rowVersion = Row(await ReviewAsync(o.Admin), pm).GetProperty("rowVersion").GetString();

        Assert.Contains("Frequency must be between 1 and 1000.", await Bad(await ApplyAsync(o.Admin, pm, 1001, "Day", rowVersion)));
        Assert.Contains("The interval must be at least 1.", await Bad(await ApplyAsync(o.Admin, pm, 0, "Day", rowVersion)));
        var after = await IntervalAsync(o.Tenant, pm);
        Assert.Equal((1, FrequencyUnit.Month), (after.Frequency, after.Unit));

        var meter = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-MR", asset: pump, type: PmScheduleType.Meter);
        Assert.Contains("Only fixed-interval PMs can be changed here.", await Bad(await ApplyAsync(o.Admin, meter, 2, "Month", null)));
        Assert.Equal(HttpStatusCode.NotFound, (await ApplyAsync(o.Admin, Guid.NewGuid(), 2, "Month", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Apply_refuses_an_interval_the_spread_cannot_take()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = new List<Guid>();
        for (var n = 1; n <= 5; n++) pumps.Add(await AssetAsync(o.Tenant, o.Site, $"PUMP-0{n}"));
        var pm = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-SA", round: pumps, unit: FrequencyUnit.Week, spreadParts: 5);
        var rowVersion = Row(await ReviewAsync(o.Admin), pm).GetProperty("rowVersion").GetString();

        Assert.Contains("Spread over at most 4 parts: one a day.", await Bad(await ApplyAsync(o.Admin, pm, 4, "Day", rowVersion)));
        var after = await IntervalAsync(o.Tenant, pm);
        Assert.Equal((1, FrequencyUnit.Week), (after.Frequency, after.Unit));

        await Ok(await ApplyAsync(o.Admin, pm, 5, "Day", rowVersion)); // one day for each of the 5 parts
        after = await IntervalAsync(o.Tenant, pm);
        Assert.Equal((5, FrequencyUnit.Day), (after.Frequency, after.Unit));
    }

    [SkippableFact]
    public async Task Apply_needs_pm_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pump = await AssetAsync(o.Tenant, o.Site, "PUMP-01");
        var pm = await PmAsync(o.Tenant, o.Site, await TemplateAsync(o.Tenant), "PM-PM", asset: pump);

        var tech = await UserAsync(fx, o.Admin, "Technician");
        var rowVersion = Row(await ReviewAsync(tech.Client), pm).GetProperty("rowVersion").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(tech.Client, pm, 15, "Day", rowVersion)).StatusCode);
        var after = await IntervalAsync(o.Tenant, pm);
        Assert.Equal((1, FrequencyUnit.Month), (after.Frequency, after.Unit));

        var planner = await UserAsync(fx, o.Admin, "Maintenance Manager");
        await Ok(await ApplyAsync(planner.Client, pm, 15, "Day", rowVersion));
    }
}
