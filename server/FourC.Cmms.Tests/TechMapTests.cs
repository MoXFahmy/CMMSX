using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>Builders for the 0.42.0 phone map tests.</summary>
public static class TechMap10
{
    public const string NotLinked = "Your account isn't linked to an employee. Ask an administrator to link it under People.";
    public const string Newer = "A newer position was saved; this one was not used.";

    /// <summary>A fix 0.0009° north of (30.0, 31.0): 100.08 m away (shared test values), ±10 m.</summary>
    public static readonly object Fix100 = new { latitude = 30.0009, longitude = 31.0, accuracyM = 10 };

    public static async Task<JsonElement> MapAsync(HttpClient c) => await Ok(await c.GetAsync("/api/tech/map"));

    /// <summary>A work order body part: assigned to <paramref name="employees"/> and due on <paramref name="due"/>, plus <paramref name="extra"/>.</summary>
    public static Dictionary<string, object?> Mine(Guid[] employees, DateOnly? due = null, Dictionary<string, object?>? extra = null) =>
        new(extra ?? []) { ["assigneeIds"] = employees, ["dueDate"] = due is { } d ? Iso(d) : null };

    /// <summary>An employee linked to <paramref name="userId"/> who works at <paramref name="sites"/> (all sites when null).</summary>
    public static async Task<Guid> LinkedAsync(HttpClient admin, Guid userId, string code, Guid[]? sites = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/employees", new { code, fullName = $"Tech {code}", isContractor = false, userId, siteIds = sites })));

    public static object?[] Tuple(JsonElement row) => row.EnumerateArray().Select(Value).ToArray();

    /// <summary>A tuple value as a plain .NET value: numbers as decimal, null as null.</summary>
    public static object? Value(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Number => e.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => e.TryGetGuid(out var g) ? g : e.GetString(),
        _ => e.GetRawText(),
    };

    public static object?[] Row(params object?[] values) => values.Select(v => v switch
    {
        double d => (object?)(decimal)d,
        int i => (decimal)i,
        _ => v,
    }).ToArray();
}

/// <summary>
/// Maps 0.42.0, Task 10, on a server without a map style: the phone's answers are byte for byte what they were before positions, lines, spots
/// and chainage were set, and <c>/api/tech/map</c> is off (Review Focus 1).
/// </summary>
public class TechMapOffTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<HttpResponseMessage> PutAssetAsync(HttpClient c, Guid asset, Dictionary<string, object?> extra)
    {
        var d = await Ok(await c.GetAsync($"/api/assets/{asset}"));
        var body = new Dictionary<string, object?>
        {
            ["assetNumber"] = d.GetProperty("assetNumber").GetString(), ["name"] = d.GetProperty("name").GetString(), ["siteId"] = d.GetProperty("siteId").GetGuid(),
            ["locationId"] = d.GetProperty("locationId").ValueKind == JsonValueKind.Null ? null : d.GetProperty("locationId").GetGuid(),
            ["parentAssetId"] = null, ["status"] = d.GetProperty("status").GetString(), ["criticality"] = d.GetProperty("criticality").GetString(),
            ["warrantyType"] = "None", ["rowVersion"] = d.GetProperty("rowVersion").GetString(),
        };
        foreach (var (k, v) in extra) body[k] = v;
        return await c.PutAsJsonAsync($"/api/assets/{asset}", body);
    }

