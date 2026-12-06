using System.Security.Claims;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features.Maps;

/// <summary>
/// 0.42.0: what the map page reads. Every answer keeps to the person's own filters (sites and branches): what they can't see is neither a
/// point, nor counted on a square, nor counted as "not on the map". Answers are compact tuples, carry a version (ETag, 304) and are compressed.
/// No answer repeats what the request sent.
/// </summary>
public static class MapEndpoints
{
    private static readonly WorkOrderStatus[] LiveWork = [WorkOrderStatus.Open, WorkOrderStatus.InProgress, WorkOrderStatus.OnHold];
    private static readonly PermitStatus[] LivePermits = [PermitStatus.Requested, PermitStatus.Approved, PermitStatus.Issued, PermitStatus.Suspended];

    public static void MapMapEndpoints(this RouteGroupBuilder api)
    {
        // { points: [[id, number, lat, lng, status, band]], places: [[kind, id, name, lat, lng, count]],
        //   lines: [[id, number, startKm, endKm, points, defects: [[workOrderId, number, fromKm, toKm]]]], notOnMap, truncated }
        api.MapGet("/map/assets", async (Guid? siteId, string? colour, HttpContext http, CmmsDbContext db, PermissionService perms, IOptions<MapOptions> maps,
            IOptions<JsonOptions> json, CancellationToken ct) =>
        {
            if (!await MapSwitch.IsOnAsync(db, maps.Value, ct)) return MapSwitch.OffResult();
            var body = await AssetsAsync(db, siteId, string.Equals(colour, "health", StringComparison.OrdinalIgnoreCase),
                await CanSeeWorkAsync(http, perms), ct);
            return TechEndpoints.Versioned(http, JsonSerializer.SerializeToUtf8Bytes(body, json.Value.SerializerOptions));
        }).RequirePermission(Permissions.AssetsView).WithTags("Maps");

        // { points: [[id, number, lat, lng, status, priority, dueDate, overdue, assigned, src]], rounds: [[workOrderId, assetId, sequence, lat, lng]],
        //   notOnMap, truncated }
        api.MapGet("/map/work", async ([AsParameters] WorkFilter f, HttpContext http, CmmsDbContext db, IOptions<MapOptions> maps, IOptions<JsonOptions> json,
            CancellationToken ct) =>
        {
            if (!await MapSwitch.IsOnAsync(db, maps.Value, ct)) return MapSwitch.OffResult();
            var today = OrganizationTime.Today(DateTimeOffset.UtcNow, await OrganizationTime.ZoneOfAsync(db, ct));
            var body = await WorkAsync(db, f, today, ct);
            return TechEndpoints.Versioned(http, JsonSerializer.SerializeToUtf8Bytes(body, json.Value.SerializerOptions));
        }).RequirePermission(Permissions.WorkOrdersView).WithTags("Maps");

        // { points: [[permitId, number, workOrderId, lat, lng, status, validTo, src]], notOnMap, truncated }
        api.MapGet("/map/permits", async (Guid? siteId, HttpContext http, CmmsDbContext db, IOptions<MapOptions> maps, IOptions<JsonOptions> json,
            CancellationToken ct) =>
        {
            if (!await MapSwitch.IsOnAsync(db, maps.Value, ct)) return MapSwitch.OffResult();
            var body = await PermitsAsync(db, siteId, ct);
            return TechEndpoints.Versioned(http, JsonSerializer.SerializeToUtf8Bytes(body, json.Value.SerializerOptions));
        }).RequirePermission(Permissions.WorkOrdersView).WithTags("Maps");

        // { assets: [{ id, number, name, distanceM }], location: { id, name, distanceM } | null, site: { id, name } | null }: what a report from
        // the map suggests for a tapped point.
        api.MapGet("/map/near", async (double? lat, double? lng, HttpContext http, CmmsDbContext db, IOptions<MapOptions> maps, IOptions<JsonOptions> json,
            CancellationToken ct) =>
        {
            if (!await MapSwitch.IsOnAsync(db, maps.Value, ct)) return MapSwitch.OffResult();
            var v = new Validator();
            if (lat is null && lng is null) v.Add("latitude", Geo.BothOrNeither);
            foreach (var (field, message) in Geo.Problems(lat, lng)) v.Add(field, message);
            if (!v.IsValid) return v.Problem();
            var body = await NearAsync(db, lat!.Value, lng!.Value, ct);
            return TechEndpoints.Versioned(http, JsonSerializer.SerializeToUtf8Bytes(body, json.Value.SerializerOptions));
        }).RequirePermission(Permissions.AssetsView).WithTags("Maps");
    }

