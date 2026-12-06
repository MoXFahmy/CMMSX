namespace FourC.Cmms.Core.Maps;

/// <summary>An asset as the resolver needs it: its own position, its parent and place, and (when linear) its range and line.</summary>
public sealed record ChainAsset(Guid Id, string Number, double? Lat, double? Lng, Guid? ParentAssetId, Guid? LocationId, Guid SiteId,
    decimal? StartKm, decimal? EndKm, string? LinePoints);

/// <summary>A location with its materialized <c>Path</c> (the ids of its ancestors and itself, root first, each followed by a slash).</summary>
public sealed record ChainLocation(Guid Id, string Name, double? Lat, double? Lng, string Path, Guid SiteId);

public sealed record ChainSite(Guid Id, string Name, double? Lat, double? Lng);

/// <summary>A resolved map point. <see cref="From"/> names the asset, location or site an inherited point came from; null for a spot, chainage or an asset's own.</summary>
public sealed record ResolvedPoint(double Lat, double Lng, MapPointSource Source, string? From);

/// <summary>
/// 0.42.0 (C5): the one place that decides where an asset, a location or a job is on the map. Every step uses <see cref="Geo.IsPosition"/>,
/// so 0, 0 and out-of-range values are skipped. Rows missing from the dictionaries (not visible to the person) count as having no position.
/// </summary>
public sealed class PositionChain(IReadOnlyDictionary<Guid, ChainAsset> assets, IReadOnlyDictionary<Guid, ChainLocation> locations,
    IReadOnlyDictionary<Guid, ChainSite> sites)
{
    /// <summary>How many parent assets are looked at, nearest first.</summary>
    public const int MaxParentLevels = 10;

    /// <summary>
    /// An asset's point: its own, else the first point of its line (a linear asset), else its parent assets' (up to ten levels; a cycle
    /// stops), else its location's chain, else its site's.
    /// </summary>
    public ResolvedPoint? Asset(Guid assetId, bool useParents = true)
    {
        if (!assets.TryGetValue(assetId, out var asset)) return null;
        if (Own(asset) is { } own) return new ResolvedPoint(own.Lat, own.Lng, MapPointSource.Asset, null);
        if (useParents)
        {
            var visited = new HashSet<Guid> { asset.Id };
            var parentId = asset.ParentAssetId;
            for (var level = 0; level < MaxParentLevels && parentId is { } id && visited.Add(id) && assets.TryGetValue(id, out var parent); level++)
            {
                if (Own(parent) is { } p) return new ResolvedPoint(p.Lat, p.Lng, MapPointSource.ParentAsset, parent.Number);
                parentId = parent.ParentAssetId;
            }
        }
        return Location(asset.LocationId, asset.SiteId);
    }

    /// <summary>A location's point: the nearest of itself and its ancestors with a position, else its site's.</summary>
    public ResolvedPoint? Location(Guid? locationId, Guid siteId)
    {
        if (locationId is { } id && locations.TryGetValue(id, out var location))
        {
            foreach (var step in Steps(id, location.Path))
                if (locations.TryGetValue(step, out var l) && Geo.Point(l.Lat, l.Lng) is { } p)
                    return new ResolvedPoint(p.Lat, p.Lng, MapPointSource.Location, l.Name);
        }
        return sites.TryGetValue(siteId, out var site) && Geo.Point(site.Lat, site.Lng) is { } s
            ? new ResolvedPoint(s.Lat, s.Lng, MapPointSource.Site, site.Name)
            : null;
    }

    /// <summary>
    /// A job's point: its own spot, else its chainage placed on its asset's line, else its asset's chain (a round without an asset: its
    /// first round asset's), else its location's chain, else its site's.
    /// </summary>
    public ResolvedPoint? Work(double? lat, double? lng, Guid? assetId, decimal? fromKm, decimal? toKm, Guid? firstRoundAssetId, Guid? locationId, Guid siteId)
    {
        if (Geo.Point(lat, lng) is { } spot) return new ResolvedPoint(spot.Lat, spot.Lng, MapPointSource.Spot, null);
        if (assetId is { } id && fromKm is { } from && assets.TryGetValue(id, out var asset)
            && asset is { StartKm: { } start, EndKm: { } end } && Line(asset) is { Count: >= 2 } line
            && Chainage.WorkPlace(line, start, end, from, toKm) is { } placed)
            return new ResolvedPoint(placed.Lat, placed.Lng, MapPointSource.Chainage, null);
        if ((assetId ?? firstRoundAssetId) is { } chainId && Asset(chainId) is { } chain) return chain;
        return Location(locationId, siteId);
    }

    /// <summary>An asset's own point: its position, else (when linear) its first line point.</summary>
    public static (double Lat, double Lng)? Own(ChainAsset a)
    {
        if (Geo.Point(a.Lat, a.Lng) is { } p) return p;
        if (a is { StartKm: not null, EndKm: not null } && Line(a) is { Count: > 0 } line && line[0] is { Length: 2 } first && Geo.Point(first[0], first[1]) is { } f) return f;
        return null;
    }

    /// <summary>
    /// The asset's stored line, or null unless every point is a valid latitude and longitude pair (final review M-a): one malformed stored point
    /// must not fail a whole map answer, so such a line is left out and the job falls back to its asset's chain.
    /// </summary>
    private static IReadOnlyList<double[]>? Line(ChainAsset a) =>
        Chainage.ParseLine(a.LinePoints) is { } line && line.All(p => p is { Length: 2 } && Geo.IsPosition(p[0], p[1])) ? line : null;

    /// <summary>The location, then its ancestors up to the root (nearest first), from its <c>Path</c>.</summary>
    public static IEnumerable<Guid> Steps(Guid id, string path)
    {
        yield return id;
        var ids = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty && g != id)
            .Reverse();
        foreach (var g in ids) yield return g;
    }
}
