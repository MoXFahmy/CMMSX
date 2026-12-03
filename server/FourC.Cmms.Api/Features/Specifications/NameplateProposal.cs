using System.Text.RegularExpressions;
using FourC.Cmms.Core.Assets;

namespace FourC.Cmms.Api.Features.Specifications;

/// <summary>One value as printed on the plate: the text, its unit, whether Claude read it clearly, and the mains column it sits in (50 or 60 Hz) if any.</summary>
public sealed record PlateValue(string Text, string? Unit, bool Clear, int? FrequencyHz = null);

/// <summary>What Claude transcribed from the plate photos. Fields are keyed by custom field key; a field may have one value per frequency column.</summary>
public sealed record PlateTranscript(bool PlateFound, PlateValue? Brand, PlateValue? Model, PlateValue? Serial,
    IReadOnlyDictionary<string, IReadOnlyList<PlateValue>> Fields, IReadOnlyList<string> Other);

public enum RowState { New, Check, Same, Differs, NotOnPlate }

/// <summary>One review row. Field is "brand", "model", "serial" or a custom field key; Label is the English label (the reading's view relabels per reader).</summary>
public sealed record ProposalRow(string Field, string Label, string? Current, string? Proposed, string? Display, string? AsPrinted,
    RowState State, bool Ticked, bool Converted, bool OutOfRange, Guid? MatchedId, bool IsNewListEntry);

public sealed record Proposal(IReadOnlyList<ProposalRow> Rows, string AlsoOnPlate);

/// <summary>The asset's current values the proposal is compared with.</summary>
public sealed record AssetSnapshot(Guid? BrandId, Guid? ModelId, string? Manufacturer, string? Model, string? Serial,
    IReadOnlyDictionary<string, string?> Custom, string? NameplateText);

/// <summary>The organization's active brands, and each brand's models.</summary>
public sealed record BrandCatalog(IReadOnlyList<(Guid Id, string Name)> Brands, IReadOnlyDictionary<Guid, IReadOnlyList<(Guid Id, string Name)>> Models);

/// <summary>
/// Turns a plate transcript and the asset's current values into review rows (0.32.0). Pure; no database.
/// Nothing here saves anything: a row is ticked only when its field is empty and the value was read clearly
/// (spec section 3). Everything else is shown unticked, and the person ticks what they accept.
/// </summary>
public static class NameplateProposal
{
    private static readonly HashSet<string> LegalEndings = new(StringComparer.Ordinal)
    {
        "gmbh", "ag", "ltd", "limited", "sa", "spa", "srl", "inc", "co", "corp", "corporation", "company", "llc", "bv", "nv", "plc", "kg",
    };

    // "Δ400/Y690": a delta or star mark in front of a number, at the start or after a slash or space.
    private static readonly Regex ConnectionMark = new(@"(?<=^|[/\s])(?:YY|yy|[ΔΔ∆△▲YyDd])(?=-?\d)", RegexOptions.CultureInvariant);

    public static Proposal Build(PlateTranscript t, AssetSnapshot a, IReadOnlyList<CustomFieldDefinition> fields, BrandCatalog brands, int mainsHz)
    {
        var rows = new List<ProposalRow>();
        var wording = new List<string>();   // lines for "Also on the plate" that this function writes

        if (!t.PlateFound)
        {
            rows.Add(Absent("brand", "Brand", BrandCurrent(a)));
            rows.Add(Absent("model", "Model", a.Model));
            rows.Add(Absent("serial", "Serial number", a.Serial));
            foreach (var f in fields) rows.Add(Absent(f.Key, f.Label, CurrentOf(a, f.Key)));
            return new Proposal(rows, a.NameplateText ?? "");
        }

        // Two or more frequency columns anywhere on the plate: only the mains column (or untagged values) may be read.
        var twoColumns = t.Fields.Values.SelectMany(v => v).Where(v => !string.IsNullOrWhiteSpace(v.Text) && v.FrequencyHz is not null)
            .Select(v => v.FrequencyHz).Distinct().Count() >= 2;

        var (brandRow, brandId, brandIsNew) = BrandRow(t.Brand, a, brands);
        rows.Add(brandRow);
        rows.Add(ModelRow(t.Model, a, brands, brandId, brandIsNew, brandRow));
        rows.Add(SerialRow(t.Serial, a));
        foreach (var f in fields) rows.Add(FieldRow(f, t, a, mainsHz, twoColumns, wording));

        return new Proposal(rows, AlsoOnPlate(a.NameplateText, t.Other.Concat(wording)));
    }

