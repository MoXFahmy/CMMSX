using System.Collections;
using System.Globalization;
using System.Text;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Dashboards;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>One part of a scheduled e-mail: a report worked out for the recipient, or the latest values of a KPI trend.</summary>
public sealed record ScheduleSection(string Title, ReportResult? Report, KpiTrend? Kpis);

/// <summary>
/// What a scheduled e-mail shows (0.36.0): the summary figures and the first rows of each report (a right-to-left table in Arabic), the latest
/// month of each KPI, and an Excel file with one sheet per report. Everything here is already the recipient's: their rows, in their language.
/// </summary>
public static class ScheduleRender
{
    public const int MaxRows = 25;
    public const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string TooLarge = "The data was too large to attach; open it in CMX.";
    public const string OnePartHidden = "1 part of this dashboard is not shown to you.";
    public const string PartsHidden = "{0} parts of this dashboard are not shown to you.";

    /// <summary>The e-mail: <paramref name="name"/> (the saved report's or dashboard's), each section, and the notes that apply.</summary>
    public static EmailContent Email(string org, string name, IReadOnlyList<ScheduleSection> sections, bool dashboard, int hidden, bool fileTooLarge,
        string? link, string ownerName, string? settingsLink, TimeZoneInfo zone)
    {
        var rtl = Translator.CurrentLanguage == "ar";
        var html = new StringBuilder();
        var text = new StringBuilder();
        var facts = new List<(string, string?)>();
        // A saved report's title and period go up with the facts; a dashboard heads each part with its own.
        if (!dashboard && sections is [{ Report: { } only }]) facts.AddRange([("Report", only.Title), ("Period", only.Subtitle)]);
        foreach (var s in sections)
        {
            if (dashboard)
            {
                html.Append($"<h2 style=\"font-size:16px;margin:20px 0 4px\">{EmailText.Html(s.Title)}</h2>");
                text.AppendLine().AppendLine(s.Title);
                if (s.Report?.Subtitle is { Length: > 0 } sub) { html.Append($"<p style=\"margin:0 0 8px;color:#56636f\">{EmailText.Html(sub)}</p>"); text.AppendLine(sub); }
            }
            if (s.Report is { } r) Report(r, rtl, zone, html, text);
            if (s.Kpis is { } k) Kpis(k, rtl, html, text);
        }
        var notes = new List<string>();
        if (hidden > 0) notes.Add(hidden == 1 ? Translator.T(OnePartHidden) : Translator.T(string.Format(PartsHidden, hidden)));
        if (fileTooLarge) notes.Add(Translator.T(TooLarge));
        foreach (var n in notes) { html.Append($"<p style=\"margin:12px 0 0;color:#56636f\">{EmailText.Html(n)}</p>"); text.AppendLine().AppendLine(n); }
        var why = Translator.T($"You get this e-mail because {ownerName} scheduled it in CMX.");
        return EmailTemplates.ScheduledReport(org, name, facts, html.ToString(), text.ToString().Trim(), link, why, settingsLink);
    }

