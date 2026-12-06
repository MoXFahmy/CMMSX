using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Maps;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>Builders for the 0.42.0 map answer tests.</summary>
public static class Map8
{
    public static readonly string[] Routes = ["/api/map/assets", "/api/map/work", "/api/map/permits", "/api/map/near?lat=30&lng=31"];

    /// <summary>Line L3 of the shared test values: 2,074.93 m long.</summary>
    public static readonly double[][] L3 = [[30.0, 31.0], [30.0, 31.01], [30.01, 31.01]];

    public static async Task<Guid> SiteAsync(HttpClient admin, string code, string name, double? lat = null, double? lng = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/sites", new { code, name, isActive = true, latitude = lat, longitude = lng })));

    public static async Task<Guid> LocationAsync(HttpClient admin, Guid site, string code, string name, Guid? parent = null, double? lat = null, double? lng = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/locations", new
        {
            siteId = site, parentId = parent, code, name, type = parent is null ? "Building" : "Room", criticality = "Medium", isActive = true, latitude = lat, longitude = lng,
        })));

    /// <summary>An asset with its number, at a site (and location), with its own position when given.</summary>
    public static async Task<Guid> AssetAsync(HttpClient admin, Guid site, string number, Guid? location = null, double? lat = null, double? lng = null, Guid? parent = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/assets", new
        {
            assetNumber = number, name = $"Asset {number}", siteId = site, locationId = location, parentAssetId = parent, status = "Active", criticality = "Medium", warrantyType = "None",
            managesPosition = true, latitude = lat, longitude = lng,
        })));

    /// <summary>A linear asset on 0–12.5 km with line L3 and no position of its own.</summary>
    public static async Task<Guid> LinearAsync(HttpClient admin, Guid site, string number, Guid? location = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/assets", new
        {
            assetNumber = number, name = "Water main", siteId = site, locationId = location, status = "Active", criticality = "High", warrantyType = "None",
            managesLinear = true, startChainageKm = 0m, endChainageKm = 12.5m, linePoints = L3,
        })));

    /// <summary>An open work order; <paramref name="extra"/> adds or replaces fields of the body.</summary>
    public static async Task<Guid> WorkAsync(HttpClient admin, Guid site, string title, Guid? location = null, Guid? asset = null, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["title"] = title, ["siteId"] = site, ["locationId"] = location, ["assetId"] = asset, ["priority"] = "Medium", ["type"] = "Corrective",
        };
        foreach (var (k, v) in extra ?? []) body[k] = v;
        return Id(await Ok(await admin.PostAsJsonAsync("/api/work-orders", body)));
    }

    public static Dictionary<string, object?> Spot(double? lat, double? lng, decimal? from = null, decimal? to = null) => new()
    {
        ["managesSpot"] = true, ["latitude"] = lat, ["longitude"] = lng, ["chainageFromKm"] = from, ["chainageToKm"] = to,
    };

    public static List<JsonElement> Rows(JsonElement answer, string name) => answer.GetProperty(name).EnumerateArray().ToList();

    /// <summary>Tuples by their first value (an id).</summary>
    public static Dictionary<Guid, JsonElement> ById(JsonElement answer, string name, int at = 0) =>
        Rows(answer, name).ToDictionary(r => r[at].GetGuid());

    public static double Round5(double v) => Math.Round(v, 5, MidpointRounding.AwayFromZero);

    public static (double Lat, double Lng) LatLng(JsonElement tuple, int latAt) => (tuple[latAt].GetDouble(), tuple[latAt + 1].GetDouble());

    public static string? Text(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetString();
}

/// <summary>Maps 0.42.0, Task 8: the map answers are off on a server without a map style, whatever the organization's switch says.</summary>
public class MapAnswerOffTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [SkippableFact]
    public async Task Map_routes_are_off_without_a_server_style()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false); // maps.on from sign-up, but this server has no style
        foreach (var route in Map8.Routes)
        {
            var r = await org.Admin.GetAsync(route);
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Equal("Maps are off.", JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        }
    }
}

