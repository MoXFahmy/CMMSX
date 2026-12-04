using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// The BI feed (0.36.0): flat, read-only datasets for Power BI and similar tools, as JSON or CSV, read with an API key (or signed in). Each dataset needs
/// its own view permission on top of reports.view and reads through the caller's own sites, so a key limited to some sites gets those only. Keys, read-only
/// ones too, may read it; the key's 120-a-minute limit applies. The same for every language: English keys, ISO 8601 dates in UTC, ids, plain numbers.
/// </summary>
public static partial class FeedEndpoints
{
    public static void MapFeedEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/feed").WithTags("BI feed").RequirePermission(Permissions.ReportsView);

        // The datasets the caller may read, with their columns.
        g.MapGet("/", async (HttpContext http, PermissionService perms) =>
        {
            var mine = await perms.GetAsync(UserId(http));
            return FeedDatasets.All.Where(d => mine.Contains(d.Permission)).Select(d => new { d.Key, d.Columns, ModifiedSince = d.Modifiable, Path = $"/api/feed/{d.Key}" });
        });

        // format: json (default) or csv; modifiedSince: only where the dataset has a change time; after: the cursor of the last page; limit: 1 to 5000 (5000 when not given).
        g.MapGet("/{dataset}", async (string dataset, HttpContext http, PermissionService perms, CmmsDbContext db, KpiService kpis, string? format, string? modifiedSince, string? after, string? limit,
            CancellationToken ct) =>
        {
            if (FeedDatasets.All.FirstOrDefault(d => d.Key == dataset) is not { } def) return Results.NotFound();
            var me = UserId(http);
            if (!(await perms.GetAsync(me)).Contains(def.Permission)) return Results.Forbid();

            var csv = string.IsNullOrWhiteSpace(format) || format.Equals("json", StringComparison.OrdinalIgnoreCase) ? false
                : format.Equals("csv", StringComparison.OrdinalIgnoreCase) ? true : throw new DomainException(FeedDatasets.BadFormat);
            // Digits only: "abc" or "-1" gets this feed's own message, not the framework's bare 400.
            var take = FeedDatasets.MostRows;
            if (!string.IsNullOrWhiteSpace(limit)
                && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out take) || take is < 1 or > FeedDatasets.MostRows))
                throw new DomainException(FeedDatasets.BadLimit);
            DateTimeOffset? since = null;
            if (!string.IsNullOrWhiteSpace(modifiedSince))
            {
                if (!def.Modifiable) throw new DomainException(FeedDatasets.NoChangeTime);
                // A "+02:00" offset arrives as " 02:00" when the caller didn't encode the plus: put it back, after a time only.
                var text = UnencodedOffset().Replace(modifiedSince.Trim(), "$1+$2");
                if (!DateTimeOffset.TryParseExact(text, SinceFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                    throw new DomainException(FeedDatasets.BadSince);
                since = parsed;
            }
            FeedCursor? cursor = null;
            if (!string.IsNullOrWhiteSpace(after))
            {
                if (!FeedCursor.TryParse(after, out var c)) throw new DomainException(FeedDatasets.BadCursor);
                cursor = c;
            }

            var page = await def.Read(new FeedContext(db, kpis, perms, me), new FeedRequest(since, cursor, take), ct);
            var shape = FeedDatasets.ShapeOf(def.Row);
            http.Response.Headers.CacheControl = "no-store";
            if (csv)
            {
                if (page.Next is { } next) http.Response.Headers["X-Next-Cursor"] = next.Encode();
                return Results.Text(Csv(shape, page.Rows), "text/csv", new UTF8Encoding(false));
            }
            return Results.Bytes(Json(shape, page), "application/json; charset=utf-8");
        });
    }

    /// <summary>ISO 8601 only, so "01/12/2026" is never read as a culture's day and month; a time with no offset is UTC.</summary>
    private static readonly string[] SinceFormats =
    [
        "yyyy-MM-dd",
        "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mmK",
        "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    ];

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?) (\d{2}:\d{2})$")]
    private static partial Regex UnencodedOffset();

    private static Guid UserId(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A date and time in UTC to the millisecond (cut, never rounded, so a row is never earlier than the time it shows), such as 2026-12-04T09:30:15.123Z.</summary>
    private static string Moment(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", Inv);

    /// <summary>A cell as text, for CSV: empty for nothing.</summary>
    private static string Text(object? v) => v switch
    {
        null => "",
        string s => s,
        DateTimeOffset t => Moment(t),
        DateOnly d => d.ToString("yyyy-MM-dd", Inv),
        Guid id => id.ToString("D"),
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        IFormattable f => f.ToString(null, Inv),
        _ => v.ToString() ?? "",
    };

    /// <summary>RFC 4180: a field with a comma, a quote or a line break is quoted, its quotes doubled; lines end with CRLF.</summary>
    private static string Field(string s) => s.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static string Csv(RowShape shape, IReadOnlyList<IFeedRow> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(',', shape.Names)).Append("\r\n");
        foreach (var row in rows)
            sb.Append(string.Join(',', shape.Properties.Select(p => Field(Text(p.GetValue(row)))))).Append("\r\n");
        return sb.ToString();
    }

    private static byte[] Json(RowShape shape, FeedPage page)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteStartArray("rows");
            foreach (var row in page.Rows)
            {
                w.WriteStartObject();
                for (var i = 0; i < shape.Names.Length; i++) Value(w, shape.Names[i], shape.Properties[i].GetValue(row));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (page.Next is { } next) w.WriteString("next", next.Encode()); else w.WriteNull("next");
            w.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void Value(Utf8JsonWriter w, string name, object? v)
    {
        switch (v)
        {
            case null: w.WriteNull(name); break;
            case bool b: w.WriteBoolean(name, b); break;
            case decimal d: w.WriteNumber(name, d); break;
            case int i: w.WriteNumber(name, i); break;
            case long l: w.WriteNumber(name, l); break;
            case double x: w.WriteNumber(name, x); break;
            default: w.WriteString(name, Text(v)); break;
        }
    }
}
