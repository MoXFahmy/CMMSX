using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Core.Maps;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ImportFiles;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>Shared helpers of the map import tests (0.42.0, Task 6).</summary>
internal static class MapImport
{
    public static readonly string[] SiteHeadings = ["Code", "Name", "Address", "City", "Country", "Time zone", "Active"];

    public static readonly string[] LocationHeadings =
        ["Site code", "Code", "Name", "Name (Arabic)", "Parent code", "Type", "Criticality", "Description", "Notes to technician", "Notes to technician (Arabic)", "Cost centre code", "Active"];

    public static readonly string[] AssetHeadings =
    [
        "Asset number", "Name", "Name (Arabic)", "Site code", "Location code", "Parent asset number", "Category code", "Status", "Criticality", "Manufacturer", "Model",
        "Serial number", "Barcode", "Operation number", "Commissioned on", "Disposed on", "Purchase price", "Current value", "Salvage value", "Expected life (years)",
        "Downtime cost per hour", "Warranty type", "Warranty expires on", "Warranty notes", "Description", "Notes", "Notes to technician", "Notes to technician (Arabic)",
        "Runs hours a day", "Runs on", "Cost centre code",
    ];

    public static List<string> Headings(byte[] workbook, string sheet) =>
        SpreadsheetReader.Read(new MemoryStream(workbook), "x.xlsx").Sheets.Single(s => s.Name == sheet).Rows[0].Select(h => h?.ToString() ?? "").ToList();

    public static async Task<byte[]> BytesAsync(HttpClient c, string url) => await (await c.GetAsync(url)).Content.ReadAsByteArrayAsync();

    public static async Task<JsonElement> GetAsync(HttpClient c, string url) => await OkAsync(await c.GetAsync(url));

    public static bool IsNull(JsonElement e, string name) => e.GetProperty(name).ValueKind == JsonValueKind.Null;
    public static double? Num(JsonElement e, string name) => IsNull(e, name) ? null : e.GetProperty(name).GetDouble();
    public static string? Str(JsonElement e, string name) => IsNull(e, name) ? null : e.GetProperty(name).GetString();
    public static DateTimeOffset? When(JsonElement e, string name) => IsNull(e, name) ? null : e.GetProperty(name).GetDateTimeOffset();

    public static async Task<Guid> NewAssetAsync(HttpClient c, Guid site, string number, string name, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["assetNumber"] = number, ["name"] = name, ["siteId"] = site, ["status"] = "Active", ["criticality"] = "High", ["warrantyType"] = "None",
        };
        foreach (var (k, v) in extra ?? []) body[k] = v;
        return Id(await OkAsync(await c.PostAsJsonAsync("/api/assets", body)));
    }

    public static Dictionary<string, object?> Place(double lat, double lng, string source = "Map", int? accuracy = null) => new()
    {
        ["managesPosition"] = true, ["latitude"] = lat, ["longitude"] = lng, ["positionSource"] = source, ["positionAccuracyM"] = accuracy,
    };

    public static Dictionary<string, object?> Linear(decimal start, decimal end, double[][]? line = null) => new()
    {
        ["managesLinear"] = true, ["startChainageKm"] = start, ["endChainageKm"] = end, ["linePoints"] = line,
    };

    public static readonly double[][] ThreePoints = [[30.0, 31.0], [30.0, 31.01], [30.01, 31.01]];

    public static Dictionary<string, object?> With(Dictionary<string, object?> a, Dictionary<string, object?> b)
    {
        var all = new Dictionary<string, object?>(a);
        foreach (var (k, v) in b) all[k] = v;
        return all;
    }

    /// <summary>The audit entries of one organization's sites, locations and assets that are updates.</summary>
    public static Task<int> UpdateEntriesAsync(ApiFixture fx, Guid tenant) =>
        DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().CountAsync(a => a.TenantId == tenant && a.Action == "Updated"
            && (a.EntityType == "Site" || a.EntityType == "Location" || a.EntityType == "Asset")));
}

