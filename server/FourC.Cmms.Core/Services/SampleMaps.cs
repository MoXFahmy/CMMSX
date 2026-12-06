using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Services;

/// <summary>
/// 0.42.0: the sample map data of the demo organization. It works only on the sites this load of sample data created (their ids are given), never on
/// sites the organization already had, whatever their code: a real site CAI keeps its assets as they were. The new sites' top-level assets that have
/// no position get one within 300 m of their site (a fixed random seed, so the same sample is made each time; the parts of a machine are left to show
/// the inheritance), and a pipeline is added at the first of them: the linear asset "Water main WM-01" (0.000 to 12.500 km, a six-point line near that
/// site), an open corrective work order "Leak at 7.250 km" and a request "Coating damage" along 3.100 to 3.400 km. When the organization already has an
/// asset WM-01 on another site, no pipeline is made (the number is taken, and the sample never touches a real asset). Check-in stays off. Nothing that
/// exists is made again (by asset number, and by title on the sample's own water main), and a position already on an asset is never changed.
/// The new sites are read across the site filter: an administrator limited to some sites still gets the sample on the sites the load made.
/// </summary>
public static class SampleMaps
{
    private const string MainNumber = "WM-01", MainName = "Water main WM-01", LeakTitle = "Leak at 7.250 km", CoatingTitle = "Coating damage";
    private const int Seed = 42;
    /// <summary>How far from its site a sample asset is put, at most (metres): inside the 300 m the sample promises, with room for rounding.</summary>
    private const double MaxOffsetM = 280;

    /// <summary>The sample's site codes, in the order "the first new site" means (a new site with another code comes after them).</summary>
    private static readonly string[] SampleSiteCodes = ["CAI", "ALX", "DXB"];

    private static int Order(string code) => Array.IndexOf(SampleSiteCodes, code) is var i and >= 0 ? i : SampleSiteCodes.Length;

    /// <summary>The line in the brief, laid out near Cairo's sample site; another site gets it moved by the difference between the two.</summary>
    private static readonly double[][] CairoLine =
        [[30.0444, 31.2357], [30.0460, 31.2500], [30.0480, 31.2650], [30.0500, 31.2800], [30.0520, 31.2950], [30.0540, 31.3100]];

