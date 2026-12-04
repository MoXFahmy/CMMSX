using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.37.0 Task 7: the asset risk ranking and the maintenance to replacement ratio, as reports and as dashboard widgets.</summary>
public class AssetHealthReportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> AssetAsync(HttpClient c, Guid site, string name, string status = "Active") =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = site, status, criticality = "Medium", warrantyType = "None" })));

    private static async Task<Guid> SecondSiteAsync(HttpClient c) => Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));

    private static async Task Recalc(HttpClient c) => await Ok(await c.PostAsync("/api/asset-health/recalculate", null));

    private Task<int> InDbAsync(Func<CmmsDbContext, Task> work) => DbAsync(fx, async db => { await work(db); return 0; });

    /// <summary>Known figures on an asset's current row (health null = no data), so a test does not depend on the arithmetic.</summary>
    private Task SetRowAsync(Guid asset, int? health, int consequence) => InDbAsync(async db =>
    {
        byte? likelihood = HealthMath.LikelihoodFromHealth((byte?)health);
        byte? risk = HealthMath.Risk((byte)consequence, likelihood);
        byte? h = (byte?)health;
        var c = (byte)consequence;
        await db.AssetHealth.IgnoreQueryFilters().Where(x => x.AssetId == asset)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Health, h).SetProperty(x => x.Likelihood, likelihood).SetProperty(x => x.Consequence, c).SetProperty(x => x.Risk, risk));
    });

    /// <summary>A stored maintenance to replacement ratio with the facts it was worked from.</summary>
    private Task SetMrrAsync(Guid asset, decimal? mrr, decimal c1, decimal? replacement, string? source) => InDbAsync(async db =>
    {
        var facts = JsonSerializer.Serialize(new { c1, replacementCost = replacement, replacementSource = source, mrr });
        await db.AssetHealth.IgnoreQueryFilters().Where(x => x.AssetId == asset).ExecuteUpdateAsync(s => s.SetProperty(x => x.Mrr, mrr).SetProperty(x => x.Facts, facts));
    });

    private Task SetFlagAsync(Guid tenant, int percent) => InDbAsync(async db =>
    {
        var t = await db.Tenants.IgnoreQueryFilters().FirstAsync(x => x.Id == tenant);
        var copy = JsonSerializer.Deserialize<FourC.Cmms.Core.Tenancy.TenantSettings>(JsonSerializer.Serialize(t.Settings))!;
        copy.Health = new FourC.Cmms.Core.Tenancy.HealthSettings { MrrFlagPercent = percent };
        t.Settings = copy;
        await db.SaveChangesAsync();
    });

    private static async Task<JsonElement> ReportAsync(HttpClient c, string key, string query = "", string? language = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/reports/{key}{query}");
        if (language is not null) request.Headers.Add("Accept-Language", language);
        return await Ok(await c.SendAsync(request));
    }

    private static string?[] Column(JsonElement report, string key) => report.GetProperty("rows").EnumerateArray()
        .Select(r => r.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : null).ToArray();

    /// <summary>The cells equal the expected ones, in order (null is an empty cell).</summary>
    private static void Same(IEnumerable<string?> expected, IEnumerable<string?> actual) => Assert.True(expected.SequenceEqual(actual), $"expected [{string.Join(", ", expected)}] but got [{string.Join(", ", actual)}]");

    private static decimal Kpi(JsonElement report, string label) =>
        report.GetProperty("summary").EnumerateArray().Single(k => k.GetProperty("label").GetString() == label).GetProperty("value").GetDecimal();

    private sealed record Seeded(Loop.Org Org, Guid Other, Guid A1, Guid A2, Guid A3, Guid A4, Guid B1);

    /// <summary>Five assets with known figures on two sites, one with no data, and a disposed one.</summary>
    private async Task<Seeded> SeedAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        var other = await SecondSiteAsync(o.Admin);
        var a1 = await AssetAsync(o.Admin, o.Site, "A1");
        var a2 = await AssetAsync(o.Admin, o.Site, "A2");
        var a3 = await AssetAsync(o.Admin, o.Site, "A3");
        var a4 = await AssetAsync(o.Admin, o.Site, "A4");
        var b1 = await AssetAsync(o.Admin, other, "B1");
        await AssetAsync(o.Admin, o.Site, "Gone", status: "Disposed");
        await Recalc(o.Admin);
        await SetRowAsync(a1, 90, 2); // risk 2, low
        await SetRowAsync(a2, 50, 4); // 12, high
        await SetRowAsync(a3, 30, 5); // 20, very high
        await SetRowAsync(a4, null, 3); // no data
        await SetRowAsync(b1, 10, 5); // 25, very high, other site
        return new Seeded(o, other, a1, a2, a3, a4, b1);
    }

    [SkippableFact]
    public async Task Asset_risk_rows_equal_the_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        foreach (var site in new[] { "", $"?siteId={s.Org.Site}" })
        {
            var report = await ReportAsync(s.Org.Admin, "asset-risk", site);
            var list = await Ok(await s.Org.Admin.GetAsync("/api/asset-health/list?pageSize=100" + site.Replace("?", "&")));
            var rows = list.GetProperty("rows").EnumerateArray().ToArray();

            Same(rows.Select(r => r.GetProperty("assetNumber").GetString()), Column(report, "assetNumber"));
            Same(rows.Select(r => r.GetProperty("name").GetString()), Column(report, "name"));
            Same(rows.Select(r => r.GetProperty("risk").ValueKind == JsonValueKind.Null ? null : r.GetProperty("risk").ToString()), Column(report, "risk"));
            Same(rows.Select(r => r.GetProperty("health").ValueKind == JsonValueKind.Null ? null : r.GetProperty("health").ToString()), Column(report, "health"));
        }

        var all = await ReportAsync(s.Org.Admin, "asset-risk");
        Same(["B1", "A3", "A2", "A1", "A4"], Column(all, "name")); // risk 25, 20, 12, 2, then no data
        Same(["assetNumber", "name", "site", "category", "criticality", "consequence", "health", "band", "likelihood", "risk", "riskBand", "topContributor"],
            all.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()));
        Same(["Very high", "Very high", "High", "Low", null], Column(all, "riskBand"));
        Same(["Failing", "Very poor", "Poor", "Good", null], Column(all, "band"));
        // The summary counts the same rows: four with data, two very high, one high, health (10 + 30 + 50 + 90) / 4.
        Assert.Equal((4m, 2m, 1m, 45m), (Kpi(all, "Assets scored"), Kpi(all, "Very high"), Kpi(all, "High"), Kpi(all, "Average health")));
        var mine = await ReportAsync(s.Org.Admin, "asset-risk", $"?siteId={s.Org.Site}");
        Assert.Equal((3m, 1m, 1m, 56.7m), (Kpi(mine, "Assets scored"), Kpi(mine, "Very high"), Kpi(mine, "High"), Kpi(mine, "Average health")));
    }

    [SkippableFact]
    public async Task Asset_risk_rows_are_capped_and_the_summary_stays_whole()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var was = AssetHealthReports.RiskMost;
        try
        {
            AssetHealthReports.RiskMost = 2; // stands in for 5,000 so the test needs no 5,000 assets
            var report = await ReportAsync(s.Org.Admin, "asset-risk");
            Same(["B1", "A3"], Column(report, "name")); // the first two by rank, as the list ranks them
            Assert.Contains("the first 5,000", report.GetProperty("subtitle").GetString());
            Assert.Equal((4m, 2m, 1m, 45m), (Kpi(report, "Assets scored"), Kpi(report, "Very high"), Kpi(report, "High"), Kpi(report, "Average health")));

            var arabic = await ReportAsync(s.Org.Admin, "asset-risk", language: "ar");
            Assert.Contains("أول 5,000", arabic.GetProperty("subtitle").GetString());
            Assert.Empty(ArabicCoverageTests.EnglishLeft(arabic.GetProperty("subtitle").GetString()!));

            AssetHealthReports.RiskMost = 5; // exactly the number of assets: nothing is cut, no notice
            var whole = await ReportAsync(s.Org.Admin, "asset-risk");
            Assert.Equal(5, whole.GetProperty("rows").GetArrayLength());
            Assert.DoesNotContain("the first 5,000", whole.GetProperty("subtitle").GetString());
        }
        finally { AssetHealthReports.RiskMost = was; }
    }

    [SkippableFact]
    public async Task Maintenance_replacement_ratio_and_flag()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        await SetMrrAsync(s.A1, 33.3m, 50000m, 150000m, "replacement"); // 50,000 of 150,000: flagged at 30
        await SetMrrAsync(s.A2, 20m, 2000m, 10000m, "purchase");
        await SetMrrAsync(s.A3, 30m, 3000m, 10000m, "replacement"); // exactly at the flag
        await SetMrrAsync(s.B1, 99999.9m, 9999m, 0.01m, "purchase");
        // A4 has no ratio: it is not in the report.

        var report = await ReportAsync(s.Org.Admin, "maintenance-replacement");
        Same(["assetNumber", "name", "replacementCost", "source", "cost12", "ratio", "flagged"], report.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()));
        Same(["currency", "currency", "percent"], report.GetProperty("columns").EnumerateArray().Where(c => c.GetProperty("type").GetString() != "text").Select(c => c.GetProperty("type").GetString()));
        Same(["B1", "A1", "A3", "A2"], Column(report, "name")); // highest ratio first
        var rows = report.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(99999.9m, rows[0].GetProperty("ratio").GetDecimal());
        Assert.Equal((150000m, 50000m, 33.3m), (rows[1].GetProperty("replacementCost").GetDecimal(), rows[1].GetProperty("cost12").GetDecimal(), rows[1].GetProperty("ratio").GetDecimal()));
        Same(["Replacement cost", "Replacement cost", "Purchase price"], Column(report, "source").Skip(1));
        Same(["Yes", "Yes", "Yes", null], Column(report, "flagged")); // 33.3 and 30 are at or over the flag; 20 is not

        var mine = await ReportAsync(s.Org.Admin, "maintenance-replacement", $"?siteId={s.Org.Site}");
        Same(["A1", "A3", "A2"], Column(mine, "name"));

        // The flag follows the organization's own percent (written straight to the settings: saving them would recalculate and replace these rows).
        await SetFlagAsync(s.Org.Tenant, 25);
        Same(["Yes", "Yes", "Yes", null], Column(await ReportAsync(s.Org.Admin, "maintenance-replacement"), "flagged"));
        await SetFlagAsync(s.Org.Tenant, 40);
        Same(["Yes", null, null, null], Column(await ReportAsync(s.Org.Admin, "maintenance-replacement"), "flagged"));
    }

    [SkippableFact]
    public async Task Maintenance_replacement_rows_are_capped_and_the_summary_stays_whole()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        await SetMrrAsync(s.A1, 33.3m, 50000m, 150000m, "replacement");
        await SetMrrAsync(s.A2, 20m, 2000m, 10000m, "purchase");
        await SetMrrAsync(s.A3, 30m, 3000m, 10000m, "replacement");
        await SetMrrAsync(s.B1, 99999.9m, 9999m, 0.01m, "purchase");
        var was = AssetHealthReports.ReplacementMost;
        try
        {
            AssetHealthReports.ReplacementMost = 2; // stands in for 5,000 so the test needs no 5,000 assets
            var report = await ReportAsync(s.Org.Admin, "maintenance-replacement");
            Same(["B1", "A1"], Column(report, "name")); // the two highest ratios
            Assert.Contains("the first 5,000", report.GetProperty("subtitle").GetString());
            Assert.Equal((4m, 3m), (Kpi(report, "Assets with a ratio"), Kpi(report, "Flagged"))); // all four, three at or over 30

            var arabic = await ReportAsync(s.Org.Admin, "maintenance-replacement", language: "ar");
            Assert.Contains("أول 5,000", arabic.GetProperty("subtitle").GetString());
            Assert.Empty(ArabicCoverageTests.EnglishLeft(arabic.GetProperty("subtitle").GetString()!));

            AssetHealthReports.ReplacementMost = 4; // exactly the assets with a ratio: nothing is cut, no notice
            var whole = await ReportAsync(s.Org.Admin, "maintenance-replacement");
            Assert.Equal(4, whole.GetProperty("rows").GetArrayLength());
            Assert.DoesNotContain("the first 5,000", whole.GetProperty("subtitle").GetString());
        }
        finally { AssetHealthReports.ReplacementMost = was; }
    }

    [SkippableFact]
    public async Task Both_reports_in_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        await SetMrrAsync(s.A1, 33.3m, 50000m, 150000m, "replacement");

        var risk = await ReportAsync(s.Org.Admin, "asset-risk", language: "ar");
        var cost = await ReportAsync(s.Org.Admin, "maintenance-replacement", language: "ar");
        Assert.Equal("ترتيب الأصول حسب المخاطرة", risk.GetProperty("title").GetString());
        Assert.Equal("نسبة الصيانة إلى الاستبدال", cost.GetProperty("title").GetString());
        var problems = new List<string>();
        foreach (var report in new[] { risk, cost })
        {
            void Check(string where, string? text)
            {
                if (text is not null && ArabicCoverageTests.EnglishLeft(text) is { Count: > 0 } left) problems.Add($"{report.GetProperty("key")} {where}: \"{text}\" ({string.Join(", ", left)})");
            }
            Check("subtitle", report.GetProperty("subtitle").GetString());
            foreach (var c in report.GetProperty("columns").EnumerateArray()) Check("column " + c.GetProperty("key"), c.GetProperty("label").GetString());
            foreach (var k in report.GetProperty("summary").EnumerateArray()) Check("summary", k.GetProperty("label").GetString());
        }
        foreach (var key in new[] { "band", "riskBand", "topContributor", "criticality" })
            foreach (var cell in Column(risk, key)) if (cell is not null) { Assert.Empty(ArabicCoverageTests.EnglishLeft(cell)); }
        foreach (var key in new[] { "source", "flagged" })
            foreach (var cell in Column(cost, key)) if (cell is not null) { Assert.Empty(ArabicCoverageTests.EnglishLeft(cell)); }
        Assert.True(problems.Count == 0, string.Join("\n", problems));

        // The catalogue lists both, in Arabic, under Assets.
        var catalogue = await Ok(await s.Org.Admin.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/reports/") { Headers = { { "Accept-Language", "ar" } } }));
        foreach (var key in new[] { "asset-risk", "maintenance-replacement" })
        {
            var entry = catalogue.EnumerateArray().Single(r => r.GetProperty("key").GetString() == key);
            Assert.Equal("Assets", entry.GetProperty("category").GetString());
            Assert.Empty(ArabicCoverageTests.EnglishLeft(entry.GetProperty("title").GetString()!));
            Assert.Empty(ArabicCoverageTests.EnglishLeft(entry.GetProperty("description").GetString()!));
        }
        var english = await Ok(await s.Org.Admin.GetAsync("/api/reports/"));
        var risky = english.EnumerateArray().Single(r => r.GetProperty("key").GetString() == "asset-risk");
        Assert.Equal("Asset risk ranking", risky.GetProperty("title").GetString());
        Assert.Equal("Assets ranked by risk, with their health, consequence and the contributor that took off the most points.", risky.GetProperty("description").GetString());
        var ratio = english.EnumerateArray().Single(r => r.GetProperty("key").GetString() == "maintenance-replacement");
        Assert.Equal("Maintenance to replacement ratio", ratio.GetProperty("title").GetString());
        Assert.Equal("Each asset's maintenance cost in the last 12 months against its replacement cost.", ratio.GetProperty("description").GetString());
    }

    [SkippableFact]
    public async Task Asset_risk_respects_site_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        await SetMrrAsync(s.A1, 33.3m, 50000m, 150000m, "replacement");
        await SetMrrAsync(s.B1, 50m, 5000m, 10000m, "replacement");
        var limited = await UserAsync(fx, s.Org.Admin, "Administrator", [s.Org.Site]);

        var risk = await ReportAsync(limited.Client, "asset-risk");
        Same(["A3", "A2", "A1", "A4"], Column(risk, "name"));
        Assert.Equal((3m, 1m, 1m), (Kpi(risk, "Assets scored"), Kpi(risk, "Very high"), Kpi(risk, "High")));
        Same(["A1"], Column(await ReportAsync(limited.Client, "maintenance-replacement"), "name"));
        // Another site's id gives them nothing, not that site's assets.
        Assert.Empty(Column(await ReportAsync(limited.Client, "asset-risk", $"?siteId={s.Other}"), "name"));
        Assert.Empty(Column(await ReportAsync(limited.Client, "maintenance-replacement", $"?siteId={s.Other}"), "name"));

        // Money needs the work order view: a requester may see assets, not the ratio.
        var requester = await UserAsync(fx, s.Org.Admin, "Requester");
        Assert.Equal(HttpStatusCode.Forbidden, (await requester.Client.GetAsync("/api/reports/maintenance-replacement")).StatusCode);
    }

    [SkippableFact]
    public async Task Report_works_as_a_dashboard_widget()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        object Widget(string id, string key) => new { id, type = "report", width = "full", reportKey = key, view = "table", choices = new { siteId = s.Org.Site } };
        var id = Id(await Ok(await s.Org.Admin.PostAsJsonAsync("/api/dashboards",
            new { name = "Health", widgets = new[] { Widget("w1", "asset-risk"), Widget("w2", "maintenance-replacement") }, sharedRoleIds = Array.Empty<Guid>() })));
        var board = await Ok(await s.Org.Admin.GetAsync($"/api/dashboards/{id}"));
        var widgets = board.GetProperty("widgets").EnumerateArray().ToArray();
        Same(["asset-risk", "maintenance-replacement"], widgets.Select(w => w.GetProperty("reportKey").GetString()));
        Assert.All(widgets, w => Assert.True(w.GetProperty("available").GetBoolean()));
        // The widget's report is the one the reports page runs, with the widget's own choices.
        Same(["A3", "A2", "A1", "A4"], Column(await ReportAsync(s.Org.Admin, "asset-risk", $"?siteId={s.Org.Site}"), "name"));
    }
}