/// <summary>The import's position, chainage and line columns on a server without a map style (the columns are accepted but not offered).</summary>
public class MapImportOffTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Pump = "A-PUMP";

    [SkippableFact]
    public async Task Templates_and_downloads_have_no_map_columns()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        foreach (var url in new[] { "/api/import/template", "/api/import/current" })
        {
            var book = await MapImport.BytesAsync(org.Admin, url);
            Assert.Equal(MapImport.SiteHeadings, MapImport.Headings(book, "Sites"));
            Assert.Equal(MapImport.LocationHeadings, MapImport.Headings(book, "Locations"));
            Assert.Equal(MapImport.AssetHeadings, MapImport.Headings(book, "Assets"));
        }
    }

    [SkippableFact]
    public async Task Map_columns_are_accepted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var result = await RunAsync(org.Admin, Book(
            new Sheet("Sites", ["Code", "Name", "Latitude", "Longitude"], ["S1", "Site", 30.5m, 31.5m]),
            new Sheet("Locations", ["Site code", "Code", "Name", "Latitude", "Longitude"], ["S1", "L1", "Hall", 30.11m, 31.22m]),
            new Sheet("Assets", ["Asset number", "Name", "Site code", "Latitude", "Longitude"], [Pump, "Pump", "S1", 30.05m, 31.24m])));
        Assert.Empty(ProblemsOf(SheetOf(result, "Sites")).Concat(ProblemsOf(SheetOf(result, "Locations"))).Concat(ProblemsOf(SheetOf(result, "Assets"))));

        var found = (await MapImport.GetAsync(org.Admin, $"/api/assets?search={Pump}")).GetProperty("items").EnumerateArray().Single();
        var asset = await MapImport.GetAsync(org.Admin, $"/api/assets/{Id(found)}");
        Assert.Equal((30.05, 31.24, "Import"), (MapImport.Num(asset, "latitude")!.Value, MapImport.Num(asset, "longitude")!.Value, MapImport.Str(asset, "positionSource")));
        Assert.True(MapImport.IsNull(asset, "positionAccuracyM"));
        Assert.NotNull(MapImport.When(asset, "positionSetAt"));

        var location = await MapImport.GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.Equal((30.11, 31.22, "Import"), (MapImport.Num(location, "latitude")!.Value, MapImport.Num(location, "longitude")!.Value, MapImport.Str(location, "positionSource")));
        Assert.True(MapImport.IsNull(location, "positionAccuracyM"));
        Assert.NotNull(MapImport.When(location, "positionSetAt"));

        var site = await MapImport.GetAsync(org.Admin, $"/api/sites/{org.Site}");
        Assert.Equal((30.5, 31.5), (MapImport.Num(site, "latitude")!.Value, MapImport.Num(site, "longitude")!.Value));

        // A moved location is re-stamped (typed pair → Import, no accuracy), a moved asset too.
        await OkAsync(await org.Admin.PutAsJsonAsync($"/api/locations/{org.Location}", MapImport.With(
            new() { ["siteId"] = org.Site, ["code"] = "L1", ["name"] = "Hall", ["type"] = "Building", ["criticality"] = "Medium", ["isActive"] = true, ["latitude"] = 30.11, ["longitude"] = 31.22 },
            MapImport.Place(30.11, 31.22, "Gps", 8))));
        var moved = await RunAsync(org.Admin, Book(new Sheet("Locations", ["Site code", "Code", "Latitude", "Longitude"], ["S1", "L1", 30.12m, 31.22m])));
        Assert.Equal((0, 1), (Count(SheetOf(moved, "Locations"), "problems"), Count(SheetOf(moved, "Locations"), "changed")));
        location = await MapImport.GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.Equal((30.12, "Import"), (MapImport.Num(location, "latitude")!.Value, MapImport.Str(location, "positionSource")));
        Assert.True(MapImport.IsNull(location, "positionAccuracyM"));
    }

    [SkippableFact]
    public async Task Blank_keeps_and_rules_apply()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var id = await MapImport.NewAssetAsync(org.Admin, org.Site, Pump, "Pump",
            MapImport.With(MapImport.Place(30.05, 31.24), MapImport.Linear(0m, 12.5m, MapImport.ThreePoints)));

        // Blank cells keep the stored position, chainage and line.
        var kept = await RunAsync(org.Admin, Book(new Sheet("Assets", ["Asset number", "Name", "Latitude", "Longitude", "Start (km)", "End (km)", "Line"], [Pump, "Pump 2", null, null, null, null, null])));
        Assert.Equal((0, 1), (Count(SheetOf(kept, "Assets"), "problems"), Count(SheetOf(kept, "Assets"), "changed")));
        var a = await MapImport.GetAsync(org.Admin, $"/api/assets/{id}");
        Assert.Equal(("Pump 2", 30.05, 31.24, "Map", 0.0, 12.5), (MapImport.Str(a, "name"), MapImport.Num(a, "latitude")!.Value, MapImport.Num(a, "longitude")!.Value,
            MapImport.Str(a, "positionSource"), MapImport.Num(a, "startChainageKm")!.Value, MapImport.Num(a, "endChainageKm")!.Value));
        Assert.Equal(3, a.GetProperty("linePoints").GetArrayLength());

        async Task<List<string>> ProblemsAsync(string[] headings, params object?[] row) =>
            ProblemsOf(SheetOf(await CheckAsync(org.Admin, Book(new Sheet("Assets", ["Asset number", .. headings], [[Pump, .. row]]))), "Assets")).ToList();

        Assert.Contains(Geo.ZeroZero, await ProblemsAsync(["Latitude", "Longitude"], 0m, 0m));
        Assert.Contains(Geo.BothOrNeither, await ProblemsAsync(["Latitude"], 31m));
        Assert.Contains(Geo.BothOrNeither, await ProblemsAsync(["Longitude"], 32m));
        Assert.Contains(Chainage.EndAfterStart, await ProblemsAsync(["Start (km)", "End (km)"], 5m, 5m));
        Assert.Contains(Chainage.LinePointCount, await ProblemsAsync(["Line"], "30,31"));
        Assert.Contains(Chainage.LinePointBad, await ProblemsAsync(["Line"], "30,31; abc"));
        Assert.Contains(Chainage.LinePointBad, await ProblemsAsync(["Line"], "30,31; 0,0"));

        // A blank end takes the stored one; a start alone is checked against it.
        Assert.Contains(Chainage.EndAfterStart, await ProblemsAsync(["Start (km)"], 13m));
        var start = await RunAsync(org.Admin, Book(new Sheet("Assets", ["Asset number", "Start (km)"], [Pump, 2m])));
        Assert.Equal(0, Count(SheetOf(start, "Assets"), "problems"));
        a = await MapImport.GetAsync(org.Admin, $"/api/assets/{id}");
        Assert.Equal((2.0, 12.5), (MapImport.Num(a, "startChainageKm")!.Value, MapImport.Num(a, "endChainageKm")!.Value));
        Assert.Equal(3, a.GetProperty("linePoints").GetArrayLength());
    }
}

