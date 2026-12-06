using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Maps;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// Maps 0.42.0, Task 5: positions on sites, locations and assets (with source, accuracy and set time), linear assets' chainage and line,
/// the "manages" flags old pages never send, and the inherited position in the answers. Positions are accepted in both maps states, but the
/// inherited <c>position</c> of an asset or location answer is worked out only with maps on (final review M-b), so these run on a server with a
/// map background (<see cref="MapsFixture"/>, sign-up organizations have maps on). Maps off is pinned in <see cref="PositionMapsOffTests"/>.
/// </summary>
public class PositionTests(MapsFixture fx) : IClassFixture<MapsFixture>
{
    private const string GpsRefusal101 = "Your phone's position is only good to 101 m. Try outside, or pick on the map.";

    // ---------------- helpers ----------------

    /// <summary>Every validation message of a 400, flattened.</summary>
    private static async Task<List<string>> ProblemsAsync(HttpResponseMessage r)
    {
        var errors = JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("errors");
        return errors.EnumerateObject().SelectMany(p => p.Value.EnumerateArray().Select(m => m.GetString()!)).ToList();
    }

    /// <summary>The messages of a 400 on one field.</summary>
    private static async Task<List<string>> FieldAsync(HttpResponseMessage r, string field)
    {
        var body = await Bad(r);
        var errors = JsonDocument.Parse(body).RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty(field, out var list), $"no '{field}' error in {body}");
        return list.EnumerateArray().Select(m => m.GetString()!).ToList();
    }

    private Task SqlAsync(string sql, params object[] args) => DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(sql, args));

    private static async Task<JsonElement> GetAsync(HttpClient c, string url) => await Ok(await c.GetAsync(url));

    private static Dictionary<string, object?> LocationBody(Guid site, string code, string name, double? lat, double? lng) => new()
    {
        ["siteId"] = site, ["parentId"] = null, ["code"] = code, ["name"] = name, ["type"] = "Building", ["criticality"] = "Medium",
        ["latitude"] = lat, ["longitude"] = lng, ["isActive"] = true,
    };

    private static Task<HttpResponseMessage> PutLocationAsync(HttpClient c, Guid id, Dictionary<string, object?> body) =>
        c.PutAsJsonAsync($"/api/locations/{id}", body);

    private static async Task<Guid> NewLocationAsync(Loop.Org org, string code, string name, double? lat = null, double? lng = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/locations", LocationBody(org.Site, code, name, lat, lng))));

    private static Task<HttpResponseMessage> PutSiteAsync(HttpClient c, Guid site, string code, string name, double? lat, double? lng) =>
        c.PutAsJsonAsync($"/api/sites/{site}", new { code, name, isActive = true, latitude = lat, longitude = lng });

    private static async Task<Guid> NewAssetAsync(Loop.Org org, string name, Guid? parent = null, bool atLocation = true) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            name, siteId = org.Site, locationId = atLocation ? org.Location : (Guid?)null, parentAssetId = parent, status = "Active", criticality = "High", warrantyType = "None",
        })));

    /// <summary>The 0.41.0 asset body (what an older page or API client sends), built from the stored asset, plus <paramref name="extra"/>.</summary>
    private static async Task<HttpResponseMessage> PutAssetAsync(HttpClient c, Guid asset, Dictionary<string, object?>? extra = null)
    {
        var d = await GetAsync(c, $"/api/assets/{asset}");
        var body = new Dictionary<string, object?>
        {
            ["assetNumber"] = d.GetProperty("assetNumber").GetString(), ["name"] = d.GetProperty("name").GetString(), ["siteId"] = d.GetProperty("siteId").GetGuid(),
            ["locationId"] = d.GetProperty("locationId").ValueKind == JsonValueKind.Null ? null : d.GetProperty("locationId").GetGuid(),
            ["parentAssetId"] = d.GetProperty("parentAssetId").ValueKind == JsonValueKind.Null ? null : d.GetProperty("parentAssetId").GetGuid(),
            ["status"] = d.GetProperty("status").GetString(), ["criticality"] = d.GetProperty("criticality").GetString(), ["warrantyType"] = "None",
            ["rowVersion"] = d.GetProperty("rowVersion").GetString(),
        };
        foreach (var (k, v) in extra ?? []) body[k] = v;
        return await c.PutAsJsonAsync($"/api/assets/{asset}", body);
    }

    private static Dictionary<string, object?> Place(double? lat, double? lng, string? source = null, int? accuracy = null) => new()
    {
        ["managesPosition"] = true, ["latitude"] = lat, ["longitude"] = lng, ["positionSource"] = source, ["positionAccuracyM"] = accuracy,
    };

    private static Dictionary<string, object?> Linear(decimal? start, decimal? end, double[][]? line) => new()
    {
        ["managesLinear"] = true, ["startChainageKm"] = start, ["endChainageKm"] = end, ["linePoints"] = line,
    };

    private static Dictionary<string, object?> With(Dictionary<string, object?> a, Dictionary<string, object?> b)
    {
        var all = new Dictionary<string, object?>(a);
        foreach (var (k, v) in b) all[k] = v;
        return all;
    }

    private static bool IsNull(JsonElement e, string name) => e.GetProperty(name).ValueKind == JsonValueKind.Null;
    private static double? Num(JsonElement e, string name) => IsNull(e, name) ? null : e.GetProperty(name).GetDouble();
    private static string? Str(JsonElement e, string name) => IsNull(e, name) ? null : e.GetProperty(name).GetString();
    private static DateTimeOffset? When(JsonElement e, string name) => IsNull(e, name) ? null : e.GetProperty(name).GetDateTimeOffset();
    private static int Src(JsonElement e) => e.GetProperty("position").GetProperty("src").GetInt32();
    private static string? From(JsonElement e) => Str(e.GetProperty("position"), "from");

    private static readonly double[][] SixPoints =
        [[30.0, 31.0], [30.001, 31.002], [30.002, 31.004], [30.003, 31.006], [30.004, 31.008], [30.005, 31.010]];

    // ---------------- tests ----------------

    [SkippableFact]
    public async Task Legacy_location_values_save_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await PutSiteAsync(org.Admin, org.Site, "S1", "Site", 30.0, 31.0));
        var zero = org.Location;
        var north = await NewLocationAsync(org, "L2", "Annex");
        // Legacy imports were never range-checked: one location sits in the sea at 0, 0, another off the globe.
        await SqlAsync("UPDATE Locations SET Latitude = 0, Longitude = 0 WHERE Id = {0}", zero);
        await SqlAsync("UPDATE Locations SET Latitude = 95, Longitude = 31 WHERE Id = {0}", north);

        await Ok(await PutLocationAsync(org.Admin, zero, LocationBody(org.Site, "L1", "Hall renamed", 0, 0)));
        await Ok(await PutLocationAsync(org.Admin, north, LocationBody(org.Site, "L2", "Annex renamed", 95, 31)));
        var z = await GetAsync(org.Admin, $"/api/locations/{zero}");
        var n = await GetAsync(org.Admin, $"/api/locations/{north}");
        Assert.Equal(("Hall renamed", 0.0, 0.0), (Str(z, "name"), Num(z, "latitude")!.Value, Num(z, "longitude")!.Value));
        Assert.Equal(("Annex renamed", 95.0, 31.0), (Str(n, "name"), Num(n, "latitude")!.Value, Num(n, "longitude")!.Value));

        // A change is checked: out of range, 0, 0 and a half pair are refused.
        Assert.Contains("Latitude must be between -90 and 90.", await FieldAsync(await PutLocationAsync(org.Admin, north, LocationBody(org.Site, "L2", "Annex", 95.5, 31)), "latitude"));
        var placed = await NewLocationAsync(org, "L3", "Yard", 30, 31);
        Assert.Contains(Geo.ZeroZero, await FieldAsync(await PutLocationAsync(org.Admin, placed, LocationBody(org.Site, "L3", "Yard", 0, 0)), "latitude"));
        Assert.Contains(Geo.BothOrNeither, await FieldAsync(await PutLocationAsync(org.Admin, placed, LocationBody(org.Site, "L3", "Yard", 30, null)), "latitude"));
        // A new location is checked too (nothing was stored before it).
        Assert.Contains(Geo.ZeroZero, await ProblemsAsync(await org.Admin.PostAsJsonAsync("/api/locations", LocationBody(org.Site, "L4", "Sea", 0, 0))));

        // Read as no position: both legacy rows take the site's.
        z = await GetAsync(org.Admin, $"/api/locations/{zero}");
        n = await GetAsync(org.Admin, $"/api/locations/{north}");
        Assert.Equal((6, "Site"), (Src(z), From(z)));
        Assert.Equal((6, "Site"), (Src(n), From(n)));
        Assert.Equal((30.0, 31.0), (z.GetProperty("position").GetProperty("lat").GetDouble(), z.GetProperty("position").GetProperty("lng").GetDouble()));
        // A location with its own position answers its own (5, its name).
        var y = await GetAsync(org.Admin, $"/api/locations/{placed}");
        Assert.Equal((5, "Yard"), (Src(y), From(y)));
    }

    [SkippableFact]
    public async Task A_location_keeps_its_source_without_the_flag()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var loc = org.Location;

        await Ok(await PutLocationAsync(org.Admin, loc, With(LocationBody(org.Site, "L1", "Hall", 30.01, 31.01), Place(30.01, 31.01, "Gps", 8))));
        var a = await GetAsync(org.Admin, $"/api/locations/{loc}");
        Assert.Equal(("Gps", 8.0), (Str(a, "positionSource"), Num(a, "positionAccuracyM")!.Value));
        var setAt = When(a, "positionSetAt");
        Assert.NotNull(setAt);

        // An older page sends the same pair and no flag: all three are kept.
        await Ok(await PutLocationAsync(org.Admin, loc, LocationBody(org.Site, "L1", "Hall again", 30.01, 31.01)));
        var b = await GetAsync(org.Admin, $"/api/locations/{loc}");
        Assert.Equal(("Gps", 8.0, setAt), (Str(b, "positionSource"), Num(b, "positionAccuracyM")!.Value, When(b, "positionSetAt")));

        // A changed pair without the flag was typed.
        await Ok(await PutLocationAsync(org.Admin, loc, LocationBody(org.Site, "L1", "Hall", 30.02, 31.02)));
        var c = await GetAsync(org.Admin, $"/api/locations/{loc}");
        Assert.Equal(("Typed", (double?)null), (Str(c, "positionSource"), Num(c, "positionAccuracyM")));
        Assert.True(When(c, "positionSetAt") > setAt);
        Assert.Equal((30.02, 31.02), (Num(c, "latitude")!.Value, Num(c, "longitude")!.Value));

        // Cleared without the flag: no source, accuracy or time.
        await Ok(await PutLocationAsync(org.Admin, loc, LocationBody(org.Site, "L1", "Hall", null, null)));
        var d = await GetAsync(org.Admin, $"/api/locations/{loc}");
        Assert.True(IsNull(d, "latitude") && IsNull(d, "positionSource") && IsNull(d, "positionAccuracyM") && IsNull(d, "positionSetAt"));
        Assert.True(IsNull(d, "position")); // the site has no position either

        // With the flag, accuracy is kept only for a GPS position.
        await Ok(await PutLocationAsync(org.Admin, loc, With(LocationBody(org.Site, "L1", "Hall", 30.03, 31.03), Place(30.03, 31.03, "Map", 8))));
        var e = await GetAsync(org.Admin, $"/api/locations/{loc}");
        Assert.Equal(("Map", (double?)null), (Str(e, "positionSource"), Num(e, "positionAccuracyM")));
    }

    [SkippableFact]
    public async Task A_managed_save_leaves_an_untouched_position_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        // Positions from before 0.42.0 (a legacy 0, 0 too) have no source. A managed page that only renames them, sending the pair back and
        // no source, leaves them unlabelled and undated.
        var quay = await NewLocationAsync(org, "L2", "Quay");
        var asset = await NewAssetAsync(org, "Pump");
        await SqlAsync("UPDATE Locations SET Latitude = 30, Longitude = 31 WHERE Id = {0}", org.Location);
        await SqlAsync("UPDATE Locations SET Latitude = 0, Longitude = 0 WHERE Id = {0}", quay);
        await SqlAsync("UPDATE Assets SET Latitude = 30, Longitude = 31 WHERE Id = {0}", asset);

        await Ok(await PutLocationAsync(org.Admin, org.Location, With(LocationBody(org.Site, "L1", "Hall renamed", 30, 31), Place(30, 31))));
        await Ok(await PutLocationAsync(org.Admin, quay, With(LocationBody(org.Site, "L2", "Quay renamed", 0, 0), Place(0, 0))));
        await Ok(await PutAssetAsync(org.Admin, asset, With(new() { ["name"] = "Pump renamed" }, Place(30, 31))));
        foreach (var (url, name) in new[] { ($"/api/locations/{org.Location}", "Hall renamed"), ($"/api/locations/{quay}", "Quay renamed"), ($"/api/assets/{asset}", "Pump renamed") })
        {
            var e = await GetAsync(org.Admin, url);
            Assert.Equal(name, Str(e, "name"));
            Assert.True(IsNull(e, "positionSource") && IsNull(e, "positionAccuracyM") && IsNull(e, "positionSetAt"), e.GetRawText());
        }

        // A managed re-save with the same pair and source keeps the set time; one that sends no source keeps the stored source and accuracy.
        await Ok(await PutLocationAsync(org.Admin, org.Location, With(LocationBody(org.Site, "L1", "Hall", 30.01, 31.01), Place(30.01, 31.01, "Gps", 8))));
        var setAt = When(await GetAsync(org.Admin, $"/api/locations/{org.Location}"), "positionSetAt");
        Assert.NotNull(setAt);
        await Ok(await PutLocationAsync(org.Admin, org.Location, With(LocationBody(org.Site, "L1", "Hall again", 30.01, 31.01), Place(30.01, 31.01, "Gps", 8))));
        var l = await GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.Equal(("Hall again", "Gps", 8.0, setAt), (Str(l, "name"), Str(l, "positionSource"), Num(l, "positionAccuracyM")!.Value, When(l, "positionSetAt")));
        await Ok(await PutLocationAsync(org.Admin, org.Location, With(LocationBody(org.Site, "L1", "Hall", 30.01, 31.01), Place(30.01, 31.01))));
        l = await GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.Equal(("Gps", 8.0, setAt), (Str(l, "positionSource"), Num(l, "positionAccuracyM")!.Value, When(l, "positionSetAt")));

        await Ok(await PutAssetAsync(org.Admin, asset, Place(30.01, 31.01, "Map")));
        var assetSetAt = When(await GetAsync(org.Admin, $"/api/assets/{asset}"), "positionSetAt");
        Assert.NotNull(assetSetAt);
        await Ok(await PutAssetAsync(org.Admin, asset, With(new() { ["name"] = "Pump again" }, Place(30.01, 31.01, "Map"))));
        var a = await GetAsync(org.Admin, $"/api/assets/{asset}");
        Assert.Equal(("Pump again", "Map", assetSetAt), (Str(a, "name"), Str(a, "positionSource"), When(a, "positionSetAt")));
    }

    [SkippableFact]
    public async Task Gps_over_100_m_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await NewAssetAsync(org, "Pump");
        Assert.Contains(GpsRefusal101, await FieldAsync(await PutAssetAsync(org.Admin, asset, Place(30.01, 31.01, "Gps", 101)), "positionAccuracyM"));
        await Ok(await PutAssetAsync(org.Admin, asset, Place(30.01, 31.01, "Gps", 100)));
        var a = await GetAsync(org.Admin, $"/api/assets/{asset}");
        Assert.Equal(("Gps", 100.0, 30.01), (Str(a, "positionSource"), Num(a, "positionAccuracyM")!.Value, Num(a, "latitude")!.Value));

        // The location form follows the same rule.
        Assert.Contains(GpsRefusal101, await FieldAsync(await PutLocationAsync(org.Admin, org.Location,
            With(LocationBody(org.Site, "L1", "Hall", 30.01, 31.01), Place(30.01, 31.01, "Gps", 101))), "positionAccuracyM"));
    }

    /// <summary>Final review M-c: a moved GPS position needs its accuracy (0 or more), on the asset and the location form alike.</summary>
    [SkippableFact]
    public async Task A_moved_gps_position_needs_its_accuracy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await NewAssetAsync(org, "Pump");
        Assert.Contains(Geo.GpsAccuracyNeeded, await FieldAsync(await PutAssetAsync(org.Admin, asset, Place(30.01, 31.01, "Gps")), "positionAccuracyM"));
        Assert.Contains(Geo.GpsAccuracyNeeded, await FieldAsync(await PutAssetAsync(org.Admin, asset, Place(30.01, 31.01, "Gps", -1)), "positionAccuracyM"));
        var a = await GetAsync(org.Admin, $"/api/assets/{asset}");
        Assert.True(IsNull(a, "latitude") && IsNull(a, "positionSource"), a.GetRawText());

        // 0 m is a valid accuracy; only a moved pair is held to it (an unmoved one re-sent saves); a cleared position needs none.
        await Ok(await PutAssetAsync(org.Admin, asset, Place(30.01, 31.01, "Gps", 0)));
        a = await GetAsync(org.Admin, $"/api/assets/{asset}");
        Assert.Equal(("Gps", 0.0, 30.01), (Str(a, "positionSource"), Num(a, "positionAccuracyM")!.Value, Num(a, "latitude")!.Value));
        await Ok(await PutAssetAsync(org.Admin, asset, With(new() { ["name"] = "Pump again" }, Place(30.01, 31.01, "Gps"))));
        Assert.Equal("Pump again", Str(await GetAsync(org.Admin, $"/api/assets/{asset}"), "name"));
        await Ok(await PutAssetAsync(org.Admin, asset, Place(null, null, "Gps")));
        Assert.True(IsNull(await GetAsync(org.Admin, $"/api/assets/{asset}"), "latitude"));

        // The location form follows the same rule.
        Assert.Contains(Geo.GpsAccuracyNeeded, await FieldAsync(await PutLocationAsync(org.Admin, org.Location,
            With(LocationBody(org.Site, "L1", "Hall", 30.02, 31.02), Place(30.02, 31.02, "Gps"))), "positionAccuracyM"));
        await Ok(await PutLocationAsync(org.Admin, org.Location, With(LocationBody(org.Site, "L1", "Hall", 30.02, 31.02), Place(30.02, 31.02, "Gps", 12))));
        var l = await GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.Equal(("Gps", 12.0), (Str(l, "positionSource"), Num(l, "positionAccuracyM")!.Value));
    }

    [SkippableFact]
    public async Task An_asset_position_needs_the_flag()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await NewAssetAsync(org, "Pump");

        // Without the flag a position (even 0, 0) is not looked at and not stored.
        await Ok(await PutAssetAsync(org.Admin, asset, new() { ["latitude"] = 30.0, ["longitude"] = 31.0 }));
        await Ok(await PutAssetAsync(org.Admin, asset, new() { ["latitude"] = 0.0, ["longitude"] = 0.0 }));
        var a = await GetAsync(org.Admin, $"/api/assets/{asset}");
        Assert.True(IsNull(a, "latitude") && IsNull(a, "longitude") && IsNull(a, "positionSource") && IsNull(a, "positionSetAt"));

        // With it: checked, saved and answered (a source left out is Typed).
        Assert.Contains(Geo.ZeroZero, await FieldAsync(await PutAssetAsync(org.Admin, asset, Place(0, 0)), "latitude"));
        Assert.Contains(Geo.BothOrNeither, await FieldAsync(await PutAssetAsync(org.Admin, asset, Place(30, null)), "latitude"));
        await Ok(await PutAssetAsync(org.Admin, asset, Place(30.0, 31.0)));
        a = await GetAsync(org.Admin, $"/api/assets/{asset}");
        Assert.Equal((30.0, 31.0, "Typed"), (Num(a, "latitude")!.Value, Num(a, "longitude")!.Value, Str(a, "positionSource")));
        Assert.True(IsNull(a, "positionAccuracyM"));
        Assert.NotNull(When(a, "positionSetAt"));
        Assert.Equal((3, (string?)null), (Src(a), From(a)));

        // A new asset with the flag is saved with its position.
        var made = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", With(new()
        {
            ["name"] = "Fan", ["siteId"] = org.Site, ["status"] = "Active", ["criticality"] = "High", ["warrantyType"] = "None",
        }, Place(30.5, 31.5, "Map")))));
        var m = await GetAsync(org.Admin, $"/api/assets/{made}");
        Assert.Equal((30.5, "Map"), (Num(m, "latitude")!.Value, Str(m, "positionSource")));
    }

    [SkippableFact]
    public async Task Asset_answers_resolve_inheritance()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await PutSiteAsync(org.Admin, org.Site, "S1", "Site", 30.0, 31.0));
        await Ok(await PutLocationAsync(org.Admin, org.Location, With(LocationBody(org.Site, "L1", "Hall", 30.001, 31.001), Place(30.001, 31.001, "Map"))));
        var parent = await NewAssetAsync(org, "Line 1");
        await Ok(await PutAssetAsync(org.Admin, parent, Place(30.002123456, 31.002)));
        var component = await NewAssetAsync(org, "Motor", parent);
        var parentNumber = Str(await GetAsync(org.Admin, $"/api/assets/{parent}"), "assetNumber");

        var c = await GetAsync(org.Admin, $"/api/assets/{component}");
        Assert.Equal((4, parentNumber), (Src(c), From(c)));
        Assert.Equal(30.00212, c.GetProperty("position").GetProperty("lat").GetDouble()); // rounded to 5 decimals
        Assert.True(IsNull(c, "latitude")); // its own stays empty

        // Without the parent's: the location's (5, its name), then the site's (6).
        await Ok(await PutAssetAsync(org.Admin, parent, Place(null, null)));
        c = await GetAsync(org.Admin, $"/api/assets/{component}");
        Assert.Equal((5, "Hall"), (Src(c), From(c)));
        await Ok(await PutLocationAsync(org.Admin, org.Location, LocationBody(org.Site, "L1", "Hall", null, null)));
        c = await GetAsync(org.Admin, $"/api/assets/{component}");
        Assert.Equal((6, "Site"), (Src(c), From(c)));
        Assert.Equal((30.0, 31.0), (c.GetProperty("position").GetProperty("lat").GetDouble(), c.GetProperty("position").GetProperty("lng").GetDouble()));

        // The parent itself: cleared, it falls to its location (now empty) and its site.
        var p = await GetAsync(org.Admin, $"/api/assets/{parent}");
        Assert.True(IsNull(p, "positionSource") && IsNull(p, "positionSetAt"));
        Assert.Equal(6, Src(p));
    }

    [SkippableFact]
    public async Task Linear_asset_fields()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var main = await NewAssetAsync(org, "Water main", atLocation: false);

        await Ok(await PutAssetAsync(org.Admin, main, Linear(0m, 12.5m, SixPoints)));
        var a = await GetAsync(org.Admin, $"/api/assets/{main}");
        Assert.Equal((0m, 12.5m), (a.GetProperty("startChainageKm").GetDecimal(), a.GetProperty("endChainageKm").GetDecimal()));
        var line = a.GetProperty("linePoints").EnumerateArray().Select(p => p.EnumerateArray().Select(v => v.GetDouble()).ToArray()).ToList();
        Assert.Equal(6, line.Count);
        Assert.All(line, p => Assert.Equal(2, p.Length));
        Assert.Equal(new[] { 30.005, 31.010 }, line[5]);
        // Without a position of its own, its first line point is its point.
        Assert.Equal((3, 30.0, 31.0), (Src(a), a.GetProperty("position").GetProperty("lat").GetDouble(), a.GetProperty("position").GetProperty("lng").GetDouble()));

        Assert.Contains(Chainage.EndAfterStart, await ProblemsAsync(await PutAssetAsync(org.Admin, main, Linear(0m, 0m, SixPoints))));
        Assert.Contains(Chainage.BothEnds, await ProblemsAsync(await PutAssetAsync(org.Admin, main, Linear(0m, null, SixPoints))));
        Assert.Contains(Chainage.LinePointCount, await FieldAsync(await PutAssetAsync(org.Admin, main, Linear(0m, 12.5m, [[30.0, 31.0]])), "linePoints"));
        Assert.Contains(Chainage.LinePointBad, await FieldAsync(await PutAssetAsync(org.Admin, main, Linear(0m, 12.5m, [[30.0, 31.0], [0, 0]])), "linePoints"));

        // Chainage is kept to 3 decimals.
        await Ok(await PutAssetAsync(org.Admin, main, Linear(0.0004m, 12.5006m, SixPoints)));
        a = await GetAsync(org.Admin, $"/api/assets/{main}");
        Assert.Equal((0.000m, 12.501m), (a.GetProperty("startChainageKm").GetDecimal(), a.GetProperty("endChainageKm").GetDecimal()));

        // Clearing both ends clears the line (a line is kept only on a linear asset).
        await Ok(await PutAssetAsync(org.Admin, main, Linear(null, null, SixPoints)));
        a = await GetAsync(org.Admin, $"/api/assets/{main}");
        Assert.True(IsNull(a, "startChainageKm") && IsNull(a, "endChainageKm") && IsNull(a, "linePoints"));
        Assert.True(IsNull(a, "position")); // no site position, no location, no line
    }

    [SkippableFact]
    public async Task Site_bad_values_refused_only_when_changed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var sea = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Port", isActive = true })));
        await SqlAsync("UPDATE Sites SET Latitude = 0, Longitude = 0 WHERE Id = {0}", sea);
        await Ok(await PutSiteAsync(org.Admin, sea, "S2", "Port renamed", 0, 0));

        var placed = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S3", name = "Works", isActive = true, latitude = 30.0, longitude = 31.0 })));
        Assert.Contains(Geo.ZeroZero, await FieldAsync(await PutSiteAsync(org.Admin, placed, "S3", "Works", 0, 0), "latitude"));
        Assert.Contains(Geo.BothOrNeither, await FieldAsync(await PutSiteAsync(org.Admin, placed, "S3", "Works", 30, null), "latitude"));
        // The range texts are as before, once each.
        Assert.Equal(new[] { "Latitude must be between -90 and 90." }, await FieldAsync(await PutSiteAsync(org.Admin, placed, "S3", "Works", 95, 31), "latitude"));
        Assert.Equal(new[] { "Longitude must be between -180 and 180." }, await FieldAsync(await PutSiteAsync(org.Admin, placed, "S3", "Works", 30, 190), "longitude"));
        // A new site is checked (nothing was stored before it).
        Assert.Contains(Geo.ZeroZero, await ProblemsAsync(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S4", name = "Sea", isActive = true, latitude = 0.0, longitude = 0.0 })));

        var s = await GetAsync(org.Admin, $"/api/sites/{sea}");
        Assert.Equal(("Port renamed", 0.0, 0.0), (Str(s, "name"), Num(s, "latitude")!.Value, Num(s, "longitude")!.Value));
    }

    [SkippableFact]
    public async Task Old_bodies_change_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await NewAssetAsync(org, "Pipeline");
        await Ok(await PutAssetAsync(org.Admin, asset, With(Place(30.01, 31.01, "Gps", 8), Linear(1m, 4m, [[30.0, 31.0], [30.0, 31.01], [30.01, 31.01]]))));
        var before = await GetAsync(org.Admin, $"/api/assets/{asset}");

        // The 0.41.0 asset body has none of the new fields.
        await Ok(await PutAssetAsync(org.Admin, asset, new() { ["name"] = "Pipeline renamed" }));
        var after = await GetAsync(org.Admin, $"/api/assets/{asset}");
        Assert.Equal("Pipeline renamed", Str(after, "name"));
        foreach (var field in new[] { "latitude", "longitude", "positionSource", "positionAccuracyM", "positionSetAt", "startChainageKm", "endChainageKm", "linePoints" })
            Assert.Equal(before.GetProperty(field).GetRawText(), after.GetProperty(field).GetRawText());
        Assert.Equal(("Gps", 8.0, 1.0, 3), (Str(after, "positionSource"), Num(after, "positionAccuracyM")!.Value, Num(after, "startChainageKm")!.Value, after.GetProperty("linePoints").GetArrayLength()));

        // The 0.41.0 location body sends its stored pair back and nothing else of the position.
        await Ok(await PutLocationAsync(org.Admin, org.Location, With(LocationBody(org.Site, "L1", "Hall", 30.02, 31.02), Place(30.02, 31.02, "Gps", 12))));
        var l1 = await GetAsync(org.Admin, $"/api/locations/{org.Location}");
        await Ok(await PutLocationAsync(org.Admin, org.Location, LocationBody(org.Site, "L1", "Hall renamed", 30.02, 31.02)));
        var l2 = await GetAsync(org.Admin, $"/api/locations/{org.Location}");
        foreach (var field in new[] { "latitude", "longitude", "positionSource", "positionAccuracyM", "positionSetAt" })
            Assert.Equal(l1.GetProperty(field).GetRawText(), l2.GetProperty(field).GetRawText());
        Assert.Equal(("Gps", 12.0), (Str(l2, "positionSource"), Num(l2, "positionAccuracyM")!.Value));
    }
    /// <summary>Final review M-b: an organization that switched maps off gets no inherited position in its answers, though the stored values stay.</summary>
    [SkippableFact]
    public async Task With_maps_switched_off_answers_carry_no_position()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await PutSiteAsync(org.Admin, org.Site, "S1", "Site", 30.0, 31.0));
        var asset = await NewAssetAsync(org, "Pump");
        await Ok(await PutAssetAsync(org.Admin, asset, Place(30.01, 31.01, "Map")));
        Assert.Equal(3, Src(await GetAsync(org.Admin, $"/api/assets/{asset}")));
        Assert.Equal(6, Src(await GetAsync(org.Admin, $"/api/locations/{org.Location}")));

        await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["on"] = false);
        var a = await GetAsync(org.Admin, $"/api/assets/{asset}");
        var l = await GetAsync(org.Admin, $"/api/locations/{org.Location}");
        Assert.True(IsNull(a, "position") && IsNull(l, "position"));
        Assert.Equal((30.01, 31.01, "Map"), (Num(a, "latitude")!.Value, Num(a, "longitude")!.Value, Str(a, "positionSource")));
    }
}

/// <summary>
/// Final review M-b on a server without a map background (maps effectively off for everyone): positions are still accepted and stored, and the
/// asset and location answers carry no inherited position (nothing is worked out).
/// </summary>
public class PositionMapsOffTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [SkippableFact]
    public async Task Positions_are_kept_but_answers_carry_no_position()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PutAsJsonAsync($"/api/sites/{org.Site}", new { code = "S1", name = "Site", isActive = true, latitude = 30.0, longitude = 31.0 }));
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            name = "Pump", siteId = org.Site, locationId = org.Location, status = "Active", criticality = "High", warrantyType = "None",
            managesPosition = true, latitude = 30.01, longitude = 31.01, positionSource = "Map",
        })));
        var a = await Ok(await org.Admin.GetAsync($"/api/assets/{asset}"));
        var l = await Ok(await org.Admin.GetAsync($"/api/locations/{org.Location}"));
        Assert.Equal((30.01, "Map"), (a.GetProperty("latitude").GetDouble(), a.GetProperty("positionSource").GetString()));
        Assert.Equal(JsonValueKind.Null, a.GetProperty("position").ValueKind);
        Assert.Equal(JsonValueKind.Null, l.GetProperty("position").ValueKind);
    }
}