    /// <summary>
    /// Lower case, with punctuation, spaces and legal endings (GmbH, Ltd, S.A., Co. ...) removed, for matching makers and models.
    /// Endings go only as whole words, so "Coventry" keeps its "co". A name made only of endings is kept.
    /// </summary>
    public static string NormalizeMaker(string name)
    {
        var words = (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant())
            .Where(w => w.Length > 0)
            .ToList();
        var kept = words.Where(w => !LegalEndings.Contains(w)).ToList();
        return string.Concat(kept.Count > 0 ? kept : words);
    }

    // ---- brand, model, serial ------------------------------------------------------------------------------

    private static string? BrandCurrent(AssetSnapshot a) => a.Manufacturer;

    private static (ProposalRow Row, Guid? MatchedId, bool IsNew) BrandRow(PlateValue? plate, AssetSnapshot a, BrandCatalog brands)
    {
        if (!HasText(plate)) return (Absent("brand", "Brand", BrandCurrent(a)), null, false);
        var text = plate!.Text.Trim();
        var key = NormalizeMaker(text);
        var hit = brands.Brands.Where(b => NormalizeMaker(b.Name) == key).Select(b => ((Guid, string)?)b).FirstOrDefault();
        var matched = hit?.Item1;
        var proposed = hit?.Item2 ?? text;

        var same = matched is not null
            ? a.BrandId == matched || (a.BrandId is null && NormalizeMaker(a.Manufacturer ?? "") == key)
            : a.BrandId is null && NormalizeMaker(a.Manufacturer ?? "") == key;
        var empty = a.BrandId is null && string.IsNullOrWhiteSpace(a.Manufacturer);

        var row = Decide("brand", "Brand", a.Manufacturer, proposed, proposed, null, plate.Clear, empty, same, false, false, matched, matched is null);
        return (row, matched, matched is null);
    }

    /// <summary>
    /// The model is ticked only when its brand will be in place after saving: the brand row is Same, or it is New and ticked, or it is not on
    /// the plate and the model was matched under the asset's own brand. Otherwise it is at most Check. Unticking the brand must untick the
    /// model (the review screen and the save rely on this).
    /// </summary>
    private static ProposalRow ModelRow(PlateValue? plate, AssetSnapshot a, BrandCatalog brands, Guid? plateBrandId, bool plateBrandIsNew, ProposalRow brandRow)
    {
        if (!HasText(plate)) return Absent("model", "Model", a.Model);
        var text = plate!.Text.Trim();
        var key = NormalizeMaker(text);

        // Models are matched only inside the brand: the plate's brand, or the asset's own when the plate shows none.
        var brandId = plateBrandIsNew ? null : plateBrandId;
        var plateShowsBrand = plateBrandId is not null || plateBrandIsNew;
        if (!plateShowsBrand) brandId = a.BrandId;

        (Guid, string)? hit = null;
        if (brandId is { } id && brands.Models.TryGetValue(id, out var models))
            hit = models.Where(m => NormalizeMaker(m.Name) == key).Select(m => ((Guid, string)?)m).FirstOrDefault();
        var matched = hit?.Item1;
        var proposed = hit?.Item2 ?? text;

        var same = matched is not null
            ? a.ModelId == matched || (a.ModelId is null && NormalizeMaker(a.Model ?? "") == key)
            : a.ModelId is null && NormalizeMaker(a.Model ?? "") == key;
        var empty = a.ModelId is null && string.IsNullOrWhiteSpace(a.Model);

        var brandInPlace = brandRow.State == RowState.Same
            || (brandRow.State == RowState.New && brandRow.Ticked)
            || (brandRow.State == RowState.NotOnPlate && matched is not null && brandId is not null && brandId == a.BrandId);
        return Decide("model", "Model", a.Model, proposed, proposed, null, plate.Clear && brandInPlace, empty, same, false, false, matched, matched is null);
    }

