using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FourC.Cmms.Core.Maps;

/// <summary>
/// 0.42.0: linear assets. Chainage is the distance along a line from its start, in kilometres with 3 decimals (C14, C15). A linear asset has
/// a start and an end chainage and, optionally, a line of points; a point of the line is placed by its share of the line's straight-line
/// length (the chainage stays the truth, the drawing is scaled to it). Pure: no database.
/// </summary>
public static class Chainage
{
    public const decimal MaxKm = 99_999.999m;
    public const int MaxLinePoints = 1000;

    public const string OutOfRange = "Chainage must be between {0} and {1} km.";
    public const string OnlyLinear = "Chainage is only for linear assets.";
    public const string EndAfterStart = "The end must be after the start.";
    public const string FromWithTo = "Enter From when you enter To.";
    public const string BothEnds = "Enter both the start and the end, or neither.";
    public const string LinePointCount = "A line needs 2 to 1,000 points.";
    public const string LinePointBad = "Each line point needs a valid latitude and longitude.";

    /// <summary>A chainage as text: 3 decimals, invariant ("12.500").</summary>
    public static string Km(decimal km) => km.ToString("0.000", CultureInfo.InvariantCulture);

    public static decimal? Round3(decimal? km) => km is { } v ? Math.Round(v, 3, MidpointRounding.AwayFromZero) : null;

    /// <summary>What is wrong with an asset's start and end: only one of them; outside 0 to 99,999.999; the end not after the start.</summary>
    public static IReadOnlyList<(string Field, string Message)> AssetProblems(decimal? startKm, decimal? endKm)
    {
        if (startKm is null && endKm is null) return [];
        if (startKm is null || endKm is null) return [("startChainageKm", BothEnds)];
        var start = Round3(startKm)!.Value;
        var end = Round3(endKm)!.Value;
        var list = new List<(string Field, string Message)>();
        if (start < 0 || end > MaxKm || end < 0 || start > MaxKm)
            list.Add(("startChainageKm", string.Format(CultureInfo.InvariantCulture, OutOfRange, Km(0), Km(MaxKm))));
        if (end <= start) list.Add(("endChainageKm", EndAfterStart));
        return list;
    }

    /// <summary>
    /// What is wrong with a job's chainage on its asset: only for a linear asset; To needs From; both inside the asset's start and end;
    /// To after From.
    /// </summary>
    public static IReadOnlyList<(string Field, string Message)> WorkProblems(decimal? fromKm, decimal? toKm, decimal? assetStartKm, decimal? assetEndKm)
    {
        if (fromKm is null && toKm is null) return [];
        if (assetStartKm is not { } aStart || assetEndKm is not { } aEnd) return [("chainageFromKm", OnlyLinear)];
        if (fromKm is null) return [("chainageFromKm", FromWithTo)];
        var from = Round3(fromKm)!.Value;
        var outside = string.Format(CultureInfo.InvariantCulture, OutOfRange, Km(aStart), Km(aEnd));
        var list = new List<(string Field, string Message)>();
        if (from < aStart || from > aEnd) list.Add(("chainageFromKm", outside));
        if (toKm is { } t)
        {
            var to = Round3(t)!.Value;
            if (to < aStart || to > aEnd) list.Add(("chainageToKm", outside));
            if (to <= from) list.Add(("chainageToKm", EndAfterStart));
        }
        return list;
    }

    /// <summary>The points of a stored line (<c>[[lat,lng],…]</c>), or null for blank or malformed text. Point lengths and values are not judged here: see <see cref="LineProblem"/>.</summary>
    public static IReadOnlyList<double[]>? ParseLine(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var points = new List<double[]>();
            foreach (var p in doc.RootElement.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Array) return null;
                var values = new List<double>();
                foreach (var n in p.EnumerateArray())
                {
                    if (n.ValueKind != JsonValueKind.Number || !n.TryGetDouble(out var d)) return null;
                    values.Add(d);
                }
                points.Add([.. values]);
            }
            return points;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>What is wrong with a line (null for no line): 2 to 1,000 points, each a valid latitude and longitude pair.</summary>
    public static string? LineProblem(IReadOnlyList<double[]>? points)
    {
        if (points is null) return null;
        if (points.Count < 2 || points.Count > MaxLinePoints) return LinePointCount;
        foreach (var p in points)
            if (p is not { Length: 2 } || !Geo.IsPosition(p[0], p[1])) return LinePointBad;
        return null;
    }

