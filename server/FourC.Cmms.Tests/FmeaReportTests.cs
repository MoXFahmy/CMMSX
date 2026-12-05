using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Dashboards;
using FourC.Cmms.Api.Features.Fmea;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.BilingualEditTests;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.39.0 Task 10: the "Failure modes (FMEA)" report, its category parameter, and the places that carry the parameter (saved reports, scheduled links).</summary>
public class FmeaReportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static DateTimeOffset DaysAgo(int days) => DateTimeOffset.UtcNow.AddDays(-days);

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

    private Task<Guid> CategoryAsync(Guid tenant, string name) =>
        AddAsync(tenant, new AssetCategory { TenantId = tenant, Code = $"FR{Guid.NewGuid():N}"[..10], Name = name }, c => c.Id);

    private Task<Guid> CodeAsync(Guid tenant, string code) =>
        AddAsync(tenant, new FailureCode { TenantId = tenant, Code = code, Name = $"Cause {code}" }, c => c.Id);

    private Task<Guid> AssetAsync(Guid tenant, Guid site, Guid category, string number) =>
        AddAsync(tenant, new Asset { TenantId = tenant, AssetNumber = number, Name = number, SiteId = site, CategoryId = category, Status = AssetStatus.Active }, a => a.Id);

    private Task<Guid> TemplateAsync(Guid tenant, string name = "Pump service") =>
        AddAsync(tenant, new PmTask { TenantId = tenant, Code = $"T{Guid.NewGuid():N}"[..10], Name = name }, t => t.Id);

    private Task<Guid> ModeAsync(Guid tenant, Guid category, string name, byte s, byte o, byte d, IEnumerable<Guid>? codes = null, bool active = true, string? nameAr = null,
        Action<FailureMode>? more = null) => InTenantAsync(tenant, async db =>
    {
        var m = new FailureMode { TenantId = tenant, AssetCategoryId = category, Name = name, NameAr = nameAr, Severity = s, Occurrence = o, Detection = d, IsActive = active, Source = FailureModeSource.Manual };
        foreach (var code in codes ?? []) m.Codes.Add(new FailureModeCode { TenantId = tenant, FailureCodeId = code });
        more?.Invoke(m);
        db.FailureModes.Add(m);
        await db.SaveChangesAsync();
        return m.Id;
    });

    private Task BreakdownAsync(Guid tenant, Guid site, Guid asset, Guid code, int daysAgo = 30, WorkOrderStatus status = WorkOrderStatus.Completed) => InTenantAsync(tenant, async db =>
    {
        db.WorkOrders.Add(new WorkOrder
        {
            TenantId = tenant, Number = $"WO-{Guid.NewGuid():N}"[..14], Title = "Pump stopped", SiteId = site, AssetId = asset, FailureCodeId = code, Type = WorkType.Breakdown,
            Status = status, CreatedAt = DaysAgo(daysAgo),
        });
        return await db.SaveChangesAsync();
    });

    private Task<Guid> PmAsync(Guid tenant, Guid site, Guid template, string code, bool active = true) => AddAsync(tenant, new PmSchedule
    {
        TenantId = tenant, Code = code, Name = $"Service {code}", SiteId = site, PmTaskId = template, Frequency = 1, Unit = FrequencyUnit.Month,
        StartDate = DateOnly.FromDateTime(DateTime.UtcNow), NextDueDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10), IsActive = active,
    }, p => p.Id);

    private Task LinkTaskAsync(Guid tenant, Guid mode, string description, Guid? template) => InTenantAsync(tenant, async db =>
    {
        db.FailureModeTasks.Add(new FailureModeTask { FailureModeId = mode, Sequence = 1, Description = description, Strategy = FmeaStrategy.Inspect, PmTaskId = template });
        return await db.SaveChangesAsync();
    });

    private static List<JsonElement> Rows(JsonElement report) => report.GetProperty("rows").EnumerateArray().ToList();
    private static string Text(JsonElement row, string key) => row.GetProperty(key).GetString()!;
    private static int Number(JsonElement row, string key) => row.GetProperty(key).GetInt32();

    [SkippableFact]
    public async Task Fmea_report_lists_modes_by_rpn_with_counts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        var fans = await CategoryAsync(o.Tenant, "Fans");
        var wear = await CodeAsync(o.Tenant, "RW-WEAR");
        var lube = await CodeAsync(o.Tenant, "RW-LUBE");
        var a1 = await AssetAsync(o.Tenant, o.Site, pumps, "P-1");
        var a2 = await AssetAsync(o.Tenant, o.Site, pumps, "P-2");
        // Pumps: seizure 8x5x5 = 200 with two codes, seal 5x5x5 = 125; Fans: stall 9x9x9 = 729, and an inactive mode that never shows.
        var seizure = await ModeAsync(o.Tenant, pumps, "Bearing seizure", 8, 5, 5, [wear, lube]);
        await ModeAsync(o.Tenant, pumps, "Seal leak", 5, 5, 5);
        await ModeAsync(o.Tenant, fans, "Blade stall", 9, 9, 9);
        await ModeAsync(o.Tenant, fans, "Retired mode", 10, 10, 10, active: false);
        // Breakdowns of the 12 months with a linked code: 2 + 1; one too old and one cancelled do not count.
        await BreakdownAsync(o.Tenant, o.Site, a1, wear, 10);
        await BreakdownAsync(o.Tenant, o.Site, a2, lube, 100);
        await BreakdownAsync(o.Tenant, o.Site, a1, wear, 300);
        await BreakdownAsync(o.Tenant, o.Site, a1, wear, 400);
        await BreakdownAsync(o.Tenant, o.Site, a1, wear, 20, WorkOrderStatus.Cancelled);
        // One mode with two tasks, one adopted onto a template; two active PMs and one inactive on that template.
        var template = await TemplateAsync(o.Tenant);
        await LinkTaskAsync(o.Tenant, seizure, "Check the bearing", template);
        await LinkTaskAsync(o.Tenant, seizure, "Replace the bearing", null);
        await PmAsync(o.Tenant, o.Site, template, "PM-A");
        await PmAsync(o.Tenant, o.Site, template, "PM-B");
        await PmAsync(o.Tenant, o.Site, template, "PM-OFF", active: false);

        var report = await Ok(await o.Admin.GetAsync("/api/reports/fmea"));
        Assert.Equal("fmea", Text(report, "key"));
        Assert.Equal("category,mode,severity,occurrence,detection,rpn,band,codes,breakdowns,tasks,templates,pms",
            string.Join(",", report.GetProperty("columns").EnumerateArray().Select(c => Text(c, "key"))));
        var rows = Rows(report);
        Assert.Equal(["Blade stall", "Bearing seizure", "Seal leak"], rows.Select(r => Text(r, "mode")));
        Assert.Equal(["Fans", "Pumps", "Pumps"], rows.Select(r => Text(r, "category")));
        Assert.Equal([729, 200, 125], rows.Select(r => Number(r, "rpn")));
        Assert.Equal(["High", "High", "Medium"], rows.Select(r => Text(r, "band")));

        var fan = rows[0];
        Assert.Equal((9, 9, 9), (Number(fan, "severity"), Number(fan, "occurrence"), Number(fan, "detection")));
        Assert.Equal("", Text(fan, "codes"));
        Assert.Equal((0, 0, 0, 0), (Number(fan, "breakdowns"), Number(fan, "tasks"), Number(fan, "templates"), Number(fan, "pms")));

        var bearing = rows[1];
        Assert.Equal("RW-LUBE, RW-WEAR", Text(bearing, "codes"));
        Assert.Equal((3, 2, 1, 2), (Number(bearing, "breakdowns"), Number(bearing, "tasks"), Number(bearing, "templates"), Number(bearing, "pms")));
        Assert.Equal((0, 0, 0, 0), (Number(rows[2], "breakdowns"), Number(rows[2], "tasks"), Number(rows[2], "templates"), Number(rows[2], "pms")));

        // The summary counts the modes shown: 3 modes, 2 high risk, 1 with severity 9 or more.
        var summary = report.GetProperty("summary").EnumerateArray().Select(k => k.GetProperty("value").GetInt32()).ToList();
        Assert.Equal([3, 2, 1], summary);
    }

    [SkippableFact]
    public async Task A_deleted_template_counts_as_none_and_a_tied_rpn_sorts_by_category_then_name()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        var fans = await CategoryAsync(o.Tenant, "Fans");
        var gone = await TemplateAsync(o.Tenant, "Gone");
        var mode = await ModeAsync(o.Tenant, pumps, "Zeta", 5, 5, 4);
        await ModeAsync(o.Tenant, pumps, "Alpha", 5, 5, 4);
        await ModeAsync(o.Tenant, fans, "Mid", 5, 5, 4);
        await LinkTaskAsync(o.Tenant, mode, "Do it", gone);
        await PmAsync(o.Tenant, o.Site, gone, "PM-G");
        await InTenantAsync(o.Tenant, async db =>
        {
            var t = await db.PmTasks.FirstAsync(x => x.Id == gone);
            t.IsDeleted = true;
            return await db.SaveChangesAsync();
        });

        var rows = Rows(await Ok(await o.Admin.GetAsync("/api/reports/fmea")));
        Assert.Equal(["Mid", "Alpha", "Zeta"], rows.Select(r => Text(r, "mode")));
        var zeta = rows[2];
        Assert.Equal((1, 0, 0), (Number(zeta, "tasks"), Number(zeta, "templates"), Number(zeta, "pms")));
    }

    [SkippableFact]
    public async Task The_category_parameter_limits_the_rows()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        var fans = await CategoryAsync(o.Tenant, "Fans");
        await ModeAsync(o.Tenant, pumps, "Bearing seizure", 8, 5, 5);
        await ModeAsync(o.Tenant, fans, "Blade stall", 9, 9, 9);

        var catalog = await Ok(await o.Admin.GetAsync("/api/reports"));
        var def = catalog.EnumerateArray().First(r => Text(r, "key") == "fmea");
        Assert.Equal("Reliability", Text(def, "category"));
        Assert.Equal("category", def.GetProperty("params").EnumerateArray().Single().GetProperty("type").GetString());

        Assert.Equal(["Bearing seizure"], Rows(await Ok(await o.Admin.GetAsync($"/api/reports/fmea?categoryId={pumps}"))).Select(r => Text(r, "mode")));
        Assert.Equal(["Blade stall"], Rows(await Ok(await o.Admin.GetAsync($"/api/reports/fmea?categoryId={fans}"))).Select(r => Text(r, "mode")));
        Assert.Equal(2, Rows(await Ok(await o.Admin.GetAsync("/api/reports/fmea"))).Count);
        // A category that doesn't exist is refused like an unknown asset group.
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.GetAsync($"/api/reports/fmea?categoryId={Guid.NewGuid()}")).StatusCode);
        // A report with no category parameter ignores the choice.
        Assert.Equal(HttpStatusCode.OK, (await o.Admin.GetAsync($"/api/reports/wo-backlog?categoryId={Guid.NewGuid()}")).StatusCode);
    }

    [SkippableFact]
    public async Task A_saved_report_keeps_its_category()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        var fans = await CategoryAsync(o.Tenant, "Fans");
        await ModeAsync(o.Tenant, pumps, "Bearing seizure", 8, 5, 5);
        await ModeAsync(o.Tenant, fans, "Blade stall", 9, 9, 9);

        var id = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/saved-reports",
            new { name = "Pump FMEA", reportKey = "fmea", choices = new { categoryId = pumps }, columns = (string[]?)null, sharedRoleIds = Array.Empty<Guid>() })));
        var saved = await Ok(await o.Admin.GetAsync($"/api/saved-reports/{id}"));
        Assert.Equal(pumps, saved.GetProperty("choices").GetProperty("categoryId").GetGuid());
        Assert.Equal(["Bearing seizure"], Rows(await Ok(await o.Admin.GetAsync($"/api/saved-reports/{id}/run"))).Select(r => Text(r, "mode")));

        // A category that doesn't exist can't be saved.
        Assert.Equal(HttpStatusCode.BadRequest, (await o.Admin.PostAsJsonAsync("/api/saved-reports",
            new { name = "Nothing", reportKey = "fmea", choices = new { categoryId = Guid.NewGuid() }, columns = (string[]?)null, sharedRoleIds = Array.Empty<Guid>() })).StatusCode);
    }

    [Fact]
    public void Saved_and_scheduled_reports_keep_the_category()
    {
        var category = Guid.NewGuid();
        var saved = new SavedReport
        {
            Name = "Pump FMEA", ReportKey = "fmea", OwnerUserId = Guid.NewGuid(),
            Choices = new ReportChoices("last30", null, null, null, null, null, null, null, null, null, null, category),
        };
        Assert.Contains($"categoryId={category}", ScheduleRender.SavedLink(saved));
        // No category chosen: nothing is added to the link.
        Assert.DoesNotContain("categoryId", ScheduleRender.SavedLink(new SavedReport
        {
            Name = "All", ReportKey = "fmea", OwnerUserId = Guid.NewGuid(), Choices = saved.Choices with { CategoryId = null },
        }));
    }

    [SkippableFact]
    public async Task Fmea_report_has_arabic_labels()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        await ModeAsync(o.Tenant, pumps, "Bearing seizure", 8, 5, 5, nameAr: "انحباس المحمل");
        await ModeAsync(o.Tenant, pumps, "Seal leak", 2, 2, 2);

        var ar = await GetAsync(o.Admin, "/api/reports/fmea", "ar");
        var labels = ar.GetProperty("columns").EnumerateArray().Select(c => Text(c, "label")).Append(Text(ar, "title")).Concat(ar.GetProperty("summary").EnumerateArray().Select(k => Text(k, "label"))).ToList();
        Assert.All(labels, l => Assert.Empty(ArabicCoverageTests.EnglishLeft(l)));
        Assert.Contains("RPN", string.Join(" ", labels));
        var rows = Rows(ar);
        Assert.Equal(["انحباس المحمل", "Seal leak"], rows.Select(r => Text(r, "mode")));
        Assert.Equal(["عالية", "منخفضة"], rows.Select(r => Text(r, "band")));
        // English stays as it is.
        Assert.Equal("Failure modes (FMEA)", Text(await GetAsync(o.Admin, "/api/reports/fmea", "en"), "title"));
    }

    [SkippableFact]
    public async Task A_site_limited_reader_sees_organization_wide_counts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var other = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        var wear = await CodeAsync(o.Tenant, "RW-WEAR");
        var here = await AssetAsync(o.Tenant, o.Site, pumps, "P-1");
        var there = await AssetAsync(o.Tenant, other, pumps, "P-2");
        var mode = await ModeAsync(o.Tenant, pumps, "Bearing seizure", 8, 5, 5, [wear]);
        await BreakdownAsync(o.Tenant, o.Site, here, wear);
        await BreakdownAsync(o.Tenant, other, there, wear);
        await BreakdownAsync(o.Tenant, other, there, wear, 50);
        var template = await TemplateAsync(o.Tenant);
        await LinkTaskAsync(o.Tenant, mode, "Check", template);
        await PmAsync(o.Tenant, o.Site, template, "PM-HERE");
        await PmAsync(o.Tenant, other, template, "PM-THERE");

        var limited = await UserAsync(fx, o.Admin, "Maintenance Manager", [o.Site]);
        var row = Rows(await Ok(await limited.Client.GetAsync("/api/reports/fmea"))).Single();
        // Numbers only, and the whole organization's: the other site's breakdowns and PMs count, and nothing of it is listed.
        Assert.Equal((3, 1, 2), (Number(row, "breakdowns"), Number(row, "templates"), Number(row, "pms")));
    }

    [SkippableFact]
    public async Task The_report_stops_at_its_cap_with_the_first_modes_by_rpn()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var pumps = await CategoryAsync(o.Tenant, "Pumps");
        await ModeAsync(o.Tenant, pumps, "Low", 2, 2, 2);
        await ModeAsync(o.Tenant, pumps, "High", 9, 9, 9);
        await ModeAsync(o.Tenant, pumps, "Middle", 5, 5, 5);
        var was = FmeaReport.Most;
        try
        {
            FmeaReport.Most = 2;
            var report = await Ok(await o.Admin.GetAsync("/api/reports/fmea"));
            Assert.Equal(["High", "Middle"], Rows(report).Select(r => Text(r, "mode")));
            Assert.EndsWith("the first 5,000", Text(report, "subtitle"));
            // The summary counts every mode, not only the rows shown.
            Assert.Equal(3, report.GetProperty("summary")[0].GetProperty("value").GetInt32());
        }
        finally { FmeaReport.Most = was; }
    }
}
