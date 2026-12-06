using FourC.Cmms.Core.Maps;

namespace FourC.Cmms.Api.Features.Import;

/// <summary>
/// 0.42.0: the position columns of the Sites, Locations and Assets sheets. A pair the row repeats as stored (to 5 decimals, as maps show it)
/// is not a change, so a downloaded file imports back without re-stamping a position's source, accuracy or time.
/// </summary>
internal static class ImportPlace
{
    /// <summary>A stored degree value as a cell: its own digits, nothing for none (or a value no cell could hold).</summary>
    public static decimal? Cell(double? degrees) => degrees is { } d && double.IsFinite(d) && Math.Abs(d) < 1e9 ? (decimal)d : null;

    /// <summary>
    /// The pair the row gives the record. Both cells blank keeps the stored pair; otherwise the row's cells are the pair (one blank cell leaves
    /// that half empty, so the rules answer "both or neither"). <c>Moved</c> is false when the pair is the stored one to 5 decimals, in which
    /// case the stored pair itself is returned.
    /// </summary>
    public static (double? Lat, double? Lng, bool Moved) Pair(ImportRow row, double? storedLat, double? storedLng)
    {
        if (!row.Has("latitude") && !row.Has("longitude")) return (storedLat, storedLng, false);
        double? lat = row.Get<decimal?>("latitude") is { } a ? (double)a : null;
        double? lng = row.Get<decimal?>("longitude") is { } b ? (double)b : null;
        var same = lat is { } x && lng is { } y && storedLat is { } sx && storedLng is { } sy
            && Geo.Round5(x) == Geo.Round5(sx) && Geo.Round5(y) == Geo.Round5(sy);
        return same ? (storedLat, storedLng, false) : (lat, lng, true);
    }

    /// <summary>A stored line as import text (<c>lat,lng; lat,lng</c>), or null when there is none.</summary>
    public static string? LineText(string? stored) =>
        Chainage.ParseLine(stored) is { Count: > 0 } points && points.All(p => p.Length == 2) ? Chainage.ImportText(points) : null;
}