    private static void Report(ReportResult r, bool rtl, TimeZoneInfo zone, StringBuilder html, StringBuilder text)
    {
        var (start, end) = rtl ? ("right", "left") : ("left", "right");
        if (r.Summary.Count > 0)
        {
            html.Append("<table role=\"presentation\" style=\"border-collapse:collapse;margin:0 0 12px\">");
            foreach (var k in r.Summary)
            {
                var value = Text(k.Value, k.Type, zone);
                html.Append($"<tr><td style=\"padding:{(rtl ? "2px 0 2px 16px" : "2px 16px 2px 0")};color:#56636f\">{EmailText.Html(k.Label)}</td><td style=\"padding:2px 0;font-weight:600\">{EmailText.Html(value)}</td></tr>");
                text.AppendLine($"{k.Label}: {value}");
            }
            html.Append("</table>");
        }
        if (r.Columns.Count == 0 || r.Rows.Count == 0) return;
        html.Append(rtl ? "<table dir=\"rtl\" " : "<table ").Append("style=\"border-collapse:collapse;width:100%;font-size:13px;margin:0 0 8px\"><tr style=\"background:#e9edf1\">");
        foreach (var c in r.Columns) html.Append($"<th align=\"{(Numeric(c.Type) ? end : start)}\" style=\"padding:6px\">{EmailText.Html(c.Label)}</th>");
        html.Append("</tr>");
        text.AppendLine().AppendLine(string.Join(" | ", r.Columns.Select(c => c.Label)));
        foreach (var row in r.Rows.Take(MaxRows))
        {
            html.Append("<tr>");
            var cells = r.Columns.Select(c => Text(row.GetValueOrDefault(c.Key), c.Type, zone)).ToList();
            for (var i = 0; i < cells.Count; i++)
                html.Append($"<td align=\"{(Numeric(r.Columns[i].Type) ? end : start)}\" style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(cells[i])}</td>");
            html.Append("</tr>");
            text.AppendLine(string.Join(" | ", cells));
        }
        html.Append("</table>");
        if (r.Rows.Count > MaxRows)
        {
            var more = Translator.T($"The first {MaxRows} of {r.Rows.Count} rows; the Excel file has them all.");
            html.Append($"<p style=\"margin:0 0 8px;font-size:12px;color:#56636f\">{EmailText.Html(more)}</p>");
            text.AppendLine(more);
        }
    }

    /// <summary>Each KPI's latest month that has a value.</summary>
    private static void Kpis(KpiTrend k, bool rtl, StringBuilder html, StringBuilder text)
    {
        var (start, end) = rtl ? ("right", "left") : ("left", "right");
        html.Append(rtl ? "<table dir=\"rtl\" " : "<table ").Append("style=\"border-collapse:collapse;width:100%;font-size:13px;margin:0 0 8px\"><tr style=\"background:#e9edf1\">")
            .Append($"<th align=\"{start}\" style=\"padding:6px\">{EmailText.Html(Translator.T("KPI"))}</th><th align=\"{start}\" style=\"padding:6px\">{EmailText.Html(Translator.T("Month"))}</th>")
            .Append($"<th align=\"{end}\" style=\"padding:6px\">{EmailText.Html(Translator.T("Value"))}</th></tr>");
        foreach (var s in k.Series)
        {
            var at = s.Values.FindLastIndex(v => v is not null);
            var month = at < 0 ? "" : MonthText(k.Months[at]);
            var value = at < 0 ? "—" : Text(s.Values[at], s.Unit, TimeZoneInfo.Utc);
            html.Append($"<tr><td style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(s.Name)}</td><td style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(month)}</td>")
                .Append($"<td align=\"{end}\" style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(value)}</td></tr>");
            text.AppendLine($"{s.Name}: {value}{(month.Length > 0 ? $" ({month})" : "")}");
        }
        html.Append("</table>");
    }

    private static string MonthText(string yyyyMm) =>
        DateOnly.TryParseExact(yyyyMm + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? MonthLabel(d.Year, d.Month) : yyyyMm;

    private static bool Numeric(string type) => type is "number" or "currency" or "hours" or "percent" or "count" or "days";

    /// <summary>A value as the e-mail shows it.</summary>
    internal static string Text(object? v, string type, TimeZoneInfo zone) => v switch
    {
        null => "",
        string s => s,
        bool b => Translator.T(b ? "Yes" : "No"),
        DateOnly d => Translator.Date(d),
        DateTimeOffset o => Translator.Date(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(o, zone).DateTime)) + TimeZoneInfo.ConvertTime(o, zone).ToString(" HH:mm", CultureInfo.InvariantCulture),
        DateTime dt => Translator.Date(DateOnly.FromDateTime(dt)),
        decimal or double or float or int or long or short or byte =>
            Convert.ToDecimal(v, CultureInfo.InvariantCulture).ToString("#,0.##", CultureInfo.InvariantCulture) + (type == "percent" ? "%" : ""),
        IEnumerable seq => string.Join(", ", seq.Cast<object?>().Select(x => Text(x, "text", zone)).Where(x => x.Length > 0)),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
    };

