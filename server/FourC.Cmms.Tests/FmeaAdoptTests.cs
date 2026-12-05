using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.39.0 Task 4: "Make template and PMs": a failure mode's task becomes a work template (new or existing) and PMs for the ticked assets, all or nothing.</summary>
public class FmeaAdoptTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Dash = " – ";
    private const string AssetsRefused = "Some ticked assets can't be used: they are not in this category or not on your sites.";

    // ---------------- Seeding and calls ----------------

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }

    private Task<Guid> CategoryAsync(Guid tenant, string name = "Pumps") => InTenantAsync(tenant, async db =>
    {
        var c = new AssetCategory { TenantId = tenant, Code = $"FA{Guid.NewGuid():N}"[..10], Name = name };
        db.AssetCategories.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    });

    private static async Task<Guid> SiteAsync(HttpClient admin, string code, string name) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/sites", new { code, name, isActive = true })));

    private Task<Guid> TradeAsync(Guid tenant, string code = "MECH") => InTenantAsync(tenant, db => db.Trades.Where(t => t.Code == code).Select(t => t.Id).SingleAsync());

    /// <summary>A failure mode with one task; answers the mode and the task.</summary>
    private Task<(Guid Mode, Guid Task)> ModeAsync(Guid tenant, Guid category, string name = "Bearing seizure", string description = "Check bearing noise",
        FmeaStrategy strategy = FmeaStrategy.Inspect, int? frequency = 1, FrequencyUnit? unit = FrequencyUnit.Month, Guid? tradeId = null, decimal? hours = null,
        List<FmeaStep>? steps = null) => InTenantAsync(tenant, async db =>
    {
        var m = new FailureMode { TenantId = tenant, AssetCategoryId = category, Name = name, Severity = 8, Occurrence = 5, Detection = 5, Source = FailureModeSource.Manual };
        var t = new FailureModeTask
        {
            FailureModeId = m.Id, Sequence = 1, Description = description, Strategy = strategy, Frequency = frequency, Unit = unit, TradeId = tradeId, EstimatedHours = hours,
            StepsJson = FmeaSteps.Write(steps ?? [new FmeaStep("Listen", null, StepType.Check, null)]),
        };
        m.Tasks.Add(t);
        db.FailureModes.Add(m);
        await db.SaveChangesAsync();
        return (m.Id, t.Id);
    });

    /// <summary>Assets of a category at a site, numbered <c>{prefix}-001</c>…; saved in reverse order so nothing relies on the order they were made in.</summary>
    private Task<List<Guid>> AssetsAsync(Guid tenant, Guid site, Guid? category, string prefix, int count, Guid? location = null, Action<Asset>? more = null,
        int width = 3) => InTenantAsync(tenant, async db =>
    {
        var assets = Enumerable.Range(1, count).Select(n =>
        {
            var number = $"{prefix}-{n.ToString().PadLeft(width, '0')}";
            var a = new Asset { TenantId = tenant, AssetNumber = number, Name = $"Pump {number}", SiteId = site, CategoryId = category, LocationId = location, Status = AssetStatus.Active };
            more?.Invoke(a);
            return a;
        }).ToList();
        db.Assets.AddRange(Enumerable.Reverse(assets));
        await db.SaveChangesAsync();
        return assets.Select(a => a.Id).ToList();
    });

    private static Task<HttpResponseMessage> AdoptAsync(HttpClient c, Guid mode, Guid task, object body) =>
        c.PostAsJsonAsync($"/api/failure-modes/{mode}/tasks/{task}/adopt", body);

    /// <summary>Every validation message of a 400 answer, as text (the body escapes apostrophes, so messages are read, not searched).</summary>
    private static async Task<List<string>> ErrorsAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True((int)r.StatusCode == 400, $"expected 400, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("errors").EnumerateObject().SelectMany(p => p.Value.EnumerateArray().Select(m => m.GetString()!)).ToList();
    }

    private Task<List<PmSchedule>> SchedulesAsync(Guid tenant) => DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().Include(s => s.Assets)
        .Where(s => s.TenantId == tenant).ToListAsync());

    private Task<List<PmTask>> TemplatesAsync(Guid tenant) => DbAsync(fx, db => db.PmTasks.IgnoreQueryFilters().AsNoTracking().Include(t => t.Steps)
        .Where(t => t.TenantId == tenant).ToListAsync());

    private Task<Guid?> LinkAsync(Guid task) => DbAsync(fx, db => db.FailureModeTasks.Where(t => t.Id == task).Select(t => t.PmTaskId).SingleAsync());

    private Task<Dictionary<Guid, string>> NumbersAsync(Guid tenant) =>
        DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == tenant).ToDictionaryAsync(a => a.Id, a => a.AssetNumber));

    private static async Task<HttpClient> PersonWithAsync(ApiFixture fx, HttpClient admin, string role, params string[] permissions)
    {
        await Ok(await admin.PostAsJsonAsync("/api/roles", new { name = role, description = "", permissions }));
        return (await UserAsync(fx, admin, role)).Client;
    }

    // ---------------- Templates and PMs ----------------

    [SkippableFact]
    public async Task Adopt_makes_a_template_and_one_pm_per_asset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var trade = await TradeAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category, tradeId: trade, hours: 1.5m, steps:
        [
            new FmeaStep("Listen for noise", null, StepType.Check, null),
            new FmeaStep("Measure vibration", "قياس الاهتزاز", StepType.Number, "mm/s"),
        ]);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 3, o.Location);

        var answer = await Ok(await AdoptAsync(o.Admin, mode, task, new { code = "PUMP-11", name = "Bearing noise check", assetIds = assets }));

        var templates = await TemplatesAsync(o.Tenant);
        var template = Assert.Single(templates);
        Assert.Equal(template.Id, answer.GetProperty("template").GetProperty("id").GetGuid());
        Assert.Equal("PUMP-11", answer.GetProperty("template").GetProperty("code").GetString());
        Assert.Equal("PUMP-11", template.Code);
        Assert.Equal("Bearing noise check", template.Name);
        Assert.Equal("Inspect: Check bearing noise (failure mode: Bearing seizure)", template.Description);
        Assert.Equal(WorkType.Preventive, template.WorkType);
        Assert.Equal(trade, template.TradeId);
        Assert.Equal(1.5m, template.EstimatedHours);
        var steps = template.Steps.OrderBy(s => s.Sequence).ToList();
        Assert.Equal(["Listen for noise", "Measure vibration"], steps.Select(s => s.Description).ToList());
        Assert.Equal([StepType.Check, StepType.Number], steps.Select(s => s.Type).ToList());
        Assert.Equal("mm/s", steps[1].Unit);
        Assert.Equal("قياس الاهتزاز", steps[1].DescriptionAr);

        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, await InTenantAsync(o.Tenant, db => OrganizationTime.ZoneOfAsync(db, default)));
        var numbers = await NumbersAsync(o.Tenant);
        var schedules = await SchedulesAsync(o.Tenant);
        Assert.Equal(3, schedules.Count);
        Assert.Equal(assets.Order().ToList(), schedules.Select(s => s.AssetId!.Value).Order().ToList());
        foreach (var s in schedules)
        {
            Assert.Equal($"Bearing noise check{Dash}{numbers[s.AssetId!.Value]}", s.Name);
            Assert.Equal(PmScheduleType.FixedInterval, s.Type);
            Assert.Equal(PmBasis.Scheduled, s.Basis);
            Assert.Equal(1, s.Frequency);
            Assert.Equal(FrequencyUnit.Month, s.Unit);
            Assert.Equal(7, s.LeadDays);
            Assert.Equal(1, s.WorkPeriodDays);
            Assert.False(s.WholeMonth);
            Assert.Equal(today, s.StartDate);
            Assert.Equal(WorkPriority.Medium, s.Priority);
            Assert.Equal(template.Id, s.PmTaskId);
            Assert.Equal(trade, s.TradeId);
            Assert.Equal(o.Site, s.SiteId);
            Assert.Equal(o.Location, s.LocationId);
            Assert.Empty(s.Assets);
            Assert.StartsWith("PM-", s.Code);
        }
        Assert.Equal(3, schedules.Select(s => s.Code).Distinct().Count());
        Assert.Equal(schedules.Select(s => (s.Id, s.Code)).Order().ToList(),
            answer.GetProperty("schedules").EnumerateArray().Select(s => (s.GetProperty("id").GetGuid(), s.GetProperty("code").GetString()!)).Order().ToList());
        Assert.Equal(template.Id, await LinkAsync(task));
    }

    [SkippableFact]
    public async Task Round_per_site_splits_at_100_assets()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var siteA = await SiteAsync(o.Admin, "SA", "Site A");
        var siteB = await SiteAsync(o.Admin, "SB", "Site B");
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var onA = await AssetsAsync(o.Tenant, siteA, category, "A", 205);
        var onB = await AssetsAsync(o.Tenant, siteB, category, "B", 2);

        var answer = await Ok(await AdoptAsync(o.Admin, mode, task, new { code = "RND-1", name = "Bearing round", assetIds = onB.Concat(onA).ToList(), style = "RoundPerSite" }));

        Assert.Equal(4, answer.GetProperty("schedules").GetArrayLength());
        var numbers = await NumbersAsync(o.Tenant);
        var schedules = (await SchedulesAsync(o.Tenant)).OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
        Assert.Equal([$"Bearing round{Dash}Site A (1 of 3)", $"Bearing round{Dash}Site A (2 of 3)", $"Bearing round{Dash}Site A (3 of 3)", $"Bearing round{Dash}Site B"],
            schedules.Select(s => s.Name).ToList());
        Assert.Equal([100, 100, 5, 2], schedules.Select(s => s.Assets.Count).ToList());
        Assert.Equal([siteA, siteA, siteA, siteB], schedules.Select(s => s.SiteId).ToList());
        var listed = schedules.Select(s => s.Assets.OrderBy(a => a.Sequence).Select(a => numbers[a.AssetId]).ToList()).ToList();
        var aNumbers = Enumerable.Range(1, 205).Select(n => $"A-{n:000}").ToList();
        Assert.Equal(aNumbers.Take(100).ToList(), listed[0]);
        Assert.Equal(aNumbers.Skip(100).Take(100).ToList(), listed[1]);
        Assert.Equal(aNumbers.Skip(200).ToList(), listed[2]);
        Assert.Equal(["B-001", "B-002"], listed[3]);
        Assert.All(schedules, s =>
        {
            Assert.Null(s.AssetId);
            Assert.Null(s.LocationId);
            Assert.Equal(MultiAssetMode.Round, s.MultiAssetMode);
            Assert.Equal(PmScheduleType.FixedInterval, s.Type);
        });
    }

    [SkippableFact]
    public async Task An_existing_template_is_reused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var trade = await TradeAsync(o.Tenant, "ELEC");
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 2);
        var existing = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/pm-tasks", new { code = "EX1", name = "Existing check", tradeId = trade, steps = new[] { "Look" } })));

        var answer = await Ok(await AdoptAsync(o.Admin, mode, task, new { existingTemplateId = existing, code = "IGNORED", name = "Ignored", assetIds = assets }));

        Assert.Equal(existing, answer.GetProperty("template").GetProperty("id").GetGuid());
        Assert.Equal("EX1", answer.GetProperty("template").GetProperty("code").GetString());
        Assert.Equal(["EX1"], (await TemplatesAsync(o.Tenant)).Select(t => t.Code).ToList());
        var numbers = await NumbersAsync(o.Tenant);
        var schedules = await SchedulesAsync(o.Tenant);
        Assert.Equal(2, schedules.Count);
        Assert.All(schedules, s =>
        {
            Assert.Equal(existing, s.PmTaskId);
            Assert.Equal(trade, s.TradeId);
            Assert.Equal($"Existing check{Dash}{numbers[s.AssetId!.Value]}", s.Name);
        });
        Assert.Equal(existing, await LinkAsync(task));
    }

    [SkippableFact]
    public async Task A_deleted_template_cannot_be_reused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 1);
        var gone = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/pm-tasks", new { code = "OLD", name = "Old check", steps = new[] { "Look" } })));
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/pm-tasks/{gone}")).StatusCode);

        Assert.Contains("This work template was deleted.", await ErrorsAsync(await AdoptAsync(o.Admin, mode, task, new { existingTemplateId = gone, assetIds = assets })));
        // An id that was never a template (or is another organization's) answers the same.
        Assert.Contains("This work template was deleted.", await ErrorsAsync(await AdoptAsync(o.Admin, mode, task, new { existingTemplateId = Guid.NewGuid(), assetIds = assets })));
        Assert.Empty(await SchedulesAsync(o.Tenant));
        Assert.Null(await LinkAsync(task));
    }

    [SkippableFact]
    public async Task Run_to_failure_makes_a_template_but_no_pms()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category, description: "Run the seal to failure", strategy: FmeaStrategy.RunToFailure, frequency: null, unit: null);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 2);

        Assert.Contains("There is no PM for run to failure or redesign; make the template only.",
            await ErrorsAsync(await AdoptAsync(o.Admin, mode, task, new { code = "RTF-2", name = "Seal replacement", assetIds = assets, frequency = 1, unit = "Month" })));
        Assert.Empty(await TemplatesAsync(o.Tenant));

        var answer = await Ok(await AdoptAsync(o.Admin, mode, task, new { code = "RTF-1", name = "Seal replacement" }));
        Assert.Equal(0, answer.GetProperty("schedules").GetArrayLength());
        var template = Assert.Single(await TemplatesAsync(o.Tenant));
        Assert.Equal("Run to failure: Run the seal to failure (failure mode: Bearing seizure)", template.Description);
        Assert.Empty(await SchedulesAsync(o.Tenant));
        Assert.Equal(template.Id, await LinkAsync(task));
    }

    [SkippableFact]
    public async Task A_task_without_an_interval_needs_one_for_pms()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category, frequency: null, unit: null);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 1);

        Assert.Contains("Choose an interval for the PMs.", await ErrorsAsync(await AdoptAsync(o.Admin, mode, task, new { code = "INT-1", name = "Check", assetIds = assets })));
        Assert.Empty(await TemplatesAsync(o.Tenant));

        // The screen's interval wins over the task's.
        await Ok(await AdoptAsync(o.Admin, mode, task, new { code = "INT-1", name = "Check", assetIds = assets, frequency = 2, unit = "Week", leadDays = 3 }));
        var s = Assert.Single(await SchedulesAsync(o.Tenant));
        Assert.Equal((2, FrequencyUnit.Week, 3), (s.Frequency, s.Unit, s.LeadDays));
    }

    [SkippableFact]
    public async Task An_invalid_row_refuses_the_whole_adopt()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 2);
        await Ok(await o.Admin.PostAsJsonAsync("/api/pm-tasks", new { code = "TAKEN", name = "Someone else's", steps = new[] { "Look" } }));

        Assert.Contains("Another task uses this number.", await ErrorsAsync(await AdoptAsync(o.Admin, mode, task, new { code = "TAKEN", name = "Mine", assetIds = assets })));
        Assert.Single(await TemplatesAsync(o.Tenant));
        Assert.Empty(await SchedulesAsync(o.Tenant));
        Assert.Null(await LinkAsync(task));
    }

    [SkippableFact]
    public async Task A_refused_schedule_leaves_no_template()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 2);

        // The template is fine; the schedule check (lead time 0-90 days) refuses after the template was saved in the transaction.
        Assert.Contains("Lead time must be between 0 and 90 days.",
            await ErrorsAsync(await AdoptAsync(o.Admin, mode, task, new { code = "LEAD-1", name = "Check", assetIds = assets, leadDays = 100 })));
        Assert.Empty(await TemplatesAsync(o.Tenant));
        Assert.Empty(await SchedulesAsync(o.Tenant));
        Assert.Null(await LinkAsync(task));

        // The same request with a good lead time goes through: nothing of the refused one is left in the way.
        var answer = await Ok(await AdoptAsync(o.Admin, mode, task, new { code = "LEAD-1", name = "Check", assetIds = assets, leadDays = 10 }));
        Assert.Equal(2, answer.GetProperty("schedules").GetArrayLength());
    }

    [SkippableFact]
    public async Task Pm_names_stay_within_300_characters()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "LONG-ASSET-NUMBER-" + new string('X', 60), 1);
        var number = (await NumbersAsync(o.Tenant))[assets[0]];
        var name = new string('N', 295);

        await Ok(await AdoptAsync(o.Admin, mode, task, new { code = "LONG-1", name, assetIds = assets }));

        var s = Assert.Single(await SchedulesAsync(o.Tenant));
        Assert.True(s.Name.Length <= 300, $"{s.Name.Length} characters");
        Assert.EndsWith($"{Dash}{number}", s.Name);
        Assert.StartsWith("NNNN", s.Name);
        Assert.Equal(name, Assert.Single(await TemplatesAsync(o.Tenant)).Name);
    }

    [SkippableFact]
    public async Task Per_asset_pms_copy_only_when_stopped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var stopped = await AssetsAsync(o.Tenant, o.Site, category, "S", 1, more: a => a.OnlyWhenStopped = true);
        var running = await AssetsAsync(o.Tenant, o.Site, category, "R", 1);

        await Ok(await AdoptAsync(o.Admin, mode, task, new { code = "STOP-1", name = "Check", assetIds = stopped.Concat(running).ToList() }));

        var schedules = await SchedulesAsync(o.Tenant);
        Assert.True(schedules.Single(s => s.AssetId == stopped[0]).OnlyWhenStopped);
        Assert.False(schedules.Single(s => s.AssetId == running[0]).OnlyWhenStopped);
    }

    [SkippableFact]
    public async Task More_than_500_pms_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 501);

        Assert.Contains("One step can make at most 500 PMs.", await ErrorsAsync(await AdoptAsync(o.Admin, mode, task, new { code = "MANY-1", name = "Check", assetIds = assets })));
        Assert.Empty(await TemplatesAsync(o.Tenant));
        Assert.Empty(await SchedulesAsync(o.Tenant));

        // The limit counts PMs, not assets: the same 501 assets make 6 rounds.
        var answer = await Ok(await AdoptAsync(o.Admin, mode, task, new { code = "MANY-1", name = "Check", assetIds = assets, style = "RoundPerSite" }));
        Assert.Equal(6, answer.GetProperty("schedules").GetArrayLength());
    }

    // ---------------- Sites and permissions ----------------

    [SkippableFact]
    public async Task Adopt_refuses_an_asset_on_a_site_the_person_cannot_see()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var siteA = await SiteAsync(o.Admin, "SA", "Site A");
        var siteB = await SiteAsync(o.Admin, "SB", "Site B");
        var category = await CategoryAsync(o.Tenant);
        var other = await CategoryAsync(o.Tenant, "Fans");
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var onA = await AssetsAsync(o.Tenant, siteA, category, "A", 1);
        var onB = await AssetsAsync(o.Tenant, siteB, category, "B", 1);
        var fan = await AssetsAsync(o.Tenant, siteA, other, "F", 1);
        var manager = await UserAsync(fx, o.Admin, "Maintenance Manager", [siteA]);

        Assert.Contains(AssetsRefused, await ErrorsAsync(await AdoptAsync(manager.Client, mode, task, new { code = "SITE-1", name = "Check", assetIds = onA.Concat(onB).ToList() })));
        // An asset of another category is refused the same way, and so are a disposed asset and a spare unit of the category.
        Assert.Contains(AssetsRefused, await ErrorsAsync(await AdoptAsync(manager.Client, mode, task, new { code = "SITE-1", name = "Check", assetIds = onA.Concat(fan).ToList() })));
        var disposed = await AssetsAsync(o.Tenant, siteA, category, "D", 1, more: a => a.Status = AssetStatus.Disposed);
        Assert.Contains(AssetsRefused, await ErrorsAsync(await AdoptAsync(o.Admin, mode, task, new { code = "SITE-1", name = "Check", assetIds = onA.Concat(disposed).ToList() })));
        Assert.Empty(await TemplatesAsync(o.Tenant));
        Assert.Empty(await SchedulesAsync(o.Tenant));
        Assert.Null(await LinkAsync(task));

        // Their own site's asset is fine.
        var answer = await Ok(await AdoptAsync(manager.Client, mode, task, new { code = "SITE-1", name = "Check", assetIds = onA }));
        Assert.Equal(siteA, Assert.Single(await SchedulesAsync(o.Tenant)).SiteId);
        Assert.Equal(1, answer.GetProperty("schedules").GetArrayLength());
    }

    [SkippableFact]
    public async Task Adopt_assets_list_shows_only_the_persons_sites()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var siteA = await SiteAsync(o.Admin, "SA", "Site A");
        var siteB = await SiteAsync(o.Admin, "SB", "Site B");
        var category = await CategoryAsync(o.Tenant);
        var other = await CategoryAsync(o.Tenant, "Fans");
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var onA = await AssetsAsync(o.Tenant, siteA, category, "A", 2);
        var onB = await AssetsAsync(o.Tenant, siteB, category, "B", 1);
        await AssetsAsync(o.Tenant, siteA, other, "F", 1);
        await AssetsAsync(o.Tenant, siteA, category, "D", 1, more: a => a.Status = AssetStatus.Disposed);
        var part = await InTenantAsync(o.Tenant, async db =>
        {
            var p = new FourC.Cmms.Core.Inventory.Part { TenantId = o.Tenant, PartNumber = $"SP{Guid.NewGuid():N}"[..10], Name = "Spare pump", UnitOfMeasure = "ea" };
            db.Parts.Add(p);
            await db.SaveChangesAsync();
            return p.Id;
        });
        await AssetsAsync(o.Tenant, siteA, category, "U", 1, more: a => a.PartId = part); // a spare unit on the shelf
        var manager = await UserAsync(fx, o.Admin, "Maintenance Manager", [siteA]);

        var seen = (await Ok(await manager.Client.GetAsync($"/api/failure-modes/{mode}/tasks/{task}/adopt-assets"))).EnumerateArray().ToList();
        var site = Assert.Single(seen);
        Assert.Equal(siteA, site.GetProperty("siteId").GetGuid());
        Assert.Equal("Site A", site.GetProperty("siteName").GetString());
        Assert.Equal(["A-001", "A-002"], site.GetProperty("assets").EnumerateArray().Select(a => a.GetProperty("assetNumber").GetString()).ToList());
        Assert.Equal(onA, site.GetProperty("assets").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToList());
        Assert.Equal("Pump A-001", site.GetProperty("assets")[0].GetProperty("name").GetString());

        var all = (await Ok(await o.Admin.GetAsync($"/api/failure-modes/{mode}/tasks/{task}/adopt-assets"))).EnumerateArray().ToList();
        Assert.Equal(["Site A", "Site B"], all.Select(s => s.GetProperty("siteName").GetString()).ToList());
        Assert.Equal(onB, all[1].GetProperty("assets").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToList());
    }

    [SkippableFact]
    public async Task A_missing_or_deleted_mode_or_task_answers_404()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var (otherMode, otherTask) = await ModeAsync(o.Tenant, category, "Seal leak");
        var body = new { code = "NF-1", name = "Check" };

        Assert.Equal(HttpStatusCode.NotFound, (await AdoptAsync(o.Admin, Guid.NewGuid(), task, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AdoptAsync(o.Admin, mode, Guid.NewGuid(), body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AdoptAsync(o.Admin, mode, otherTask, body)).StatusCode); // a task of another mode
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.GetAsync($"/api/failure-modes/{mode}/tasks/{otherTask}/adopt-assets")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/failure-modes/{otherMode}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AdoptAsync(o.Admin, otherMode, otherTask, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.GetAsync($"/api/failure-modes/{otherMode}/tasks/{otherTask}/adopt-assets")).StatusCode);
        Assert.Empty(await TemplatesAsync(o.Tenant));

        // Another organization's mode and task are not found either.
        var stranger = await OrgAsync(fx, emailOn: false);
        Assert.Equal(HttpStatusCode.NotFound, (await AdoptAsync(stranger.Admin, mode, task, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Admin.GetAsync($"/api/failure-modes/{mode}/tasks/{task}/adopt-assets")).StatusCode);
    }

    [SkippableFact]
    public async Task Adopt_needs_fmea_manage_and_pm_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await ModeAsync(o.Tenant, category);
        var assets = await AssetsAsync(o.Tenant, o.Site, category, "P", 1);
        var fmeaOnly = await PersonWithAsync(fx, o.Admin, "FMEA only", "fmea.manage", "assets.view", "pm.view");
        var pmOnly = await PersonWithAsync(fx, o.Admin, "PM only", "pm.manage", "pm.view", "assets.view");
        var body = new { code = "PERM-1", name = "Check", assetIds = assets };

        Assert.Equal(HttpStatusCode.Forbidden, (await AdoptAsync(fmeaOnly, mode, task, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AdoptAsync(pmOnly, mode, task, body)).StatusCode);
        Assert.Empty(await TemplatesAsync(o.Tenant));
        // The asset list is for whoever edits failure modes.
        Assert.Equal(HttpStatusCode.OK, (await fmeaOnly.GetAsync($"/api/failure-modes/{mode}/tasks/{task}/adopt-assets")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pmOnly.GetAsync($"/api/failure-modes/{mode}/tasks/{task}/adopt-assets")).StatusCode);

        var both = await PersonWithAsync(fx, o.Admin, "FMEA and PM", "fmea.manage", "pm.manage", "assets.view", "pm.view");
        Assert.Equal(HttpStatusCode.OK, (await AdoptAsync(both, mode, task, body)).StatusCode);
    }
}
