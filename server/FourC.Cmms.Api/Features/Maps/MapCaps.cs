namespace FourC.Cmms.Api.Features.Maps;

/// <summary>
/// 0.42.0: how much one map answer carries. Over a cap an answer holds the first rows by number and says <c>truncated: true</c>, and the page
/// asks the person to choose a site or a filter. The nearby suggestions (report from the map) have their own limits.
/// </summary>
public static class MapCaps
{
    public const int Assets = 30_000;
    public const int Places = 10_000;
    public const int Work = 5_000;
    public const int Permits = 2_000;
    public const int Lines = 2_000;
    public const int LinePointsPerAnswer = 200_000;

    /// <summary>The first narrowing around a tapped point, in degrees each way, before the exact distance.</summary>
    public const double NearBoxDegrees = 0.01;
    public const int NearAssets = 5;
    public const int NearAssetM = 100;
    public const int NearLocationM = 500;

    /// <summary>The first <paramref name="max"/> of <paramref name="sorted"/>, and whether there were more. Reads at most one row past the cap.</summary>
    public static (List<T> Rows, bool Truncated) Cap<T>(IEnumerable<T> sorted, int max)
    {
        var rows = sorted.Take(max + 1).ToList();
        if (rows.Count <= max) return (rows, false);
        rows.RemoveAt(max);
        return (rows, true);
    }
}
