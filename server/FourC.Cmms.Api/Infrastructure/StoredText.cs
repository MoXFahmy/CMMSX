using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Safety;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// Lines CMX writes itself in English (0.29.2, spec decision 6), put into the reader's language where they leave the server for a screen
/// or an export. Two families, never mixed:
/// <list type="bullet">
/// <item><see cref="Forms"/> / <see cref="Show"/>: lines that are stored (activity summaries, work order history notes, stock movement notes,
/// a request's automatic approval). They stay stored exactly as written (searches and old rows rely on it), so rows written before 0.29.2
/// show in Arabic too. Their columns also hold what people typed: that text never matches a form and is shown as written, even when it
/// happens to be a phrase the catalogue knows. Inside a form the values (a name, a number, a code, a date, a person's own words) are shown
/// as written, apart from those CMX wrote itself (a reopen hold note's gate items, 0.40.0).</item>
/// <item><see cref="PmForms"/> / <see cref="PmResult"/>: PM generation results, never stored, only returned by the PM endpoints
/// (<c>PmGenerator.Shown</c>). Here a value can itself be a line CMX wrote (a skip reason, an asset status) and is translated in turn.</item>
/// </list>
/// The Arabic is in Localization/ar.json under the English form.
/// </summary>
public static partial class StoredText
{
    /// <summary>
    /// Every stored line, exactly as the code writes it, <c>{0}</c>… for the values. A count written by <c>AuditLog.Count</c> ("1 asset" /
    /// "14 assets") is spelt out in each form, singular and plural, so a count needs no catch-all "{0} assets" entry that would rewrite
    /// names ending in "assets" in other messages.
    /// </summary>
    public static IReadOnlyList<string> Forms { get; } =
    [
        // Activity log summaries of changes made in bulk (AuditLog.Summary, 0.25.0).
        "Brand renamed to {0}: {1} asset", "Brand renamed to {0}: {1} assets", "Brand merged into {0}: {1} asset", "Brand merged into {0}: {1} assets",
        "Model renamed to {0}: {1} asset", "Model renamed to {0}: {1} assets", "Model merged into {0}: {1} asset", "Model merged into {0}: {1} assets",
        "Moved to another site: {0} asset followed", "Moved to another site: {0} assets followed",
        "Unit renamed to {0}: {1} part and {2} point or step", "Unit renamed to {0}: {1} part and {2} points and steps",
        "Unit renamed to {0}: {1} parts and {2} point or step", "Unit renamed to {0}: {1} parts and {2} points and steps",
        "Cost centre set on {0} work order and {1} issue", "Cost centre set on {0} work order and {1} issues",
        "Cost centre set on {0} work orders and {1} issue", "Cost centre set on {0} work orders and {1} issues",
        "No longer the preferred supplier of {0} part", "No longer the preferred supplier of {0} parts",
        "{0} request unlinked", "{0} requests unlinked",
        // A work order made in the background with people left off or warned by the qualifications check (0.41.0, B1): the items alone, or after
        // the note the work order was made with. Before the history notes: "{0} Qualifications: {1}." has as much fixed text as "Generated from PM
        // {0}", and equal fixed-text lengths keep list order, so it is tried first and the PM note doesn't take its lines (F1).
        QualificationRules.CheckedNote, QualificationRules.CheckedAfterNote,
        // Work order history notes (status changes).
        "Created from work request", "Created on the phone", "Started automatically: labour logged", "Started automatically: checklist step done",
        "Generated from PM {0}", "Generated from PM {0} (group {1})", "Follow-up of a reading", "Follow-up of {0}", "Refused by {0}", "Refused by {0}: {1}",
        // A request's decision note when nobody decided.
        "Approved automatically (type: {0})",
        // Stock movement notes.
        "From the phone", "Stock take {0}", "Stock take {0}: {1}", "Stock count {0}", "Received on {0}", "Opening balance (import)", "Unit found",
        "Unit {0} fitted to {1}", "Unit {0} removed", "Unit {0} sent for repair", "Unit {0} back from repair", "Unit {0} scrapped",
        // Unit movement notes (0.41.0): a tool marked lost while out ("Lost while checked out to Sara Adel (WO-00012)"). Its fixed text is the only one
        // starting "Lost while", so no other form takes its lines and it takes none of theirs (F1).
        ToolRules.LostNote,
        // Shipments between stores (0.34.0).
        "Shipment {0} to {1}", "Shipment {0} from {1}", "Shipment {0} sent back", "Shipment {0} closed short", "Lost in transit, shipment {0}: {1}",
        // A reopen of finished work held for its permits and locks (0.40.0, B1), alone or after the note the reopen came with.
        PermitGate.ReopenHeld, PermitGate.ReopenHeldAfterNote,
        // Running work put on hold by SafetyHold (0.40.0): a permit or lock added, a permit suspended or closed.
        PermitGate.AddedHeld, PermitGate.SuspendedHeld, PermitGate.ClosedHeld,
        // A plan copied onto a work order made in the background with isolation points left out for being on another site (0.40.0, B6): the
        // sentence alone, or after the note the work order was made with.
        PermitGate.Skipped, PermitGate.SkippedAfterNote,
    ];