    private static ProposalRow SerialRow(PlateValue? plate, AssetSnapshot a)
    {
        if (!HasText(plate)) return Absent("serial", "Serial number", a.Serial);
        var text = plate!.Text.Trim();
        return Decide("serial", "Serial number", a.Serial, text, text, null, plate.Clear,
            string.IsNullOrWhiteSpace(a.Serial), SameText(a.Serial, text), false, false, null, false);
    }

    // ---- specification fields ------------------------------------------------------------------------------

    private static ProposalRow FieldRow(CustomFieldDefinition f, PlateTranscript t, AssetSnapshot a, int mainsHz, bool twoColumns, List<string> wording)
    {
        var current = CurrentOf(a, f.Key);
        if (!t.Fields.TryGetValue(f.Key, out var values) || values is not { Count: > 0 } || values.All(v => string.IsNullOrWhiteSpace(v.Text)))
            return Absent(f.Key, f.Label, current);

        var taken = PickColumn(f, values, mainsHz, twoColumns, wording);
        if (taken is null) return Absent(f.Key, f.Label, current);

        return f.DataType switch
        {
            CustomFieldType.Number => NumberRow(f, taken, current, wording),
            CustomFieldType.Select => SelectRow(f, taken, current, wording),
            // The asset only accepts yyyy-MM-dd and true/false, so plate wording is never written into these.
            CustomFieldType.Date or CustomFieldType.Boolean => NotFilled(f, taken, current, wording),
            _ => TextRow(f, taken, current),
        };
    }

    private static ProposalRow NotFilled(CustomFieldDefinition f, PlateValue plate, string? current, List<string> wording)
    {
        wording.Add($"{f.Label}: {AsPrinted(plate)}");
        return Absent(f.Key, f.Label, current, AsPrinted(plate));
    }

    /// <summary>
    /// One value per field, or none. On a plate with two or more frequency columns only the mains column (and untagged values) may be read;
    /// a value from another column goes to Also as "60 Hz: Current 26 A". When more than one candidate is left the field is not filled and
    /// every candidate goes to Also: a single-column plate is read as it is, but never by guessing between values.
    /// </summary>
    private static PlateValue? PickColumn(CustomFieldDefinition f, IReadOnlyList<PlateValue> values, int mainsHz, bool twoColumns, List<string> wording)
    {
        var usable = values.Where(v => !string.IsNullOrWhiteSpace(v.Text)).ToList();
        var candidates = twoColumns ? usable.Where(v => v.FrequencyHz is null || v.FrequencyHz == mainsHz).ToList() : usable;
        var taken = candidates.Count == 1 ? candidates[0] : null;
        foreach (var v in usable.Where(v => !ReferenceEquals(v, taken)))
            wording.Add(v.FrequencyHz is { } hz ? $"{hz} Hz: {f.Label} {AsPrinted(v)}" : $"{f.Label}: {AsPrinted(v)}");
        return taken;
    }

    private static ProposalRow NumberRow(CustomFieldDefinition f, PlateValue plate, string? current, List<string> wording)
    {
        var printed = AsPrinted(plate);
        var rating = ToFieldUnit(plate, f.Unit, out var converted, out var unitAssumed);
        if (rating is null)
        {
            wording.Add($"{f.Label}: {printed}");
            return Absent(f.Key, f.Label, current, printed);
        }
        if (converted) wording.Add($"{f.Label}: {printed}");

        var proposed = rating.ToStored();
        var empty = string.IsNullOrWhiteSpace(current);
        var same = !empty && Rating.TryParse(current, out var cur) && cur.ToStored() == proposed;
        // Clear speaks to the digits, not the unit: a value printed with no unit is proposed but never ticked.
        return Decide(f.Key, f.Label, current, proposed, rating.ToDisplay(f.Unit), printed, plate.Clear && !unitAssumed, empty, same,
            converted, rating.OutsideOf(f.Min, f.Max), null, false);
    }

