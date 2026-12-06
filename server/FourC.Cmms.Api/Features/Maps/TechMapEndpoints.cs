using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Maps;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features.Maps;

/// <summary>
/// 0.42.0 (D13): the phone's map answer, a new answer beside the bundle, places and stock (which stay exactly as they were). It carries my jobs'
/// points (the bundle's jobs, in its order), the assets, places and lines of my sites, what I may do from the map, and my latest check-in per job.
/// Everything is read through the person's own filters; the answer is versioned and compressed and repeats nothing of the request.
/// </summary>
public static class TechMapEndpoints
{
    /// <summary>A job as its point needs it (<see cref="PositionChain.Work"/>), and whether its asset is linear.</summary>
    internal sealed record PhoneJob(Guid Id, double? Lat, double? Lng, Guid? AssetId, decimal? FromKm, decimal? ToKm, Guid? LocationId, Guid SiteId, bool Linear);

    public static void MapTechMapEndpoints(this RouteGroupBuilder api)
    {
        // { styleUrl, checkIn: { on, radiusM }, can: { assetPosition, locationPosition, checkIn },
        //   jobs: [[workOrderId, lat, lng, src, fromKm, toKm, linear]], roundAssets: [[workOrderId, assetId, lat, lng, src]],
        //   assets: [[assetId, lat, lng, linear]], locations: [[locationId, lat, lng]], sites: [[siteId, lat, lng]],
        //   lines: [[assetId, startKm, endKm, points]], checkIns: [[workOrderId, at, distanceM, near]] }
        api.MapGet("/tech/map", async (HttpContext http, CmmsDbContext db, ITenantContext ctx, PermissionService perms, IOptions<MapOptions> maps,
            IOptions<JsonOptions> json, CancellationToken ct) =>
        {
            var o = maps.Value;
            var settings = o.Available ? await SlaQueries.SettingsAsync(db, ct) : null;
            if (settings is null || !MapSwitch.IsOn(o, settings)) return MapSwitch.OffResult();
            var me = await TechEndpoints.EmployeeAsync(db, ctx, ct);
            if (me is null) return TechEndpoints.NotLinked();
            var allowed = await perms.GetAsync(ctx.UserId!.Value);

            var teams = await TeamEndpoints.TeamsOfAsync(db, me.EmployeeId, ct);
            var jobs = await TechEndpoints.MyJobs(db, me.EmployeeId, teams)
                .Select(w => new PhoneJob(w.Id, w.Latitude, w.Longitude, w.AssetId, w.ChainageFromKm, w.ChainageToKm, w.LocationId, w.SiteId,
                    w.Asset != null && w.Asset.StartChainageKm != null && w.Asset.EndChainageKm != null))
                .ToListAsync(ct);
            var (chain, rounds) = await ChainAsync(db, jobs, ct);
            var jobRows = new List<object?[]>();
            var roundRows = new List<object?[]>();
            foreach (var j in jobs)
            {
                var p = Point(chain, rounds, j);
                jobRows.Add([j.Id, Lat(p), Lng(p), Src(p), j.FromKm, j.ToKm, j.Linear]);
                foreach (var assetId in rounds[j.Id])
                {
                    var r = chain.Asset(assetId);
                    roundRows.Add([j.Id, assetId, Lat(r), Lng(r), Src(r)]);
                }
            }

            var places = allowed.Contains(Permissions.AssetsView) ? await PlacesAsync(db, me.SiteIds, ct) : Places.None;

            // My latest check-in on each of my jobs (C12): a time, a distance and whether it was near, never a position.
            var ids = jobs.Select(j => j.Id).ToList();
            var mine = ids.Count == 0 ? [] : await db.WorkOrderCheckIns.AsNoTracking()
                .Where(c => c.EmployeeId == me.EmployeeId && ids.Contains(c.WorkOrderId))
                .Select(c => new { c.WorkOrderId, c.At, c.DistanceM, c.Near, c.CreatedAt })
                .ToListAsync(ct);
            var latest = mine.GroupBy(c => c.WorkOrderId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.At).ThenByDescending(c => c.CreatedAt).First());

            var body = new
            {
                styleUrl = o.StyleUrl,
                checkIn = new { on = settings.Maps.CheckIn, radiusM = settings.Maps.CheckInRadiusM },
                can = new
                {
                    assetPosition = allowed.Contains(Permissions.AssetsEdit),
                    locationPosition = allowed.Contains(Permissions.LocationsManage),
                    checkIn = allowed.Contains(Permissions.WorkOrdersExecute),
                },
                jobs = jobRows,
                roundAssets = roundRows,
                assets = places.Assets,
                locations = places.Locations,
                sites = places.Sites,
                lines = places.Lines,
                checkIns = jobs.Where(j => latest.ContainsKey(j.Id)).Select(j => new object?[] { j.Id, latest[j.Id].At, latest[j.Id].DistanceM, latest[j.Id].Near }),
            };
            return TechEndpoints.Versioned(http, JsonSerializer.SerializeToUtf8Bytes(body, json.Value.SerializerOptions));
        }).RequirePermission(Permissions.WorkOrdersView).WithTags("Technician app");
    }

    /// <summary>
    /// The jobs' visible round assets in sequence (as the bundle lists them) and the chain for the jobs' points: their assets and round assets with
    /// parents, their locations and sites.
    /// </summary>
    internal static async Task<(PositionChain Chain, ILookup<Guid, Guid> Rounds)> ChainAsync(CmmsDbContext db, IReadOnlyCollection<PhoneJob> jobs, CancellationToken ct)
    {
        var ids = jobs.Select(j => j.Id).ToList();
        var rounds = (ids.Count == 0 ? [] : await db.WorkOrderAssets.AsNoTracking().Where(a => ids.Contains(a.WorkOrderId) && a.Asset != null)
                .OrderBy(a => a.Sequence).Select(a => new { a.WorkOrderId, a.AssetId }).ToListAsync(ct))
            .ToLookup(a => a.WorkOrderId, a => a.AssetId);
        var assetIds = jobs.Where(j => j.AssetId is not null).Select(j => j.AssetId!.Value).Concat(rounds.SelectMany(r => r)).Distinct().ToList();
        var chain = await MapPositions.ForWorkAsync(db, assetIds, jobs.Where(j => j.LocationId is not null).Select(j => j.LocationId!.Value),
            jobs.Select(j => j.SiteId), ct);
        return (chain, rounds);
    }

    /// <summary>A job's point: its spot, its chainage on its asset's line, its asset's chain (a round: its first round asset's), its location's, its site's.</summary>
    internal static ResolvedPoint? Point(PositionChain chain, ILookup<Guid, Guid> rounds, PhoneJob j) =>
        chain.Work(j.Lat, j.Lng, j.AssetId, j.FromKm, j.ToKm, rounds[j.Id].Select(a => (Guid?)a).FirstOrDefault(), j.LocationId, j.SiteId);

    private static double? Lat(ResolvedPoint? p) => p is null ? null : Geo.Round5(p.Lat);
    private static double? Lng(ResolvedPoint? p) => p is null ? null : Geo.Round5(p.Lng);
    private static int? Src(ResolvedPoint? p) => p is null ? null : (int)p.Source;

    private sealed record Places(List<object?[]> Assets, List<object?[]> Locations, List<object?[]> Sites, List<object?[]> Lines)
    {
        public static readonly Places None = new([], [], [], []);
    }

    /// <summary>
    /// The assets (not Disposed, no spare units in stock), locations and sites of my sites (all when the employee has none, as <c>/tech/places</c>)
    /// with a position of their own, and the linear assets' lines. Assets by number, at most 30,000; lines capped as on the map page.
    /// </summary>
    private static async Task<Places> PlacesAsync(CmmsDbContext db, List<Guid> mySites, CancellationToken ct)
    {
        var rows = await db.Assets.AsNoTracking().Where(a => a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit)
            .Where(a => (mySites.Count == 0 || mySites.Contains(a.SiteId)) && (a.Latitude != null || a.LinePoints != null))
            .OrderBy(a => a.AssetNumber)
            .Select(a => new ChainAsset(a.Id, a.AssetNumber, a.Latitude, a.Longitude, null, null, a.SiteId, a.StartChainageKm, a.EndChainageKm, a.LinePoints))
            .ToListAsync(ct);
        var (positioned, _) = MapCaps.Cap(rows.Select(a => (Asset: a, Own: PositionChain.Own(a))).Where(x => x.Own is not null), MapCaps.Assets);
        var assets = positioned.Select(x => new object?[]
        {
            x.Asset.Id, Geo.Round5(x.Own!.Value.Lat), Geo.Round5(x.Own.Value.Lng), x.Asset is { StartKm: not null, EndKm: not null },
        }).ToList();

        var lines = new List<object?[]>();
        var linePoints = 0;
        foreach (var a in rows)
        {
            if (a.StartKm is not { } start || a.EndKm is not { } end || Chainage.ParseLine(a.LinePoints) is not { } line || Chainage.LineProblem(line) is not null)
                continue;
            if (lines.Count == MapCaps.Lines || linePoints + line.Count > MapCaps.LinePointsPerAnswer) break;
            lines.Add([a.Id, start, end, line]);
            linePoints += line.Count;
        }

        var locationRows = await db.Locations.AsNoTracking()
            .Where(l => (mySites.Count == 0 || mySites.Contains(l.SiteId)) && l.Latitude != null && l.Longitude != null)
            .OrderBy(l => l.Path).Select(l => new { l.Id, l.Latitude, l.Longitude }).ToListAsync(ct);
        var siteRows = await db.Sites.AsNoTracking()
            .Where(s => (mySites.Count == 0 || mySites.Contains(s.Id)) && s.Latitude != null && s.Longitude != null)
            .OrderBy(s => s.Name).ThenBy(s => s.Id).Select(s => new { s.Id, s.Latitude, s.Longitude }).ToListAsync(ct);
        return new Places(
            assets,
            locationRows.Where(l => Geo.IsPosition(l.Latitude, l.Longitude))
                .Select(l => new object?[] { l.Id, Geo.Round5(l.Latitude!.Value), Geo.Round5(l.Longitude!.Value) }).ToList(),
            siteRows.Where(s => Geo.IsPosition(s.Latitude, s.Longitude))
                .Select(s => new object?[] { s.Id, Geo.Round5(s.Latitude!.Value), Geo.Round5(s.Longitude!.Value) }).ToList(),
            lines);
    }
}