    /// <summary>PM generation results and their reasons (<c>PmGenerator</c>): never stored, so never matched against a note column.</summary>
    public static IReadOnlyList<string> PmForms { get; } =
    [
        "Skipped: {0}", "Waiting: {0}", "the asset is {0}", "the previous work order is still open", "every asset on the round has a status that skips PM work",
        "changed by another generation run", "Waiting for the last work order to be completed", "Previous PM work order is still open", "PM task not found",
        "Already generated", "No active assets in this part", "Nothing to generate", "No active assets in the list", "The asset group is inactive.",
        "No next date: its calendars have no dates after {0}.",
    ];

    /// <summary>How a value inside a form is shown.</summary>
    private enum Value
    {
        /// <summary>As written: a name, a number, a code, a date, a person's own words (every value not listed in <see cref="Values"/>).</summary>
        Written,
        /// <summary>A line CMX wrote (a PM skip reason, an asset status), translated in turn.</summary>
        Translated,
        /// <summary>The note a change came with: a stored line in its turn ("Refused by Rana: Still flickers"), else as written.</summary>
        Note,
        /// <summary>The gate's items ("Hot work: PTW-00001 is requested, not issued; MCC-2: not applied"), each translated; the names and numbers in them as written.</summary>
        Items,
        /// <summary>A count, as written. It is matched as one word, so the note in front of it keeps all of its words ("Generated from PM PM-0004 2 …").</summary>
        Count,
    }

    /// <summary>The forms with values that aren't simply written, by hole ({0} first).</summary>
    private static readonly Dictionary<string, Value[]> Values = new()
    {
        ["Skipped: {0}"] = [Value.Translated], ["Waiting: {0}"] = [Value.Translated], ["the asset is {0}"] = [Value.Translated],
        [PermitGate.ReopenHeld] = [Value.Items], [PermitGate.ReopenHeldAfterNote] = [Value.Note, Value.Items],
        [PermitGate.SkippedAfterNote] = [Value.Note, Value.Count],
        [QualificationRules.CheckedNote] = [Value.Items], [QualificationRules.CheckedAfterNote] = [Value.Note, Value.Items],
        // The suspend reason: CMX's own ("Validity ended", "Gas test out of limits: …") in the reader's language, a person's as written (0.40.0).
        [PermitGate.SuspendedHeld] = [Value.Written, Value.Translated],
    };

    private sealed record Form(Regex Pattern, string Arabic, Value[] Values);