    /// <summary>
    /// The plate's rating in the field's unit; null when the text isn't a number, the unit is unknown or of another quantity,
    /// or a value can't be converted. A plate unit left blank is taken to be the field's unit, and flagged so the row is never ticked.
    /// </summary>
    private static Rating? ToFieldUnit(PlateValue plate, string? fieldUnit, out bool converted, out bool unitAssumed)
    {
        converted = false;
        unitAssumed = false;
        var text = plate.Text.Trim();
        if (!Rating.TryParse(text, out var rating) && !Rating.TryParse(ConnectionMark.Replace(text, ""), out rating)) return null;

        var printedUnit = string.IsNullOrWhiteSpace(plate.Unit) ? null : plate.Unit.Trim();
        if (string.IsNullOrWhiteSpace(fieldUnit)) return printedUnit is null ? rating : null;   // a bare field takes a bare number
        if (printedUnit is null) { unitAssumed = true; return rating; }

        var from = Units.Normalize(printedUnit);
        var to = Units.Normalize(fieldUnit) ?? fieldUnit.Trim();
        if (from is null) return null;
        if (from == to) return rating;

        var ok = true;
        var result = rating.Map(v =>
        {
            if (!ok || !Units.TryConvert(v, from, to, out var c)) { ok = false; return v; }
            return c;
        });
        if (!ok) return null;
        converted = true;
        return result;
    }

    private static ProposalRow SelectRow(CustomFieldDefinition f, PlateValue plate, string? current, List<string> wording)
    {
        var text = plate.Text.Trim();
        var option = f.Options.FirstOrDefault(o => SameText(o, text));
        if (option is null)
        {
            wording.Add($"{f.Label}: {AsPrinted(plate)}");
            return Absent(f.Key, f.Label, current, AsPrinted(plate));
        }
        return Decide(f.Key, f.Label, current, option, option, null, plate.Clear, string.IsNullOrWhiteSpace(current), SameText(current, option), false, false, null, false);
    }

    private static ProposalRow TextRow(CustomFieldDefinition f, PlateValue plate, string? current)
    {
        var text = plate.Text.Trim();
        return Decide(f.Key, f.Label, current, text, text, null, plate.Clear, string.IsNullOrWhiteSpace(current), SameText(current, text), false, false, null, false);
    }

    // ---- the tick table ------------------------------------------------------------------------------------

    /// <summary>Spec section 3: empty + clear = New (ticked); empty + unsure = Check; same = Same; different = Differs. Only New is ticked.</summary>
    private static ProposalRow Decide(string field, string label, string? current, string proposed, string? display, string? asPrinted, bool clear,
        bool currentEmpty, bool same, bool converted, bool outOfRange, Guid? matchedId, bool isNewListEntry)
    {
        var state = same ? RowState.Same : currentEmpty ? (clear ? RowState.New : RowState.Check) : RowState.Differs;
        return new ProposalRow(field, label, current, proposed, display, asPrinted, state, state == RowState.New, converted, outOfRange, matchedId, isNewListEntry);
    }

    private static ProposalRow Absent(string field, string label, string? current, string? asPrinted = null) =>
        new(field, label, current, null, null, asPrinted, RowState.NotOnPlate, false, false, false, null, false);

    // ---- also on the plate ---------------------------------------------------------------------------------

    /// <summary>The current text exactly as it is, then each new line (trimmed, not already there, ignoring case) on a line of its own.</summary>
    private static string AlsoOnPlate(string? current, IEnumerable<string> candidates)
    {
        current ??= "";
        var seen = new HashSet<string>(current.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0), StringComparer.OrdinalIgnoreCase);
        var added = new List<string>();
        foreach (var line in candidates.Select(l => (l ?? "").Trim()))
            if (line.Length > 0 && seen.Add(line)) added.Add(line);
        if (added.Count == 0) return current;
        var text = string.Join('\n', added);
        return current.Length == 0 ? text : current.EndsWith('\n') ? current + text : current + "\n" + text;
    }

    // ---- small helpers -------------------------------------------------------------------------------------

    private static bool HasText(PlateValue? v) => v is not null && !string.IsNullOrWhiteSpace(v.Text);

    private static string? CurrentOf(AssetSnapshot a, string key) => a.Custom.TryGetValue(key, out var v) ? v : null;

    private static string AsPrinted(PlateValue v) => string.IsNullOrWhiteSpace(v.Unit) ? v.Text.Trim() : $"{v.Text.Trim()} {v.Unit.Trim()}";

    private static bool SameText(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
}