    /// <summary>The stored form of a line: <c>[[lat,lng],…]</c>, each value with 6 decimals (about 0.1 m).</summary>
    public static string FormatLine(IReadOnlyList<double[]> points)
    {
        var sb = new StringBuilder("[");
        for (var i = 0; i < points.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append('[').Append(Six(points[i][0])).Append(',').Append(Six(points[i][1])).Append(']');
        }
        return sb.Append(']').ToString();
    }

    /// <summary>A line typed or imported as <c>lat,lng; lat,lng; …</c> (a trailing <c>;</c> is allowed), or null when anything is malformed.</summary>
    public static IReadOnlyList<double[]>? ParseImportLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(';', StringSplitOptions.TrimEntries).ToList();
        if (parts.Count > 1 && parts[^1].Length == 0) parts.RemoveAt(parts.Count - 1);
        var points = new List<double[]>();
        foreach (var part in parts)
        {
            var pair = part.Split(',', StringSplitOptions.TrimEntries);
            if (pair.Length != 2
                || !double.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) || !double.IsFinite(lat)
                || !double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lng) || !double.IsFinite(lng)) return null;
            points.Add([lat, lng]);
        }
        return points;
    }

    /// <summary>A line as import text: 6 decimals, <c>"; "</c> between points.</summary>
    public static string ImportText(IReadOnlyList<double[]> points) =>
        string.Join("; ", points.Select(p => Six(p[0]) + "," + Six(p[1])));

    /// <summary>The share (0 to 1) of the way from <paramref name="startKm"/> to <paramref name="endKm"/> that <paramref name="km"/> is at, clamped.</summary>
    public static double Fraction(decimal startKm, decimal endKm, decimal km)
    {
        if (endKm <= startKm) return 0;
        var f = (double)((km - startKm) / (endKm - startKm));
        return Math.Clamp(f, 0, 1);
    }

    /// <summary>The map point of a chainage on a line (null when the line has under 2 points or the range is empty).</summary>
    public static (double Lat, double Lng)? Place(IReadOnlyList<double[]> line, decimal startKm, decimal endKm, decimal km)
    {
        if (line.Count < 2 || endKm <= startKm) return null;
        var lengths = new double[line.Count - 1];
        var total = 0.0;
        for (var i = 0; i < lengths.Length; i++)
        {
            lengths[i] = Geo.DistanceM(line[i][0], line[i][1], line[i + 1][0], line[i + 1][1]);
            total += lengths[i];
        }
        if (total <= 0) return (line[0][0], line[0][1]);
        var remaining = Fraction(startKm, endKm, km) * total;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (remaining > lengths[i] && i < lengths.Length - 1) { remaining -= lengths[i]; continue; }
            var t = lengths[i] <= 0 ? 0 : Math.Clamp(remaining / lengths[i], 0, 1);
            return (line[i][0] + (line[i + 1][0] - line[i][0]) * t, line[i][1] + (line[i + 1][1] - line[i][1]) * t);
        }
        return (line[^1][0], line[^1][1]);
    }

    /// <summary>A job's point on the line: its chainage, or the middle of its segment when it has an end.</summary>
    public static (double Lat, double Lng)? WorkPlace(IReadOnlyList<double[]> line, decimal startKm, decimal endKm, decimal fromKm, decimal? toKm) =>
        Place(line, startKm, endKm, toKm is { } to ? (fromKm + to) / 2 : fromKm);

    /// <summary>A job's chainage for a list: "7.250", "3.100–3.400" (an en dash), or null when it has none.</summary>
    public static string? ListText(decimal? fromKm, decimal? toKm) =>
        fromKm is not { } from ? null : toKm is { } to ? Km(from) + "–" + Km(to) : Km(from);

    private static string Six(double v)
    {
        var r = Math.Round(v, 6, MidpointRounding.AwayFromZero);
        return (r == 0 ? 0 : r).ToString("F6", CultureInfo.InvariantCulture);
    }
}