/// <summary>
/// Maps 0.42.0, Task 8: <c>/api/map/assets|work|permits|near</c> on a server with a map style. Points, squares and "not on the map" add up to
/// what the person sees; every answer keeps to their site and branch limits; caps, compression and versions.
/// </summary>
public class MapAnswerTests(MapsFixture fx) : IClassFixture<MapsFixture>
{
    private Task DisposeAsync(Guid asset) =>
        DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == asset).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AssetStatus.Disposed)));

    /// <summary>0, 0 written straight to the database, as an old import could leave it.</summary>
    private Task ZeroZeroAsync(Guid asset) =>
        DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == asset).ExecuteUpdateAsync(s => s.SetProperty(a => a.Latitude, 0.0).SetProperty(a => a.Longitude, 0.0)));

    private Task SqlTeam(Guid workOrder, Guid team) =>
        DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == workOrder).ExecuteUpdateAsync(s => s.SetProperty(w => w.TeamId, team)));

    private Task<int> RoundAsync(Guid workOrder, params Guid[] assets) => DbAsync(fx, async db =>
    {
        foreach (var (a, i) in assets.Select((a, i) => (a, i))) db.WorkOrderAssets.Add(new WorkOrderAsset { WorkOrderId = workOrder, AssetId = a, Sequence = i + 1 });
        return await db.SaveChangesAsync();
    });

    private Task<int> HealthAsync(Guid tenant, Guid asset, byte? health) => DbAsync(fx, async db =>
    {
        db.AssetHealth.Add(new AssetHealth
        {
            TenantId = tenant, AssetId = asset, Day = DateOnly.FromDateTime(DateTime.UtcNow), CalculatedAt = DateTimeOffset.UtcNow, Health = health,
            Likelihood = HealthMath.LikelihoodFromHealth(health), Consequence = 3, Criticality = Criticality.Medium, Weights = "3,2,3,2,1,2,1,1",
        });
        return await db.SaveChangesAsync();
    });

    private static async Task<JsonElement> Get(HttpClient c, string path) => await Ok(await c.GetAsync(path));

    [SkippableFact]
    public async Task Off_organization_answers_404()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        foreach (var route in Map8.Routes) Assert.Equal(HttpStatusCode.OK, (await org.Admin.GetAsync(route)).StatusCode);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["on"] = false);
        foreach (var route in Map8.Routes)
        {
            var r = await org.Admin.GetAsync(route);
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Equal("Maps are off.", JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        }
    }

    [SkippableFact]
    public async Task Assets_points_places_lines_and_not_on_map()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var s = await Map8.SiteAsync(admin, "S", "Cairo plant", 30.0444, 31.2357);
        var bare = await Map8.SiteAsync(admin, "S2", "Unplaced plant");
        var l1 = await Map8.LocationAsync(admin, s, "L1", "Packing hall", lat: 30.045, lng: 31.236);
        var l2 = await Map8.LocationAsync(admin, s, "L2", "Bay", parent: l1);
        var a1 = await Map8.AssetAsync(admin, s, "A1", l1, 30.05, 31.24);
        var a2 = await Map8.AssetAsync(admin, s, "A2", l2);
        var a3 = await Map8.AssetAsync(admin, s, "A3");
        var a4 = await Map8.AssetAsync(admin, bare, "A4");
        var a5 = await Map8.AssetAsync(admin, s, "A5", l1, 30.06, 31.25);
        await DisposeAsync(a5);
        var a6 = await Map8.LinearAsync(admin, s, "A6", l1);
        var leak = await Map8.WorkAsync(admin, s, "Leak at 7.25", l1, a6, Map8.Spot(null, null, 7.25m));
        var leakNumber = (await Get(admin, $"/api/work-orders/{leak}")).GetProperty("number").GetString();
        var a7 = await Map8.AssetAsync(admin, s, "A7", l2);
        await ZeroZeroAsync(a7); // 0, 0 is no position

        var map = await Get(admin, "/api/map/assets");

        // Points: own positions, and a linear asset's first line point; Disposed is never sent; by number.
        var points = Map8.Rows(map, "points");
        Assert.Equal([a1, a6], points.Select(p => p[0].GetGuid()).ToList());
        Assert.Equal(("A1", 30.05, 31.24, "Active"), (points[0][1].GetString(), points[0][2].GetDouble(), points[0][3].GetDouble(), points[0][4].GetString()));
        Assert.Equal((30.0, 31.0), Map8.LatLng(points[1], 2));
        Assert.All(points, p => Assert.Equal(JsonValueKind.Null, p[5].ValueKind)); // band only with colour=health

        // Squares: the nearest place up the path with a position (L2 has none, so L1), else the site; sites first.
        var places = Map8.Rows(map, "places");
        Assert.Equal(2, places.Count);
        Assert.Equal(("site", s, "Cairo plant", 30.0444, 31.2357, 1),
            (places[0][0].GetString(), places[0][1].GetGuid(), places[0][2].GetString(), places[0][3].GetDouble(), places[0][4].GetDouble(), places[0][5].GetInt32()));
        Assert.Equal(("location", l1, "Packing hall", 30.045, 31.236, 2), // A2 and A7 (0, 0)
            (places[1][0].GetString(), places[1][1].GetGuid(), places[1][2].GetString(), places[1][3].GetDouble(), places[1][4].GetDouble(), places[1][5].GetInt32()));
        Assert.Equal(1, map.GetProperty("notOnMap").GetInt32()); // A4: its site has no position
        Assert.False(map.GetProperty("truncated").GetBoolean());
        // Every non-disposed asset is somewhere: a point, on a square, or not on the map.
        Assert.Equal(6, points.Count + places.Sum(p => p[5].GetInt32()) + map.GetProperty("notOnMap").GetInt32());

        // Lines: the linear asset with its line as stored and its open work along it.
        var line = Assert.Single(Map8.Rows(map, "lines"));
        Assert.Equal((a6, "A6", 0m, 12.5m), (line[0].GetGuid(), line[1].GetString(), line[2].GetDecimal(), line[3].GetDecimal()));
        Assert.Equal(Map8.L3.Select(p => (p[0], p[1])), line[4].EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())));
        var defect = Assert.Single(line[5].EnumerateArray());
        Assert.Equal((leak, leakNumber, 7.25m), (defect[0].GetGuid(), defect[1].GetString(), defect[2].GetDecimal()));
        Assert.Equal(JsonValueKind.Null, defect[3].ValueKind);

        // A site picked: only its assets (A4 is the only one at the bare site, and it is not on the map).
        var only = await Get(admin, $"/api/map/assets?siteId={bare}");
        Assert.Empty(Map8.Rows(only, "points"));
        Assert.Empty(Map8.Rows(only, "places"));
        Assert.Empty(Map8.Rows(only, "lines"));
        Assert.Equal(1, only.GetProperty("notOnMap").GetInt32());

        // Without workorders.view the lines carry no work.
        var viewer = await Chain7.RoleUserAsync(fx, admin, "Map viewer", "assets.view");
        var plain = Assert.Single(Map8.Rows(await Get(viewer.Client, "/api/map/assets"), "lines"));
        Assert.Empty(plain[5].EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync("/api/map/work")).StatusCode);
    }

    [SkippableFact]
    public async Task Colour_by_health_sends_bands()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var good = await Map8.AssetAsync(org.Admin, org.Site, "H1", lat: 30.01, lng: 31.01);
        var veryPoor = await Map8.AssetAsync(org.Admin, org.Site, "H2", lat: 30.02, lng: 31.02);
        var failing = await Map8.AssetAsync(org.Admin, org.Site, "H3", lat: 30.03, lng: 31.03);
        var none = await Map8.AssetAsync(org.Admin, org.Site, "H4", lat: 30.04, lng: 31.04);
        var unscored = await Map8.AssetAsync(org.Admin, org.Site, "H5", lat: 30.05, lng: 31.05);
        await HealthAsync(org.Tenant, good, 85);
        await HealthAsync(org.Tenant, veryPoor, 30);
        await HealthAsync(org.Tenant, failing, 10);
        await HealthAsync(org.Tenant, unscored, null); // a row with no score

        var byHealth = Map8.ById(await Get(org.Admin, "/api/map/assets?colour=health"), "points");
        Assert.Equal(("good", "veryPoor", "failing", (string?)null, (string?)null),
            (Map8.Text(byHealth[good][5]), Map8.Text(byHealth[veryPoor][5]), Map8.Text(byHealth[failing][5]), Map8.Text(byHealth[none][5]), Map8.Text(byHealth[unscored][5])));

        foreach (var path in new[] { "/api/map/assets?colour=status", "/api/map/assets" })
            Assert.All(Map8.Rows(await Get(org.Admin, path), "points"), p => Assert.Equal(JsonValueKind.Null, p[5].ValueKind));
    }

    [Fact]
    public void Caps_are_pinned()
    {
        Assert.Equal((30_000, 10_000, 5_000, 2_000, 2_000, 200_000),
            (MapCaps.Assets, MapCaps.Places, MapCaps.Work, MapCaps.Permits, MapCaps.Lines, MapCaps.LinePointsPerAnswer));
        Assert.Equal((0.01, 5, 100, 500), (MapCaps.NearBoxDegrees, MapCaps.NearAssets, MapCaps.NearAssetM, MapCaps.NearLocationM));
        foreach (var n in new[] { MapCaps.Assets, MapCaps.Places, MapCaps.Work, MapCaps.Permits, MapCaps.Lines, MapCaps.LinePointsPerAnswer })
        {
            var (over, truncated) = MapCaps.Cap(Enumerable.Range(0, n + 1), n);
            Assert.Equal(n, over.Count);
            Assert.True(truncated);
            Assert.Equal(n - 1, over[^1]); // the first n, in order
            var (exact, notTruncated) = MapCaps.Cap(Enumerable.Range(0, n), n);
            Assert.Equal(n, exact.Count);
            Assert.False(notTruncated);
        }
        // It reads only one row past the cap.
        static IEnumerable<int> Endless() { for (var i = 0; ; i++) yield return i; }
        var endless = MapCaps.Cap(Endless(), 3);
        Assert.Equal([0, 1, 2], endless.Rows);
        Assert.True(endless.Truncated);
    }

    [SkippableFact]
    public async Task Work_points_follow_the_chain()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        await TestSettings.SetSettingsAsync(admin, x => x["timeZone"] = "Africa/Cairo"); // UTC+2
        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, "Africa/Cairo");
        var s = await Map8.SiteAsync(admin, "S", "Cairo plant", 30.0444, 31.2357);
        var bare = await Map8.SiteAsync(admin, "S2", "Unplaced plant");
        var hall = await Map8.LocationAsync(admin, s, "L1", "Packing hall", lat: 30.045, lng: 31.236);
        var wm = await Map8.LinearAsync(admin, s, "WM-01", hall);
        var parent = await Map8.AssetAsync(admin, s, "P1", hall, 30.06, 31.26);
        var component = await Map8.AssetAsync(admin, s, "P1-C", hall, parent: parent);
        var r1 = await Map8.AssetAsync(admin, s, "R1", hall, 30.07, 31.27);
        var r2 = await Map8.AssetAsync(admin, s, "R2", hall, 30.08, 31.28);
        var r3 = await Map8.AssetAsync(admin, s, "R3", hall, 30.09, 31.29);
        var (e1, _) = await EmployeeAsync(admin, "E1");
        var (e2, _) = await EmployeeAsync(admin, "E2");
        var team = Id(await Ok(await admin.PostAsJsonAsync("/api/teams", new { code = "T1", name = "Night crew", siteId = s, memberIds = Array.Empty<Guid>() })));

        var spot = await Map8.WorkAsync(admin, s, "Spot", hall, extra: new(Map8.Spot(30.05, 31.25)) { ["assigneeIds"] = new[] { e1 }, ["dueDate"] = Iso(today.AddDays(-1)) });
        var chain = await Map8.WorkAsync(admin, s, "Leak", hall, wm, new(Map8.Spot(null, null, 7.25m)) { ["dueDate"] = Iso(today) });
        var comp = await Map8.WorkAsync(admin, s, "Component", hall, component, new() { ["dueDate"] = Iso(today.AddDays(5)) });
        var atHall = await Map8.WorkAsync(admin, s, "Hall", hall, extra: new() { ["assigneeIds"] = new[] { e1, e2 }, ["dueDate"] = Iso(today.AddDays(30)) });
        var atSite = await Map8.WorkAsync(admin, s, "Site");
        await SqlTeam(atSite, team);
        var nowhere = await Map8.WorkAsync(admin, bare, "Nowhere", extra: new() { ["assigneeIds"] = new[] { e2 } });
        var round = await Map8.WorkAsync(admin, s, "Round", hall);
        await RoundAsync(round, r1, r2, r3);
        var done = await Map8.WorkAsync(admin, s, "Done", hall);
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == done).ExecuteUpdateAsync(x => x.SetProperty(w => w.Status, WorkOrderStatus.Completed)));

        var map = await Get(admin, "/api/map/work");
        var points = Map8.ById(map, "points");
        Assert.Equal(new[] { spot, chain, comp, atHall, atSite, round }.Order(), points.Keys.Order()); // open work only; Nowhere has no point
        Assert.Equal(1, map.GetProperty("notOnMap").GetInt32());
        Assert.False(map.GetProperty("truncated").GetBoolean());
        int Src(Guid id) => points[id][9].GetInt32();
        Assert.Equal((1, 2, 4, 5, 6, 3), (Src(spot), Src(chain), Src(comp), Src(atHall), Src(atSite), Src(round)));
        var placed = Chainage.WorkPlace(Map8.L3, 0m, 12.5m, 7.25m, null)!.Value;
        Assert.Equal((Map8.Round5(placed.Lat), Map8.Round5(placed.Lng)), Map8.LatLng(points[chain], 2));
        Assert.Equal((30.05, 31.25), Map8.LatLng(points[spot], 2));
        Assert.Equal((30.06, 31.26), Map8.LatLng(points[comp], 2)); // the parent asset's
        Assert.Equal((30.045, 31.236), Map8.LatLng(points[atHall], 2));
        Assert.Equal((30.0444, 31.2357), Map8.LatLng(points[atSite], 2));
        Assert.Equal((30.07, 31.27), Map8.LatLng(points[round], 2)); // its first round asset's

        // The tuple: number, status, priority, due date, overdue against the organization's today, assigned.
        var first = points[spot];
        Assert.Equal((await Get(admin, $"/api/work-orders/{spot}")).GetProperty("number").GetString(), first[1].GetString());
        Assert.Equal(("Open", "Medium", Iso(today.AddDays(-1)), true, true), (first[4].GetString(), first[5].GetString(), first[6].GetString(), first[7].GetBoolean(), first[8].GetBoolean()));
        Assert.Equal((Iso(today), false, false), (points[chain][6].GetString(), points[chain][7].GetBoolean(), points[chain][8].GetBoolean()));
        Assert.Equal((JsonValueKind.Null, false), (points[atSite][6].ValueKind, points[atSite][7].GetBoolean()));

        // A round: each of its assets' points, in order.
        var rounds = Map8.Rows(map, "rounds");
        Assert.Equal([(round, r1, 1, 30.07, 31.27), (round, r2, 2, 30.08, 31.28), (round, r3, 3, 30.09, 31.29)],
            rounds.Select(r => (r[0].GetGuid(), r[1].GetGuid(), r[2].GetInt32(), r[3].GetDouble(), r[4].GetDouble())).ToList());

        // Filters narrow as named.
        async Task<List<Guid>> Ids(string query) => Map8.ById(await Get(admin, "/api/map/work?" + query), "points").Keys.Order().ToList();
        Assert.Equal([spot], await Ids("due=overdue"));
        Assert.Equal([chain], await Ids("due=today"));
        Assert.Equal(new[] { chain, comp }.Order(), await Ids("due=week"));
        Assert.Equal(new[] { chain, comp, atSite, round }.Order(), await Ids("unassigned=true"));
        Assert.Equal(new[] { spot, atHall }.Order(), await Ids($"employeeId={e1}"));
        Assert.Equal([atSite], await Ids($"teamId={team}"));
        Assert.Equal(new[] { spot, chain, comp, atHall, atSite, round }.Order(), await Ids($"siteId={s}&due=all"));
        var bareOnly = await Get(admin, $"/api/map/work?siteId={bare}");
        Assert.Empty(Map8.Rows(bareOnly, "points"));
        Assert.Equal(1, bareOnly.GetProperty("notOnMap").GetInt32());
        Assert.Equal(0, (await Get(admin, "/api/map/work?due=overdue")).GetProperty("notOnMap").GetInt32());
    }

    [SkippableFact]
    public async Task Permits_follow_their_work_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var bare = await Map8.SiteAsync(org.Admin, "S2", "Unplaced plant");
        var spot = await Map8.WorkAsync(org.Admin, org.Site, "Weld the rail", org.Location, extra: Map8.Spot(30.05, 31.25));
        var nowhere = await Map8.WorkAsync(org.Admin, bare, "Weld elsewhere");
        var validTo = DateTimeOffset.UtcNow.AddHours(2);
        var issued = await SafetyRig.PermitAsync(fx, spot, "HOT", PermitStatus.Issued, DateTimeOffset.UtcNow.AddMinutes(-5), validTo);
        await SafetyRig.PermitAsync(fx, spot, "ELEC", PermitStatus.Closed, DateTimeOffset.UtcNow.AddHours(-3), DateTimeOffset.UtcNow.AddHours(-1));
        await SafetyRig.PermitAsync(fx, nowhere, "HOT", PermitStatus.Requested);

        var map = await Get(org.Admin, "/api/map/permits");
        var point = Assert.Single(Map8.Rows(map, "points"));
        var number = await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == issued).Select(p => p.Number).SingleAsync());
        Assert.Equal((issued, number, spot, 30.05, 31.25, "Issued", 1),
            (point[0].GetGuid(), point[1].GetString(), point[2].GetGuid(), point[3].GetDouble(), point[4].GetDouble(), point[5].GetString(), point[7].GetInt32()));
        Assert.Equal(validTo.ToUnixTimeSeconds(), point[6].GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal(1, map.GetProperty("notOnMap").GetInt32());
        Assert.False(map.GetProperty("truncated").GetBoolean());
        var bareOnly = await Get(org.Admin, $"/api/map/permits?siteId={bare}");
        Assert.Empty(Map8.Rows(bareOnly, "points"));
        Assert.Equal(1, bareOnly.GetProperty("notOnMap").GetInt32());
    }

    [SkippableFact]
    public async Task Site_and_branch_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var s1 = await Map8.SiteAsync(admin, "N1", "North", 30.0, 31.0);
        var s2 = await Map8.SiteAsync(admin, "N2", "South", 29.9, 31.1);
        var s3 = await Map8.SiteAsync(admin, "N3", "Unplaced");
        var ls2 = await Map8.LocationAsync(admin, s2, "LS2", "South hall", lat: 29.9004, lng: 31.1004);
        var a1 = await Map8.AssetAsync(admin, s1, "SA1", lat: 30.001, lng: 31.001);
        var a2 = await Map8.AssetAsync(admin, s1, "SA2");
        var b1 = await Map8.AssetAsync(admin, s2, "SB1", lat: 29.9002, lng: 31.1002);
        var b2 = await Map8.AssetAsync(admin, s2, "SB2", ls2);
        var b3 = await Map8.LinearAsync(admin, s2, "SB3");
        await Map8.AssetAsync(admin, s3, "SC1");
        var w1 = await Map8.WorkAsync(admin, s1, "North job");
        var w2 = await Map8.WorkAsync(admin, s2, "South job");
        var w3 = await Map8.WorkAsync(admin, s3, "Unplaced job");
        var w4 = await Map8.WorkAsync(admin, s2, "South leak", asset: b3, extra: Map8.Spot(null, null, 2m));
        var p1 = await SafetyRig.PermitAsync(fx, w1, "HOT", PermitStatus.Issued, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1));
        var p2 = await SafetyRig.PermitAsync(fx, w2, "HOT", PermitStatus.Issued, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1));
        await SafetyRig.PermitAsync(fx, w3, "HOT", PermitStatus.Requested);

        // The admin sees everything.
        var all = await Get(admin, "/api/map/assets");
        Assert.Equal(new[] { a1, b1, b3 }.Order(), Map8.ById(all, "points").Keys.Order());
        Assert.Equal(new[] { s1, ls2 }.Order(), Map8.ById(all, "places", 1).Keys.Order());
        Assert.Equal([b3], Map8.ById(all, "lines").Keys.ToList());
        Assert.Single(Map8.Rows(all, "lines")[0][5].EnumerateArray());
        Assert.Equal(1, all.GetProperty("notOnMap").GetInt32());
        var allWork = await Get(admin, "/api/map/work");
        Assert.Equal(new[] { w1, w2, w4 }.Order(), Map8.ById(allWork, "points").Keys.Order());
        Assert.Equal(1, allWork.GetProperty("notOnMap").GetInt32());
        var allPermits = await Get(admin, "/api/map/permits");
        Assert.Equal(new[] { p1, p2 }.Order(), Map8.ById(allPermits, "points").Keys.Order());
        Assert.Equal(1, allPermits.GetProperty("notOnMap").GetInt32());

        // A person limited to North gets only North's points, squares, lines, work, permits and counts.
        var north = await UserAsync(fx, admin, "Maintenance Manager", siteIds: [s1]);
        var mine = await Get(north.Client, "/api/map/assets");
        Assert.Equal([a1], Map8.ById(mine, "points").Keys.ToList());
        var square = Assert.Single(Map8.Rows(mine, "places"));
        Assert.Equal(("site", s1, 1), (square[0].GetString(), square[1].GetGuid(), square[5].GetInt32())); // SA2
        Assert.Empty(Map8.Rows(mine, "lines"));
        Assert.Equal(0, mine.GetProperty("notOnMap").GetInt32());
        Assert.Equal(0, (await Get(north.Client, $"/api/map/assets?siteId={s2}")).GetProperty("points").GetArrayLength());
        var myWork = await Get(north.Client, "/api/map/work");
        Assert.Equal([w1], Map8.ById(myWork, "points").Keys.ToList());
        Assert.Empty(Map8.Rows(myWork, "rounds"));
        Assert.Equal(0, myWork.GetProperty("notOnMap").GetInt32());
        var myPermits = await Get(north.Client, "/api/map/permits");
        Assert.Equal([p1], Map8.ById(myPermits, "points").Keys.ToList());
        Assert.Equal(0, myPermits.GetProperty("notOnMap").GetInt32());

        // Beside a South asset, nothing of South is suggested to them; the admin gets it.
        var adminNear = await Get(admin, "/api/map/near?lat=29.9002&lng=31.1002");
        Assert.Equal(b1, adminNear.GetProperty("assets")[0].GetProperty("id").GetGuid());
        Assert.Equal(ls2, adminNear.GetProperty("location").GetProperty("id").GetGuid());
        Assert.Equal(s2, adminNear.GetProperty("site").GetProperty("id").GetGuid());
        var near = await Get(north.Client, "/api/map/near?lat=29.9002&lng=31.1002");
        Assert.Empty(near.GetProperty("assets").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, near.GetProperty("location").ValueKind);
        Assert.Equal(s1, near.GetProperty("site").GetProperty("id").GetGuid()); // the only site they see

        // A branch: L2 under L1. The person limited to L2 doesn't see L1, so A2 falls through to the site's square, never L1's.
        var l1 = await Map8.LocationAsync(admin, s1, "BL1", "Upper hall", lat: 30.002, lng: 31.002);
        var l2 = await Map8.LocationAsync(admin, s1, "BL2", "Lower bay", parent: l1);
        await Map8.AssetAsync(admin, s1, "SA3", l2);
        var adminSquares = Map8.ById(await Get(admin, $"/api/map/assets?siteId={s1}"), "places", 1);
        Assert.Equal(1, adminSquares[l1][5].GetInt32()); // the admin: SA3 on L1
        var (branchClient, _) = await SiteAccessTests.UserAsync(fx, admin, "Maintenance Manager", locationIds: [l2]);
        var branch = await Get(branchClient, "/api/map/assets");
        Assert.Empty(Map8.Rows(branch, "points"));
        var onSite = Assert.Single(Map8.Rows(branch, "places"));
        Assert.Equal(("site", s1, 1), (onSite[0].GetString(), onSite[1].GetGuid(), onSite[5].GetInt32()));
        Assert.DoesNotContain(Map8.Rows(branch, "places"), p => p[1].GetGuid() == l1);
        Assert.Equal(0, branch.GetProperty("notOnMap").GetInt32());
    }

    [SkippableFact]
    public async Task Near_suggests()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        // Offsets north of (30.0, 31.0): 0.0009° of latitude is 100.08 m (shared test values).
        const double PerM = 0.0009 / 100.08;
        var near = await Map8.SiteAsync(admin, "NS", "Near plant", 30.01, 31.0); // about 1.1 km away
        await Map8.SiteAsync(admin, "FS", "Far plant", 30.2, 31.2);
        await Map8.SiteAsync(admin, "US", "Unplaced plant");
        await DbAsync(fx, db => db.Sites.IgnoreQueryFilters().Where(x => x.Id == org.Site).ExecuteUpdateAsync(x => x.SetProperty(y => y.Latitude, 30.0444).SetProperty(y => y.Longitude, 31.2357)));
        var a50 = await Map8.AssetAsync(admin, near, "N50", lat: 30.0 + 50 * PerM, lng: 31.0);
        var a90 = await Map8.AssetAsync(admin, near, "N90", lat: 30.0 + 90 * PerM, lng: 31.0);
        await Map8.AssetAsync(admin, near, "N150", lat: 30.0 + 150 * PerM, lng: 31.0);
        var gone = await Map8.AssetAsync(admin, near, "N20", lat: 30.0 + 20 * PerM, lng: 31.0);
        await DisposeAsync(gone);
        var l400 = await Map8.LocationAsync(admin, near, "L400", "Pump house", lat: 30.0 + 400 * PerM, lng: 31.0);
        await Map8.LocationAsync(admin, near, "L450", "Store", lat: 30.0 + 450 * PerM, lng: 31.0);
        await Map8.LocationAsync(admin, near, "L600", "Gate", lat: 30.0 + 600 * PerM, lng: 31.1); // far from (30.0, 31.0); 600 m from (30.0, 31.1)

        var answer = await Get(admin, "/api/map/near?lat=30.0&lng=31.0");
        var assets = answer.GetProperty("assets").EnumerateArray().ToList();
        Assert.Equal([a50, a90], assets.Select(a => a.GetProperty("id").GetGuid()).ToList());
        Assert.Equal(("N50", "Asset N50", 50), (assets[0].GetProperty("number").GetString(), assets[0].GetProperty("name").GetString(), assets[0].GetProperty("distanceM").GetInt32()));
        Assert.Equal(90, assets[1].GetProperty("distanceM").GetInt32());
        var location = answer.GetProperty("location");
        Assert.Equal((l400, "Pump house", 400), (location.GetProperty("id").GetGuid(), location.GetProperty("name").GetString(), location.GetProperty("distanceM").GetInt32()));
        Assert.Equal((near, "Near plant"), (answer.GetProperty("site").GetProperty("id").GetGuid(), answer.GetProperty("site").GetProperty("name").GetString()));

        var farther = await Get(admin, "/api/map/near?lat=30.0&lng=31.1");
        Assert.Empty(farther.GetProperty("assets").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, farther.GetProperty("location").ValueKind); // the gate is 600 m away

        // A person limited to a site without a position: that site; none at all for someone without a site to see.
        var unplaced = await DbAsync(fx, db => db.Sites.IgnoreQueryFilters().Where(x => x.TenantId == org.Tenant && x.Code == "US").Select(x => x.Id).SingleAsync());
        var limited = await UserAsync(fx, admin, "Maintenance Manager", siteIds: [unplaced]);
        var theirs = await Get(limited.Client, "/api/map/near?lat=30.0&lng=31.0");
        Assert.Equal(unplaced, theirs.GetProperty("site").GetProperty("id").GetGuid());
        Assert.Empty(theirs.GetProperty("assets").EnumerateArray());

        Assert.Contains(Geo.ZeroZero, await Bad(await admin.GetAsync("/api/map/near?lat=0&lng=0")));
        Assert.Contains(Geo.LatitudeRange, await Bad(await admin.GetAsync("/api/map/near?lat=91&lng=31")));
        Assert.Contains(Geo.LongitudeRange, await Bad(await admin.GetAsync("/api/map/near?lat=30&lng=181")));
        Assert.Contains(Geo.BothOrNeither, await Bad(await admin.GetAsync("/api/map/near?lat=30")));
    }

    [SkippableFact]
    public async Task Map_answers_are_compressed_and_versioned()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Map8.AssetAsync(org.Admin, org.Site, "C1", lat: 30.01, lng: 31.01);
        foreach (var route in Map8.Routes)
        {
            async Task<HttpResponseMessage> Send(string[] encodings, string? etag = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, route);
                foreach (var e in encodings) request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue(e));
                if (etag is not null) request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(etag));
                return await org.Admin.SendAsync(request);
            }
            var br = await Send(["br", "gzip"]);
            Assert.Equal(HttpStatusCode.OK, br.StatusCode);
            Assert.Equal(["br"], br.Content.Headers.ContentEncoding);
            var gzip = await Send(["gzip"]);
            Assert.Equal(["gzip"], gzip.Content.Headers.ContentEncoding);
            var etag = br.Headers.ETag?.Tag;
            Assert.NotNull(etag);
            Assert.Equal(etag, gzip.Headers.ETag?.Tag); // the version is of the answer, not of its encoding
            Assert.Equal(HttpStatusCode.NotModified, (await Send(["br"], etag)).StatusCode);
        }
    }

    [SkippableFact]
    public async Task Thousands_of_assets_and_jobs_in_one_answer()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        // More rows than SQL Server takes parameters (2,100): every list of ids must still load in one answer.
        const int count = 2_300;
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, async db =>
        {
            for (var i = 0; i < count; i++)
            {
                var asset = new Asset { TenantId = org.Tenant, AssetNumber = $"M-{i:D5}", Name = $"Motor {i}", SiteId = org.Site, Latitude = 30 + i * 1e-5, Longitude = 31 };
                db.Assets.Add(asset);
                db.WorkOrders.Add(new WorkOrder { TenantId = org.Tenant, Number = $"MW-{i:D5}", Title = "Check", SiteId = org.Site, AssetId = asset.Id });
            }
            return await db.SaveChangesAsync();
        });
        var assets = await Get(org.Admin, "/api/map/assets");
        Assert.Equal(count, assets.GetProperty("points").GetArrayLength());
        var work = await Get(org.Admin, "/api/map/work");
        var points = Map8.Rows(work, "points");
        Assert.Equal(count, points.Count);
        Assert.All(points, p => Assert.Equal((int)MapPointSource.Asset, p[9].GetInt32()));
        Assert.Equal("MW-00000", points[0][1].GetString()); // by number
    }
}