    /// <summary>
    /// Puts the positions and the pipeline in place on <paramref name="newSiteIds"/>, the sites this load created (none: nothing is made); returns the
    /// records made (positions set, asset, work order, request).
    /// </summary>
    public static async Task<int> SeedAsync(CmmsDbContext db, IReadOnlyCollection<Guid> newSiteIds, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear(); // may run again after a dropped connection: everything is read afresh
        if (newSiteIds.Count == 0) return 0;
        var wanted = newSiteIds.ToList();
        var sites = (await db.Sites.AllSites().Where(s => wanted.Contains(s.Id) && s.Latitude != null && s.Longitude != null).ToListAsync(ct))
            .Where(s => Geo.IsPosition(s.Latitude, s.Longitude)).OrderBy(s => Order(s.Code)).ThenBy(s => s.Code).ToList();
        if (sites.Count == 0) return 0;
        var made = 0;
        var now = DateTimeOffset.UtcNow;

        // Positions: the top-level assets of the new sites that have none (units of a tool and linear assets are not placed here).
        var rnd = new Random(Seed);
        var siteIds = sites.Select(s => s.Id).ToList();
        var bySite = sites.ToDictionary(s => s.Id);
        var unplaced = await db.Assets.AllSites()
            .Where(a => siteIds.Contains(a.SiteId) && a.Latitude == null && a.Longitude == null && a.ParentAssetId == null && a.PartId == null && a.StartChainageKm == null)
            .OrderBy(a => a.AssetNumber).ToListAsync(ct);
        foreach (var asset in unplaced)
        {
            var site = bySite[asset.SiteId];
            var (lat, lng) = Around(site.Latitude!.Value, site.Longitude!.Value, rnd);
            asset.Latitude = lat; asset.Longitude = lng;
            asset.PositionSource = PositionSource.Typed; asset.PositionSetAt = now;
            made++;
        }

        // The pipeline, at the first new site. An asset WM-01 elsewhere is a real one: no pipeline then (asset numbers are unique in an organization).
        var first = sites[0];
        var main = await db.Assets.AllSites().FirstOrDefaultAsync(a => a.AssetNumber == MainNumber, ct);
        if (main is not null && !siteIds.Contains(main.SiteId))
        {
            await db.SaveChangesAsync(ct);
            return made;
        }
        if (main is null)
        {
            var dLat = first.Latitude!.Value - CairoLine[0][0];
            var dLng = first.Longitude!.Value - CairoLine[0][1];
            var line = CairoLine.Select(p => new[] { p[0] + dLat, p[1] + dLng }).ToList();
            main = new Asset
            {
                AssetNumber = MainNumber, Name = MainName, SiteId = first.Id, Status = AssetStatus.Active, Criticality = Criticality.High,
                StartChainageKm = 0m, EndChainageKm = 12.500m, LinePoints = Chainage.FormatLine(line),
            };
            db.Assets.Add(main);
            made++;
        }

        var mainId = main.Id;
        if (!await db.WorkOrders.AllSites().AnyAsync(w => w.AssetId == mainId && w.Title == LeakTitle, ct))
        {
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
            var (sequence, prefix) = Numbering.For(settings, first, NumberKind.WorkOrder, now);
            var number = await Numbering.NextAsync(db, sequence, prefix, 5,
                n => db.WorkOrders.AnyAsync(w => w.Number == n, ct), p => db.WorkOrders.Where(w => w.Number.StartsWith(p)).Select(w => w.Number).ToListAsync(ct), ct);
            db.WorkOrders.Add(new WorkOrder
            {
                Number = number, Title = LeakTitle, Description = "Water seen on the surface above the main.", Type = WorkType.Corrective, Priority = WorkPriority.High,
                Status = WorkOrderStatus.Open, SiteId = main.SiteId, AssetId = main.Id, RequestedBy = "Pipeline patrol", ChainageFromKm = 7.250m,
            });
            made++;
        }

        if (!await db.WorkRequests.AllSites().AnyAsync(r => r.AssetId == mainId && r.Title == CoatingTitle, ct))
        {
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
            var (sequence, prefix) = Numbering.For(settings, first, NumberKind.WorkRequest, now);
            var number = await Numbering.NextAsync(db, sequence, prefix, 5,
                n => db.WorkRequests.AnyAsync(r => r.Number == n, ct), p => db.WorkRequests.Where(r => r.Number.StartsWith(p)).Select(r => r.Number).ToListAsync(ct), ct);
            db.WorkRequests.Add(new WorkRequest
            {
                Number = number, Title = CoatingTitle, Description = "The outer coating is peeling along this stretch.", SiteId = main.SiteId, AssetId = main.Id,
                Type = WorkType.Corrective, Priority = WorkPriority.Medium, RequesterName = "Pipeline patrol", ChainageFromKm = 3.100m, ChainageToKm = 3.400m,
            });
            made++;
        }

        await db.SaveChangesAsync(ct);
        return made;
    }

    /// <summary>A point at most <see cref="MaxOffsetM"/> from the given one, in a random direction (rounded to 6 decimals, about 0.1 m).</summary>
    private static (double Lat, double Lng) Around(double lat, double lng, Random rnd)
    {
        const double metresPerDegree = Math.PI / 180 * Geo.EarthRadiusM;
        var distance = MaxOffsetM * Math.Sqrt(rnd.NextDouble()); // the square root spreads the points evenly over the disc
        var angle = rnd.NextDouble() * 2 * Math.PI;
        var dLat = distance * Math.Cos(angle) / metresPerDegree;
        var dLng = distance * Math.Sin(angle) / (metresPerDegree * Math.Cos(lat * Math.PI / 180));
        return (Math.Round(lat + dLat, 6), Math.Round(lng + dLng, 6));
    }
}
