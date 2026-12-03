using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Work;
using static FourC.Cmms.Tests.BilingualEditTests;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.31.0: <c>GET /api/work-orders/{id}/code-history</c>.</summary>
public class CodeHistoryTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> CodeAsync(HttpClient c, string path, string code, string? nameAr = null) =>
        Id(await Ok(await c.PostAsJsonAsync(path, new { code, name = code, nameAr, isActive = true })));

    private Task<Guid> AddAsync(Loop.Org org, Guid site, Guid? asset, WorkOrderStatus status, DateTimeOffset? completed, Guid? symptom = null, Guid? cause = null, Guid? remedy = null,
        string number = "", int count = 1) => DbAsync(fx, async db =>
    {
        Guid last = default;
        for (var n = 0; n < count; n++)
        {
            var w = new WorkOrder
            {
                TenantId = org.Tenant, Number = number.Length > 0 ? number : $"T-{Guid.NewGuid():N}"[..20], Title = "Coded work", TitleAr = "عمل", SiteId = site, AssetId = asset,
                Status = status, CompletedAt = completed, SymptomId = symptom, FailureCodeId = cause, RemedyId = remedy,
            };
            db.WorkOrders.Add(w);
            last = w.Id;
        }
        await db.SaveChangesAsync();
        return last;
    });

    private static int Total(JsonElement tier) => tier.EnumerateArray().Sum(r => r.GetProperty("count").GetInt32());

    [SkippableFact]
    public async Task Tiers_count_completed_work_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s1 = await CodeAsync(org.Admin, "/api/symptoms", "S1");
        var asset = await AssetAsync(org.Admin, org.Site);
        var recent = DateTimeOffset.UtcNow.AddDays(-10);
        await AddAsync(org, org.Site, asset, WorkOrderStatus.Completed, recent, s1, count: 2);
        await AddAsync(org, org.Site, asset, WorkOrderStatus.Closed, recent, s1);
        await AddAsync(org, org.Site, asset, WorkOrderStatus.Open, null, s1, count: 3);
        await AddAsync(org, org.Site, asset, WorkOrderStatus.Cancelled, recent, s1, count: 3);
        await AddAsync(org, org.Site, asset, WorkOrderStatus.Completed, DateTimeOffset.UtcNow.AddYears(-3).AddDays(-5), s1, count: 4);
        var open = await AddAsync(org, org.Site, asset, WorkOrderStatus.Open, null);

        var h = await Ok(await org.Admin.GetAsync($"/api/work-orders/{open}/code-history"));
        Assert.Equal(3, Total(h.GetProperty("asset")));
        Assert.Equal(3, Total(h.GetProperty("organization")));
        Assert.Equal(3, h.GetProperty("lastJobs").GetArrayLength());
    }

    private static async Task<Guid> PumpAsync(HttpClient c, Guid site, Guid category, string name, string maker, string model) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new
        {
            name, siteId = site, categoryId = category, manufacturer = maker, model, status = "Active", criticality = "High", warrantyType = "None",
        })));

    [SkippableFact]
    public async Task Viewer_sees_only_their_places()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var s1 = await CodeAsync(org.Admin, "/api/symptoms", "S1");
        var category = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "PMP", name = "Pumps", isActive = true })));
        var mine = await PumpAsync(org.Admin, org.Site, category, "Pump A", "Grundfos", "CR5");
        var theirs = await PumpAsync(org.Admin, other, category, "Pump B", "GRUNDFOS ", "cr5");
        var recent = DateTimeOffset.UtcNow.AddDays(-10);
        await AddAsync(org, org.Site, mine, WorkOrderStatus.Completed, recent, s1);
        await AddAsync(org, other, theirs, WorkOrderStatus.Completed, recent, s1, count: 5);
        await AddAsync(org, other, mine, WorkOrderStatus.Completed, recent, s1, count: 2); // on the visible asset, but at a site the user can't see
        var visible = await AddAsync(org, org.Site, mine, WorkOrderStatus.Open, null);
        var hidden = await AddAsync(org, other, theirs, WorkOrderStatus.Open, null);

        var user = await UserAsync(fx, org.Admin, "Maintenance Manager", [org.Site]);
        var h = await Ok(await user.Client.GetAsync($"/api/work-orders/{visible}/code-history"));
        foreach (var tier in new[] { "asset", "model", "category", "organization" })
            Assert.Equal(1, Total(h.GetProperty(tier)));
        Assert.Equal(1, h.GetProperty("lastJobs").GetArrayLength());
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await user.Client.GetAsync($"/api/work-orders/{hidden}/code-history")).StatusCode);

        // The admin sees both sites; the model tier matches across case and spacing.
        var all = await Ok(await org.Admin.GetAsync($"/api/work-orders/{visible}/code-history"));
        Assert.Equal(3, Total(all.GetProperty("asset")));
        Assert.Equal(8, Total(all.GetProperty("model")));
        Assert.Equal(8, Total(all.GetProperty("category")));
        Assert.Equal(8, Total(all.GetProperty("organization")));
        Assert.Equal(3, all.GetProperty("lastJobs").GetArrayLength());
    }

    [SkippableFact]
    public async Task Last_jobs_are_three_newest_on_the_asset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site);
        var otherAsset = await AssetAsync(org.Admin, org.Site, "Second pump", null);
        var now = DateTimeOffset.UtcNow;
        var numbers = new List<string>();
        for (var d = 1; d <= 5; d++)
        {
            var number = $"LJ-{d}-{Guid.NewGuid():N}"[..20];
            numbers.Add(number);
            await AddAsync(org, org.Site, asset, WorkOrderStatus.Completed, now.AddDays(-d * 10), number: number);
        }
        await AddAsync(org, org.Site, otherAsset, WorkOrderStatus.Completed, now.AddDays(-1));
        var open = await AddAsync(org, org.Site, asset, WorkOrderStatus.Open, null);

        var h = await Ok(await org.Admin.GetAsync($"/api/work-orders/{open}/code-history"));
        Assert.Equal(numbers.Take(3), h.GetProperty("lastJobs").EnumerateArray().Select(j => j.GetProperty("number").GetString()));
    }

    [SkippableFact]
    public async Task Last_jobs_use_the_viewers_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s1 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/symptoms", new { code = "LK", name = "Leak", nameAr = "تسريب", isActive = true })));
        var asset = await AssetAsync(org.Admin, org.Site);
        await AddAsync(org, org.Site, asset, WorkOrderStatus.Completed, DateTimeOffset.UtcNow.AddDays(-3), s1);
        var open = await AddAsync(org, org.Site, asset, WorkOrderStatus.Open, null);

        var ar = await GetAsync(org.Admin, $"/api/work-orders/{open}/code-history", "ar");
        Assert.Equal("تسريب", ar.GetProperty("lastJobs")[0].GetProperty("symptom").GetProperty("name").GetString());
        var en = await GetAsync(org.Admin, $"/api/work-orders/{open}/code-history", "en");
        Assert.Equal("Leak", en.GetProperty("lastJobs")[0].GetProperty("symptom").GetProperty("name").GetString());
    }

    [SkippableFact]
    public async Task Organization_rows_keep_300_most_used()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var symptoms = new List<Guid>();
        var causes = new List<Guid>();
        for (var n = 0; n < 20; n++) symptoms.Add(await CodeAsync(org.Admin, "/api/symptoms", $"SY{n:00}"));
        for (var n = 0; n < 16; n++) causes.Add(await CodeAsync(org.Admin, "/api/failure-codes", $"CA{n:00}"));
        var recent = DateTimeOffset.UtcNow.AddDays(-5);
        // 320 combinations used twice on one day (a deliberate tie) ... except the last one, used once, so it is clearly the least used.
        await DbAsync(fx, async db =>
        {
            var k = 0;
            foreach (var s in symptoms)
                foreach (var c in causes)
                {
                    var times = ++k == 320 ? 1 : 2;
                    for (var t = 0; t < times; t++)
                        db.WorkOrders.Add(new WorkOrder { TenantId = org.Tenant, Number = $"T-{Guid.NewGuid():N}"[..20], Title = "x", SiteId = org.Site, Status = WorkOrderStatus.Completed, CompletedAt = recent, SymptomId = s, FailureCodeId = c });
                }
            await db.SaveChangesAsync();
            return 0;
        });
        var open = await AddAsync(org, org.Site, null, WorkOrderStatus.Open, null);

        var h = await Ok(await org.Admin.GetAsync($"/api/work-orders/{open}/code-history"));
        var rows = h.GetProperty("organization").EnumerateArray().ToList();
        Assert.Equal(300, rows.Count);
        Assert.All(rows, r => Assert.Equal(2, r.GetProperty("count").GetInt32()));
        // the tied rows are cut by the ids as text, the same as in memory
        var expected = CodeHistoryOrder(symptoms, causes).Take(300).ToList();
        Assert.Equal(expected, rows.Select(r => (r.GetProperty("symptomId").GetGuid(), r.GetProperty("causeId").GetGuid())));
    }

    private static IEnumerable<(Guid, Guid)> CodeHistoryOrder(List<Guid> symptoms, List<Guid> causes) =>
        symptoms.SelectMany(s => causes.Select(c => (s, c))).Take(319)
            .OrderBy(p => p.Item1.ToString(), StringComparer.Ordinal).ThenBy(p => p.Item2.ToString(), StringComparer.Ordinal);
}
