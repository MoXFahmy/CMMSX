using System.Globalization;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Specifications;

/// <summary>One condition of the asset list's specification filter (<c>spec=key:...</c>, repeated; all terms must hold).</summary>
public abstract record SpecTerm(string Key);

/// <summary>"power_kw:15..22", "power_kw:15.." or "power_kw:..22": any value of the rating, or the range, overlaps the limits.</summary>
public sealed record SpecRange(string Key, decimal? From, decimal? To) : SpecTerm(Key);

/// <summary>"insulation_class:=F|H": the value is any of those (case does not matter).</summary>
public sealed record SpecChoice(string Key, IReadOnlyList<string> Values) : SpecTerm(Key);

/// <summary>"frame_size:~132": the value contains this text (case does not matter).</summary>
public sealed record SpecText(string Key, string Contains) : SpecTerm(Key);

/// <summary>
/// The specification filter and sort of the asset list (0.32.0, rulings R22 to R24). Terms apply only to the organization's specification
/// fields; the in-memory steps start from the already limited query (tenant, site and screen filters), load only ids, values and asset
/// numbers, and never touch a row the caller cannot see.
/// </summary>
public static class SpecQuery
{
    public const string BadSpec = "A specification filter must be a range (15..22), a choice (=F|H) or a text (~132).";

    private const string NumberText = @"-?[0-9]+(?:\.[0-9]+)?";
    private static readonly Regex RangeForm = new($@"^(?<from>{NumberText})?\.\.(?<to>{NumberText})?$", RegexOptions.CultureInvariant);

    /// <summary>Reads one <c>spec=</c> value; null when it is not one of the three forms (or a range with from above to).</summary>
    public static SpecTerm? Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var colon = raw.IndexOf(':');
        if (colon <= 0) return null;
        var key = raw[..colon].Trim();
        if (key.Length == 0 || key.Any(char.IsWhiteSpace)) return null;
        var rest = raw[(colon + 1)..].Trim();
        if (rest.Length == 0) return null;

        if (rest[0] == '=')
        {
            var values = rest[1..].Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return values.Length == 0 ? null : new SpecChoice(key, values);
        }
        if (rest[0] == '~')
        {
            var text = rest[1..].Trim();
            return text.Length == 0 ? null : new SpecText(key, text);
        }

        var m = RangeForm.Match(rest);
        if (!m.Success) return null;
        if (!TryLimit(m.Groups["from"], out var from) || !TryLimit(m.Groups["to"], out var to)) return null;
        if (from is null && to is null) return null;
        if (from is { } f && to is { } t && f > t) return null;
        return new SpecRange(key, from, to);
    }

    /// <summary>An absent limit is open (null); a number too large for a decimal is unreadable.</summary>
    private static bool TryLimit(Group g, out decimal? limit)
    {
        limit = null;
        if (!g.Success) return true;
        if (!decimal.TryParse(g.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) return false;
        limit = n;
        return true;
    }

    /// <summary>The terms of every <c>spec=</c> value, or null when any of them cannot be read.</summary>
    public static List<SpecTerm>? ParseAll(IEnumerable<string>? raw)
    {
        var terms = new List<SpecTerm>();
        foreach (var r in raw ?? [])
        {
            if (Parse(r) is not { } term) return null;
            terms.Add(term);
        }
        return terms;
    }

    /// <summary>R23: an unreadable <c>spec=</c> value is refused (400 keyed "spec"), not ignored. Null when all are readable.</summary>
    public static Validator? Check(IEnumerable<string>? raw)
    {
        if (ParseAll(raw) is not null) return null;
        var v = new Validator();
        v.Add("spec", BadSpec);
        return v;
    }

    /// <summary>Whether one stored value satisfies a term. A range only matches values <see cref="Rating.TryParse"/> can read.</summary>
    public static bool Test(SpecTerm term, string? value) => term switch
    {
        SpecRange r => Rating.TryParse(value, out var rating) && rating.Matches(r.From, r.To),
        SpecChoice c => value is not null && c.Values.Any(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase)),
        SpecText t => value is not null && value.Contains(t.Contains, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>The keys of the organization's specification fields for assets.</summary>
    private static async Task<HashSet<string>> SpecKeysAsync(CmmsDbContext db, CancellationToken ct) =>
        (await db.CustomFields.AsNoTracking().Where(d => d.EntityType == "Asset" && d.IsSpecification).Select(d => d.Key).ToListAsync(ct))
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Keeps the assets of <paramref name="q"/> where every term holds (R22: a term on a key that is not a specification field matches nothing).
    /// No terms returns <paramref name="q"/> unchanged.
    /// </summary>
    public static async Task<IQueryable<Asset>> ApplyAsync(CmmsDbContext db, IQueryable<Asset> q, IReadOnlyList<SpecTerm> terms, CancellationToken ct)
    {
        if (terms.Count == 0) return q;
        var specKeys = await SpecKeysAsync(db, ct);
        List<Guid> ids;
        if (terms.Any(t => !specKeys.Contains(t.Key))) ids = [];
        else
        {
            var rows = await q.Select(a => new { a.Id, a.CustomFields }).ToListAsync(ct);
            ids = rows.Where(r => terms.All(t => Test(t, r.CustomFields.TryGetValue(t.Key, out var v) ? v : null))).Select(r => r.Id).ToList();
        }
        return q.Where(a => ids.Contains(a.Id));
    }

    /// <summary>True when <paramref name="sort"/> is <c>cf_&lt;key&gt;</c> of a specification number field; the key is returned.</summary>
    public static async Task<string?> SortKeyAsync(CmmsDbContext db, string? sort, CancellationToken ct)
    {
        if (sort is null || !sort.StartsWith("cf_", StringComparison.OrdinalIgnoreCase) || sort.Length <= 3) return null;
        var key = sort[3..];
        return await db.CustomFields.AsNoTracking()
            .AnyAsync(d => d.EntityType == "Asset" && d.Key == key && d.IsSpecification && d.DataType == CustomFieldType.Number, ct) ? key : null;
    }

    /// <summary>
    /// The ids of <paramref name="q"/> in order of the rating under <paramref name="key"/> (its first value, or the low end of a range), R24:
    /// blank and unreadable values go last in both directions; ties go by asset number, then id (always ascending), so pages never overlap.
    /// </summary>
    public static async Task<List<Guid>> OrderedIdsAsync(IQueryable<Asset> q, string key, bool descending, CancellationToken ct)
    {
        var rows = await q.Select(a => new { a.Id, a.AssetNumber, a.CustomFields }).ToListAsync(ct);
        var keyed = rows.Select(r => (r.Id, r.AssetNumber,
            Sort: r.CustomFields.TryGetValue(key, out var v) && Rating.TryParse(v, out var rating) ? (decimal?)rating.SortKey : null)).ToList();
        var withValue = keyed.Where(r => r.Sort is not null);
        var head = (descending ? withValue.OrderByDescending(r => r.Sort) : withValue.OrderBy(r => r.Sort))
            .ThenBy(r => r.AssetNumber, StringComparer.Ordinal).ThenBy(r => r.Id);
        var blanks = keyed.Where(r => r.Sort is null).OrderBy(r => r.AssetNumber, StringComparer.Ordinal).ThenBy(r => r.Id);
        return head.Concat(blanks).Select(r => r.Id).ToList();
    }
}