    private static async Task<(byte[] Bytes, string? ETag)> ReadAsync(HttpClient c, string path)
    {
        var r = await c.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await r.Content.ReadAsByteArrayAsync(), r.Headers.ETag?.Tag);
    }

    [SkippableFact]
    public async Task Maps_off_phone_answers_are_byte_identical()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var me = await TechMap10.LinkedAsync(admin, org.AdminId, "E1");
        var s = await Map8.SiteAsync(admin, "S", "Cairo plant", 30.0444, 31.2357);
        var hall = await Map8.LocationAsync(admin, s, "L1", "Packing hall", lat: 30.045, lng: 31.236);
        var store = await Map8.LocationAsync(admin, s, "L2", "Store room", lat: 30.046, lng: 31.237);
        var pump = await Map8.AssetAsync(admin, s, "P1", hall);
        var wm = await Map8.AssetAsync(admin, s, "WM-01", hall);
        var shelf = await StoreAsync(admin, s);
        var part = await PartAsync(admin, shelf);
        await ReceiveAsync(admin, part, shelf, 4);
        var today = Today;
        await Map8.WorkAsync(admin, s, "Pump check", hall, pump, TechMap10.Mine([me], today));
        var leakBody = TechMap10.Mine([me], today.AddDays(1));
        var leak = await Map8.WorkAsync(admin, s, "Leak", hall, wm, leakBody);
        await Map8.WorkAsync(admin, s, "Store check", store, extra: TechMap10.Mine([me], today.AddDays(2)));

        string[] paths = ["/api/tech/bundle", "/api/tech/places", "/api/tech/stock"];
        var before = new List<(byte[] Bytes, string? ETag)>();
        foreach (var p in paths) before.Add(await ReadAsync(admin, p));
        Assert.Equal(3, JsonDocument.Parse(before[0].Bytes).RootElement.GetProperty("jobs").GetArrayLength());

        // Positions, a line and a job's spot and chainage, all through the API.
        await Ok(await PutAssetAsync(admin, pump, new() { ["managesPosition"] = true, ["latitude"] = 30.05, ["longitude"] = 31.24, ["positionSource"] = "Gps", ["positionAccuracyM"] = 8 }));
        await Ok(await admin.PutAsJsonAsync($"/api/locations/{store}", new Dictionary<string, object?>
        {
            ["siteId"] = s, ["parentId"] = null, ["code"] = "L2", ["name"] = "Store room", ["type"] = "Building", ["criticality"] = "Medium", ["isActive"] = true,
            ["managesPosition"] = true, ["latitude"] = 30.047, ["longitude"] = 31.238, ["positionSource"] = "Map",
        }));
        await Ok(await PutAssetAsync(admin, wm, new() { ["managesLinear"] = true, ["startChainageKm"] = 0m, ["endChainageKm"] = 12.5m, ["linePoints"] = Map8.L3 }));
        var leakUpdate = new Dictionary<string, object?>(leakBody)
        {
            ["title"] = "Leak", ["siteId"] = s, ["locationId"] = hall, ["assetId"] = wm, ["priority"] = "Medium", ["type"] = "Corrective",
        };
        foreach (var (k, v) in Map8.Spot(30.06, 31.26, 7.25m)) leakUpdate[k] = v;
        await Ok(await admin.PutAsJsonAsync($"/api/work-orders/{leak}", leakUpdate));
        var stored = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(w => w.Id == leak));
        Assert.Equal((30.06, 31.26, 7.25m), (stored.Latitude, stored.Longitude, stored.ChainageFromKm));

        for (var i = 0; i < paths.Length; i++)
        {
            var after = await ReadAsync(admin, paths[i]);
            Assert.True(before[i].Bytes.AsSpan().SequenceEqual(after.Bytes), $"{paths[i]} changed");
            Assert.Equal(before[i].ETag, after.ETag);
        }

        var map = await admin.GetAsync("/api/tech/map");
        Assert.Equal(HttpStatusCode.NotFound, map.StatusCode);
        Assert.Equal("Maps are off.", JsonDocument.Parse(await map.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
    }
}

/// <summary>
/// Maps 0.42.0, Task 10: <c>GET /api/tech/map</c>, the phone's <c>position.set</c> and <c>checkin.add</c> through the outbox, and the office's
/// check-ins list, on a server with a map style. A check-in keeps a distance, never a position.
/// </summary>
public class TechMapTests(MapsFixture fx) : IClassFixture<MapsFixture>
{
    private Task<int> RoundAsync(Guid workOrder, params Guid[] assets) => DbAsync(fx, async db =>
    {
        foreach (var (a, i) in assets.Select((a, i) => (a, i))) db.WorkOrderAssets.Add(new WorkOrderAsset { WorkOrderId = workOrder, AssetId = a, Sequence = i + 1 });
        return await db.SaveChangesAsync();
    });

    private Task<List<WorkOrderCheckIn>> CheckInsAsync(Guid workOrder) =>
        DbAsync(fx, db => db.WorkOrderCheckIns.IgnoreQueryFilters().AsNoTracking().Where(c => c.WorkOrderId == workOrder).OrderBy(c => c.At).ToListAsync());

    private Task<int> TenantCheckInsAsync(Guid tenant) => DbAsync(fx, db => db.WorkOrderCheckIns.IgnoreQueryFilters().CountAsync(c => c.TenantId == tenant));

