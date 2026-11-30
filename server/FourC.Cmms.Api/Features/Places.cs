using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The place rules shared by work orders, requests and PM schedules (0.29.5): the location and asset belong to the chosen site, and an
/// asset named together with a location is at that location or below it. Background creation (PM generation, groups, checklist
/// follow-ups) and the import never run it.
/// </summary>
public static class Places
{
    public const string AssetNotHere = "The asset isn't at this location or below it.";
    public const string ParentElsewhere = "The parent asset must be at the same site.";

    /// <summary>Where a record is: its site, and the location and asset it names (either may be empty).</summary>
    public sealed record Place(Guid SiteId, Guid? LocationId, Guid? AssetId);

    /// <param name="now">The place being saved.</param>
    /// <param name="before">The place the record already has (an edit, or approving a request): the asset-at-the-location rule is checked
    /// only when the place changed, so a record from before the rule still saves when only its title or notes change.</param>
    public static async Task CheckAsync(CmmsDbContext db, Validator v, Place now, Place? before, CancellationToken ct)
    {
        if (now.LocationId is { } loc && !await db.Locations.AnyAsync(l => l.Id == loc && l.SiteId == now.SiteId, ct))
            v.Add("locationId", "Location must belong to the selected site.");
        if (now.AssetId is { } asset && !await db.Assets.AnyAsync(a => a.Id == asset && a.SiteId == now.SiteId, ct))
        {
            v.Add("assetId", "Asset must belong to the selected site.");
            return; // one message per field: the location rule below would only repeat it
        }
        if (before is not null && before == now) return;
        if (now.AssetId is not { } assetId || now.LocationId is not { } locationId) return;
        var assetPlace = await db.Assets.Where(a => a.Id == assetId).Select(a => new { a.LocationId, Path = a.Location != null ? a.Location.Path : null }).FirstOrDefaultAsync(ct);
        if (assetPlace is null) return; // not found or not visible: the site message above already says so
        if (assetPlace.LocationId is null || assetPlace.Path is null) { v.Add("assetId", AssetNotHere); return; }
        var chosen = await db.Locations.Where(l => l.Id == locationId).Select(l => l.Path).FirstOrDefaultAsync(ct);
        if (chosen is not null && !assetPlace.Path.StartsWith(chosen, StringComparison.Ordinal)) v.Add("assetId", AssetNotHere);
    }
}
