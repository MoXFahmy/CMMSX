using System.Globalization;
using System.Text.RegularExpressions;

namespace FourC.Cmms.Core.Assets;

public enum RatingShape { Single, List, Range }

/// <summary>
/// An equipment rating (0.32.0): one value (15), a pair or triple (400/690) or a range (380..415). Pure; no database.
/// A range holds [low, high]; a list holds 2 to <see cref="MaxListValues"/> values in the order written.
/// </summary>
public sealed record Rating(RatingShape Shape, IReadOnlyList<decimal> Values)
{
    public const int MaxListValues = 3;

    private const string Number = @"-?[0-9]+(?:\.[0-9]+)?";
    private static readonly Regex RangeForm = new($@"^({Number})\s*(?:-|–|\.\.|\s+to\s+)\s*({Number})$", RegexOptions.CultureInvariant);
    private static readonly Regex ListForm = new($@"^{Number}(?:\s*/\s*{Number}){{1,{MaxListValues - 1}}}$", RegexOptions.CultureInvariant);
    private static readonly Regex SingleForm = new($@"^{Number}$", RegexOptions.CultureInvariant);

    /// <summary>Reads "15", "400/690", "380-415", "380–415", "380..415" or "380 to 415" (a leading - or − is a sign). Commas are not decimal points.</summary>
    public static bool TryParse(string? text, out Rating rating)
    {
        rating = default!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace('−', '-');

        if (SingleForm.IsMatch(s))
        {
            if (!TryNumber(s, out var one)) return false;
            rating = new Rating(RatingShape.Single, [one]);
            return true;
        }

        var range = RangeForm.Match(s);
        if (range.Success)
        {
            if (!TryNumber(range.Groups[1].Value, out var a) || !TryNumber(range.Groups[2].Value, out var b)) return false;
            if (a == b) { rating = new Rating(RatingShape.Single, [a]); return true; }
            rating = new Rating(RatingShape.Range, [Math.Min(a, b), Math.Max(a, b)]);
            return true;
        }

        if (ListForm.IsMatch(s))
        {
            var values = new List<decimal>();
            foreach (var part in s.Split('/'))
            {
                if (!TryNumber(part.Trim(), out var v)) return false;
                values.Add(v);
            }
            rating = new Rating(RatingShape.List, values);
            return true;
        }
        return false;
    }

    private static bool TryNumber(string s, out decimal value) =>
        decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);

    private static string Format(decimal v) => (v == 0 ? 0m : v).ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>The stored text: "14.9", "400/690", "380..415" (invariant culture, no trailing zeros).</summary>
    public string ToStored() => Shape switch
    {
        RatingShape.List => string.Join('/', Values.Select(Format)),
        RatingShape.Range => $"{Format(Values[0])}..{Format(Values[1])}",
        _ => Format(Values[0]),
    };

    /// <summary>The text people read: "14.9 kW", "400/690 V", "380–415 V"; without a unit the bare value.</summary>
    public string ToDisplay(string? unit)
    {
        var text = Shape == RatingShape.Range ? $"{Format(Values[0])}–{Format(Values[1])}" : ToStored();
        return string.IsNullOrWhiteSpace(unit) ? text : $"{text} {unit.Trim()}";
    }

    /// <summary>What a list sorts by: the first value, or the low end of a range.</summary>
    public decimal SortKey => Values[0];

    /// <summary>True when any value lies inside from..to, or a range overlaps it. A null end is open.</summary>
    public bool Matches(decimal? from, decimal? to)
    {
        if (Shape == RatingShape.Range)
            return (to is null || Values[0] <= to) && (from is null || Values[1] >= from);
        return Values.Any(v => (from is null || v >= from) && (to is null || v <= to));
    }

    /// <summary>True when any value (or either end of a range) falls below min or above max. A null limit is open.</summary>
    public bool OutsideOf(decimal? min, decimal? max) =>
        Values.Any(v => (min is not null && v < min) || (max is not null && v > max));

    /// <summary>The same rating with every value converted; a range stays low..high.</summary>
    public Rating Map(Func<decimal, decimal> f)
    {
        var mapped = Values.Select(f).ToList();
        if (Shape == RatingShape.Range) mapped.Sort();
        return new Rating(Shape, mapped);
    }
}

/// <summary>Units of measure on nameplates (0.32.0): aliases to one symbol, and conversion within one quantity. Pure.</summary>
public static class Units
{
    /// <summary>One quantity: symbols with their factor to the first symbol (null = affine temperature, handled apart).</summary>
    private sealed record Quantity(string Name, (string Symbol, decimal Factor, string[] Aliases)[] Units);