    /// <summary>The Excel file: a sheet per report (KPI trends have none), named after its part.</summary>
    public static byte[]? Workbook(IReadOnlyList<ScheduleSection> sections, TimeZoneInfo zone)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sheets = sections.Where(s => s.Report is not null).Select(s =>
        {
            var r = s.Report!;
            var cols = r.Columns.Select(c => new ExportColumn(c.Key, c.Label)).ToList();
            var rows = r.Rows.Select(row => r.Columns.Select(c => Cell(row.GetValueOrDefault(c.Key), zone)).ToArray()).ToList();
            return new ExportSheet(SheetName(s.Title, taken), cols, rows);
        }).ToList();
        return sheets.Count == 0 ? null : TableExport.Xlsx(sheets);
    }

    /// <summary>A cell as Excel takes it: numbers as numbers, dates as dates (date-times in the organization's time), the rest as text.</summary>
    private static object? Cell(object? v, TimeZoneInfo zone) => v switch
    {
        null => null,
        string s => s,
        bool b => Translator.T(b ? "Yes" : "No"),
        DateOnly d => d,
        DateTimeOffset o => TimeZoneInfo.ConvertTime(o, zone).DateTime,
        DateTime dt => dt,
        decimal or double or float or int or long or short or byte => Convert.ToDecimal(v, CultureInfo.InvariantCulture),
        IEnumerable seq => string.Join(", ", seq.Cast<object?>().Select(x => Convert.ToString(x, CultureInfo.InvariantCulture))),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    };

    /// <summary>A sheet name Excel accepts: no [ ] : * ? / \, at most 31 characters, and not one already taken (a number is added).</summary>
    public static string SheetName(string title, ISet<string> taken)
    {
        var clean = new string(title.Where(ch => !"[]:*?/\\".Contains(ch)).ToArray()).Trim().Trim('\'');
        if (clean.Length == 0) clean = "Sheet";
        var name = clean[..Math.Min(31, clean.Length)];
        for (var n = 2; taken.Contains(name); n++)
        {
            var tail = $" ({n})";
            name = clean[..Math.Min(31 - tail.Length, clean.Length)] + tail;
        }
        taken.Add(name);
        return name;
    }

    /// <summary>The file's name: the schedule's target and the organization's date, with characters file systems refuse taken out.</summary>
    public static string FileName(string name, DateOnly day)
    {
        var bad = Path.GetInvalidFileNameChars().Concat("\"<>|:*?\\/").ToHashSet();
        var clean = new string(name.Select(ch => bad.Contains(ch) || char.IsControl(ch) ? '-' : ch).ToArray()).Trim(' ', '.', '-');
        if (clean.Length == 0) clean = "Report";
        return $"{clean[..Math.Min(80, clean.Length)]} {day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
    }

    /// <summary>The address that opens a saved report with its choices and columns, as the web's saved-report link does.</summary>
    public static string SavedLink(SavedReport s)
    {
        var c = s.Choices;
        var q = new List<(string, string?)>();
        if (c.Preset is { Length: > 0 }) q.Add(("preset", c.Preset));
        else { q.Add(("from", c.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))); q.Add(("to", c.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))); }
        q.AddRange([("siteId", c.SiteId?.ToString()), ("groupBy", c.GroupBy), ("days", c.Days?.ToString(CultureInfo.InvariantCulture)), ("assetId", c.AssetId?.ToString()),
            ("year", c.Year?.ToString(CultureInfo.InvariantCulture)), ("components", c.Components == true ? "true" : null), ("costCentreId", c.CostCentreId?.ToString()),
            ("assetGroupId", c.AssetGroupId?.ToString()), ("categoryId", c.CategoryId?.ToString())]);
        if (s.Columns is { Count: > 0 } cols) q.Add(("cols", string.Join(",", cols)));
        var query = string.Join("&", q.Where(p => !string.IsNullOrEmpty(p.Item2)).Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2!)}"));
        return $"/reports/{Uri.EscapeDataString(s.ReportKey)}{(query.Length > 0 ? "?" + query : "")}";
    }
}