    private static async Task<string> TitleAsync(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;

    private static List<Guid> Ids(JsonElement map, string name) => Map8.Rows(map, name).Select(r => r[0].GetGuid()).ToList();

    [SkippableFact]
    public async Task Phone_map_carries_my_jobs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var today = Today;
        var me = await TechMap10.LinkedAsync(admin, org.AdminId, "E1");
        var (other, _) = await EmployeeAsync(admin, "E2");
        var s = await Map8.SiteAsync(admin, "S", "Cairo plant", 30.0444, 31.2357);
        var bare = await Map8.SiteAsync(admin, "S2", "Unplaced plant");
        var hall = await Map8.LocationAsync(admin, s, "L1", "Packing hall", lat: 30.045, lng: 31.236);
        var bay = await Map8.LocationAsync(admin, s, "L2", "Bay", parent: hall);
        var a1 = await Map8.AssetAsync(admin, s, "A1", hall, 30.05, 31.24);
        await Map8.AssetAsync(admin, s, "A2", bay); // no position of its own
        var wm = await Map8.LinearAsync(admin, s, "WM-01", hall);
        var r1 = await Map8.AssetAsync(admin, s, "R1", hall, 30.07, 31.27);
        var r2 = await Map8.AssetAsync(admin, s, "R2", bay);
        var r3 = await Map8.AssetAsync(admin, bare, "R3");

        var spot = await Map8.WorkAsync(admin, s, "Spot", hall, extra: TechMap10.Mine([me], today.AddDays(-1), Map8.Spot(30.05, 31.25)));
        var chain = await Map8.WorkAsync(admin, s, "Leak at 7.25", hall, wm, TechMap10.Mine([me], today, Map8.Spot(null, null, 7.25m)));
        var nowhere = await Map8.WorkAsync(admin, bare, "Nowhere", extra: TechMap10.Mine([me], today.AddDays(1)));
        var round = await Map8.WorkAsync(admin, s, "Round", extra: TechMap10.Mine([me]));
        await RoundAsync(round, r1, r2, r3);
        await Map8.WorkAsync(admin, s, "Not mine", hall, extra: TechMap10.Mine([other], today));

        var bundle = await Ok(await admin.GetAsync("/api/tech/bundle"));
        var map = await TechMap10.MapAsync(admin);

        // Jobs: the bundle's, in its order; each with its point (or nulls), its chainage and whether its asset is linear.
        var jobs = Map8.Rows(map, "jobs");
        Assert.Equal(bundle.GetProperty("jobs").EnumerateArray().Select(j => j.GetProperty("id").GetGuid()).ToList(), jobs.Select(j => j[0].GetGuid()).ToList());
        Assert.Equal([spot, chain, nowhere, round], jobs.Select(j => j[0].GetGuid()).ToList());
        var placed = Chainage.WorkPlace(Map8.L3, 0m, 12.5m, 7.25m, null)!.Value;
        Assert.Equal(TechMap10.Row(spot, 30.05, 31.25, 1, null, null, false), TechMap10.Tuple(jobs[0]));
        Assert.Equal(TechMap10.Row(chain, Map8.Round5(placed.Lat), Map8.Round5(placed.Lng), 2, 7.25m, null, true), TechMap10.Tuple(jobs[1]));
        Assert.Equal(TechMap10.Row(nowhere, null, null, null, null, null, false), TechMap10.Tuple(jobs[2]));
        Assert.Equal(TechMap10.Row(round, 30.07, 31.27, 3, null, null, false), TechMap10.Tuple(jobs[3])); // its first round asset's

        // A round's assets in their order, with their points or nulls.
        Assert.Equal(
            [TechMap10.Row(round, r1, 30.07, 31.27, 3), TechMap10.Row(round, r2, 30.045, 31.236, 5), TechMap10.Row(round, r3, null, null, null)],
            Map8.Rows(map, "roundAssets").Select(TechMap10.Tuple).ToList());

        // Assets with a position of their own (a linear asset's first line point), by number; places with their own; the lines.
        Assert.Equal(
            [TechMap10.Row(a1, 30.05, 31.24, false), TechMap10.Row(r1, 30.07, 31.27, false), TechMap10.Row(wm, 30.0, 31.0, true)],
            Map8.Rows(map, "assets").Select(TechMap10.Tuple).ToList());
        Assert.Equal([TechMap10.Row(hall, 30.045, 31.236)], Map8.Rows(map, "locations").Select(TechMap10.Tuple).ToList());
        Assert.Equal([TechMap10.Row(s, 30.0444, 31.2357)], Map8.Rows(map, "sites").Select(TechMap10.Tuple).ToList());
        var line = Assert.Single(Map8.Rows(map, "lines"));
        Assert.Equal((wm, 0m, 12.5m), (line[0].GetGuid(), line[1].GetDecimal(), line[2].GetDecimal()));
        Assert.Equal(Map8.L3.Select(p => (p[0], p[1])), line[3].EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())));

        Assert.Equal(MapsSetupTests.Liberty, map.GetProperty("styleUrl").GetString());
        Assert.Equal((false, 200), (map.GetProperty("checkIn").GetProperty("on").GetBoolean(), map.GetProperty("checkIn").GetProperty("radiusM").GetInt32()));
        var can = map.GetProperty("can");
        Assert.Equal((true, true, true), (can.GetProperty("assetPosition").GetBoolean(), can.GetProperty("locationPosition").GetBoolean(), can.GetProperty("checkIn").GetBoolean()));
        Assert.Empty(Map8.Rows(map, "checkIns"));

        // A technician's role: no position setting, check-in allowed.
        var tech = await UserAsync(fx, admin, "Technician");
        await TechMap10.LinkedAsync(admin, tech.Id, "T1");
        var theirs = (await TechMap10.MapAsync(tech.Client)).GetProperty("can");
        Assert.Equal((false, false, true), (theirs.GetProperty("assetPosition").GetBoolean(), theirs.GetProperty("locationPosition").GetBoolean(), theirs.GetProperty("checkIn").GetBoolean()));
    }

    [SkippableFact]
    public async Task Without_assets_view_lists_are_empty()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s = await Map8.SiteAsync(org.Admin, "S", "Cairo plant", 30.0444, 31.2357);
        var hall = await Map8.LocationAsync(org.Admin, s, "L1", "Packing hall", lat: 30.045, lng: 31.236);
        await Map8.AssetAsync(org.Admin, s, "A1", hall, 30.05, 31.24);
        await Map8.LinearAsync(org.Admin, s, "WM-01", hall);
        var viewer = await Chain7.RoleUserAsync(fx, org.Admin, "Phone viewer", "workorders.view");
        var e = await TechMap10.LinkedAsync(org.Admin, viewer.Id, "V1");
        var job = await Map8.WorkAsync(org.Admin, s, "Spot", hall, extra: TechMap10.Mine([e], Today, Map8.Spot(30.05, 31.25)));

        var map = await TechMap10.MapAsync(viewer.Client);
        Assert.Equal(TechMap10.Row(job, 30.05, 31.25, 1, null, null, false), TechMap10.Tuple(Assert.Single(Map8.Rows(map, "jobs"))));
        foreach (var name in new[] { "assets", "locations", "sites", "lines" }) Assert.Empty(Map8.Rows(map, name));
        var can = map.GetProperty("can");
        Assert.Equal((false, false, false), (can.GetProperty("assetPosition").GetBoolean(), can.GetProperty("locationPosition").GetBoolean(), can.GetProperty("checkIn").GetBoolean()));

        // Without workorders.view there is no phone map.
        var places = await Chain7.RoleUserAsync(fx, org.Admin, "Places only", "assets.view");
        await TechMap10.LinkedAsync(org.Admin, places.Id, "V2");
        Assert.Equal(HttpStatusCode.Forbidden, (await places.Client.GetAsync("/api/tech/map")).StatusCode);
    }

    [SkippableFact]
    public async Task Off_organization_answers_404()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TechMap10.LinkedAsync(org.Admin, org.AdminId, "E1");
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.GetAsync("/api/tech/map")).StatusCode);

        var unlinked = await UserAsync(fx, org.Admin, "Technician");
        var r = await unlinked.Client.GetAsync("/api/tech/map");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(TechMap10.NotLinked, await TitleAsync(r));

        await TestSettings.SetSettingsAsync(org.Admin, x => x["maps"]!["on"] = false);
        var off = await org.Admin.GetAsync("/api/tech/map");
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
        Assert.Equal("Maps are off.", await TitleAsync(off));
    }

    [SkippableFact]
    public async Task One_site_technician_sees_only_their_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var s1 = await Map8.SiteAsync(admin, "N1", "North", 30.0, 31.0);
        var s2 = await Map8.SiteAsync(admin, "N2", "South", 29.9, 31.1);
        var l1 = await Map8.LocationAsync(admin, s1, "LN", "North hall", lat: 30.001, lng: 31.001);
        var l2 = await Map8.LocationAsync(admin, s2, "LS", "South hall", lat: 29.901, lng: 31.101);
        var a1 = await Map8.AssetAsync(admin, s1, "NA1", l1, 30.002, 31.002);
        var b1 = await Map8.AssetAsync(admin, s2, "SB1", l2, 29.902, 31.102);
        var wmNorth = await Map8.LinearAsync(admin, s1, "WN-01", l1);
        var wmSouth = await Map8.LinearAsync(admin, s2, "WS-01", l2);

        // Limited by their account to North: only North's jobs, assets, places and lines.
        var tech = await UserAsync(fx, admin, "Technician", siteIds: [s1]);
        var t = await TechMap10.LinkedAsync(admin, tech.Id, "T1");
        var north = await Map8.WorkAsync(admin, s1, "North job", l1, a1, TechMap10.Mine([t], Today));
        await Map8.WorkAsync(admin, s2, "South job", l2, b1, TechMap10.Mine([t], Today));
        var map = await TechMap10.MapAsync(tech.Client);
        var bundle = await Ok(await tech.Client.GetAsync("/api/tech/bundle"));
        Assert.Equal([north], bundle.GetProperty("jobs").EnumerateArray().Select(j => j.GetProperty("id").GetGuid()).ToList());
        Assert.Equal([north], Ids(map, "jobs"));
        Assert.Equal([a1, wmNorth], Ids(map, "assets"));
        Assert.Equal([l1], Ids(map, "locations"));
        Assert.Equal([s1], Ids(map, "sites"));
        Assert.Equal([wmNorth], Ids(map, "lines"));

        // Working at South (the employee's sites, as /tech/places): only South's assets, places and lines.
        var walker = await UserAsync(fx, admin, "Technician");
        await TechMap10.LinkedAsync(admin, walker.Id, "T2", [s2]);
        var south = await TechMap10.MapAsync(walker.Client);
        Assert.Equal([b1, wmSouth], Ids(south, "assets"));
        Assert.Equal([l2], Ids(south, "locations"));
        Assert.Equal([s2], Ids(south, "sites"));
        Assert.Equal([wmSouth], Ids(south, "lines"));
    }

    [SkippableFact]
    public async Task Compressed_and_versioned()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var me = await TechMap10.LinkedAsync(org.Admin, org.AdminId, "E1");
        await Map8.AssetAsync(org.Admin, org.Site, "C1", lat: 30.01, lng: 31.01);
        await Map8.WorkAsync(org.Admin, org.Site, "Spot", extra: TechMap10.Mine([me], Today, Map8.Spot(30.05, 31.25)));

        async Task<HttpResponseMessage> Send(string path, string[] encodings, string? etag = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            foreach (var e in encodings) request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue(e));
            if (etag is not null) request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(etag));
            return await org.Admin.SendAsync(request);
        }
        var br = await Send("/api/tech/map", ["br", "gzip"]);
        Assert.Equal(HttpStatusCode.OK, br.StatusCode);
        Assert.Equal(["br"], br.Content.Headers.ContentEncoding);
        var gzip = await Send("/api/tech/map", ["gzip"]);
        Assert.Equal(["gzip"], gzip.Content.Headers.ContentEncoding);
        var etag = br.Headers.ETag?.Tag;
        Assert.NotNull(etag);
        Assert.Equal(etag, gzip.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.NotModified, (await Send("/api/tech/map", ["br"], etag)).StatusCode);

        // The bundle is not compressed (only the map answers are).
        var bundle = await Send("/api/tech/bundle", ["br", "gzip"]);
        Assert.Equal(HttpStatusCode.OK, bundle.StatusCode);
        Assert.Empty(bundle.Content.Headers.ContentEncoding);
    }

    [SkippableFact]
    public async Task Position_set()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var asset = await Map8.AssetAsync(admin, org.Site, "P1", lat: 30.01, lng: 31.01); // typed, now
        var place = await Map8.LocationAsync(admin, org.Site, "LP", "Pump house");
        Task<Asset> StoredAsset() => DbAsync(fx, db => db.Assets.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == asset));
        Task<Location> StoredPlace() => DbAsync(fx, db => db.Locations.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == place));
        static object Fix(string kind, Guid id, double lat = 30.02, double lng = 31.02, int? accuracy = 8) =>
            new { kind, id, latitude = lat, longitude = lng, accuracyM = accuracy };
        static (string, string?) Said(JsonElement a) => (Status(a), Message(a));

        // Permissions: assets.edit for an asset, locations.manage for a location.
        var tech = await UserAsync(fx, admin, "Technician");
        Assert.Equal(("rejected", "You don't have permission to do this."), Said(await ActAsync(tech.Client, "position.set", Fix("asset", asset))));
        Assert.Equal(("rejected", "You don't have permission to do this."), Said(await ActAsync(tech.Client, "position.set", Fix("location", place))));

        // A rough fix, a fix without its accuracy, 0, 0 and out of range are refused.
        Assert.Equal(("rejected", "Your phone's position is only good to 101 m. Try outside, or pick on the map."),
            Said(await ActAsync(admin, "position.set", Fix("asset", asset, accuracy: 101))));
        Assert.Equal(("rejected", "This change couldn't be read."), Said(await ActAsync(admin, "position.set", Fix("asset", asset, accuracy: null))));
        Assert.Equal(("rejected", Geo.ZeroZero), Said(await ActAsync(admin, "position.set", Fix("asset", asset, 0, 0))));
        Assert.Equal(("rejected", Geo.LatitudeRange), Said(await ActAsync(admin, "position.set", Fix("asset", asset, 91))));

        // A fix older than the saved position: done, nothing changed.
        var typed = await StoredAsset();
        Assert.Equal(PositionSource.Typed, typed.PositionSource);
        Assert.Equal(("done", TechMap10.Newer), Said(await ActAsync(admin, "position.set", Fix("asset", asset), at: typed.PositionSetAt!.Value.AddMinutes(-5))));
        var unchanged = await StoredAsset();
        Assert.Equal((30.01, 31.01, PositionSource.Typed, (short?)null, typed.PositionSetAt),
            (unchanged.Latitude, unchanged.Longitude, unchanged.PositionSource, unchanged.PositionAccuracyM, unchanged.PositionSetAt));

        // A normal one: the fix, Gps, its accuracy, set at the change's time.
        var at = DateTimeOffset.UtcNow;
        Assert.Equal(("done", (string?)null), Said(await ActAsync(admin, "position.set", Fix("asset", asset), at: at)));
        var gps = await StoredAsset();
        Assert.Equal((30.02, 31.02, PositionSource.Gps, (short?)8, at), (gps.Latitude, gps.Longitude, gps.PositionSource, gps.PositionAccuracyM, gps.PositionSetAt!.Value));

        // Accepted whatever the maps switch says.
        await TestSettings.SetSettingsAsync(admin, x => x["maps"]!["on"] = false);
        var later = DateTimeOffset.UtcNow;
        Assert.Equal(("done", (string?)null), Said(await ActAsync(admin, "position.set", Fix("asset", asset, 30.03, 31.03, 5), at: later)));
        var off = await StoredAsset();
        Assert.Equal((30.03, 31.03, (short?)5, later), (off.Latitude, off.Longitude, off.PositionAccuracyM, off.PositionSetAt!.Value));

        // A location, with locations.manage.
        var placeAt = DateTimeOffset.UtcNow;
        Assert.Equal(("done", (string?)null), Said(await ActAsync(admin, "position.set", Fix("location", place, 30.04, 31.04, 12), at: placeAt)));
        var located = await StoredPlace();
        Assert.Equal((30.04, 31.04, PositionSource.Gps, (short?)12, placeAt),
            (located.Latitude, located.Longitude, located.PositionSource, located.PositionAccuracyM, located.PositionSetAt!.Value));

        // Another kind, a missing record and a record outside the person's sites are not found.
        Assert.Equal(("rejected", "Not found."), Said(await ActAsync(admin, "position.set", Fix("pipe", asset))));
        Assert.Equal(("rejected", "Not found."), Said(await ActAsync(admin, "position.set", Fix("asset", Guid.NewGuid()))));
        var elsewhere = await Map8.SiteAsync(admin, "S2", "Other plant");
        var far = await Map8.AssetAsync(admin, elsewhere, "P2");
        var manager = await UserAsync(fx, admin, "Maintenance Manager", siteIds: [org.Site]);
        Assert.Equal(("rejected", "Not found."), Said(await ActAsync(manager.Client, "position.set", Fix("asset", far))));
        Assert.Null((await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == far))).Latitude);
    }

    [SkippableFact]
    public async Task Check_in()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var me = await TechMap10.LinkedAsync(admin, org.AdminId, "E1");
        var s = await Map8.SiteAsync(admin, "S", "Plant", 30.0444, 31.2357);
        var bare = await Map8.SiteAsync(admin, "S2", "Unplaced plant");
        var job = await Map8.WorkAsync(admin, s, "Pump check", extra: TechMap10.Mine([me], Today, Map8.Spot(30.0, 31.0)));
        var job2 = await Map8.WorkAsync(admin, s, "Valve check", extra: TechMap10.Mine([me], Today, Map8.Spot(30.0, 31.0)));
        var nowhere = await Map8.WorkAsync(admin, bare, "Nowhere", extra: TechMap10.Mine([me], Today));
        static (string, string?) Said(JsonElement a) => (Status(a), Message(a));

        // Off (the default): refused, nothing stored.
        Assert.Equal(("rejected", CheckInRules.Off), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job)));
        Assert.Equal(0, await TenantCheckInsAsync(org.Tenant));

        // Queued while on, arriving after it was switched off: the same.
        await TestSettings.SetSettingsAsync(admin, x => { x["maps"]!["checkIn"] = true; x["maps"]!["checkInRadiusM"] = 100; });
        var queuedAt = DateTimeOffset.UtcNow;
        await TestSettings.SetSettingsAsync(admin, x => x["maps"]!["checkIn"] = false);
        Assert.Equal(("rejected", CheckInRules.Off), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job, at: queuedAt)));
        Assert.Equal(0, await TenantCheckInsAsync(org.Tenant));

        // Maps off with check-in on: the same.
        await TestSettings.SetSettingsAsync(admin, x => { x["maps"]!["checkIn"] = true; x["maps"]!["on"] = false; });
        Assert.Equal(("rejected", CheckInRules.Off), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job)));
        Assert.Equal(0, await TenantCheckInsAsync(org.Tenant));
        await TestSettings.SetSettingsAsync(admin, x => x["maps"]!["on"] = true);

        // Without workorders.execute, at 0, 0 or out of range: refused.
        var requester = await UserAsync(fx, admin, "Requester");
        Assert.Equal(("rejected", "You don't have permission to do this."), Said(await ActAsync(requester.Client, "checkin.add", TechMap10.Fix100, job)));
        Assert.Equal(("rejected", Geo.ZeroZero), Said(await ActAsync(admin, "checkin.add", new { latitude = 0.0, longitude = 0.0, accuracyM = 10 }, job)));
        Assert.Equal(("rejected", Geo.LongitudeRange), Said(await ActAsync(admin, "checkin.add", new { latitude = 30.0, longitude = 181.0, accuracyM = 10 }, job)));

        // Radius 100: 100 m away ±10 is near. Only a distance is kept.
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-30);
        var firstId = Guid.NewGuid();
        Assert.Equal(("done", (string?)null), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job, clientId: firstId, at: t0)));
        var row = Assert.Single(await CheckInsAsync(job));
        Assert.Equal((me, "Tech E1", 100, (short)10, true, MapPointSource.Spot, t0), (row.EmployeeId, row.EmployeeName, row.DistanceM, row.AccuracyM, row.Near, row.PointSource, row.At));
        Assert.InRange(row.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddMinutes(1));

        // Radius 50: 100 − 10 = 90 is not near.
        await TestSettings.SetSettingsAsync(admin, x => x["maps"]!["checkInRadiusM"] = 50);
        Assert.Equal(("done", (string?)null), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job2, at: t0)));
        var notNear = Assert.Single(await CheckInsAsync(job2));
        Assert.Equal((100, false), (notNear.DistanceM, notNear.Near));

        // A job without a point.
        Assert.Equal(("rejected", CheckInRules.NoPosition), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, nowhere)));
        Assert.Empty(await CheckInsAsync(nowhere));

        // Pressed again 4:59 later (or earlier): done, no new row; 5:00 later: a second row.
        Assert.Equal(("done", (string?)null), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job, at: t0.AddSeconds(299))));
        Assert.Equal(("done", (string?)null), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job, at: t0.AddSeconds(-299))));
        Assert.Single(await CheckInsAsync(job));
        Assert.Equal(("done", (string?)null), Said(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job, at: t0.AddMinutes(5))));
        Assert.Equal([t0, t0.AddMinutes(5)], (await CheckInsAsync(job)).Select(c => c.At).ToList());

        // Never a position: not on the row, not on the change's record, not in the activity log.
        Assert.DoesNotContain(typeof(WorkOrderCheckIn).GetProperties(), p =>
            p.Name.Contains("Lat", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Lng", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("Long", StringComparison.OrdinalIgnoreCase));
        var record = await DbAsync(fx, db => db.TechActions.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.ClientId == firstId));
        Assert.Equal(("checkin.add", "done", (string?)null), (record.Type, record.Status, record.Message));
        var messages = await DbAsync(fx, db => db.TechActions.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant).Select(a => a.Message).ToListAsync());
        Assert.DoesNotContain(messages, m => m != null && m.Contains("30.0009"));
        var changes = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant).Select(a => a.Changes).ToListAsync());
        Assert.DoesNotContain(changes, c => c != null && c.Contains("30.0009"));
    }

    [SkippableFact]
    public async Task Check_ins_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        await TestSettings.SetSettingsAsync(admin, x => x["maps"]!["checkIn"] = true);
        var me = await TechMap10.LinkedAsync(admin, org.AdminId, "E1");
        var tech = await UserAsync(fx, admin, "Technician");
        var t = await TechMap10.LinkedAsync(admin, tech.Id, "T1");
        var job = await Map8.WorkAsync(admin, org.Site, "Pump check", extra: TechMap10.Mine([me, t], Today, Map8.Spot(30.0, 31.0)));
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-30);
        Assert.Equal("done", Status(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job, at: t0)));
        Assert.Equal("done", Status(await ActAsync(tech.Client, "checkin.add", new { latitude = 30.00045, longitude = 31.0, accuracyM = 5 }, job, at: t0.AddMinutes(10))));

        var r = await admin.GetAsync($"/api/work-orders/{job}/check-ins");
        var text = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.DoesNotContain("latitude", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", text, StringComparison.OrdinalIgnoreCase);
        var list = JsonDocument.Parse(text).RootElement.EnumerateArray().ToList();
        Assert.Equal(2, list.Count);
        Assert.All(list, c => Assert.Equal(["id", "at", "employeeName", "distanceM", "accuracyM", "near", "pointSource"], c.EnumerateObject().Select(p => p.Name).ToList()));
        Assert.Equal(("Tech T1", 50, 5, true, "Spot", t0.AddMinutes(10)), (list[0].GetProperty("employeeName").GetString(), list[0].GetProperty("distanceM").GetInt32(),
            list[0].GetProperty("accuracyM").GetInt32(), list[0].GetProperty("near").GetBoolean(), list[0].GetProperty("pointSource").GetString(), list[0].GetProperty("at").GetDateTimeOffset()));
        Assert.Equal(("Tech E1", 100, true, t0), (list[1].GetProperty("employeeName").GetString(), list[1].GetProperty("distanceM").GetInt32(),
            list[1].GetProperty("near").GetBoolean(), list[1].GetProperty("at").GetDateTimeOffset()));

        // A job the caller can't see, or none at all: 404.
        var elsewhere = await Map8.SiteAsync(admin, "S2", "Other plant");
        var manager = await UserAsync(fx, admin, "Maintenance Manager", siteIds: [elsewhere]);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.Client.GetAsync($"/api/work-orders/{job}/check-ins")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/work-orders/{Guid.NewGuid()}/check-ins")).StatusCode);
    }

    [SkippableFact]
    public async Task My_latest_check_in_is_on_the_phone_map()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        await TestSettings.SetSettingsAsync(admin, x => x["maps"]!["checkIn"] = true);
        var me = await TechMap10.LinkedAsync(admin, org.AdminId, "E1");
        var tech = await UserAsync(fx, admin, "Technician");
        var t = await TechMap10.LinkedAsync(admin, tech.Id, "T1");
        var job = await Map8.WorkAsync(admin, org.Site, "Pump check", extra: TechMap10.Mine([me, t], Today, Map8.Spot(30.0, 31.0)));
        await Map8.WorkAsync(admin, org.Site, "Valve check", extra: TechMap10.Mine([me], Today.AddDays(1), Map8.Spot(30.0, 31.0)));
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-30);
        Assert.Equal("done", Status(await ActAsync(admin, "checkin.add", TechMap10.Fix100, job, at: t0)));
        Assert.Equal("done", Status(await ActAsync(admin, "checkin.add", new { latitude = 30.00045, longitude = 31.0, accuracyM = 5 }, job, at: t0.AddMinutes(6))));
        Assert.Equal("done", Status(await ActAsync(tech.Client, "checkin.add", TechMap10.Fix100, job, at: t0.AddMinutes(8))));

        var map = await TechMap10.MapAsync(admin);
        Assert.Equal((true, 200), (map.GetProperty("checkIn").GetProperty("on").GetBoolean(), map.GetProperty("checkIn").GetProperty("radiusM").GetInt32()));
        var mine = Assert.Single(Map8.Rows(map, "checkIns"));
        Assert.Equal((job, t0.AddMinutes(6), 50, true), (mine[0].GetGuid(), mine[1].GetDateTimeOffset(), mine[2].GetInt32(), mine[3].GetBoolean()));
        var theirs = Assert.Single(Map8.Rows(await TechMap10.MapAsync(tech.Client), "checkIns"));
        Assert.Equal((job, t0.AddMinutes(8), 100), (theirs[0].GetGuid(), theirs[1].GetDateTimeOffset(), theirs[2].GetInt32()));
    }
}