    private static readonly Quantity[] Quantities =
    [
        new("power", [("kW", 1m, ["kw"]), ("W", 0.001m, ["w"]), ("MW", 1000m, ["mw"]), ("hp", 0.7457m, ["hp"]), ("PS", 0.7355m, ["ps"])]),
        new("apparent power", [("kVA", 1m, ["kva"]), ("MVA", 1000m, ["mva"])]),
        new("voltage", [("V", 1m, ["v"]), ("kV", 1000m, ["kv"])]),
        new("current", [("A", 1m, ["a"])]),
        new("speed", [("rpm", 1m, ["rpm", "r/min", "1/min", "min-1", "min^-1"])]),
        new("frequency", [("Hz", 1m, ["hz"])]),
        new("flow", [("m³/h", 1m, ["m3/h", "m3/hr", "m^3/h", "m^3/hr", "m³/hr"]), ("m³/min", 60m, ["m3/min", "m^3/min"]),
            ("L/s", 3.6m, ["l/s", "ltr/s", "lps"]), ("L/min", 0.06m, ["l/min", "ltr/min", "lpm"]), ("gpm", 0.227125m, ["gpm"])]),
        new("pressure", [("bar", 1m, ["bar"]), ("kPa", 0.01m, ["kpa"]), ("MPa", 10m, ["mpa"]), ("Pa", 0.00001m, ["pa"]), ("psi", 0.0689476m, ["psi"])]),
        new("length", [("m", 1m, ["m", "meter", "metre"]), ("mm", 0.001m, ["mm"]), ("ft", 0.3048m, ["ft", "feet", "foot"]), ("in", 0.0254m, ["in", "inch"])]),
        new("torque", [("N·m", 1m, ["n.m", "nm", "n-m"]), ("kgf·m", 9.80665m, ["kgf.m", "kgfm", "kgf-m"])]),
        new("temperature", [("°C", 1m, ["c", "degc", "deg c"]), ("°F", 1m, ["f", "degf", "deg f"])]),
        new("volume", [("L", 1m, ["l", "ltr", "litre", "liter"]), ("m³", 1000m, ["m3", "m^3"])]),
        new("percent", [("%", 1m, ["percent"])]),
        new("velocity", [("m/s", 1m, [])]),
        new("mass flow", [("t/h", 1m, [])]),
    ];

    private static readonly Dictionary<string, (Quantity Quantity, string Symbol, decimal Factor)> BySpelling = Build();

    private static Dictionary<string, (Quantity, string, decimal)> Build()
    {
        var map = new Dictionary<string, (Quantity, string, decimal)>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in Quantities)
            foreach (var (symbol, factor, aliases) in q.Units)
            {
                map.TryAdd(symbol, (q, symbol, factor));
                foreach (var alias in aliases) map.TryAdd(alias, (q, symbol, factor));
            }
        return map;
    }

    /// <summary>An alias ("KW", "r/min", "m3/hr") to its symbol ("kW", "rpm", "m³/h"); null when unknown.</summary>
    public static string? Normalize(string? unit) =>
        !string.IsNullOrWhiteSpace(unit) && BySpelling.TryGetValue(unit.Trim(), out var u) ? u.Symbol : null;

    /// <summary>Converts within one quantity, rounded to 3 significant figures; the same unit returns the value as is.</summary>
    public static bool TryConvert(decimal value, string fromUnit, string toUnit, out decimal result)
    {
        result = 0;
        if (!BySpelling.TryGetValue((fromUnit ?? "").Trim(), out var from) || !BySpelling.TryGetValue((toUnit ?? "").Trim(), out var to)) return false;
        if (from.Quantity != to.Quantity) return false;
        if (from.Symbol == to.Symbol) { result = value; return true; }

        try
        {
            if (from.Quantity.Name == "temperature")
                result = Round3(from.Symbol == "°F" ? (value - 32m) * 5m / 9m : value * 9m / 5m + 32m);
            else
                result = Round3(value * from.Factor / to.Factor);
            return true;
        }
        catch (OverflowException)   // a garbage plate value too large for decimal: refuse instead of throwing
        {
            result = 0;
            return false;
        }
    }

    /// <summary>Rounds to 3 significant figures (14.914 to 14.9, 1234 to 1230).</summary>
    public static decimal Round3(decimal value)
    {
        if (value == 0) return 0;
        var a = Math.Abs(value);
        var digits = 0;                       // a / 10^digits lands in [0.1, 1)
        while (a >= 1m) { a /= 10m; digits++; }
        while (a < 0.1m) { a *= 10m; digits--; }
        var decimals = 3 - digits;
        if (decimals >= 0) return Math.Round(value, Math.Min(decimals, 28), MidpointRounding.AwayFromZero);
        var step = (decimal)Math.Pow(10, -decimals);
        return Math.Round(value / step, 0, MidpointRounding.AwayFromZero) * step;
    }
}
