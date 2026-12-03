using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Specifications;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.32.0 (Task 12): the asset list's specification filter, sort and export (rulings R22 to R24).</summary>
public class SpecFilterTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [Fact]
    public void Parse_reads_the_three_forms()
    {
        Assert.Equal(new SpecRange("power_kw", 15m, 22m), SpecQuery.Parse("power_kw:15..22"));
        Assert.Equal(new SpecRange("power_kw", 15m, null), SpecQuery.Parse("power_kw:15.."));
        Assert.Equal(new SpecRange("power_kw", null, 22m), SpecQuery.Parse("power_kw:..22"));
        Assert.Equal(new SpecRange("power_kw", 1.5m, 2.5m), SpecQuery.Parse("power_kw:1.5..2.5"));
        Assert.Equal(new SpecRange("temp", -5m, 10m), SpecQuery.Parse("temp:-5..10"));

        var choice = Assert.IsType<SpecChoice>(SpecQuery.Parse("insulation_class:=F|H"));
        Assert.Equal("insulation_class", choice.Key);
        Assert.Equal(["F", "H"], choice.Values);

        Assert.Equal(new SpecText("frame_size", "132"), SpecQuery.Parse("frame_size:~132"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("power_kw")]
    [InlineData(":15..22")]
    [InlineData("power_kw:")]
    [InlineData("power_kw:abc")]
    [InlineData("power_kw:15")]
    [InlineData("power_kw:..")]
    [InlineData("power_kw:22..15")]
    [InlineData("power_kw:=")]
    [InlineData("power_kw:=||")]
    [InlineData("power_kw:~")]
    [InlineData("power kw:1..2")]
    [InlineData("power_kw:99999999999999999999999999999999..1")]
    [InlineData("power_kw:1..99999999999999999999999999999999")]
    public void Parse_rejects_junk(string raw)
    {
        Assert.Null(SpecQuery.Parse(raw));
        Assert.Null(SpecQuery.ParseAll([raw]));
        Assert.NotNull(SpecQuery.Check(["power_kw:1..2", raw]));
    }

    [Fact]
    public void Test_reads_values_the_way_ratings_are_read()
    {
        var range = new SpecRange("volts", 380m, 415m);
        Assert.True(SpecQuery.Test(range, "400/690"));
        Assert.True(SpecQuery.Test(range, "380..415"));
        Assert.True(SpecQuery.Test(range, "400"));
        Assert.False(SpecQuery.Test(range, "690"));
        Assert.False(SpecQuery.Test(range, "220..240"));
        Assert.False(SpecQuery.Test(range, "15 kW"));
        Assert.False(SpecQuery.Test(range, ""));
        Assert.False(SpecQuery.Test(range, null));
        Assert.True(SpecQuery.Test(new SpecChoice("c", ["F", "H"]), " h "));
        Assert.False(SpecQuery.Test(new SpecChoice("c", ["F", "H"]), "B"));
        Assert.True(SpecQuery.Test(new SpecText("f", "132"), "IEC 132M"));
        Assert.True(SpecQuery.Test(new SpecText("f", "iec"), "IEC 132M"));
        Assert.False(SpecQuery.Test(new SpecText("f", "160"), "IEC 132M"));
    }

    private static Task<HttpResponseMessage> FieldAsync(HttpClient c, string key, string type, bool spec, string? unit = null) =>
        c.PostAsJsonAsync("/api/custom-fields", new { entityType = "Asset", key, label = key, dataType = type, isRequired = false, sortOrder = 1, showInList = false,
            isSpecification = spec, unit, labelAr = spec ? "حقل" : null });

    private static async Task<Guid> MakeAsync(HttpClient c, Guid site, string number, Dictionary<string, string?>? custom = null)
    {
        var made = await Ok(await c.PostAsJsonAsync("/api/assets", new Dictionary<string, object?>
        {
            ["assetNumber"] = number, ["name"] = "Unit " + number, ["siteId"] = site, ["status"] = "Active", ["criticality"] = "Medium", ["warrantyType"] = "None",
            ["customFields"] = custom,
        }));
        return Id(made);
    }

    private static async Task<List<string>> NumbersAsync(HttpClient c, string query)
    {
        var page = await Ok(await c.GetAsync("/api/assets?pageSize=100&" + query));
        return page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("assetNumber").GetString()!).ToList();
    }

    private async Task<Loop.Org> SpecOrgAsync()
    {
        var org = await OrgAsync(fx);
        await Ok(await FieldAsync(org.Admin, "power_kw", "Number", spec: true, unit: "kW"));
        await Ok(await FieldAsync(org.Admin, "volts", "Number", spec: true, unit: "V"));
        await Ok(await FieldAsync(org.Admin, "insulation_class", "Text", spec: true));
        await Ok(await FieldAsync(org.Admin, "frame_size", "Text", spec: true));
        await Ok(await FieldAsync(org.Admin, "notes", "Text", spec: false));
        return org;
    }

    [SkippableFact]
    public async Task Range_matches_singles_pairs_and_overlapping_ranges()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        await MakeAsync(org.Admin, org.Site, "V-PAIR", new() { ["volts"] = "400/690" });
        await MakeAsync(org.Admin, org.Site, "V-RANGE", new() { ["volts"] = "380..415" });
        await MakeAsync(org.Admin, org.Site, "V-ONE", new() { ["volts"] = "400" });
        await MakeAsync(org.Admin, org.Site, "V-HIGH", new() { ["volts"] = "690" });
        await MakeAsync(org.Admin, org.Site, "V-LOW", new() { ["volts"] = "220..240" });
        await MakeAsync(org.Admin, org.Site, "V-NONE");

        var found = await NumbersAsync(org.Admin, "spec=volts:380..415&sort=assetNumber");
        Assert.Equal(["V-ONE", "V-PAIR", "V-RANGE"], found);
        Assert.Equal(["V-HIGH", "V-PAIR"], await NumbersAsync(org.Admin, "spec=volts:500..&sort=assetNumber"));
        Assert.Equal(["V-LOW"], await NumbersAsync(org.Admin, "spec=volts:..300&sort=assetNumber"));
    }

    [SkippableFact]
    public async Task Several_terms_must_all_hold()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        await MakeAsync(org.Admin, org.Site, "S-BOTH", new() { ["power_kw"] = "18", ["volts"] = "400/690" });
        await MakeAsync(org.Admin, org.Site, "S-POWER", new() { ["power_kw"] = "18", ["volts"] = "220" });
        await MakeAsync(org.Admin, org.Site, "S-VOLTS", new() { ["power_kw"] = "45", ["volts"] = "400" });

        Assert.Equal(["S-BOTH"], await NumbersAsync(org.Admin, "spec=power_kw:15..22&spec=volts:380..415"));
        Assert.Equal(["S-BOTH", "S-POWER"], (await NumbersAsync(org.Admin, "spec=power_kw:15..22")).Order().ToList());
        Assert.Empty(await NumbersAsync(org.Admin, "spec=power_kw:15..22&spec=volts:800.."));
    }

    [SkippableFact]
    public async Task Filter_ignores_unparseable_values()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        var good = await MakeAsync(org.Admin, org.Site, "U-GOOD", new() { ["power_kw"] = "18" });
        var words = await MakeAsync(org.Admin, org.Site, "U-WORDS", new() { ["power_kw"] = "18" });
        var blank = await MakeAsync(org.Admin, org.Site, "U-BLANK", new() { ["power_kw"] = "18" });
        await MakeAsync(org.Admin, org.Site, "U-MISSING");
        // The form refuses these on number fields, so they are written the way an old import or a changed field could leave them.
        await DbAsync(fx, async db =>
        {
            foreach (var (id, text) in new[] { (words, "15 kW"), (blank, "") })
            {
                var a = await db.Assets.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
                a.CustomFields = new Dictionary<string, string?>(a.CustomFields) { ["power_kw"] = text };
            }
            await db.SaveChangesAsync();
            return 0;
        });

        Assert.Equal(["U-GOOD"], await NumbersAsync(org.Admin, "spec=power_kw:..100"));
        Assert.Equal(["U-GOOD"], await NumbersAsync(org.Admin, "spec=power_kw:10.."));
        Assert.NotEqual(Guid.Empty, good);
    }

    [SkippableFact]
    public async Task Choice_and_text_terms()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        await MakeAsync(org.Admin, org.Site, "C-F", new() { ["insulation_class"] = "F", ["frame_size"] = "IEC 132M" });
        await MakeAsync(org.Admin, org.Site, "C-H", new() { ["insulation_class"] = "h", ["frame_size"] = "IEC 160L" });
        await MakeAsync(org.Admin, org.Site, "C-B", new() { ["insulation_class"] = "B", ["frame_size"] = "NEMA 143T" });
        await MakeAsync(org.Admin, org.Site, "C-NONE");

        Assert.Equal(["C-F", "C-H"], (await NumbersAsync(org.Admin, "spec=insulation_class:=F|H")).Order().ToList());
        Assert.Equal(["C-B"], await NumbersAsync(org.Admin, "spec=insulation_class:=b"));
        Assert.Equal(["C-F"], await NumbersAsync(org.Admin, "spec=frame_size:~132"));
        Assert.Equal(["C-F", "C-H"], (await NumbersAsync(org.Admin, "spec=frame_size:~iec")).Order().ToList());
        Assert.Equal(["C-F"], await NumbersAsync(org.Admin, "spec=frame_size:~iec&spec=insulation_class:=F|B"));
    }

    [SkippableFact]
    public async Task Terms_on_other_keys_match_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        await MakeAsync(org.Admin, org.Site, "K-ONE", new() { ["power_kw"] = "18", ["notes"] = "see manual" });

        Assert.Empty(await NumbersAsync(org.Admin, "spec=notes:~manual"));      // an ordinary custom field
        Assert.Empty(await NumbersAsync(org.Admin, "spec=gone_field:=x"));      // a deleted or never-defined key
        Assert.Empty(await NumbersAsync(org.Admin, "spec=power_kw:..100&spec=gone_field:~x"));
        Assert.Equal(["K-ONE"], await NumbersAsync(org.Admin, "spec=power_kw:..100"));
    }

    [SkippableFact]
    public async Task Unreadable_terms_are_refused_by_the_list_and_the_export()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        foreach (var url in new[] { "/api/assets?spec=power_kw:22..15", "/api/assets?spec=junk", "/api/assets?spec=power_kw:99999999999999999999999999999999..", "/api/assets?spec=power_kw:..&spec=volts:1..2",
                                    "/api/assets/export?format=csv&spec=power_kw:22..15", "/api/assets/export?format=csv&spec=junk" })
        {
            var body = await Bad(await org.Admin.GetAsync(url));
            using var json = JsonDocument.Parse(body);
            Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("spec", out var spec), url + ": " + body);
            Assert.Contains("range (15..22)", spec[0].GetString());
        }
    }

    [SkippableFact]
    public async Task Export_follows_the_filter_and_the_sort()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        await MakeAsync(org.Admin, org.Site, "X-ONE", new() { ["power_kw"] = "30" });
        await MakeAsync(org.Admin, org.Site, "X-TWO", new() { ["power_kw"] = "18" });
        await MakeAsync(org.Admin, org.Site, "X-THREE", new() { ["power_kw"] = "7.5" });
        await MakeAsync(org.Admin, org.Site, "X-NONE");

        var res = await org.Admin.GetAsync("/api/assets/export?format=csv&c=assetNumber&c=customFields.power_kw&t=No&t=Power%20(kW)&spec=power_kw:5..40&sort=cf_power_kw&dir=asc");
        var csv = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, csv);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().TrimStart('﻿')).ToList();
        Assert.StartsWith("No,", lines[0]);
        Assert.Equal(["X-THREE", "X-TWO", "X-ONE"], lines.Skip(1).Select(l => l.Split(',')[0]).ToList());
        Assert.DoesNotContain("X-NONE", csv);
    }

    [SkippableFact]
    public async Task Spec_sort_orders_by_first_value_and_puts_blanks_last()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        await MakeAsync(org.Admin, org.Site, "O-01", new() { ["power_kw"] = "22" });
        await MakeAsync(org.Admin, org.Site, "O-02", new() { ["power_kw"] = "5" });
        await MakeAsync(org.Admin, org.Site, "O-03");
        await MakeAsync(org.Admin, org.Site, "O-04", new() { ["power_kw"] = "10" });
        var words = await MakeAsync(org.Admin, org.Site, "O-05", new() { ["power_kw"] = "10" });
        await MakeAsync(org.Admin, org.Site, "O-06", new() { ["power_kw"] = "15/30" });
        await MakeAsync(org.Admin, org.Site, "O-07", new() { ["power_kw"] = "9.5" });
        var empty = await MakeAsync(org.Admin, org.Site, "O-08", new() { ["power_kw"] = "1" });
        await MakeAsync(org.Admin, org.Site, "O-09", new() { ["power_kw"] = "12..14" });
        await DbAsync(fx, async db =>
        {
            foreach (var (id, text) in new[] { (words, "15 kW"), (empty, "") })
            {
                var a = await db.Assets.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
                a.CustomFields = new Dictionary<string, string?>(a.CustomFields) { ["power_kw"] = text };
            }
            await db.SaveChangesAsync();
            return 0;
        });

        // First value (low end of a range); ties by asset number; blank, missing and unreadable values last, in both directions.
        var blanks = new[] { "O-03", "O-05", "O-08" };
        string[] ascending = ["O-02", "O-07", "O-04", "O-09", "O-06", "O-01", .. blanks];
        string[] descending = ["O-01", "O-06", "O-09", "O-04", "O-07", "O-02", .. blanks];
        Assert.Equal(ascending, await NumbersAsync(org.Admin, "sort=cf_power_kw&dir=asc"));
        Assert.Equal(descending, await NumbersAsync(org.Admin, "sort=cf_power_kw&dir=desc"));

        // Paging is stable: the pages together are the whole order, with nothing repeated or lost.
        foreach (var (dir, expected) in new[] { ("asc", ascending), ("desc", descending) })
        foreach (var size in new[] { 2, 4 })
        {
            var seen = new List<string>();
            for (var page = 1; page <= 9; page++)
            {
                var res = await Ok(await org.Admin.GetAsync($"/api/assets?sort=cf_power_kw&dir={dir}&page={page}&pageSize={size}"));
                Assert.Equal(expected.Length, res.GetProperty("total").GetInt32());
                seen.AddRange(res.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("assetNumber").GetString()!));
            }
            Assert.Equal(expected, seen);
        }

        // A sort on a field that is not a specification number keeps today's way (by asset number).
        Assert.Equal(["O-01", "O-02"], (await NumbersAsync(org.Admin, "sort=cf_notes")).Take(2).ToList());
    }

    [SkippableFact]
    public async Task Filter_respects_site_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SpecOrgAsync();
        var away = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Away", isActive = true })));
        await MakeAsync(org.Admin, org.Site, "L-HOME", new() { ["power_kw"] = "18" });
        await MakeAsync(org.Admin, away, "L-AWAY", new() { ["power_kw"] = "18" });
        await MakeAsync(org.Admin, away, "L-AWAY-2", new() { ["power_kw"] = "3" });
        var tech = await UserAsync(fx, org.Admin, "Technician", [org.Site]);

        Assert.Equal(["L-AWAY", "L-HOME"], (await NumbersAsync(org.Admin, "spec=power_kw:15..22")).Order().ToList());
        Assert.Equal(["L-HOME"], await NumbersAsync(tech.Client, "spec=power_kw:15..22"));
        Assert.Equal(["L-HOME"], await NumbersAsync(tech.Client, "sort=cf_power_kw&dir=desc"));
        var paged = await Ok(await tech.Client.GetAsync("/api/assets?sort=cf_power_kw&page=1&pageSize=5"));
        Assert.Equal(1, paged.GetProperty("total").GetInt32());
    }
}
