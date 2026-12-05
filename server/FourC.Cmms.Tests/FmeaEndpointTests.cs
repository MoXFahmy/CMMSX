using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.39.0 Task 3: the failure mode endpoints, the 12-month breakdown history, the cause-code links and the translate list.</summary>
public class FmeaEndpointTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static DateTimeOffset DaysAgo(int days) => DateTimeOffset.UtcNow.AddDays(-days);

    // ---------------- Seeding and calls ----------------

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }

    private Task<Guid> CategoryAsync(Guid tenant, string name = "Pumps") => InTenantAsync(tenant, async db =>
    {
        var c = new AssetCategory { TenantId = tenant, Code = $"FE{Guid.NewGuid():N}"[..10], Name = name };
        db.AssetCategories.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    });

    private Task<Guid> CodeAsync(Guid tenant, string code, string name, bool active = true, bool catchAll = false) => InTenantAsync(tenant, async db =>
    {
        var c = new FailureCode { TenantId = tenant, Code = code, Name = name, IsActive = active, IsCatchAll = catchAll };
        db.FailureCodes.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    });

    private Task<List<Guid>> CodesAsync(Guid tenant, int count) => InTenantAsync(tenant, async db =>
    {
        var codes = Enumerable.Range(0, count).Select(n => new FailureCode { TenantId = tenant, Code = $"C{n:000}", Name = $"Cause {n}" }).ToList();
        db.FailureCodes.AddRange(codes);
        await db.SaveChangesAsync();
        return codes.Select(c => c.Id).ToList();
    });

    private Task<Guid> ModeAsync(Guid tenant, Guid category, string name, byte s, byte o, byte d, bool active = true, IEnumerable<Guid>? codes = null,
        Action<FailureMode>? more = null) => InTenantAsync(tenant, async db =>
    {
        var m = new FailureMode { TenantId = tenant, AssetCategoryId = category, Name = name, Severity = s, Occurrence = o, Detection = d, IsActive = active, Source = FailureModeSource.Manual };
        foreach (var code in codes ?? []) m.Codes.Add(new FailureModeCode { TenantId = tenant, FailureCodeId = code });
        more?.Invoke(m);
        db.FailureModes.Add(m);
        await db.SaveChangesAsync();
        return m.Id;
    });

    private Task<Guid> AssetAsync(Guid tenant, Guid site, Guid? category, string number, AssetStatus status = AssetStatus.Active, Guid? part = null) => InTenantAsync(tenant, async db =>
    {
        var a = new Asset { TenantId = tenant, AssetNumber = number, Name = number, SiteId = site, CategoryId = category, Status = status, PartId = part };
        db.Assets.Add(a);
        await db.SaveChangesAsync();
        return a.Id;
    });

    private Task<Guid> SparePartAsync(Guid tenant) => InTenantAsync(tenant, async db =>
    {
        var p = new FourC.Cmms.Core.Inventory.Part { TenantId = tenant, PartNumber = $"SP{Guid.NewGuid():N}"[..10], Name = "Spare motor", UnitOfMeasure = "ea" };
        db.Parts.Add(p);
        await db.SaveChangesAsync();
        return p.Id;
    });

    private Task BreakdownAsync(Guid tenant, Guid site, Guid? asset, Guid? code, int daysAgo = 30, WorkOrderStatus status = WorkOrderStatus.Completed,
        WorkType type = WorkType.Breakdown, bool wasDown = false) => InTenantAsync(tenant, async db =>
    {
        db.WorkOrders.Add(new WorkOrder
        {
            TenantId = tenant, Number = $"WO-{Guid.NewGuid():N}"[..14], Title = "Pump stopped", SiteId = site, AssetId = asset, FailureCodeId = code, Type = type, Status = status,
            AssetWasDown = wasDown, CreatedAt = DaysAgo(daysAgo),
        });
        return await db.SaveChangesAsync();
    });

    private static object Task_(string description, string strategy = "Inspect", int? frequency = null, string? unit = null, object[]? steps = null, Guid? id = null,
        string? descriptionAr = null) => new { id, description, descriptionAr, strategy, frequency, unit, steps = steps ?? [] };

    private static object Input(Guid category, string name = "Bearing seizes", int s = 9, int o = 7, int d = 4, Guid[]? codes = null, object[]? tasks = null,
        string? rowVersion = null, bool isActive = true, string? nameAr = null, string? effect = null, string? causes = null, string? controls = null) =>
        new { assetCategoryId = category, name, nameAr, effect, causes, controls, severity = s, occurrence = o, detection = d, isActive, failureCodeIds = codes, tasks, rowVersion };

    private static async Task<JsonElement> GetModeAsync(HttpClient c, Guid id) => await Ok(await c.GetAsync($"/api/failure-modes/{id}"));

    /// <summary>Every validation message of a 400 answer, as text (the body escapes apostrophes, so messages are read, not searched).</summary>
    private static async Task<List<string>> ErrorsAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True((int)r.StatusCode == 400, $"expected 400, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("errors").EnumerateObject().SelectMany(p => p.Value.EnumerateArray().Select(m => m.GetString()!)).ToList();
    }

    private static async Task<Guid> TemplateAsync(HttpClient c, string code) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/pm-tasks", new { code, name = $"Template {code}", steps = new[] { "Look" } })));

    // ---------------- Create and read ----------------

    [SkippableFact]
    public async Task Create_and_read_a_failure_mode()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var c1 = await CodeAsync(o.Tenant, "BRG", "Bearing wear");
        var c2 = await CodeAsync(o.Tenant, "LUB", "Lube failure");
        var created = await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, codes: [c1, c2], effect: "Pump stops", tasks:
        [
            Task_("Check the bearing", "Inspect", 1, "Month", [new { description = "Listen", descriptionAr = (string?)null, type = "Check", unit = (string?)null },
                new { description = "Measure vibration", descriptionAr = "قياس الاهتزاز", type = "Number", unit = "mm/s" }]),
            Task_("Replace the bearing", "Replace"),
        ]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = Id(await Ok(created));

        var m = await GetModeAsync(o.Admin, id);
        Assert.Equal(252, m.GetProperty("rpn").GetInt32());
        Assert.Equal("High", m.GetProperty("band").GetString());
        Assert.True(m.GetProperty("severe").GetBoolean());
        Assert.Equal("Pump stops", m.GetProperty("effect").GetString());
        Assert.Equal(1, m.GetProperty("sequence").GetInt32());
        Assert.Equal("Manual", m.GetProperty("source").GetString());
        Assert.Equal(["BRG", "LUB"], m.GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString()!).Order().ToList());
        var tasks = m.GetProperty("tasks").EnumerateArray().ToList();
        Assert.Equal(["Check the bearing", "Replace the bearing"], tasks.Select(t => t.GetProperty("description").GetString()).ToList());
        Assert.Equal([1, 2], tasks.Select(t => t.GetProperty("sequence").GetInt32()).ToList());
        Assert.Equal("Inspect", tasks[0].GetProperty("strategy").GetString());
        Assert.Equal(1, tasks[0].GetProperty("frequency").GetInt32());
        Assert.Equal("Month", tasks[0].GetProperty("unit").GetString());
        var steps = tasks[0].GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(2, steps.Count);
        Assert.Equal("Number", steps[1].GetProperty("type").GetString());
        Assert.Equal("mm/s", steps[1].GetProperty("unit").GetString());
        Assert.Equal("قياس الاهتزاز", steps[1].GetProperty("descriptionAr").GetString());
        Assert.Equal(JsonValueKind.Null, tasks[0].GetProperty("template").ValueKind);
        Assert.Equal(JsonValueKind.Null, tasks[1].GetProperty("frequency").ValueKind);

        // The next mode of the category takes the next sequence.
        var second = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, "Seal leaks", 5, 5, 5))));
        Assert.Equal(2, (await GetModeAsync(o.Admin, second)).GetProperty("sequence").GetInt32());
    }

    // ---------------- History ----------------

    [SkippableFact]
    public async Task History_suggests_occurrence_from_linked_breakdowns()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var linked = await CodeAsync(o.Tenant, "BRG", "Bearing wear");
        var other = await CodeAsync(o.Tenant, "ELC", "Electrical");
        var assets = new List<Guid>();
        for (var n = 0; n < 8; n++) assets.Add(await AssetAsync(o.Tenant, o.Site, category, $"P-{n}"));
        var disposed = await AssetAsync(o.Tenant, o.Site, category, "P-OLD", AssetStatus.Disposed);
        var spare = await AssetAsync(o.Tenant, o.Site, category, "P-SPARE", part: await SparePartAsync(o.Tenant));
        for (var n = 0; n < 9; n++) await BreakdownAsync(o.Tenant, o.Site, assets[n % 8], linked, daysAgo: 20 + n);
        await BreakdownAsync(o.Tenant, o.Site, assets[0], linked, daysAgo: 400);        // outside the 12 months
        await BreakdownAsync(o.Tenant, o.Site, assets[1], linked, daysAgo: 800);
        await BreakdownAsync(o.Tenant, o.Site, assets[2], linked, daysAgo: 10, status: WorkOrderStatus.Cancelled);
        await BreakdownAsync(o.Tenant, o.Site, assets[3], other, daysAgo: 10);          // another cause
        await BreakdownAsync(o.Tenant, o.Site, disposed, linked, daysAgo: 10);          // not a counted asset
        await BreakdownAsync(o.Tenant, o.Site, spare, linked, daysAgo: 10);
        await BreakdownAsync(o.Tenant, o.Site, assets[4], linked, daysAgo: 10, type: WorkType.Corrective); // not a breakdown
        var mode = await ModeAsync(o.Tenant, category, "Bearing seizes", 8, 5, 5, codes: [linked]);
        var bare = await ModeAsync(o.Tenant, category, "Unknown", 5, 5, 5);

        var h = (await GetModeAsync(o.Admin, mode)).GetProperty("history");
        Assert.Equal(9, h.GetProperty("breakdowns").GetInt32());
        Assert.Equal(8, h.GetProperty("countedAssets").GetInt32());
        Assert.Equal(1.125m, h.GetProperty("perAssetYear").GetDecimal());
        Assert.Equal(7, h.GetProperty("suggestedOccurrence").GetInt32());

        // The editor's line while links are being changed.
        var live = await Ok(await o.Admin.GetAsync($"/api/failure-modes/history?categoryId={category}&codeIds={linked},{other}"));
        Assert.Equal(10, live.GetProperty("breakdowns").GetInt32());
        Assert.Equal(8, live.GetProperty("countedAssets").GetInt32());
        var none = await Ok(await o.Admin.GetAsync($"/api/failure-modes/history?categoryId={category}"));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("suggestedOccurrence").ValueKind);

        var noCodes = (await GetModeAsync(o.Admin, bare)).GetProperty("history");
        Assert.Equal(JsonValueKind.Null, noCodes.GetProperty("suggestedOccurrence").ValueKind);
        Assert.Equal(8, noCodes.GetProperty("countedAssets").GetInt32());

        // The list's count per mode is the same figure.
        var rows = (await Ok(await o.Admin.GetAsync($"/api/failure-modes?categoryId={category}"))).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(9, rows.Single(r => r.GetProperty("id").GetGuid() == mode).GetProperty("breakdowns").GetInt32());
        Assert.Equal(0, rows.Single(r => r.GetProperty("id").GetGuid() == bare).GetProperty("breakdowns").GetInt32());
    }

    [SkippableFact]
    public async Task History_counts_every_site_for_a_site_limited_reader()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Alex Plant", isActive = true })));
        var category = await CategoryAsync(o.Tenant);
        var code = await CodeAsync(o.Tenant, "BRG", "Bearing wear");
        var a1 = await AssetAsync(o.Tenant, o.Site, category, "A-1");
        var a2 = await AssetAsync(o.Tenant, o.Site, category, "A-2");
        var b1 = await AssetAsync(o.Tenant, siteB, category, "B-1");
        await BreakdownAsync(o.Tenant, o.Site, a1, code);
        await BreakdownAsync(o.Tenant, o.Site, a2, code);
        await BreakdownAsync(o.Tenant, siteB, b1, code);
        await BreakdownAsync(o.Tenant, siteB, b1, code, daysAgo: 60);
        var mode = await ModeAsync(o.Tenant, category, "Bearing seizes", 8, 5, 5, codes: [code]);
        var reader = await UserAsync(fx, o.Admin, "Viewer", siteIds: [o.Site]);

        // The reader's own asset list shows only site A, yet the history is the whole organization's.
        Assert.Equal(2, (await Ok(await reader.Client.GetAsync("/api/assets?pageSize=50"))).GetProperty("total").GetInt32());
        var response = await reader.Client.GetAsync($"/api/failure-modes/{mode}");
        var text = await response.Content.ReadAsStringAsync();
        var h = (await Ok(response)).GetProperty("history");
        Assert.Equal(4, h.GetProperty("breakdowns").GetInt32());
        Assert.Equal(3, h.GetProperty("countedAssets").GetInt32());
        Assert.DoesNotContain("A-1", text);
        Assert.DoesNotContain("B-1", text);
        Assert.DoesNotContain("assetNumber", text, StringComparison.OrdinalIgnoreCase);

        var live = await Ok(await reader.Client.GetAsync($"/api/failure-modes/history?categoryId={category}&codeIds={code}"));
        Assert.Equal(4, live.GetProperty("breakdowns").GetInt32());
        Assert.Equal(3, live.GetProperty("countedAssets").GetInt32());
        var row = (await Ok(await reader.Client.GetAsync($"/api/failure-modes?categoryId={category}"))).GetProperty("rows").EnumerateArray().Single();
        Assert.Equal(4, row.GetProperty("breakdowns").GetInt32());
    }

    // ---------------- Lists ----------------

    [SkippableFact]
    public async Task List_is_sorted_by_rpn_and_filters_by_band()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant, "Fans");
        await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, "Small", 3, 5, 4)));            // 60
        await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, "Big", 9, 7, 4)));              // 252
        await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, "Middle", 5, 6, 5)));           // 150
        await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, "Retired", 10, 10, 10, isActive: false)));

        var list = await Ok(await o.Admin.GetAsync($"/api/failure-modes?categoryId={category}"));
        Assert.Equal("Fans", list.GetProperty("categoryName").GetString());
        Assert.Equal(category, list.GetProperty("categoryId").GetGuid());
        var rows = list.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal([252, 150, 60], rows.Select(r => r.GetProperty("rpn").GetInt32()).ToList());
        Assert.Equal(["High", "Medium", "Low"], rows.Select(r => r.GetProperty("band").GetString()).ToList());
        Assert.Equal([true, false, false], rows.Select(r => r.GetProperty("severe").GetBoolean()).ToList());

        var medium = (await Ok(await o.Admin.GetAsync($"/api/failure-modes?categoryId={category}&band=medium"))).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("Middle", Assert.Single(medium).GetProperty("name").GetString());

        var all = (await Ok(await o.Admin.GetAsync($"/api/failure-modes?categoryId={category}&inactive=true"))).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["Retired", "Big", "Middle", "Small"], all.Select(r => r.GetProperty("name").GetString()).ToList());
        Assert.False(all[0].GetProperty("isActive").GetBoolean());
    }

    [SkippableFact]
    public async Task Category_list_counts_modes_high_severe_and_adopted_tasks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        var fans = await CategoryAsync(o.Tenant, "Fans");
        var empty = await CategoryAsync(o.Tenant, "Zebra rigs");
        var template = await TemplateAsync(o.Admin, "FE-1");
        await ModeAsync(o.Tenant, pumps, "Seizure", 9, 7, 4, more: m =>
        {
            m.Tasks.Add(new FailureModeTask { Sequence = 1, Description = "Check", Strategy = FmeaStrategy.Inspect, PmTaskId = template });
            m.Tasks.Add(new FailureModeTask { Sequence = 2, Description = "Replace", Strategy = FmeaStrategy.Replace });
        });
        await ModeAsync(o.Tenant, pumps, "Leak", 5, 6, 5, more: m => m.Tasks.Add(new FailureModeTask { Sequence = 1, Description = "Look", Strategy = FmeaStrategy.Inspect }));
        await ModeAsync(o.Tenant, pumps, "Noise", 4, 3, 3);                                         // 36
        await ModeAsync(o.Tenant, pumps, "Retired", 10, 10, 10, active: false, more: m =>
            m.Tasks.Add(new FailureModeTask { Sequence = 1, Description = "Ignored", Strategy = FmeaStrategy.Inspect, PmTaskId = template })); // inactive: not counted
        await ModeAsync(o.Tenant, fans, "Imbalance", 4, 5, 5);                                       // 100, medium

        var rows = (await Ok(await o.Admin.GetAsync("/api/failure-modes/categories"))).EnumerateArray().ToList();
        JsonElement Row(Guid id) => rows.Single(r => r.GetProperty("id").GetGuid() == id);
        var p = Row(pumps);
        Assert.Equal("Pumps", p.GetProperty("name").GetString());
        Assert.Equal(3, p.GetProperty("modes").GetInt32());
        Assert.Equal(252, p.GetProperty("highestRpn").GetInt32());
        Assert.Equal("High", p.GetProperty("highestBand").GetString());
        Assert.Equal(1, p.GetProperty("high").GetInt32());
        Assert.Equal(1, p.GetProperty("severe").GetInt32());
        Assert.Equal(3, p.GetProperty("tasks").GetInt32());
        Assert.Equal(1, p.GetProperty("tasksAdopted").GetInt32());
        var f = Row(fans);
        Assert.Equal(("Medium", 0, 0), (f.GetProperty("highestBand").GetString(), f.GetProperty("high").GetInt32(), f.GetProperty("severe").GetInt32()));
        var e = Row(empty);
        Assert.Equal(0, e.GetProperty("modes").GetInt32());
        Assert.Equal(JsonValueKind.Null, e.GetProperty("highestRpn").ValueKind);
        Assert.Equal(JsonValueKind.Null, e.GetProperty("highestBand").ValueKind);

        // Highest RPN first, categories with no modes last (by name); sort=name is by name.
        var ids = rows.Select(r => r.GetProperty("id").GetGuid()).ToList();
        Assert.Equal([pumps, fans], ids.Take(2).ToList());
        Assert.True(rows.Skip(2).All(r => r.GetProperty("highestRpn").ValueKind == JsonValueKind.Null));
        Assert.Equal("Zebra rigs", rows[^1].GetProperty("name").GetString());
        var byName = (await Ok(await o.Admin.GetAsync("/api/failure-modes/categories?sort=name"))).EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToList();
        Assert.Equal(byName.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList(), byName);
        var searched = (await Ok(await o.Admin.GetAsync("/api/failure-modes/categories?search=zebra"))).EnumerateArray().ToList();
        Assert.Equal(empty, Assert.Single(searched).GetProperty("id").GetGuid());
    }

    // ---------------- Saving ----------------

    [SkippableFact]
    public async Task Saving_keeps_a_returned_tasks_template()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var template = await TemplateAsync(o.Admin, "FE-2");
        var mode = await ModeAsync(o.Tenant, category, "Bearing seizes", 8, 5, 5, more: m =>
        {
            m.Tasks.Add(new FailureModeTask { Sequence = 1, Description = "Check the bearing", Strategy = FmeaStrategy.Inspect, PmTaskId = template });
            m.Tasks.Add(new FailureModeTask { Sequence = 2, Description = "Replace the bearing", Strategy = FmeaStrategy.Replace });
        });
        var before = await GetModeAsync(o.Admin, mode);
        var tasks = before.GetProperty("tasks").EnumerateArray().ToList();
        var checkTask = tasks[0].GetProperty("id").GetGuid();
        var linked = tasks[0].GetProperty("template");
        Assert.Equal(template, linked.GetProperty("id").GetGuid());
        Assert.Equal("FE-2", linked.GetProperty("code").GetString());

        // The returned task keeps its row and its template; the other, not sent back, is removed; a new one is added.
        var put = await o.Admin.PutAsJsonAsync($"/api/failure-modes/{mode}", Input(category, "Bearing seizes", 8, 5, 5, rowVersion: before.GetProperty("rowVersion").GetString(),
            tasks: [Task_("Check the bearing weekly", "Inspect", 1, "Week", id: checkTask), Task_("Grease it", "Service")]));
        Assert.Equal(mode, Id(await Ok(put)));
        var kept = await InTenantAsync(o.Tenant, db => db.FailureModeTasks.AsNoTracking().Where(t => t.FailureModeId == mode).OrderBy(t => t.Sequence).ToListAsync());
        Assert.Equal(2, kept.Count);
        Assert.Equal(checkTask, kept[0].Id);
        Assert.Equal(template, kept[0].PmTaskId);
        Assert.Equal("Check the bearing weekly", kept[0].Description);
        Assert.Equal([1, 2], kept.Select(t => t.Sequence).ToList());
        Assert.Null(kept[1].PmTaskId);

        // Without it the task is gone.
        var rv = (await GetModeAsync(o.Admin, mode)).GetProperty("rowVersion").GetString();
        Assert.Equal(HttpStatusCode.OK, (await o.Admin.PutAsJsonAsync($"/api/failure-modes/{mode}", Input(category, "Bearing seizes", 8, 5, 5, rowVersion: rv, tasks: [Task_("Grease it", "Service")]))).StatusCode);
        var left = await InTenantAsync(o.Tenant, db => db.FailureModeTasks.AsNoTracking().Where(t => t.FailureModeId == mode).ToListAsync());
        Assert.Equal("Grease it", Assert.Single(left).Description);
        Assert.DoesNotContain(left, t => t.Id == checkTask);
    }

    [SkippableFact]
    public async Task Task_whose_template_was_deleted_shows_no_template()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var template = await TemplateAsync(o.Admin, "FE-3");
        var mode = await ModeAsync(o.Tenant, category, "Bearing seizes", 8, 5, 5, more: m =>
            m.Tasks.Add(new FailureModeTask { Sequence = 1, Description = "Check the bearing", Strategy = FmeaStrategy.Inspect, PmTaskId = template }));
        var adopted = (await Ok(await o.Admin.GetAsync($"/api/failure-modes?categoryId={category}"))).GetProperty("rows").EnumerateArray().Single();
        Assert.Equal(1, adopted.GetProperty("tasksAdopted").GetInt32());

        // A template soft-deleted earlier (its task still points at it): written directly, as the delete itself would have cleared the link.
        await InTenantAsync(o.Tenant, async db =>
        {
            var t = await db.PmTasks.SingleAsync(x => x.Id == template);
            db.PmTasks.Remove(t);
            return await db.SaveChangesAsync();
        });
        Assert.Equal(template, (await InTenantAsync(o.Tenant, db => db.FailureModeTasks.AsNoTracking().SingleAsync(t => t.FailureModeId == mode))).PmTaskId);

        var detail = await GetModeAsync(o.Admin, mode);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("tasks")[0].GetProperty("template").ValueKind);
        var row = (await Ok(await o.Admin.GetAsync($"/api/failure-modes?categoryId={category}"))).GetProperty("rows").EnumerateArray().Single();
        Assert.Equal(0, row.GetProperty("tasksAdopted").GetInt32());
        Assert.Equal(1, row.GetProperty("tasks").GetInt32());
        var cat = (await Ok(await o.Admin.GetAsync("/api/failure-modes/categories"))).EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == category);
        Assert.Equal(0, cat.GetProperty("tasksAdopted").GetInt32());
    }

    [SkippableFact]
    public async Task Stale_row_version_answers_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var mode = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, "Original", 5, 5, 5, tasks: [Task_("Look")]))));
        var first = await GetModeAsync(o.Admin, mode);
        var second = await GetModeAsync(o.Admin, mode);
        var stale = first.GetProperty("rowVersion").GetString();
        Assert.Equal(stale, second.GetProperty("rowVersion").GetString());

        var ok = await o.Admin.PutAsJsonAsync($"/api/failure-modes/{mode}", Input(category, "First edit", 6, 5, 5, rowVersion: stale, tasks: [Task_("Look closer")]));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var lost = await o.Admin.PutAsJsonAsync($"/api/failure-modes/{mode}", Input(category, "Second edit", 7, 5, 5, rowVersion: stale, tasks: [Task_("Never saved")]));
        Assert.Equal(HttpStatusCode.Conflict, lost.StatusCode);
        Assert.Contains("This failure mode was changed by someone else. Reload it.", await lost.Content.ReadAsStringAsync());

        var now = await GetModeAsync(o.Admin, mode);
        Assert.Equal("First edit", now.GetProperty("name").GetString());
        Assert.Equal(6, now.GetProperty("severity").GetInt32());
        Assert.Equal("Look closer", Assert.Single(now.GetProperty("tasks").EnumerateArray()).GetProperty("description").GetString());
        // With the new version the edit goes through.
        var fresh = await o.Admin.PutAsJsonAsync($"/api/failure-modes/{mode}", Input(category, "Second edit", 7, 5, 5, rowVersion: now.GetProperty("rowVersion").GetString()));
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
    }

    [SkippableFact]
    public async Task Task_values_are_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var theirTrade = Guid.CreateVersion7();
        await InTenantAsync(other.Tenant, async db => { db.Trades.Add(new Trade { Id = theirTrade, TenantId = other.Tenant, Code = "FMEA-X", Name = "Other organization trade" }); return await db.SaveChangesAsync(); });

        async Task<List<string>> Refused(object task) => await ErrorsAsync(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, tasks: [task])));
        static object T(object? strategy = null, object? unit = null, int? frequency = null, Guid? trade = null, decimal? hours = null, object[]? steps = null) =>
            new { description = "Look", strategy = strategy ?? "Inspect", frequency, unit, tradeId = trade, estimatedHours = hours, steps = steps ?? [] };

        Assert.Contains("Unknown trade.", await Refused(T(trade: Guid.NewGuid())));
        Assert.Contains("Unknown trade.", await Refused(T(trade: theirTrade)));
        Assert.Contains("Estimate cannot be negative.", await Refused(T(hours: -1m)));
        Assert.Contains("The estimate is too large.", await Refused(T(hours: 10_000_000m)));
        foreach (var strategy in new object[] { 0, 8, -1 })
            Assert.Contains("Choose what the task does.", await Refused(T(strategy: strategy)));
        Assert.Contains("Choose what the task does.", await ErrorsAsync(await o.Admin.PostAsJsonAsync("/api/failure-modes",
            Input(category, tasks: [new { description = "No strategy", steps = Array.Empty<object>() }]))));
        Assert.Contains("The interval must be at least 1.", await Refused(T(unit: 9, frequency: 1)));
        Assert.Contains("Choose what each step asks for.", await Refused(T(steps: [new { description = "Look", type = 9 }])));
        Assert.Contains("A step unit can be at most 20 characters.", await Refused(T(steps: [new { description = "Read", type = "Number", unit = new string('u', 21) }])));

        // The edges are fine: no trade, zero hours, the largest estimate, a 20-character unit.
        var good = await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, tasks:
            [T(hours: 9_999_999.99m, steps: [new { description = "Read", type = "Number", unit = new string('u', 20) }]), T(hours: 0m, strategy: 7)]));
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);
    }

    [SkippableFact]
    public async Task Limits_and_rules_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var codes = await CodesAsync(o.Tenant, 21);
        var catchAll = await CodeAsync(o.Tenant, "OTH", "Other", catchAll: true);
        var removed = await CodeAsync(o.Tenant, "GONE", "Removed cause");
        await InTenantAsync(o.Tenant, async db => { db.FailureCodes.Remove(await db.FailureCodes.SingleAsync(c => c.Id == removed)); return await db.SaveChangesAsync(); });

        async Task<List<string>> Refused(object input) => await ErrorsAsync(await o.Admin.PostAsJsonAsync("/api/failure-modes", input));
        var step = new { description = "Look", descriptionAr = (string?)null, type = "Check", unit = (string?)null };

        Assert.Contains("Choose a category.", await Refused(Input(Guid.Empty)));
        Assert.Contains("Choose a category.", await Refused(Input(Guid.NewGuid())));
        Assert.Contains("Give the failure mode a name.", await Refused(Input(category, name: "  ")));
        Assert.Contains("The name can be at most 200 characters.", await Refused(Input(category, name: new string('x', 201))));
        Assert.Contains("The name can be at most 200 characters.", await Refused(Input(category, nameAr: new string('ب', 201))));
        foreach (var long_ in new[] { Input(category, effect: new string('e', 1001)), Input(category, causes: new string('c', 1001)), Input(category, controls: new string('k', 1001)) })
            Assert.Contains("Effect, causes and controls can be at most 1,000 characters each.", await Refused(long_));
        foreach (var rating in new[] { Input(category, s: 0), Input(category, o: 11), Input(category, d: -1) })
            Assert.Contains("Ratings are whole numbers from 1 to 10.", await Refused(rating));
        Assert.Contains("A failure mode can link at most 20 cause codes.", await Refused(Input(category, codes: [.. codes])));
        Assert.Contains("A failure mode can have at most 5 tasks.", await Refused(Input(category, tasks: [.. Enumerable.Range(0, 6).Select(n => Task_($"Task {n}"))])));
        Assert.Contains("Describe the task.", await Refused(Input(category, tasks: [Task_(" ")])));
        Assert.Contains("A task description can be at most 500 characters.", await Refused(Input(category, tasks: [Task_(new string('d', 501))])));
        Assert.Contains("A task can have at most 30 steps.", await Refused(Input(category, tasks: [Task_("Look", steps: [.. Enumerable.Range(0, 31).Select(_ => (object)step)])])));
        Assert.Contains("The interval must be at least 1.", await Refused(Input(category, tasks: [Task_("Look", "Inspect", 0, "Month")])));
        Assert.Contains("Frequency must be between 1 and 1000.", await Refused(Input(category, tasks: [Task_("Look", "Inspect", 1001, "Day")])));
        Assert.Contains("Run to failure and redesign tasks have no interval.", await Refused(Input(category, tasks: [Task_("Wait", "RunToFailure", 1, "Month")])));
        Assert.Contains("Run to failure and redesign tasks have no interval.", await Refused(Input(category, tasks: [Task_("Rebuild", "Redesign", 2, "Year")])));
        Assert.Contains("A catch-all cause can't be linked: it says nothing about how something failed.", await Refused(Input(category, codes: [catchAll])));
        Assert.Contains("This cause code was removed.", await Refused(Input(category, codes: [removed])));
        Assert.Contains("This cause code was removed.", await Refused(Input(category, codes: [Guid.NewGuid()])));

        // The limits are the limits: 20 codes, 5 tasks, 30 steps, an interval of 1000 and no interval at all are fine.
        var good = await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, codes: [.. codes.Take(20)], tasks:
        [
            Task_("Look", steps: [.. Enumerable.Range(0, 30).Select(_ => (object)step)]), Task_("Two", "Test", 1000, "Day"), Task_("Three", "ConditionCheck"), Task_("Four"), Task_("Wait", "RunToFailure"),
        ]));
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);

        // The 51st mode of a category.
        var full = await CategoryAsync(o.Tenant, "Full");
        await InTenantAsync(o.Tenant, async db =>
        {
            for (var n = 0; n < 50; n++)
                db.FailureModes.Add(new FailureMode { TenantId = o.Tenant, AssetCategoryId = full, Name = $"Mode {n}", Severity = 5, Occurrence = 5, Detection = 5, Sequence = n + 1, Source = FailureModeSource.Manual });
            return await db.SaveChangesAsync();
        });
        Assert.Contains("A category can have at most 50 failure modes.", await Refused(Input(full)));
        // A mode already in the full category can still be edited.
        var existing = await InTenantAsync(o.Tenant, db => db.FailureModes.AsNoTracking().Where(m => m.AssetCategoryId == full).Select(m => m.Id).FirstAsync());
        Assert.Equal(HttpStatusCode.OK, (await o.Admin.PutAsJsonAsync($"/api/failure-modes/{existing}", Input(full, "Renamed"))).StatusCode);
    }

    [SkippableFact]
    public async Task An_inactive_code_stays_linked_and_shows_greyed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var worn = await CodeAsync(o.Tenant, "BRG", "Bearing wear");
        var gone = await CodeAsync(o.Tenant, "OLD", "Old cause");
        var other = await CodeAsync(o.Tenant, "LUB", "Lube failure");
        var mode = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, codes: [worn, gone]))));
        await InTenantAsync(o.Tenant, async db =>
        {
            (await db.FailureCodes.SingleAsync(c => c.Id == worn)).IsActive = false;
            db.FailureCodes.Remove(await db.FailureCodes.SingleAsync(c => c.Id == gone));
            return await db.SaveChangesAsync();
        });

        var detail = await GetModeAsync(o.Admin, mode);
        var shown = detail.GetProperty("codes").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetGuid(), c => c.GetProperty("isActive").GetBoolean());
        Assert.Equal(new Dictionary<Guid, bool> { [worn] = false, [gone] = false }, shown);

        // Sent back, they stay (and a new, active code can be added beside them).
        var put = await o.Admin.PutAsJsonAsync($"/api/failure-modes/{mode}", Input(category, codes: [worn, gone, other], rowVersion: detail.GetProperty("rowVersion").GetString()));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var after = (await GetModeAsync(o.Admin, mode)).GetProperty("codes").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetGuid(), c => c.GetProperty("isActive").GetBoolean());
        Assert.Equal(new Dictionary<Guid, bool> { [worn] = false, [gone] = false, [other] = true }, after);

        // A NEW link to an inactive or removed code is refused.
        var fresh = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, "Another"))));
        Assert.Contains("This cause code was removed.", await ErrorsAsync(await o.Admin.PutAsJsonAsync($"/api/failure-modes/{fresh}", Input(category, "Another", codes: [worn]))));
        // Left out, a link goes.
        var rv = (await GetModeAsync(o.Admin, mode)).GetProperty("rowVersion").GetString();
        Assert.Equal(HttpStatusCode.OK, (await o.Admin.PutAsJsonAsync($"/api/failure-modes/{mode}", Input(category, codes: [other], rowVersion: rv))).StatusCode);
        Assert.Equal([other], (await GetModeAsync(o.Admin, mode)).GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToList());
        Assert.Equal(1, await InTenantAsync(o.Tenant, db => db.FailureModeCodes.CountAsync(c => c.FailureModeId == mode)));
    }

    [SkippableFact]
    public async Task Deleting_a_failure_mode_is_soft_and_leaves_templates()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var template = await TemplateAsync(o.Admin, "FE-4");
        var mode = await ModeAsync(o.Tenant, category, "Bearing seizes", 8, 5, 5, more: m =>
            m.Tasks.Add(new FailureModeTask { Sequence = 1, Description = "Check", Strategy = FmeaStrategy.Inspect, PmTaskId = template }));

        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/failure-modes/{mode}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.GetAsync($"/api/failure-modes/{mode}")).StatusCode);
        Assert.Empty((await Ok(await o.Admin.GetAsync($"/api/failure-modes?categoryId={category}&inactive=true"))).GetProperty("rows").EnumerateArray());
        Assert.True(await DbAsync(fx, db => db.FailureModes.IgnoreQueryFilters().Where(m => m.Id == mode).Select(m => m.IsDeleted).SingleAsync()));
        Assert.False(await DbAsync(fx, db => db.PmTasks.IgnoreQueryFilters().Where(t => t.Id == template).Select(t => t.IsDeleted).SingleAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.DeleteAsync($"/api/failure-modes/{mode}")).StatusCode);
        // A new mode in the category goes after the deleted one's sequence.
        var next = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/failure-modes", Input(category, "Next"))));
        Assert.Equal(await DbAsync(fx, db => db.FailureModes.IgnoreQueryFilters().Where(m => m.Id == mode).Select(m => m.Sequence).SingleAsync()) + 1,
            (await GetModeAsync(o.Admin, next)).GetProperty("sequence").GetInt32());
    }

    // ---------------- Cause codes and permissions ----------------

    [SkippableFact]
    public async Task Linked_modes_are_listed_per_cause_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        var worn = await CodeAsync(o.Tenant, "BRG", "Bearing wear");
        var lonely = await CodeAsync(o.Tenant, "LNL", "Never linked");
        await ModeAsync(o.Tenant, pumps, "Bearing seizure", 8, 5, 5, codes: [worn]);
        await ModeAsync(o.Tenant, pumps, "Retired mode", 8, 5, 5, active: false, codes: [worn]);
        var deleted = await ModeAsync(o.Tenant, pumps, "Deleted mode", 8, 5, 5, codes: [worn]);
        await InTenantAsync(o.Tenant, async db => { db.FailureModes.Remove(await db.FailureModes.SingleAsync(m => m.Id == deleted)); return await db.SaveChangesAsync(); });

        var rows = (await Ok(await o.Admin.GetAsync("/api/failure-codes/linked-modes"))).EnumerateArray().ToList();
        var row = Assert.Single(rows);
        Assert.Equal(worn, row.GetProperty("failureCodeId").GetGuid());
        Assert.Equal(["Pumps: Bearing seizure"], row.GetProperty("modes").EnumerateArray().Select(m => m.GetString()).ToList());
        Assert.DoesNotContain(rows, r => r.GetProperty("failureCodeId").GetGuid() == lonely);

        // Work-order viewers see the names too, as they see the cause codes; Arabic readers get the Arabic names when there are any.
        var viewer = await UserAsync(fx, o.Admin, "Viewer");
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync("/api/failure-codes/linked-modes")).StatusCode);
        var requester = await UserAsync(fx, o.Admin, "Requester");
        Assert.Equal(HttpStatusCode.Forbidden, (await requester.Client.GetAsync("/api/failure-codes/linked-modes")).StatusCode);
    }

    [SkippableFact]
    public async Task Linked_modes_use_arabic_names_for_arabic_readers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await InTenantAsync(o.Tenant, async db =>
        {
            var c = new AssetCategory { TenantId = o.Tenant, Code = "ARP", Name = "Pumps", NameAr = "المضخات" };
            db.AssetCategories.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });
        var worn = await CodeAsync(o.Tenant, "BRG", "Bearing wear");
        await ModeAsync(o.Tenant, pumps, "Bearing seizure", 8, 5, 5, codes: [worn], more: m => m.NameAr = "تعطل المحمل");
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/failure-codes/linked-modes");
        request.Headers.Add("Accept-Language", "ar");
        var rows = await Ok(await o.Admin.SendAsync(request));
        Assert.Equal("المضخات: تعطل المحمل", rows[0].GetProperty("modes")[0].GetString());
    }

    [SkippableFact]
    public async Task Editing_needs_fmea_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var mode = await ModeAsync(o.Tenant, category, "Bearing seizes", 8, 5, 5);
        var viewer = await UserAsync(fx, o.Admin, "Viewer");

        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync("/api/failure-modes/categories")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync($"/api/failure-modes?categoryId={category}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync($"/api/failure-modes/{mode}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync($"/api/failure-modes/history?categoryId={category}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsJsonAsync("/api/failure-modes", Input(category))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PutAsJsonAsync($"/api/failure-modes/{mode}", Input(category))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.DeleteAsync($"/api/failure-modes/{mode}")).StatusCode);
        Assert.Equal(1, await InTenantAsync(o.Tenant, db => db.FailureModes.CountAsync()));

        // A requester reads them too (assets.view); a manager can edit.
        var requester = await UserAsync(fx, o.Admin, "Requester");
        Assert.Equal(HttpStatusCode.OK, (await requester.Client.GetAsync("/api/failure-modes/categories")).StatusCode); // Requester has assets.view
        var manager = await UserAsync(fx, o.Admin, "Maintenance Manager");
        Assert.Equal(HttpStatusCode.Created, (await manager.Client.PostAsJsonAsync("/api/failure-modes", Input(category, "By manager"))).StatusCode);
    }

    [SkippableFact]
    public async Task Another_organizations_modes_are_not_visible()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var mine = await OrgAsync(fx, emailOn: false);
        var theirs = await OrgAsync(fx, emailOn: false);
        var theirCategory = await CategoryAsync(theirs.Tenant);
        var theirMode = await ModeAsync(theirs.Tenant, theirCategory, "Secret mode", 9, 9, 9);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.Admin.GetAsync($"/api/failure-modes/{theirMode}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.Admin.PutAsJsonAsync($"/api/failure-modes/{theirMode}", Input(theirCategory))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.Admin.DeleteAsync($"/api/failure-modes/{theirMode}")).StatusCode);
        await ErrorsAsync(await mine.Admin.PostAsJsonAsync("/api/failure-modes", Input(theirCategory)));
        Assert.DoesNotContain(theirCategory, (await Ok(await mine.Admin.GetAsync("/api/failure-modes/categories"))).EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
    }

    // ---------------- The translate button ----------------

    [SkippableFact]
    public async Task Translate_lists_cover_mode_names_and_task_descriptions()
    {
        Assert.Equal(Permissions.FmeaManage, AiTranslate.Lists["failure-modes"].Permission);
        Assert.Equal(["name", "tasks"], AiTranslate.Lists["failure-modes"].Fields.Select(f => f.Field).ToList());

        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        fx.Ai.Reset();
        fx.Ai.Responder = ask =>
        {
            var items = JsonNode.Parse(ask.Prompt)!.AsArray();
            var answer = new JsonArray(items.Select(i => (JsonNode)new JsonObject { ["id"] = i!["id"]!.GetValue<string>(), ["ar"] = "ع " + i["text"]!.GetValue<string>() }).ToArray());
            return Task.FromResult(FakeAiClient.Answer(new JsonObject { ["items"] = answer }.ToJsonString()));
        };
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => s["aiEnabled"] = true));
        var other = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var theirCategory = await CategoryAsync(other.Tenant);
        var mine = await ModeAsync(o.Tenant, category, "Bearing seizes", 8, 5, 5, more: m =>
        {
            m.Tasks.Add(new FailureModeTask { Sequence = 1, Description = "Check the bearing", Strategy = FmeaStrategy.Inspect });
            m.Tasks.Add(new FailureModeTask { Sequence = 2, Description = "Already done", DescriptionAr = "تم", Strategy = FmeaStrategy.Inspect });
        });
        var theirs = await ModeAsync(other.Tenant, theirCategory, "Their mode", 8, 5, 5, more: m => m.Tasks.Add(new FailureModeTask { Sequence = 1, Description = "Their task", Strategy = FmeaStrategy.Inspect }));

        // Names first.
        var names = await Ok(await o.Admin.PostAsJsonAsync("/api/translations/draft", new { list = "failure-modes" }));
        Assert.Equal("name", names.GetProperty("field").GetString());
        var item = Assert.Single(names.GetProperty("items").EnumerateArray());
        Assert.Equal(mine, item.GetProperty("id").GetGuid());
        Assert.Equal("ع Bearing seizes", item.GetProperty("draft").GetString());
        await Ok(await o.Admin.PostAsJsonAsync("/api/translations/save", new { list = "failure-modes", field = "name", items = new[] { new { id = mine, ar = "ع Bearing seizes" } } }));

        // Then the task descriptions of this organization's modes only.
        var tasks = await Ok(await o.Admin.PostAsJsonAsync("/api/translations/draft", new { list = "failure-modes" }));
        Assert.Equal("tasks", tasks.GetProperty("field").GetString());
        var task = Assert.Single(tasks.GetProperty("items").EnumerateArray());
        Assert.Equal("Check the bearing", task.GetProperty("text").GetString());
        var taskId = task.GetProperty("id").GetGuid();
        var saved = await Ok(await o.Admin.PostAsJsonAsync("/api/translations/save", new { list = "failure-modes", field = "tasks", items = new[] { new { id = taskId, ar = "ع Check the bearing" } } }));
        Assert.Equal(1, saved.GetProperty("saved").GetInt32());
        Assert.Equal("ع Check the bearing", await DbAsync(fx, db => db.FailureModeTasks.Where(t => t.Id == taskId).Select(t => t.DescriptionAr).SingleAsync()));
        Assert.Equal("ع Bearing seizes", await DbAsync(fx, db => db.FailureModes.IgnoreQueryFilters().Where(m => m.Id == mine).Select(m => m.NameAr).SingleAsync()));
        // The other organization's rows were never touched, and saving can't reach them either.
        Assert.Null(await DbAsync(fx, db => db.FailureModes.IgnoreQueryFilters().Where(m => m.Id == theirs).Select(m => m.NameAr).SingleAsync()));
        var theirTask = await DbAsync(fx, db => db.FailureModeTasks.Where(t => t.FailureModeId == theirs).Select(t => t.Id).SingleAsync());
        var attempt = await Ok(await o.Admin.PostAsJsonAsync("/api/translations/save", new { list = "failure-modes", field = "tasks", items = new[] { new { id = theirTask, ar = "اختراق" } } }));
        Assert.Equal(0, attempt.GetProperty("saved").GetInt32());
        Assert.Null(await DbAsync(fx, db => db.FailureModeTasks.Where(t => t.Id == theirTask).Select(t => t.DescriptionAr).SingleAsync()));

        // The permission is fmea.manage: a viewer can't draft.
        var viewer = await UserAsync(fx, o.Admin, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsJsonAsync("/api/translations/draft", new { list = "failure-modes" })).StatusCode);
    }
}
