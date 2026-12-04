using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.BilingualEditTests;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.38.0 Task 6: the "Stock level recommendations" and "Critical spares" reports read what the list and the critical-spares check read (same rows, same order),
/// stay inside a person's sites, and stop at 5,000 rows with a notice while their summaries count every row. Calculations run on 1 Dec 2026 (Cairo).
/// </summary>
public class StockOptimisationReportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 22, 30, 0, TimeSpan.Zero);
    private static readonly decimal[] Use = [5, 3, 4, 6, 2, 5, 4, 3, 5, 4, 6, 3];
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private sealed record W(Loop.Org O, Guid SiteB, Guid StoreA, Guid StoreB)
    {
        public HttpClient C => O.Admin;
        public Guid Tenant => O.Tenant;
        public Guid SiteA => O.Site;
    }

    private async Task<W> SetupAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(o.Admin, s => s["timeZone"] = "Africa/Cairo");
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var a = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SA", name = "Store A", siteId = o.Site })));
        var b = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SB", name = "Store B", siteId = siteB })));
        return new W(o, siteB, a, b);
    }

    private static async Task<Guid> PartAsync(W w, string no, Guid[] stores, bool critical = false, decimal min = 0, decimal reorder = 0, decimal max = 0, decimal rq = 0) =>
        Id(await Ok(await w.C.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10m, isCritical = critical, isShelfItem = false, allowNegativeStock = false,
            levels = stores.Select(s => new { storeId = s, bin = (string?)null, minLevel = min, reorderLevel = reorder, maxLevel = max, reorderQuantity = rq }),
        })));

    private async Task PostAsync(W w, params StockPost[] posts)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(w.Tenant);
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
        foreach (var p in posts) await StockLedger.PostAsync(db, ctx, p);
    }

    /// <summary>Held since 15 Oct 2025 with an issue on the 10th of every window month: Regular.</summary>
    private Task RegularAsync(W w, Guid part, Guid store) => PostAsync(w, [new StockPost(StockTransactionType.Adjustment, part, store, 60, D(2025, 10, 15)),
        .. Use.Select((q, i) => new StockPost(StockTransactionType.Issue, part, store, q, D(2025, 12, 1).AddMonths(i).AddDays(9)))]);

    /// <summary>Held since 1 Jun 2024 and last used on 1 Mar 2025: SlowMoving, 8 on hand.</summary>
    private Task SlowAsync(W w, Guid part, Guid store) => PostAsync(w, new StockPost(StockTransactionType.Adjustment, part, store, 10, D(2024, 6, 1)),
        new StockPost(StockTransactionType.Issue, part, store, 2, D(2025, 3, 1)));

    private Task<Guid> AssetAsync(W w, string number, Guid site, Criticality level, Guid part) => DbAsync(fx, async db =>
    {
        var a = new Asset { TenantId = w.Tenant, AssetNumber = number, Name = number, SiteId = site, Criticality = level };
        db.Assets.Add(a);
        db.AssetParts.Add(new AssetPart { TenantId = w.Tenant, AssetId = a.Id, PartId = part, Quantity = 1 });
        await db.SaveChangesAsync();
        return a.Id;
    });

    private async Task RecalcAsync(W w)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await StockOptimisationService.RecalculateOrgAsync(scope.ServiceProvider, w.Tenant, Now, default);
    }

    private static List<JsonElement> Items(JsonElement array) => [.. array.EnumerateArray()];
    private static string? S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static decimal? M(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
    private static List<JsonElement> Rows(JsonElement report) => Items(report.GetProperty("rows"));
    private static object? Kpi(JsonElement report, string label) =>
        Items(report.GetProperty("summary")).Where(k => S(k, "label") == label).Select(k => k.GetProperty("value").GetDecimal() as object).Single();

    /// <summary>Regular, slow, new and unused levels on both sites, and critical spares of each status on both.</summary>
    private async Task<W> SeedAsync()
    {
        var w = await SetupAsync();
        var both = await PartAsync(w, "R-BOTH", [w.StoreA, w.StoreB], min: 2, reorder: 5, max: 25, rq: 20);
        await RegularAsync(w, both, w.StoreA);
        await RegularAsync(w, both, w.StoreB);
        var slow = await PartAsync(w, "R-SLOW", [w.StoreA, w.StoreB]);
        await SlowAsync(w, slow, w.StoreA);
        await SlowAsync(w, slow, w.StoreB);
        await PartAsync(w, "R-NEW", [w.StoreA]);
        var flag = await PartAsync(w, "C-FLAG", [w.StoreA, w.StoreB], critical: true);
        await PostAsync(w, new StockPost(StockTransactionType.Adjustment, flag, w.StoreA, 3, D(2026, 1, 1)));
        var onlyB = await PartAsync(w, "C-BASSET", [w.StoreA, w.StoreB]);
        await AssetAsync(w, "B-CRIT", w.SiteB, Criticality.Critical, onlyB);
        await PostAsync(w, new StockPost(StockTransactionType.Adjustment, onlyB, w.StoreB, 4, D(2026, 1, 1)));
        await RecalcAsync(w);
        return w;
    }

    [SkippableFact]
    public async Task Recommendations_report_rows_equal_the_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SeedAsync();
        foreach (var site in new string?[] { null, $"?siteId={w.SiteA}", $"?siteId={w.SiteB}" })
        {
            var list = await Ok(await w.C.GetAsync("/api/stock-optimisation?sort=excess&pageSize=100" + (site is null ? "" : site.Replace("?", "&"))));
            var report = await GetAsync(w.C, "/api/reports/stock-recommendations" + site, "en");
            var expected = Items(list.GetProperty("rows"));
            var actual = Rows(report);
            Assert.NotEmpty(expected);
            Assert.Equal(expected.Count, actual.Count);
            Assert.Equal(expected.Select(r => $"{S(r, "partNumber")} · {S(r, "partName")}"), actual.Select(r => S(r, "part")));
            Assert.Equal(expected.Select(r => S(r, "storeName")), actual.Select(r => S(r, "store")));
            Assert.Equal(expected.Select(r => S(r, "siteName")), actual.Select(r => S(r, "site")));
            Assert.Equal(expected.Select(r => (M(r, "monthlyUse"), M(r, "leadTimeDays"), M(r, "valueBefore"), M(r, "valueAfter"), M(r, "excessValue"))),
                actual.Select(r => (M(r, "monthlyUse"), M(r, "leadTime"), M(r, "valueBefore"), M(r, "valueAfter"), M(r, "excess"))));
            Assert.Equal(expected.Select(r => (M(r.GetProperty("current"), "min"), M(r.GetProperty("current"), "reorder"), M(r.GetProperty("current"), "max"), M(r.GetProperty("current"), "reorderQuantity"))),
                actual.Select(r => (M(r, "currentMin"), M(r, "currentReorder"), M(r, "currentMax"), M(r, "currentQuantity"))));
            Assert.Equal(expected.Select(r => r.GetProperty("recommended").ValueKind == JsonValueKind.Null ? (decimal?)null : M(r.GetProperty("recommended"), "min")), actual.Select(r => M(r, "newMin")));
            Assert.Equal(expected.Select(r => r.GetProperty("recommended").ValueKind == JsonValueKind.Null ? (decimal?)null : M(r.GetProperty("recommended"), "reorderQuantity")), actual.Select(r => M(r, "newQuantity")));
            // The summary is the list's totals.
            var totals = list.GetProperty("totals");
            Assert.Equal((list.GetProperty("total").GetInt32(), totals.GetProperty("toChange").GetInt32(), totals.GetProperty("valueBefore").GetDecimal(), totals.GetProperty("excess").GetDecimal()),
                (Convert.ToInt32(Kpi(report, "Levels")), Convert.ToInt32(Kpi(report, "To change")), (decimal)Kpi(report, "Stock value now")!, (decimal)Kpi(report, "Excess value")!));
        }
        var all = Rows(await GetAsync(w.C, "/api/reports/stock-recommendations", "en"));
        Assert.Contains("Regular", all.Select(r => S(r, "kind")));
        Assert.Contains("Slow moving", all.Select(r => S(r, "kind")));
        Assert.Contains("New", all.Select(r => S(r, "kind")));
        Assert.Contains("Critical spare (insurance)", all.Select(r => S(r, "kind"))); // the screen's wording
        Assert.All(all, r => Assert.Contains(S(r, "leadSource"), new[] { "Actual", "Catalogue", "Part", "Default" }));
        var arabic = Rows(await GetAsync(w.C, "/api/reports/stock-recommendations", "ar"));
        Assert.Contains("منتظم", arabic.Select(r => S(r, "kind")));
        Assert.Contains("بطيء الحركة", arabic.Select(r => S(r, "kind")));
        Assert.Contains("قطعة غيار حرجة (تأمين)", arabic.Select(r => S(r, "kind"))); // as the screen says it
    }

    [SkippableFact]
    public async Task Critical_spares_report_equals_the_endpoint()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SeedAsync();
        foreach (var site in new string?[] { null, $"?siteId={w.SiteA}", $"?siteId={w.SiteB}" })
        {
            var endpoint = Items(await Ok(await w.C.GetAsync("/api/stock-optimisation/critical-spares" + site)));
            var report = await GetAsync(w.C, "/api/reports/critical-spares" + site, "en");
            var rows = Rows(report);
            Assert.NotEmpty(endpoint);
            Assert.Equal(endpoint.Select(r => $"{S(r, "partNumber")} · {S(r, "partName")}"), rows.Select(r => S(r, "part")));
            Assert.Equal(endpoint.Select(r => S(r, "siteName")), rows.Select(r => S(r, "site")));
            Assert.Equal(endpoint.Select(r => (M(r, "onHand"), M(r, "requiredMinimum"), M(r, "leadTimeDays"))), rows.Select(r => (M(r, "onHand"), M(r, "requiredMinimum"), M(r, "leadTime"))));
            Assert.Equal(endpoint.Select(r => string.Join(", ", Items(r.GetProperty("protectedAssets")).Select(a => a.GetString()))), rows.Select(r => S(r, "assets")));
            Assert.Equal(endpoint.Select(r => S(r, "status") switch { "BelowMinimum" => "Below minimum", "NoneHeld" => "None held", _ => "OK" }), rows.Select(r => S(r, "status")));
            Assert.Equal(endpoint.Select(r => S(r, "classRule") == "asset" ? "Used on a protected asset" : "Marked as a critical spare"), rows.Select(r => S(r, "why")));
            Assert.Equal(endpoint.Select(r => string.Join(", ", Items(r.GetProperty("stores")).Select(s => $"{S(s, "storeName")} ({M(s, "onHand"):0.####})"))), rows.Select(r => S(r, "stores")));
            Assert.Equal(endpoint.Count, Convert.ToInt32(Kpi(report, "Critical spares")));
        }
        var arabic = Rows(await GetAsync(w.C, "/api/reports/critical-spares", "ar"));
        Assert.Contains("محددة كقطعة غيار حرجة", arabic.Select(r => S(r, "why")));
        Assert.Contains("مستخدمة في أصل محمي", arabic.Select(r => S(r, "why")));
    }

    /// <summary>One set of names: the report and the Excel say each kind and status in the words the screen uses, in English and Arabic (0.38.0 final review).</summary>
    [Fact]
    public void Kind_and_status_words_match_the_screen()
    {
        using var en = JsonDocument.Parse(WebLocale("en"));
        using var ar = JsonDocument.Parse(WebLocale("ar"));
        string Screen(JsonDocument d, string group, string key) =>
            group.Split('.').Aggregate(d.RootElement.GetProperty("stock"), (e, part) => e.GetProperty(part)).GetProperty(key).GetString()!;
        foreach (var kind in Enum.GetValues<StockKind>())
        {
            var word = StockOptimisationReports.KindWord(kind);
            Assert.Equal((kind, Screen(en, "kind", kind.ToString())), (kind, word));
            Assert.Equal((kind, Screen(ar, "kind", kind.ToString())), (kind, Translator.T(word, "ar")));
        }
        foreach (var status in Enum.GetValues<CriticalSpareStatus>())
        {
            var word = StockOptimisationReports.StatusWord(status);
            Assert.Equal((status, Screen(en, "spare.status", status.ToString())), (status, word));
            Assert.Equal((status, Screen(ar, "spare.status", status.ToString())), (status, Translator.T(word, "ar")));
        }
    }

    private static string WebLocale(string language)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VERSION"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir?.FullName ?? throw new FileNotFoundException("VERSION"), "web", "src", "locales", $"{language}.json"));
    }

    [SkippableFact]
    public async Task Reports_respect_site_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SeedAsync();
        var keeper = (await UserAsync(fx, w.C, "Maintenance Manager", [w.SiteA])).Client;

        var recommendations = await GetAsync(keeper, "/api/reports/stock-recommendations", "en");
        var mine = Rows(recommendations);
        Assert.NotEmpty(mine);
        Assert.All(mine, r => Assert.Equal(("Store A", "Site"), (S(r, "store"), S(r, "site"))));
        var everything = Rows(await GetAsync(w.C, "/api/reports/stock-recommendations", "en"));
        Assert.True(everything.Count > mine.Count);
        Assert.Equal(mine.Count, Convert.ToInt32(Kpi(recommendations, "Levels")));
        Assert.Empty(Rows(await GetAsync(keeper, $"/api/reports/stock-recommendations?siteId={w.SiteB}", "en")));

        var spares = await GetAsync(keeper, "/api/reports/critical-spares", "en");
        Assert.All(Rows(spares), r => Assert.Equal("Site", S(r, "site")));
        Assert.DoesNotContain("C-BASSET", Rows(spares).Select(r => S(r, "part")).Select(p => p!.Split(" · ")[0])); // covered on site B alone
        Assert.Equal(["C-FLAG"], Rows(spares).Select(r => S(r, "part")!.Split(" · ")[0]));
        Assert.Equal(1, Convert.ToInt32(Kpi(spares, "Critical spares")));
        Assert.Empty(Rows(await GetAsync(keeper, $"/api/reports/critical-spares?siteId={w.SiteB}", "en")));
        Assert.Equal(3, Rows(await GetAsync(w.C, "/api/reports/critical-spares", "en")).Count);
    }

    [SkippableFact]
    public async Task Cap_and_notice()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SeedAsync();
        var (was, wasSpares) = (StockOptimisationReports.RecommendationsMost, StockOptimisationReports.SparesMost);
        try
        {
            StockOptimisationReports.RecommendationsMost = 2; // stand in for 5,000
            StockOptimisationReports.SparesMost = 1;
            var list = await Ok(await w.C.GetAsync("/api/stock-optimisation?sort=excess&pageSize=100"));
            var cut = await GetAsync(w.C, "/api/reports/stock-recommendations", "en");
            Assert.Equal(2, Rows(cut).Count);
            Assert.Equal(Items(list.GetProperty("rows")).Take(2).Select(r => S(r, "partNumber")), Rows(cut).Select(r => S(r, "part")!.Split(" · ")[0]));
            Assert.Contains("the first 5,000", S(cut, "subtitle"));
            Assert.Equal(list.GetProperty("total").GetInt32(), Convert.ToInt32(Kpi(cut, "Levels"))); // the summary counts every row
            var arabic = await GetAsync(w.C, "/api/reports/stock-recommendations", "ar");
            Assert.Contains("أول 5,000", S(arabic, "subtitle"));
            Assert.Empty(ArabicCoverageTests.EnglishLeft(S(arabic, "subtitle")!));

            var spares = await GetAsync(w.C, "/api/reports/critical-spares", "en");
            Assert.Single(Rows(spares));
            Assert.Contains("the first 5,000", S(spares, "subtitle"));
            Assert.Equal(3, Convert.ToInt32(Kpi(spares, "Critical spares")));

            StockOptimisationReports.RecommendationsMost = list.GetProperty("total").GetInt32(); // exactly the number of rows: no notice
            StockOptimisationReports.SparesMost = 3;
            Assert.DoesNotContain("the first 5,000", S(await GetAsync(w.C, "/api/reports/stock-recommendations", "en"), "subtitle"));
            Assert.DoesNotContain("the first 5,000", S(await GetAsync(w.C, "/api/reports/critical-spares", "en"), "subtitle"));
        }
        finally { (StockOptimisationReports.RecommendationsMost, StockOptimisationReports.SparesMost) = (was, wasSpares); }
    }
}
