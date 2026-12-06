using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Maps;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Maps;

/// <summary>
/// 0.42.0: loads what <see cref="PositionChain"/> needs to answer where assets and locations are on the map (C5). Every read goes through the
/// person's own filters (sites and branches): a parent asset, a location above their branch or a site they can't see is simply not loaded,
/// and counts as having no position.
/// </summary>
public static class MapPositions
{
    private static readonly IReadOnlyDictionary<Guid, ChainAsset> NoAssets = new Dictionary<Guid, ChainAsset>();

    /// <summary>
    /// The chain for <paramref name="assetIds"/>: the assets, then (with <paramref name="withParents"/>) their parent assets level by level, at most
    /// <see cref="PositionChain.MaxParentLevels"/> queries and only above assets without a position of their own; then the assets' locations and every
    /// location on their paths; then their sites.
    /// </summary>
    public static Task<PositionChain> ForAssetsAsync(CmmsDbContext db, IReadOnlyCollection<Guid> assetIds, bool withParents, CancellationToken ct) =>
        ChainAsync(db, assetIds, withParents, [], [], ct);

    /// <summary>
    /// The chain for jobs (<see cref="PositionChain.Work"/>): their assets and round assets with their parents, as <see cref="ForAssetsAsync"/>
    /// loads them, and also the jobs' own locations (with their paths) and sites, for jobs whose point comes from where they are.
    /// </summary>
    public static Task<PositionChain> ForWorkAsync(CmmsDbContext db, IReadOnlyCollection<Guid> assetIds, IEnumerable<Guid> locationIds, IEnumerable<Guid> siteIds,
        CancellationToken ct) =>
        ChainAsync(db, assetIds, withParents: true, locationIds, siteIds, ct);

    private static async Task<PositionChain> ChainAsync(CmmsDbContext db, IReadOnlyCollection<Guid> assetIds, bool withParents, IEnumerable<Guid> locationIds,
        IEnumerable<Guid> siteIds, CancellationToken ct)
    {
        var wanted = assetIds.Distinct().ToList();
        var found = wanted.Count == 0 ? [] : await AssetsAsync(db, wanted, ct);
        var assets = found.ToDictionary(a => a.Id);
        if (withParents)
        {
            var asked = new HashSet<Guid>(wanted);
            var level = found;
            for (var i = 0; i < PositionChain.MaxParentLevels; i++)
            {
                var parents = new List<Guid>();
                foreach (var a in level)
                    if (!Geo.IsPosition(a.Lat, a.Lng) && a.ParentAssetId is { } p && asked.Add(p)) parents.Add(p);
                if (parents.Count == 0) break;
                level = await AssetsAsync(db, parents, ct);
                foreach (var a in level) assets[a.Id] = a;
            }
        }
        var (locations, sites) = await PlacesAsync(db, found.Where(a => a.LocationId is not null).Select(a => a.LocationId!.Value).Concat(locationIds),
            found.Select(a => a.SiteId).Concat(siteIds), ct);
        return new PositionChain(assets, locations, sites);
    }

    /// <summary>The chain for <paramref name="locationIds"/>: the locations, every location on their paths, and their sites.</summary>
    public static async Task<PositionChain> ForLocationsAsync(CmmsDbContext db, IReadOnlyCollection<Guid> locationIds, CancellationToken ct)
    {
        var (locations, sites) = await PlacesAsync(db, locationIds, [], ct);
        return new PositionChain(NoAssets, locations, sites);
    }

    /// <summary>A resolved point as answers carry it: <c>{ lat, lng, src, from }</c> (5 decimals; <c>src</c> the <see cref="MapPointSource"/> number), or null.</summary>
    public static object? Answer(ResolvedPoint? p) =>
        p is null ? null : new { lat = Geo.Round5(p.Lat), lng = Geo.Round5(p.Lng), src = (int)p.Source, from = p.From };

    private static Task<List<ChainAsset>> AssetsAsync(CmmsDbContext db, List<Guid> ids, CancellationToken ct) =>
        db.Assets.AsNoTracking().Where(a => ids.Contains(a.Id))
            .Select(a => new ChainAsset(a.Id, a.AssetNumber, a.Latitude, a.Longitude, a.ParentAssetId, a.LocationId, a.SiteId, a.StartChainageKm, a.EndChainageKm, a.LinePoints))
            .ToListAsync(ct);

    private static async Task<(Dictionary<Guid, ChainLocation> Locations, Dictionary<Guid, ChainSite> Sites)> PlacesAsync(CmmsDbContext db,
        IEnumerable<Guid> locationIds, IEnumerable<Guid> siteIds, CancellationToken ct)
    {
        var locations = new Dictionary<Guid, ChainLocation>();
        var first = locationIds.Distinct().ToList();
        if (first.Count > 0)
        {
            foreach (var l in await LocationsAsync(db, first, ct)) locations[l.Id] = l;
            var above = locations.Values.SelectMany(l => LocationEndpoints.PathIds(l.Path)).Where(id => !locations.ContainsKey(id)).Distinct().ToList();
            if (above.Count > 0) foreach (var l in await LocationsAsync(db, above, ct)) locations[l.Id] = l;
        }
        var siteList = siteIds.Concat(locations.Values.Select(l => l.SiteId)).Distinct().ToList();
        var sites = siteList.Count == 0 ? [] : await db.Sites.AsNoTracking().Where(s => siteList.Contains(s.Id))
            .Select(s => new ChainSite(s.Id, s.Name, s.Latitude, s.Longitude)).ToListAsync(ct);
        return (locations, sites.ToDictionary(s => s.Id));
    }

    /// <summary>Locations with their name in the reader's language (0.28.0), as the location answers give it.</summary>
    private static Task<List<ChainLocation>> LocationsAsync(CmmsDbContext db, List<Guid> ids, CancellationToken ct)
    {
        var ar = Bilingual.Arabic;
        return db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id))
            .Select(l => new ChainLocation(l.Id, ar && l.NameAr != null ? l.NameAr : l.Name, l.Latitude, l.Longitude, l.Path, l.SiteId))
            .ToListAsync(ct);
    }
}
