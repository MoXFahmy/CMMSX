using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.31.0: the failure reports show how much work is flagged and how much a supervisor has checked, and link to those lists.</summary>
public class CodeCheckReportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Period = "from=2026-01-01&to=2026-06-30";
    private const string Flagged = "Flagged, still to check";
    private const string Checked = "Checked by a supervisor";

    private static DateTimeOffset March(int day) => new(2026, 3, day, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Five breakdowns done in March: one flagged, two confirmed or changed by a supervisor, one whose flag was cleared, one never checked.</summary>
    private async Task<Loop.Org> SeedAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new { assetNumber = $"A{Guid.NewGuid():N}"[..8], name = "Pump", siteId = org.Site, locationId = org.Location, status = "Active", criticality = "High", warrantyType = "None" })));
        var cause = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/failure-codes", new { code = "CXA", name = "Wear", isActive = true })));
        CodeCheckStatus?[] statuses = [CodeCheckStatus.Flagged, CodeCheckStatus.Confirmed, CodeCheckStatus.Changed, CodeCheckStatus.Cleared, null];
        await DbAsync(fx, async db =>
        {
            for (var i = 0; i < statuses.Length; i++)
            {
                var w = new WorkOrder
                {
                    TenantId = org.Tenant, Number = $"T-{Guid.NewGuid():N}"[..20], Title = "Work", SiteId = org.Site, AssetId = asset, Type = WorkType.Breakdown,
                    Status = WorkOrderStatus.Completed, CompletedAt = March(5 + i), CreatedAt = March(5 + i), FailureCodeId = cause,
                };
                db.WorkOrders.Add(w);
                if (statuses[i] is { } st) db.WorkOrderCodeChecks.Add(new WorkOrderCodeCheck { TenantId = org.Tenant, WorkOrderId = w.Id, Status = st, FlaggedAt = March(5 + i) });
            }
            await db.SaveChangesAsync();
            return 0;
        });
        return org;
    }

    private static int Kpi(JsonElement report, string label) =>
        report.GetProperty("summary").EnumerateArray().Single(k => k.GetProperty("label").GetString() == label).GetProperty("value").GetInt32();

    [SkippableFact]
    public async Task Tree_shows_flagged_and_checked_with_links()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SeedAsync();
        var report = await Ok(await org.Admin.GetAsync($"/api/reports/failure-tree?{Period}"));
        Assert.Equal((1, 2), (Kpi(report, Flagged), Kpi(report, Checked)));
        foreach (var (label, filter) in new[] { (Flagged, "flagged"), (Checked, "reviewed") })
        {
            var kpi = report.GetProperty("summary").EnumerateArray().Single(k => k.GetProperty("label").GetString() == label);
            var query = kpi.GetProperty("listQuery").GetString()!;
            Assert.EndsWith($"&codeCheck={filter}", query);
            var list = await Ok(await org.Admin.GetAsync($"/api/work-orders?pageSize=1&{query}"));
            Assert.Equal(kpi.GetProperty("value").GetInt32(), list.GetProperty("total").GetInt32());
        }
        // Flagged work stays counted under its recorded code.
        Assert.Equal(5, report.GetProperty("rows").EnumerateArray().First().GetProperty("workOrders").GetInt32());
    }

    [SkippableFact]
    public async Task Pareto_has_flagged_per_bar()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SeedAsync();
        var report = await Ok(await org.Admin.GetAsync($"/api/reports/failure-pareto?{Period}"));
        Assert.Contains(report.GetProperty("columns").EnumerateArray(), c => c.GetProperty("key").GetString() == "flagged" && c.GetProperty("label").GetString() == "Flagged");
        var bar = report.GetProperty("rows").EnumerateArray().Single();
        Assert.Equal((5, 1), (bar.GetProperty("failures").GetInt32(), bar.GetProperty("flagged").GetInt32()));
        Assert.Equal((1, 2), (Kpi(report, Flagged), Kpi(report, Checked)));
        Assert.Contains("&codeCheck=flagged", report.GetProperty("summary").EnumerateArray().First(k => k.GetProperty("label").GetString() == Flagged).GetProperty("listQuery").GetString());
    }

    [SkippableFact]
    public async Task Pareto_figures_match_their_links()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SeedAsync();
        // Two more flagged jobs that the Pareto's own breakdowns would count differently: created before the period but completed inside it,
        // and a corrective (not a breakdown) completed inside it.
        await DbAsync(fx, async db =>
        {
            foreach (var (type, created) in new[] { (WorkType.Breakdown, new DateTimeOffset(2025, 12, 1, 10, 0, 0, TimeSpan.Zero)), (WorkType.Corrective, March(20)) })
            {
                var w = new WorkOrder { TenantId = org.Tenant, Number = $"T-{Guid.NewGuid():N}"[..20], Title = "Work", SiteId = org.Site, Type = type, Status = WorkOrderStatus.Completed, CompletedAt = March(21), CreatedAt = created };
                db.WorkOrders.Add(w);
                db.WorkOrderCodeChecks.Add(new WorkOrderCodeCheck { TenantId = org.Tenant, WorkOrderId = w.Id, Status = CodeCheckStatus.Flagged, FlaggedAt = March(21) });
            }
            await db.SaveChangesAsync();
            return 0;
        });
        var report = await Ok(await org.Admin.GetAsync($"/api/reports/failure-pareto?{Period}"));
        Assert.Equal((3, 2), (Kpi(report, Flagged), Kpi(report, Checked)));
        foreach (var kpi in report.GetProperty("summary").EnumerateArray().Where(k => k.TryGetProperty("listQuery", out var q) && q.ValueKind == JsonValueKind.String))
        {
            var list = await Ok(await org.Admin.GetAsync($"/api/work-orders?pageSize=1&{kpi.GetProperty("listQuery").GetString()}"));
            Assert.Equal(kpi.GetProperty("value").GetInt32(), list.GetProperty("total").GetInt32());
        }
    }

    [SkippableFact]
    public async Task Links_carry_the_asset_group()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SeedAsync();
        var inside = await DbAsync(fx, db => Task.FromResult(db.Assets.IgnoreQueryFilters().Where(x => x.TenantId == org.Tenant).Select(x => x.Id).Single()));
        var outside = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new { name = "Fan", siteId = org.Site, locationId = org.Location, status = "Active", criticality = "High", warrantyType = "None" })));
        await DbAsync(fx, async db =>
        {
            var w = new WorkOrder { TenantId = org.Tenant, Number = $"T-{Guid.NewGuid():N}"[..20], Title = "Work", SiteId = org.Site, AssetId = outside, Type = WorkType.Breakdown, Status = WorkOrderStatus.Completed, CompletedAt = March(22), CreatedAt = March(22) };
            db.WorkOrders.Add(w);
            db.WorkOrderCodeChecks.Add(new WorkOrderCodeCheck { TenantId = org.Tenant, WorkOrderId = w.Id, Status = CodeCheckStatus.Flagged, FlaggedAt = March(22) });
            await db.SaveChangesAsync();
            return 0;
        });
        var group = await AssetGroupTests.GroupAsync(org.Admin, $"G{Guid.NewGuid():N}"[..8]);
        await AssetGroupTests.MembersAsync(org.Admin, group, [inside]);
        foreach (var key in new[] { "failure-tree", "failure-pareto" })
        {
            var report = await Ok(await org.Admin.GetAsync($"/api/reports/{key}?{Period}&assetGroupId={group}"));
            Assert.Equal((1, 2), (Kpi(report, Flagged), Kpi(report, Checked))); // the flagged job outside the group is left out
            foreach (var kpi in report.GetProperty("summary").EnumerateArray().Where(k => k.TryGetProperty("listQuery", out var q) && q.ValueKind == JsonValueKind.String))
            {
                var list = await Ok(await org.Admin.GetAsync($"/api/work-orders?pageSize=1&{kpi.GetProperty("listQuery").GetString()}"));
                Assert.Equal(kpi.GetProperty("value").GetInt32(), list.GetProperty("total").GetInt32());
            }
            if (key == "failure-tree")
                foreach (var row in report.GetProperty("rows").EnumerateArray())
                    Assert.Equal(row.GetProperty("workOrders").GetInt32(), (await Ok(await org.Admin.GetAsync($"/api/work-orders?pageSize=1&{row.GetProperty("listQuery").GetString()}"))).GetProperty("total").GetInt32());
        }
    }

    [SkippableFact]
    public async Task No_figures_when_switched_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SeedAsync();
        await TestSettings.SetSettingsAsync(org.Admin, s => s["codeCheckEnabled"] = false);
        foreach (var key in new[] { "failure-tree", "failure-pareto" })
        {
            var report = await Ok(await org.Admin.GetAsync($"/api/reports/{key}?{Period}"));
            var labels = report.GetProperty("summary").EnumerateArray().Select(k => k.GetProperty("label").GetString()).ToList();
            Assert.DoesNotContain(Flagged, labels);
            Assert.DoesNotContain(Checked, labels);
            Assert.DoesNotContain(report.GetProperty("columns").EnumerateArray(), c => c.GetProperty("key").GetString() == "flagged");
        }
    }
}
