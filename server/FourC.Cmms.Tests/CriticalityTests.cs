using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Locations;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ImportFiles;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.37.0 Task 4: rating an asset's consequence and likelihood (its level comes from the matrix), health inputs, and the health settings.</summary>
public class CriticalityTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> AssetAsync(HttpClient c, Guid site, string name = "Pump", string criticality = "Low") =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = site, status = "Active", criticality, warrantyType = "None" })));

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid asset) => await Ok(await c.GetAsync($"/api/assets/{asset}"));

    private static Task<HttpResponseMessage> Assess(HttpClient c, Guid asset, int? safety = null, int? production = null, int? cost = null, int? environment = null, int? likelihood = null) =>
        c.PutAsJsonAsync($"/api/assets/{asset}/criticality", new { safety, production, cost, environment, likelihood });

    private static async Task<Guid> SecondSiteAsync(HttpClient c) => Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));

    private static string Level(JsonElement e) => e.GetProperty("criticality").GetString()!;

    private Task<List<FourC.Cmms.Core.Auditing.AuditEntry>> AuditAsync(Guid asset) =>
        DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityType == "Asset" && a.EntityId == asset).ToListAsync());

    private static async Task<JsonElement> MatrixAsync(HttpClient c) => await Ok(await c.GetAsync("/api/settings/health"));

    private static async Task<HttpResponseMessage> SaveHealthAsync(HttpClient c, JsonElement current, Action<Dictionary<string, object?>> change)
    {
        var body = new Dictionary<string, object?>
        {
            ["weights"] = current.GetProperty("weights").EnumerateArray().Select(w => w.GetInt32()).ToArray(),
            ["matrix"] = current.GetProperty("matrix").EnumerateArray().Select(m => m.GetString()).ToArray(),
            ["mrrFlagPercent"] = current.GetProperty("mrrFlagPercent").GetInt32(),
        };
        change(body);
        return await c.PutAsJsonAsync("/api/settings/health", body);
    }

    [SkippableFact]
    public async Task Assessing_sets_the_level_from_the_matrix()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);

        var r = await Ok(await Assess(o.Admin, a, production: 4, likelihood: 3)); // p = 12
        Assert.Equal(("High", true, 4), (Level(r), r.GetProperty("assessed").GetBoolean(), r.GetProperty("consequence").GetInt32()));

        var detail = await DetailAsync(o.Admin, a);
        Assert.Equal("High", Level(detail));
        Assert.True(detail.GetProperty("assessed").GetBoolean());
        Assert.Equal((4, 3), (detail.GetProperty("productionConsequence").GetInt32(), detail.GetProperty("failureLikelihood").GetInt32()));
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("safetyConsequence").ValueKind);

        var changes = (await AuditAsync(a)).Where(e => e.Action == "Updated" && e.Changes != null && e.Changes.Contains("Criticality")).ToList();
        Assert.Single(changes);
        Assert.Contains("High", changes[0].Changes);
    }

    [SkippableFact]
    public async Task The_highest_rated_axis_is_the_consequence()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);
        var r = await Ok(await Assess(o.Admin, a, safety: 5, production: 2, likelihood: 4)); // 5 x 4 = 20
        Assert.Equal(("Critical", 5), (Level(r), r.GetProperty("consequence").GetInt32()));
    }

    [SkippableFact]
    public async Task Clearing_keeps_the_level_as_hand_set()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);
        await Ok(await Assess(o.Admin, a, production: 4, likelihood: 3));

        var cleared = await Ok(await Assess(o.Admin, a));
        Assert.Equal(("High", false), (Level(cleared), cleared.GetProperty("assessed").GetBoolean()));
        var detail = await DetailAsync(o.Admin, a);
        Assert.False(detail.GetProperty("assessed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("failureLikelihood").ValueKind);

        // Hand-set again: the form's level now sticks.
        var form = new { assetNumber = detail.GetProperty("assetNumber").GetString(), name = "Pump", siteId = o.Site, status = "Active", criticality = "Low", warrantyType = "None", rowVersion = detail.GetProperty("rowVersion").GetString() };
        await Ok(await o.Admin.PutAsJsonAsync($"/api/assets/{a}", form));
        Assert.Equal("Low", Level(await DetailAsync(o.Admin, a)));
    }

    [SkippableFact]
    public async Task A_rating_of_6_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);
        var english = await Bad(await Assess(o.Admin, a, production: 6, likelihood: 3));
        Assert.Contains("Choose a rating from 1 to 5.", english);
        Assert.Contains("Choose a rating from 1 to 5.", await Bad(await Assess(o.Admin, a, safety: 0, likelihood: 3)));
        Assert.Contains("Choose a rating from 1 to 5.", await Bad(await Assess(o.Admin, a, production: 3, likelihood: 9)));

        var arabic = await BilingualEditTests.SendAsync(o.Admin, HttpMethod.Put, $"/api/assets/{a}/criticality", "ar", new { production = 6, likelihood = 3 });
        Assert.Contains("اختر تقييمًا من 1 إلى 5.", await Bad(arabic));
        Assert.Equal("Low", Level(await DetailAsync(o.Admin, a)));
    }

    [SkippableFact]
    public async Task Asset_form_save_keeps_the_assessed_level()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);
        await Ok(await Assess(o.Admin, a, production: 4, likelihood: 3));
        var detail = await DetailAsync(o.Admin, a);

        await Ok(await o.Admin.PutAsJsonAsync($"/api/assets/{a}", new
        {
            assetNumber = detail.GetProperty("assetNumber").GetString(), name = "Pump renamed", siteId = o.Site, status = "Active", criticality = "Low", warrantyType = "None", rowVersion = detail.GetProperty("rowVersion").GetString(),
        }));
        var after = await DetailAsync(o.Admin, a);
        Assert.Equal(("High", "Pump renamed"), (Level(after), after.GetProperty("name").GetString()));
    }

    [SkippableFact]
    public async Task Bulk_set_criticality_keeps_assessed_assets()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var assessed = await AssetAsync(o.Admin, o.Site, "Assessed");
        var plain = await AssetAsync(o.Admin, o.Site, "Plain");
        await Ok(await Assess(o.Admin, assessed, production: 4, likelihood: 3));

        var r = await Ok(await o.Admin.PostAsJsonAsync("/api/assets/bulk", new { ids = new[] { assessed, plain }, criticality = "Critical" }));
        Assert.Equal((2, 1), (r.GetProperty("updated").GetInt32(), r.GetProperty("keptAssessed").GetInt32()));
        Assert.Equal(("High", "Critical"), (Level(await DetailAsync(o.Admin, assessed)), Level(await DetailAsync(o.Admin, plain))));

        var statusOnly = await Ok(await o.Admin.PostAsJsonAsync("/api/assets/bulk", new { ids = new[] { assessed }, status = "Inactive" }));
        Assert.Equal(0, statusOnly.GetProperty("keptAssessed").GetInt32());
    }

    [SkippableFact]
    public async Task Import_update_keeps_the_assessed_level()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);
        var number = (await DetailAsync(o.Admin, a)).GetProperty("assetNumber").GetString();
        await Ok(await Assess(o.Admin, a, production: 4, likelihood: 3));

        await RunAsync(o.Admin, Book(new Sheet("Assets", ["Asset number", "Name", "Criticality"], [number, "Pump imported", "Low"])));
        var after = await DetailAsync(o.Admin, a);
        Assert.Equal(("High", "Pump imported"), (Level(after), after.GetProperty("name").GetString()));
    }

    [SkippableFact]
    public async Task Bulk_assess_applies_to_visible_assets_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var other = await SecondSiteAsync(o.Admin);
        var mine = await AssetAsync(o.Admin, o.Site, "Mine");
        var theirs = await AssetAsync(o.Admin, other, "Theirs");
        var limited = await UserAsync(fx, o.Admin, "Administrator", [o.Site]);

        var r = await Ok(await limited.Client.PostAsJsonAsync("/api/assets/criticality/bulk", new { ids = new[] { mine, theirs }, production = 4, likelihood = 3 }));
        Assert.Equal(1, r.GetProperty("updated").GetInt32());
        Assert.Equal(("High", "Low"), (Level(await DetailAsync(o.Admin, mine)), Level(await DetailAsync(o.Admin, theirs))));
        Assert.False((await DetailAsync(o.Admin, theirs)).GetProperty("assessed").GetBoolean());
    }

    [SkippableFact]
    public async Task Bulk_assess_over_500_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var many = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToArray();
        Assert.Contains("Choose between 1 and 500 assets.", await Bad(await o.Admin.PostAsJsonAsync("/api/assets/criticality/bulk", new { ids = many, production = 4, likelihood = 3 })));
        Assert.Contains("Choose between 1 and 500 assets.", await Bad(await o.Admin.PostAsJsonAsync("/api/assets/criticality/bulk", new { ids = Array.Empty<Guid>(), production = 4, likelihood = 3 })));
        Assert.Contains("Choose a rating from 1 to 5.", await Bad(await o.Admin.PostAsJsonAsync("/api/assets/criticality/bulk", new { ids = new[] { Guid.NewGuid() }, production = 7, likelihood = 3 })));
    }

    [SkippableFact]
    public async Task Matrix_change_relevels_with_history()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);
        await Ok(await Assess(o.Admin, a, production: 4, likelihood: 3)); // cell (c 4, l 3): High
        var settings = await MatrixAsync(o.Admin);
        Assert.Equal("High", settings.GetProperty("matrix")[(3 - 1) * 5 + (4 - 1)].GetString());

        var saved = await Ok(await SaveHealthAsync(o.Admin, settings, b => ((string?[])b["matrix"]!)[(3 - 1) * 5 + (4 - 1)] = "Critical"));
        Assert.Equal(1, saved.GetProperty("relevelled").GetInt32());
        Assert.True(saved.GetProperty("recalculated").GetProperty("assets").GetInt32() >= 1);
        Assert.Equal("Critical", Level(await DetailAsync(o.Admin, a)));

        var entries = await AuditAsync(a);
        Assert.Contains(entries, e => e.Action == "Updated" && e.Source == "Settings" && e.UserId == o.AdminId && e.Changes!.Contains("Critical"));
        var events = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(e => e.TenantId == o.Tenant && e.Action == "SettingsChanged").Select(e => e.Changes).ToListAsync());
        Assert.Contains(events, c => c!.Contains("settings.health"));
        // The health row follows at once: consequence 4, the matrix level is Critical.
        var row = await DbAsync(fx, db => db.AssetHealth.IgnoreQueryFilters().AsNoTracking().SingleAsync(h => h.AssetId == a));
        Assert.Equal((byte)4, row.Consequence);
        Assert.Equal(Criticality.Critical, row.Criticality);

        // Saving the same matrix again changes nothing.
        var again = await Ok(await SaveHealthAsync(o.Admin, await MatrixAsync(o.Admin), _ => { }));
        Assert.Equal(0, again.GetProperty("relevelled").GetInt32());
    }

    [SkippableFact]
    public async Task All_zero_weights_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var settings = await MatrixAsync(o.Admin);
        Assert.Equal([3, 2, 3, 2, 1, 2, 1, 1], settings.GetProperty("weights").EnumerateArray().Select(w => w.GetInt32()));
        Assert.Contains("Give at least one contributor a weight.", await Bad(await SaveHealthAsync(o.Admin, settings, b => b["weights"] = new int[8])));
        Assert.Contains("Weights run from 0 to 10.", await Bad(await SaveHealthAsync(o.Admin, settings, b => b["weights"] = new[] { 3, 2, 3, 2, 1, 2, 1, 11 })));
        Assert.Contains("Weights run from 0 to 10.", await Bad(await SaveHealthAsync(o.Admin, settings, b => b["weights"] = new[] { 3, 2, 3, -1, 1, 2, 1, 1 })));
        Assert.Contains("The matrix needs 25 cells, each a level.", await Bad(await SaveHealthAsync(o.Admin, settings, b => b["matrix"] = new[] { "Low" })));
        Assert.Contains("The matrix needs 25 cells, each a level.", await Bad(await SaveHealthAsync(o.Admin, settings, b => b["matrix"] = Enumerable.Repeat((object)99, 25).ToArray())));
        Assert.Contains("Enter between 1 and 500 per cent.", await Bad(await SaveHealthAsync(o.Admin, settings, b => b["mrrFlagPercent"] = 0)));
        Assert.Contains("Enter between 1 and 500 per cent.", await Bad(await SaveHealthAsync(o.Admin, settings, b => b["mrrFlagPercent"] = 501)));

        var arabic = await BilingualEditTests.SendAsync(o.Admin, HttpMethod.Put, "/api/settings/health", "ar", new { weights = new int[8], matrix = settings.GetProperty("matrix").EnumerateArray().Select(m => m.GetString()).ToArray(), mrrFlagPercent = 30 });
        Assert.Contains("أعطِ وزنًا لعنصر واحد على الأقل.", await Bad(arabic));
        Assert.Equal([3, 2, 3, 2, 1, 2, 1, 1], (await MatrixAsync(o.Admin)).GetProperty("weights").EnumerateArray().Select(w => w.GetInt32()));
    }

    [SkippableFact]
    public async Task Weights_and_threshold_save_and_recalculate()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await AssetAsync(o.Admin, o.Site);
        var saved = await Ok(await SaveHealthAsync(o.Admin, await MatrixAsync(o.Admin), b => { b["weights"] = new[] { 0, 2, 3, 2, 1, 2, 1, 1 }; b["mrrFlagPercent"] = 45; }));
        Assert.Equal(0, saved.GetProperty("relevelled").GetInt32());
        Assert.Equal(1, saved.GetProperty("recalculated").GetProperty("assets").GetInt32());
        var after = await MatrixAsync(o.Admin);
        Assert.Equal((0, 45), (after.GetProperty("weights")[0].GetInt32(), after.GetProperty("mrrFlagPercent").GetInt32()));
        var row = await DbAsync(fx, db => db.AssetHealth.IgnoreQueryFilters().AsNoTracking().SingleAsync(h => h.TenantId == o.Tenant));
        Assert.Equal("0,2,3,2,1,2,1,1", row.Weights);
    }

    [SkippableFact]
    public async Task The_general_settings_page_keeps_the_health_settings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await SaveHealthAsync(o.Admin, await MatrixAsync(o.Admin), b => { b["weights"] = new[] { 5, 2, 3, 2, 1, 2, 1, 1 }; b["mrrFlagPercent"] = 45; }));

        var page = await Ok(await o.Admin.GetAsync("/api/settings"));
        var stored = page.GetProperty("settings");
        // The page sends everything back with its own edit, health left out...
        var leftOut = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stored.GetRawText())!;
        leftOut.Remove("health");
        await Ok(await o.Admin.PutAsJsonAsync("/api/settings", new { name = "Loop Co", settings = leftOut }));
        var after = await MatrixAsync(o.Admin);
        Assert.Equal((5, 45), (after.GetProperty("weights")[0].GetInt32(), after.GetProperty("mrrFlagPercent").GetInt32()));

        // ... or with different values.
        var different = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stored.GetRawText())!;
        different["health"] = JsonSerializer.SerializeToElement(new { weights = new[] { 1, 1, 1, 1, 1, 1, 1, 1 }, matrix = Enumerable.Repeat("Low", 25), mrrFlagPercent = 99 });
        await Ok(await o.Admin.PutAsJsonAsync("/api/settings", new { name = "Loop Co", settings = different }));
        after = await MatrixAsync(o.Admin);
        Assert.Equal((5, 45, "High"), (after.GetProperty("weights")[0].GetInt32(), after.GetProperty("mrrFlagPercent").GetInt32(), after.GetProperty("matrix")[(3 - 1) * 5 + (4 - 1)].GetString()));
    }

    [SkippableFact]
    public async Task Settings_need_settings_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var settings = await MatrixAsync(o.Admin);
        var viewer = await UserAsync(fx, o.Admin, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync("/api/settings/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveHealthAsync(viewer.Client, settings, _ => { })).StatusCode);
        // Rating assets needs assets.edit.
        var a = await AssetAsync(o.Admin, o.Site);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assess(viewer.Client, a, production: 4, likelihood: 3)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PutAsJsonAsync($"/api/assets/{a}/health-inputs", new { replacementCost = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsync($"/api/assets/{a}/health/refresh", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Assessing_refreshes_the_health_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site); // Low: consequence 2 until rated
        await Ok(await o.Admin.PostAsync($"/api/assets/{a}/health/refresh", null));
        Assert.Equal((byte)2, (await RowAsync(a)).Consequence);

        await Ok(await Assess(o.Admin, a, production: 4, likelihood: 3));
        var row = await RowAsync(a);
        Assert.Equal(((byte)4, Criticality.High), (row.Consequence, row.Criticality));

        // Bulk assessment refreshes its assets too.
        await Ok(await o.Admin.PostAsJsonAsync("/api/assets/criticality/bulk", new { ids = new[] { a }, safety = 5, likelihood = 1 }));
        Assert.Equal((byte)5, (await RowAsync(a)).Consequence);
    }

    [SkippableFact]
    public async Task Refresh_scores_an_asset_with_no_row_yet()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);
        Assert.Null(await DbAsync(fx, db => db.AssetHealth.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(h => h.AssetId == a)));
        var r = await Ok(await o.Admin.PostAsync($"/api/assets/{a}/health/refresh", null));
        Assert.Equal(1, r.GetProperty("assets").GetInt32());
        Assert.NotNull(await DbAsync(fx, db => db.AssetHealth.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(h => h.AssetId == a)));
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.PostAsync($"/api/assets/{Guid.NewGuid()}/health/refresh", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Health_inputs_ranges()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var a = await AssetAsync(o.Admin, o.Site);
        var url = $"/api/assets/{a}/health-inputs";

        Assert.Contains("Enter a cost of 0 or more.", await Bad(await o.Admin.PutAsJsonAsync(url, new { replacementCost = -1, ageAdjustYears = 0 })));
        Assert.Contains("Enter between −50 and 50 years.", await Bad(await o.Admin.PutAsJsonAsync(url, new { replacementCost = 100, ageAdjustYears = 50.5 })));
        Assert.Contains("Enter between −50 and 50 years.", await Bad(await o.Admin.PutAsJsonAsync(url, new { ageAdjustYears = -51 })));
        var arabic = await BilingualEditTests.SendAsync(o.Admin, HttpMethod.Put, url, "ar", new { replacementCost = -1 });
        Assert.Contains("أدخل تكلفة 0 أو أكثر.", await Bad(arabic));

        var ok = await Ok(await o.Admin.PutAsJsonAsync(url, new { replacementCost = 25000.5m, ageAdjustYears = -3 }));
        Assert.Equal((25000.5m, -3m), (ok.GetProperty("replacementCost").GetDecimal(), ok.GetProperty("ageAdjustYears").GetDecimal()));
        var row = await RowAsync(a); // refreshed in the same request
        Assert.Equal(25000.5m, JsonDocument.Parse(row.Facts).RootElement.GetProperty("replacementCost").GetDecimal());
        var detail = await DetailAsync(o.Admin, a);
        Assert.Equal((25000.5m, -3m), (detail.GetProperty("replacementCost").GetDecimal(), detail.GetProperty("ageAdjustYears").GetDecimal()));
        Assert.Contains((await AuditAsync(a)), e => e.Action == "Updated" && e.Changes!.Contains("ReplacementCost"));

        // The ends are allowed, and empty clears.
        await Ok(await o.Admin.PutAsJsonAsync(url, new { replacementCost = 0, ageAdjustYears = 50 }));
        await Ok(await o.Admin.PutAsJsonAsync(url, new { ageAdjustYears = -50 }));
        var cleared = await Ok(await o.Admin.PutAsJsonAsync(url, new { }));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (cleared.GetProperty("replacementCost").ValueKind, cleared.GetProperty("ageAdjustYears").ValueKind));
    }

    private Task<AssetHealth> RowAsync(Guid asset) => DbAsync(fx, db => db.AssetHealth.IgnoreQueryFilters().AsNoTracking().SingleAsync(h => h.AssetId == asset));
}
