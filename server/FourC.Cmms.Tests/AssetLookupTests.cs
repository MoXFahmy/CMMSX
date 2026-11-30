using System.Net.Http.Json;
using System.Text.Json;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.PlaceRulesTests;

namespace FourC.Cmms.Tests;

/// <summary>0.29.5: the asset picker's list knows the location tree and the component tree, pages past thirty, and respects who is asking.</summary>
public class AssetLookupTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<List<JsonElement>> LookupAsync(HttpClient c, string query) =>
        (await Ok(await c.GetAsync("/api/assets/lookup?" + query))).EnumerateArray().ToList();

    private static List<Guid> Ids(IEnumerable<JsonElement> rows) => rows.Select(r => r.GetProperty("id").GetGuid()).ToList();

    private static async Task<JsonElement> MakeAsync(Tree t, string name, Guid loc, Guid? parent = null) =>
        await Ok(await t.Admin.PostAsJsonAsync("/api/assets", new { name, siteId = t.Site, locationId = loc, parentAssetId = parent, status = "Active", criticality = "Low", warrantyType = "None" }));

    [SkippableFact]
    public async Task Lookup_by_location_includes_places_below_it_and_nothing_else()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var ids = Ids(await LookupAsync(t.Admin, $"locationId={t.B1}"));
        Assert.Equal([t.AssetR1], ids);
        Assert.DoesNotContain(t.AssetB2, ids);
        Assert.DoesNotContain(t.AssetS2, ids);
    }

    [SkippableFact]
    public async Task Lookup_lists_components_under_their_parent()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var line = Id(await MakeAsync(t, "Line", t.R1));
        var gearbox = Id(await MakeAsync(t, "Gearbox", t.R1, line));
        var motor = Id(await MakeAsync(t, "Motor", t.R1, gearbox));
        var rows = await LookupAsync(t.Admin, $"locationId={t.R1}");
        var ours = rows.Where(r => new[] { line, gearbox, motor }.Contains(r.GetProperty("id").GetGuid())).ToList();
        Assert.Equal([line, gearbox, motor], Ids(ours));
        Assert.Equal([0, 1, 2], ours.Select(r => r.GetProperty("depth").GetInt32()));
    }

    [SkippableFact]
    public async Task Lookup_pages_past_thirty()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        for (var i = 0; i < 34; i++) await MakeAsync(t, $"Unit {i}", t.R1); // plus AC R1 already there: 35
        var first = Ids(await LookupAsync(t.Admin, $"locationId={t.R1}&offset=0"));
        var second = Ids(await LookupAsync(t.Admin, $"locationId={t.R1}&offset=30"));
        Assert.Equal(30, first.Count);
        Assert.Equal(5, second.Count);
        Assert.Empty(first.Intersect(second));
    }

    [SkippableFact]
    public async Task Search_stays_inside_the_location()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        Assert.Equal([t.AssetR1], Ids(await LookupAsync(t.Admin, $"locationId={t.B1}&search=AC")));
    }

    [SkippableFact]
    public async Task Search_shows_the_parent_of_a_component()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var gearbox = await MakeAsync(t, "Gearbox", t.R1);
        await MakeAsync(t, "Motor", t.R1, Id(gearbox));
        var rows = await LookupAsync(t.Admin, "search=Motor");
        var motor = Assert.Single(rows);
        Assert.Equal(gearbox.GetProperty("assetNumber").GetString(), motor.GetProperty("parentNumber").GetString());
        Assert.Equal(0, motor.GetProperty("depth").GetInt32());
    }

    [SkippableFact]
    public async Task Lookup_returns_site_name_and_location_path()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var row = (await LookupAsync(t.Admin, $"siteId={t.Site}")).Single(r => r.GetProperty("id").GetGuid() == t.AssetR1);
        Assert.Equal("Site", row.GetProperty("siteName").GetString());
        Assert.Equal("B1 › F1 › R1", row.GetProperty("locationPath").GetString());
    }

    [SkippableFact]
    public async Task Lookup_respects_the_person_access()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await TreeAsync(fx);
        var (branch, _) = await SiteAccessTests.UserAsync(fx, t.Admin, "Maintenance Manager", [t.Site], [t.B1]);
        Assert.Equal([t.AssetR1], Ids(await LookupAsync(branch, $"siteId={t.Site}")));
        var (other, _) = await SiteAccessTests.UserAsync(fx, t.Admin, "Maintenance Manager", [t.Site2]);
        Assert.Empty(await LookupAsync(other, $"siteId={t.Site}"));
        Assert.Equal([t.AssetS2], Ids(await LookupAsync(other, $"siteId={t.Site2}")));
    }
}