    /// <summary>The work map's filters. <c>type</c> and <c>priority</c> take comma lists of names (unknown names are ignored).</summary>
    public sealed record WorkFilter(Guid? SiteId, string? Due, string? Type, string? Priority, Guid? TradeId, Guid? TeamId, Guid? EmployeeId, bool? Unassigned);

    private sealed record Job(Guid Id, string Number, double? Lat, double? Lng, WorkOrderStatus Status, WorkPriority Priority, DateOnly? DueDate, bool Assigned,
        Guid? AssetId, decimal? FromKm, decimal? ToKm, Guid? LocationId, Guid SiteId);

    private sealed record Place(string Kind, Guid Id, string Name, double Lat, double Lng);

    private static async Task<bool> CanSeeWorkAsync(HttpContext http, PermissionService perms) =>
        (await perms.GetAsync(Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!))).Contains(Permissions.WorkOrdersView);

    private static async Task<object> AssetsAsync(CmmsDbContext db, Guid? siteId, bool byHealth, bool withWork, CancellationToken ct)
    {
        // Spare units (serial parts in stock, 0.24.0) stay off the map, as they stay off the site and location counts.
        var scope = db.Assets.AsNoTracking().Where(a => a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit);
        var locationScope = db.Locations.AsNoTracking();
        var siteScope = db.Sites.AsNoTracking();
        if (siteId is { } only)
        {
            scope = scope.Where(a => a.SiteId == only);
            locationScope = locationScope.Where(l => l.SiteId == only);
            siteScope = siteScope.Where(s => s.Id == only);
        }

        var rows = await scope.OrderBy(a => a.AssetNumber)
            .Select(a => new { a.Id, a.AssetNumber, a.Latitude, a.Longitude, a.Status, a.LocationId, a.SiteId, a.StartChainageKm, a.EndChainageKm, a.LinePoints })
            .ToListAsync(ct);
        var locationRows = await locationScope.Select(l => new { l.Id, l.Name, l.NameAr, l.Latitude, l.Longitude, l.Path }).ToListAsync(ct);
        var locations = locationRows.ToDictionary(l => l.Id);
        var sites = await siteScope.Select(s => new { s.Id, s.Name, s.Latitude, s.Longitude }).ToDictionaryAsync(s => s.Id, ct);
        var health = byHealth
            ? await db.AssetHealth.AsNoTracking().Where(h => h.Health != null && scope.Any(a => a.Id == h.AssetId))
                .Select(h => new { h.AssetId, Health = h.Health!.Value }).ToDictionaryAsync(h => h.AssetId, h => h.Health, ct)
            : new Dictionary<Guid, byte>();

        // Each asset without a point of its own is counted once: on the nearest location up its path with a position, else on its site, else not on the map.
        var placeOf = new Dictionary<Guid, Guid?>();
        Guid? PlaceOf(Guid locationId)
        {
            if (placeOf.TryGetValue(locationId, out var known)) return known;
            Guid? found = null;
            if (locations.TryGetValue(locationId, out var location))
                foreach (var step in PositionChain.Steps(locationId, location.Path))
                    if (locations.TryGetValue(step, out var l) && Geo.IsPosition(l.Latitude, l.Longitude)) { found = step; break; }
            return placeOf[locationId] = found;
        }

        var points = new List<object?[]>();
        var counts = new Dictionary<Guid, int>();
        var notOnMap = 0;
        foreach (var a in rows)
        {
            var chainAsset = new ChainAsset(a.Id, a.AssetNumber, a.Latitude, a.Longitude, null, a.LocationId, a.SiteId, a.StartChainageKm, a.EndChainageKm, a.LinePoints);
            if (PositionChain.Own(chainAsset) is { } own)
            {
                string? band = health.TryGetValue(a.Id, out var h) ? HealthMath.HealthBand(h) : null;
                points.Add([a.Id, a.AssetNumber, Geo.Round5(own.Lat), Geo.Round5(own.Lng), a.Status.ToString(), band]);
            }
            else if ((a.LocationId is { } lid ? PlaceOf(lid) : null) is { } place) counts[place] = counts.GetValueOrDefault(place) + 1;
            else if (sites.TryGetValue(a.SiteId, out var site) && Geo.IsPosition(site.Latitude, site.Longitude)) counts[a.SiteId] = counts.GetValueOrDefault(a.SiteId) + 1;
            else notOnMap++;
        }

        Place Square(Guid id)
        {
            if (sites.TryGetValue(id, out var s)) return new Place("site", s.Id, s.Name, s.Latitude!.Value, s.Longitude!.Value);
            var l = locations[id];
            return new Place("location", l.Id, Bilingual.Pick(l.Name, l.NameAr), l.Latitude!.Value, l.Longitude!.Value);
        }
        var squares = counts.Select(c => (Place: Square(c.Key), Count: c.Value))
            .OrderBy(x => x.Place.Kind == "site" ? 0 : 1).ThenBy(x => x.Place.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Place.Id);

        var lines = new List<(Guid Id, string Number, decimal StartKm, decimal EndKm, IReadOnlyList<double[]> Points)>();
        var linesTruncated = false;
        var linePoints = 0;
        foreach (var a in rows)
        {
            if (a.StartChainageKm is not { } start || a.EndChainageKm is not { } end || Chainage.ParseLine(a.LinePoints) is not { } line || Chainage.LineProblem(line) is not null)
                continue;
            if (lines.Count == MapCaps.Lines || linePoints + line.Count > MapCaps.LinePointsPerAnswer) { linesTruncated = true; break; }
            lines.Add((a.Id, a.AssetNumber, start, end, line));
            linePoints += line.Count;
        }

        // The open work along the lines, with workorders.view only. One query: the work on the person's linear assets in this answer's scope.
        var defects = new Dictionary<Guid, List<object?[]>>();
        if (withWork && lines.Count > 0)
        {
            var linear = scope.Where(a => a.StartChainageKm != null && a.EndChainageKm != null && a.LinePoints != null);
            var work = await db.WorkOrders.AsNoTracking()
                .Where(w => LiveWork.Contains(w.Status) && w.ChainageFromKm != null && linear.Any(a => a.Id == w.AssetId))
                .Select(w => new { w.Id, w.Number, AssetId = w.AssetId!.Value, From = w.ChainageFromKm!.Value, w.ChainageToKm })
                .ToListAsync(ct);
            foreach (var w in work.OrderBy(w => w.From).ThenBy(w => w.Number, StringComparer.Ordinal))
            {
                if (!defects.TryGetValue(w.AssetId, out var list)) defects[w.AssetId] = list = [];
                list.Add([w.Id, w.Number, w.From, w.ChainageToKm]);
            }
        }

        var (cappedPoints, pointsTruncated) = MapCaps.Cap(points, MapCaps.Assets);
        var (cappedPlaces, placesTruncated) = MapCaps.Cap(squares, MapCaps.Places);
        return new
        {
            points = cappedPoints,
            places = cappedPlaces.Select(x => new object?[] { x.Place.Kind, x.Place.Id, x.Place.Name, Geo.Round5(x.Place.Lat), Geo.Round5(x.Place.Lng), x.Count }),
            lines = lines.Select(l => new object?[] { l.Id, l.Number, l.StartKm, l.EndKm, l.Points, defects.GetValueOrDefault(l.Id) ?? [] }),
            notOnMap,
            truncated = pointsTruncated || placesTruncated || linesTruncated,
        };
    }

    private static async Task<object> WorkAsync(CmmsDbContext db, WorkFilter f, DateOnly today, CancellationToken ct)
    {
        var q = db.WorkOrders.AsNoTracking().Where(w => LiveWork.Contains(w.Status));
        if (f.SiteId is { } site) q = q.Where(w => w.SiteId == site);
        // D12: against the organization's today; "week" is today through a week from today; anything else is all.
        var weekEnd = today.AddDays(7);
        switch (f.Due?.ToLowerInvariant())
        {
            case "overdue": q = q.Where(w => w.DueDate < today); break;
            case "today": q = q.Where(w => w.DueDate == today); break;
            case "week": q = q.Where(w => w.DueDate >= today && w.DueDate <= weekEnd); break;
        }
        if (ParseEnums<WorkType>(f.Type) is { Count: > 0 } types) q = q.Where(w => types.Contains(w.Type));
        if (ParseEnums<WorkPriority>(f.Priority) is { Count: > 0 } priorities) q = q.Where(w => priorities.Contains(w.Priority));
        if (f.TradeId is { } trade) q = q.Where(w => w.TradeId == trade);
        if (f.TeamId is { } team) q = q.Where(w => w.TeamId == team);
        if (f.EmployeeId is { } employee) q = q.Where(w => w.Assignees.Any(a => a.EmployeeId == employee));
        if (f.Unassigned == true) q = q.Where(w => !w.Assignees.Any());

        var jobs = await JobsAsync(q, ct);
        var (chain, rounds) = await ChainForJobsAsync(db, q, jobs, ct);
        var pointed = new List<(Job Job, ResolvedPoint Point)>();
        var notOnMap = 0;
        foreach (var j in jobs)
            if (JobPoint(chain, rounds, j) is { } p) pointed.Add((j, p));
            else notOnMap++;

        var (capped, truncated) = MapCaps.Cap(pointed, MapCaps.Work);
        var roundRows = new List<object?[]>();
        foreach (var (j, _) in capped)
            foreach (var r in rounds[j.Id])
                if (chain.Asset(r.AssetId) is { } p) roundRows.Add([j.Id, r.AssetId, r.Sequence, Geo.Round5(p.Lat), Geo.Round5(p.Lng)]);
        return new
        {
            points = capped.Select(x => new object?[]
            {
                x.Job.Id, x.Job.Number, Geo.Round5(x.Point.Lat), Geo.Round5(x.Point.Lng), x.Job.Status.ToString(), x.Job.Priority.ToString(),
                x.Job.DueDate?.ToString("yyyy-MM-dd"), x.Job.DueDate < today, x.Job.Assigned, (int)x.Point.Source,
            }),
            rounds = roundRows,
            notOnMap,
            truncated,
        };
    }

    private static async Task<object> PermitsAsync(CmmsDbContext db, Guid? siteId, CancellationToken ct)
    {
        var permits = db.Permits.AsNoTracking().Where(p => LivePermits.Contains(p.Status));
        if (siteId is { } site) permits = permits.Where(p => p.SiteId == site);
        var rows = await permits.OrderBy(p => p.Number).Select(p => new { p.Id, p.Number, p.WorkOrderId, p.Status, p.ValidTo }).ToListAsync(ct);
        // A permit is where its work order is (whatever the work order's status): the same chain as the work map.
        var jobsQuery = db.WorkOrders.AsNoTracking().Where(w => permits.Any(p => p.WorkOrderId == w.Id));
        var jobs = await JobsAsync(jobsQuery, ct);
        var (chain, rounds) = await ChainForJobsAsync(db, jobsQuery, jobs, ct);
        var points = jobs.ToDictionary(j => j.Id, j => JobPoint(chain, rounds, j));

        var pointed = new List<object?[]>();
        var notOnMap = 0;
        foreach (var p in rows)
            if (points.GetValueOrDefault(p.WorkOrderId) is { } point)
                pointed.Add([p.Id, p.Number, p.WorkOrderId, Geo.Round5(point.Lat), Geo.Round5(point.Lng), p.Status.ToString(), p.ValidTo, (int)point.Source]);
            else notOnMap++;
        var (capped, truncated) = MapCaps.Cap(pointed, MapCaps.Permits);
        return new { points = capped, notOnMap, truncated };
    }

    private static async Task<object> NearAsync(CmmsDbContext db, double lat, double lng, CancellationToken ct)
    {
        var (minLat, maxLat, minLng, maxLng) = Geo.Box(lat, lng, MapCaps.NearBoxDegrees);
        var assetRows = await db.Assets.AsNoTracking().Where(a => a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit)
            .Where(a => a.Latitude != null && a.Latitude >= minLat && a.Latitude <= maxLat && a.Longitude >= minLng && a.Longitude <= maxLng)
            .Select(a => new { a.Id, a.AssetNumber, a.Name, a.NameAr, a.Latitude, a.Longitude })
            .ToListAsync(ct);
        var assets = assetRows.Where(a => Geo.IsPosition(a.Latitude, a.Longitude))
            .Select(a => (a.Id, a.AssetNumber, Name: Bilingual.Pick(a.Name, a.NameAr), M: Geo.DistanceM(lat, lng, a.Latitude!.Value, a.Longitude!.Value)))
            .Where(a => a.M <= MapCaps.NearAssetM)
            .OrderBy(a => a.M).ThenBy(a => a.AssetNumber, StringComparer.Ordinal)
            .Take(MapCaps.NearAssets)
            .Select(a => new { id = a.Id, number = a.AssetNumber, name = a.Name, distanceM = Metres(a.M) })
            .ToList();

        var locationRows = await db.Locations.AsNoTracking()
            .Where(l => l.Latitude != null && l.Latitude >= minLat && l.Latitude <= maxLat && l.Longitude >= minLng && l.Longitude <= maxLng)
            .Select(l => new { l.Id, l.Name, l.NameAr, l.Latitude, l.Longitude })
            .ToListAsync(ct);
        var location = locationRows.Where(l => Geo.IsPosition(l.Latitude, l.Longitude))
            .Select(l => (l.Id, Name: Bilingual.Pick(l.Name, l.NameAr), M: Geo.DistanceM(lat, lng, l.Latitude!.Value, l.Longitude!.Value)))
            .Where(l => l.M <= MapCaps.NearLocationM)
            .OrderBy(l => l.M).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(l => new { id = l.Id, name = l.Name, distanceM = Metres(l.M) })
            .FirstOrDefault();

        // The person's sites: the nearest with a position, else their only one.
        var sites = await db.Sites.AsNoTracking().Select(s => new { s.Id, s.Name, s.Latitude, s.Longitude }).ToListAsync(ct);
        var nearest = sites.Where(s => Geo.IsPosition(s.Latitude, s.Longitude))
            .OrderBy(s => Geo.DistanceM(lat, lng, s.Latitude!.Value, s.Longitude!.Value)).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? (sites.Count == 1 ? sites[0] : null);

        return new { assets, location, site = nearest is null ? null : new { id = nearest.Id, name = nearest.Name } };
    }

    private static int Metres(double m) => (int)Math.Round(m, MidpointRounding.AwayFromZero);

    private static Task<List<Job>> JobsAsync(IQueryable<WorkOrder> q, CancellationToken ct) =>
        q.OrderBy(w => w.Number)
            .Select(w => new Job(w.Id, w.Number, w.Latitude, w.Longitude, w.Status, w.Priority, w.DueDate, w.Assignees.Any(), w.AssetId, w.ChainageFromKm,
                w.ChainageToKm, w.LocationId, w.SiteId))
            .ToListAsync(ct);

    /// <summary>The jobs' rounds (by sequence) and the chain for their points: their assets and round assets with parents, their locations and sites.</summary>
    private static async Task<(PositionChain Chain, ILookup<Guid, (Guid AssetId, int Sequence)> Rounds)> ChainForJobsAsync(CmmsDbContext db,
        IQueryable<WorkOrder> jobsQuery, List<Job> jobs, CancellationToken ct)
    {
        // Only round assets the viewer can see (the asset's site filter applies through the navigation), as the phone's bundle does (final review M-e).
        var roundRows = await db.WorkOrderAssets.AsNoTracking().Where(x => jobsQuery.Any(w => w.Id == x.WorkOrderId) && x.Asset != null)
            .Select(x => new { x.WorkOrderId, x.AssetId, x.Sequence })
            .ToListAsync(ct);
        var rounds = roundRows.OrderBy(r => r.Sequence).ToLookup(r => r.WorkOrderId, r => (r.AssetId, r.Sequence));
        var assetIds = jobs.Where(j => j.AssetId is not null).Select(j => j.AssetId!.Value).Concat(roundRows.Select(r => r.AssetId)).Distinct().ToList();
        var chain = await MapPositions.ForWorkAsync(db, assetIds, jobs.Where(j => j.LocationId is not null).Select(j => j.LocationId!.Value),
            jobs.Select(j => j.SiteId), ct);
        return (chain, rounds);
    }

    private static ResolvedPoint? JobPoint(PositionChain chain, ILookup<Guid, (Guid AssetId, int Sequence)> rounds, Job j)
    {
        Guid? firstRound = rounds[j.Id].Select(r => (Guid?)r.AssetId).FirstOrDefault();
        return chain.Work(j.Lat, j.Lng, j.AssetId, j.FromKm, j.ToKm, firstRound, j.LocationId, j.SiteId);
    }

    private static List<T> ParseEnums<T>(string? csv) where T : struct, Enum =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Enum.TryParse<T>(s, ignoreCase: true, out var v) && Enum.IsDefined(v) ? (T?)v : null)
            .Where(v => v is not null).Select(v => v!.Value).Distinct().ToList();
}