/// <summary>The same columns on a server with a map style, for an organization that has maps on.</summary>
public class MapImportOnTests(MapsFixture fx) : IClassFixture<MapsFixture>
{
    [SkippableFact]
    public async Task Templates_show_map_columns()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        foreach (var url in new[] { "/api/import/template", "/api/import/current" })
        {
            var book = await MapImport.BytesAsync(org.Admin, url);
            Assert.Equal([.. MapImport.SiteHeadings, "Latitude", "Longitude"], MapImport.Headings(book, "Sites"));
            Assert.Equal([.. MapImport.LocationHeadings, "Latitude", "Longitude"], MapImport.Headings(book, "Locations"));
            Assert.Equal([.. MapImport.AssetHeadings, "Latitude", "Longitude", "Start (km)", "End (km)", "Line"], MapImport.Headings(book, "Assets"));
        }

        // Switched off for the organization, the columns are gone again.
        await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["on"] = false);
        var off = await MapImport.BytesAsync(org.Admin, "/api/import/template");
        Assert.Equal(MapImport.SiteHeadings, MapImport.Headings(off, "Sites"));
        Assert.Equal(MapImport.AssetHeadings, MapImport.Headings(off, "Assets"));
    }

    [SkippableFact]
    public async Task Download_imports_back_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await OkAsync(await org.Admin.PutAsJsonAsync($"/api/sites/{org.Site}", new { code = "S1", name = "Site", isActive = true, latitude = 30.0444, longitude = 31.2357 }));
        // The location was set from a phone: its source, accuracy and time must survive the round trip.
        await OkAsync(await org.Admin.PutAsJsonAsync($"/api/locations/{org.Location}", MapImport.With(
            new() { ["siteId"] = org.Site, ["code"] = "L1", ["name"] = "Hall", ["type"] = "Building", ["criticality"] = "Medium", ["isActive"] = true, ["latitude"] = 30.01234, ["longitude"] = 31.04321 },
            MapImport.Place(30.01234, 31.04321, "Gps", 8))));
        await MapImport.NewAssetAsync(org.Admin, org.Site, "A-PUMP", "Pump", MapImport.Place(30.05, 31.24));
        await MapImport.NewAssetAsync(org.Admin, org.Site, "A-PIPE", "Pipe", MapImport.With(MapImport.Place(30.0, 31.0, "Typed"), MapImport.Linear(0m, 12.5m, MapImport.ThreePoints)));
        var before = await MapImport.GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.Equal(("Gps", 8.0), (MapImport.Str(before, "positionSource"), MapImport.Num(before, "positionAccuracyM")!.Value));

        var download = await MapImport.BytesAsync(org.Admin, "/api/import/current");
        var line = SpreadsheetReader.Read(new MemoryStream(download), "x.xlsx").Sheets.Single(s => s.Name == "Assets").Rows
            .Select(r => r.ElementAtOrDefault(MapImport.AssetHeadings.Length + 4)?.ToString()).Single(t => !string.IsNullOrEmpty(t) && t != "Line");
        Assert.Equal("30.000000,31.000000; 30.000000,31.010000; 30.010000,31.010000", line);

        var entries = await MapImport.UpdateEntriesAsync(fx, org.Tenant);
        var checkedOnly = await CheckAsync(org.Admin, download);
        foreach (var key in new[] { "Sites", "Locations", "Assets" })
            Assert.Equal((0, 0, 0), (Count(SheetOf(checkedOnly, key), "new"), Count(SheetOf(checkedOnly, key), "changed"), Count(SheetOf(checkedOnly, key), "problems")));
        var run = await RunAsync(org.Admin, download);
        foreach (var key in new[] { "Sites", "Locations", "Assets" })
            Assert.Equal((0, 0, 0), (Count(SheetOf(run, key), "new"), Count(SheetOf(run, key), "changed"), Count(SheetOf(run, key), "problems")));
        Assert.Equal(entries, await MapImport.UpdateEntriesAsync(fx, org.Tenant));

        var after = await MapImport.GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.Equal(("Gps", 8.0, MapImport.When(before, "positionSetAt")), (MapImport.Str(after, "positionSource"), MapImport.Num(after, "positionAccuracyM")!.Value, MapImport.When(after, "positionSetAt")));
    }

    [SkippableFact]
    public async Task A_changed_row_next_to_an_unchanged_position_keeps_the_stamp()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await OkAsync(await org.Admin.PutAsJsonAsync($"/api/locations/{org.Location}", MapImport.With(
            new() { ["siteId"] = org.Site, ["code"] = "L1", ["name"] = "Hall", ["type"] = "Building", ["criticality"] = "Medium", ["isActive"] = true, ["latitude"] = 30.01234, ["longitude"] = 31.04321 },
            MapImport.Place(30.01234, 31.04321, "Gps", 8))));
        var before = await MapImport.GetAsync(org.Admin, $"/api/locations/{org.Location}");
        // The file repeats the position (rounded to 5 decimals, as a map shows it) and renames the place.
        var run = await RunAsync(org.Admin, Book(new Sheet("Locations", ["Site code", "Code", "Name", "Latitude", "Longitude"], ["S1", "L1", "Hall renamed", 30.01234m, 31.04321m])));
        Assert.Equal((0, 1), (Count(SheetOf(run, "Locations"), "problems"), Count(SheetOf(run, "Locations"), "changed")));
        var after = await MapImport.GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.Equal(("Hall renamed", "Gps", 8.0, MapImport.When(before, "positionSetAt")),
            (MapImport.Str(after, "name"), MapImport.Str(after, "positionSource"), MapImport.Num(after, "positionAccuracyM")!.Value, MapImport.When(after, "positionSetAt")));
    }
}
