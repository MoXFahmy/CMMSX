using System.Globalization;

namespace FourC.Cmms.Core.Maps;

/// <summary>
/// 0.42.0: the pure rules for a position on the earth (WGS 84 decimal degrees). No database: the server's endpoints, the importers and the
/// map answers all call these, and the web and the phone repeat the same numbers (the shared test values).
/// <para>0, 0 is no position (it is in the sea, and it is what an empty form field often turns into), and so is any out-of-range or
/// non-finite value: they are refused when typed and ignored when read (BC12).</para>
/// </summary>
public static class Geo
{
    /// <summary>The mean earth radius in metres (IUGG), the one every distance in CMX uses.</summary>
    public const double EarthRadiusM = 6_371_008.8;

    /// <summary>A phone's position worse than this (metres) is refused; between <see cref="RoughFromM"/> and this it is saved as rough.</summary>
    public const int GpsMaxAccuracyM = 100;
    public const int RoughFromM = 50;

    public const string ZeroZero = "0, 0 is in the sea. Leave the position empty if you don't know it.";
    public const string BothOrNeither = "Enter both latitude and longitude, or neither.";
    public const string LatitudeRange = "Latitude must be between -90 and 90.";
    public const string LongitudeRange = "Longitude must be between -180 and 180.";
    public const string GpsTooRough = "Your phone's position is only good to {0} m. Try outside, or pick on the map.";
    /// <summary>A moved GPS position saved with no accuracy, or a negative one (final review M-c).</summary>
    public const string GpsAccuracyNeeded = "Choose a valid GPS accuracy.";

    /// <summary>The haversine distance in metres between two points.</summary>
    public static double DistanceM(double lat1, double lng1, double lat2, double lng2)
    {
        const double rad = Math.PI / 180;
        var dLat = (lat2 - lat1) * rad;
        var dLng = (lng2 - lng1) * rad;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return 2 * EarthRadiusM * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>True when both values are set, finite, in range, and not both 0.</summary>
    public static bool IsPosition(double? lat, double? lng) =>
        lat is { } la && lng is { } lo && InLatitude(la) && InLongitude(lo) && !(la == 0 && lo == 0);

    /// <summary>The pair when <see cref="IsPosition"/>, else null.</summary>
    public static (double Lat, double Lng)? Point(double? lat, double? lng) =>
        IsPosition(lat, lng) ? (lat!.Value, lng!.Value) : null;

    /// <summary>True when the pair differs from the saved one (exact comparison): validation runs only then, so a bad legacy value still saves.</summary>
    public static bool Changed(double? oldLat, double? oldLng, double? newLat, double? newLng) =>
        !Nullable.Equals(oldLat, newLat) || !Nullable.Equals(oldLng, newLng);

    /// <summary>
    /// What is wrong with a typed position, as (field, message) pairs: nothing when both are empty; one without the other; a range
    /// (only when <paramref name="ranges"/>: a site's own check already says the range); 0, 0.
    /// </summary>
    public static IReadOnlyList<(string Field, string Message)> Problems(double? lat, double? lng, bool ranges = true)
    {
        if (lat is null && lng is null) return [];
        if (lat is null || lng is null) return [("latitude", BothOrNeither)];
        var list = new List<(string Field, string Message)>();
        if (ranges)
        {
            if (!InLatitude(lat.Value)) list.Add(("latitude", LatitudeRange));
            if (!InLongitude(lng.Value)) list.Add(("longitude", LongitudeRange));
        }
        if (lat.Value == 0 && lng.Value == 0) list.Add(("latitude", ZeroZero));
        return list;
    }

    /// <summary>The refusal for a phone fix that is too rough (over <see cref="GpsMaxAccuracyM"/> m), else null.</summary>
    public static string? GpsProblem(int accuracyM) =>
        accuracyM > GpsMaxAccuracyM ? string.Format(CultureInfo.InvariantCulture, GpsTooRough, accuracyM) : null;

    /// <summary>
    /// Final review M-c: true when a page that manages the position sends a moved (not cleared) pair as <see cref="PositionSource.Gps"/> with
    /// no accuracy or a negative one, which would otherwise be saved as a GPS position of unknown accuracy.
    /// </summary>
    public static bool GpsAccuracyMissing(double? oldLat, double? oldLng, double? lat, double? lng, PositionSource? source, short? accuracyM) =>
        source == PositionSource.Gps && lat is not null && lng is not null && Changed(oldLat, oldLng, lat, lng) && accuracyM is not >= 0;

    /// <summary>A degree value as it is sent to maps: 5 decimals (about 1 m).</summary>
    public static double Round5(double v) => Math.Round(v, 5, MidpointRounding.AwayFromZero);

    /// <summary>A square of ±<paramref name="degrees"/> around a point, for a first narrowing in SQL before the exact distance.</summary>
    public static (double MinLat, double MaxLat, double MinLng, double MaxLng) Box(double lat, double lng, double degrees) =>
        (lat - degrees, lat + degrees, lng - degrees, lng + degrees);

    private static bool InLatitude(double v) => double.IsFinite(v) && v >= -90 && v <= 90;
    private static bool InLongitude(double v) => double.IsFinite(v) && v >= -180 && v <= 180;
}