    /// <summary>The forms with the most fixed text first, so "Refused by {0}" doesn't take "Refused by {0}: {1}"'s lines.</summary>
    private static Form[] Compile(IEnumerable<string> forms) => forms
        .OrderByDescending(f => Hole().Replace(f, "").Length)
        .Select(f =>
        {
            var values = Values.GetValueOrDefault(f) ?? [];
            string Pattern(Match h) => values.ElementAtOrDefault(int.Parse(h.Groups[1].Value)) == Value.Count ? @"\S+" : ".+?";
            return new Form(
                new Regex("^" + Hole().Replace(Regex.Escape(f).Replace(@"\{", "{"), h => $"(?<p{h.Groups[1].Value}>{Pattern(h)})") + "$",
                    RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)),
                Translator.T(f, "ar"), // the form is its own key: this is its Arabic, {0}… kept
                values);
        })
        .ToArray();

    private static readonly Form[] Stored = Compile(Forms);
    private static readonly Form[] Pm = Compile(PmForms);

    /// <summary>
    /// A stored line in the reader's language (or <paramref name="language"/>); anything that isn't one of <see cref="Forms"/> as it is.
    /// For note columns (history, decision and stock notes) and activity summaries; values inside a form are shown as written, apart from
    /// a reopen hold note's gate items and the note in front of them (<see cref="Value"/>).
    /// </summary>
    [return: NotNullIfNotNull(nameof(english))]
    public static string? Show(string? english, string? language = null) => Shown(Stored, english, language);

    /// <summary>A PM generation result's reason in the reader's language (one of <see cref="PmForms"/>; anything else as it is).</summary>
    [return: NotNullIfNotNull(nameof(english))]
    public static string? PmResult(string? english, string? language = null) => Shown(Pm, english, language);

    private static string? Shown(Form[] forms, string? english, string? language) =>
        string.IsNullOrEmpty(english) || (language ?? Translator.CurrentLanguage) != "ar" ? english : Arabic(forms, english, 0) ?? english;

    private static string? Arabic(Form[] forms, string text, int depth)
    {
        foreach (var form in forms)
        {
            Match m;
            try { m = form.Pattern.Match(text); }
            catch (RegexMatchTimeoutException) { continue; }
            if (!m.Success) continue;
            return Hole().Replace(form.Arabic, h =>
            {
                var value = m.Groups["p" + h.Groups[1].Value].Value;
                return depth >= 2 ? value : form.Values.ElementAtOrDefault(int.Parse(h.Groups[1].Value)) switch
                {
                    Value.Translated => Arabic(forms, value, depth + 1) ?? Translator.T(value, "ar"),
                    Value.Note => Arabic(forms, value, depth + 1) ?? value,
                    Value.Items => Translator.Inner(value, "ar"),
                    _ => value,
                };
            });
        }
        return null;
    }

    /// <summary>Arabic stays readable in an exported cell; characters that matter in HTML are still escaped.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Arabic) };

    /// <summary>
    /// An activity entry's changes JSON for the reader: a lone <c>{"Summary":{"to":"…"}}</c> (AuditLog.Summary) gets its line in the reader's
    /// language; field changes and everything else come back exactly as stored.
    /// </summary>
    [return: NotNullIfNotNull(nameof(changesJson))]
    public static string? Changes(string? changesJson, string? language = null)
    {
        if (string.IsNullOrEmpty(changesJson) || (language ?? Translator.CurrentLanguage) != "ar" || !changesJson.Contains("\"Summary\"", StringComparison.Ordinal))
            return changesJson;
        try
        {
            using var doc = JsonDocument.Parse(changesJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return changesJson;
            var entries = doc.RootElement.EnumerateObject().ToList();
            if (entries.Count != 1 || entries[0].Name != "Summary" || entries[0].Value.ValueKind != JsonValueKind.Object) return changesJson;
            var fields = entries[0].Value.EnumerateObject().ToList();
            if (fields.Count != 1 || fields[0].Name != "to" || fields[0].Value.ValueKind != JsonValueKind.String) return changesJson;
            var english = fields[0].Value.GetString()!;
            var shown = Show(english, "ar");
            return shown == english ? changesJson
                : JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string>> { ["Summary"] = new() { ["to"] = shown } }, Json);
        }
        catch (JsonException) { return changesJson; }
    }

    [GeneratedRegex(@"\{(\d)\}")]
    private static partial Regex Hole();
}
