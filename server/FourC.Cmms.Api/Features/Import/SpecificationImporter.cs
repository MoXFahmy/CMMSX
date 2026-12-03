using System.Globalization;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Import;

/// <summary>
/// The Specifications sheet (0.32.0, spec section 8): one row per asset, matched by asset number, with its brand, model, serial number,
/// "Also on the plate" and a column for each specification field of its category. It updates assets and never creates one.
/// <list type="bullet">
/// <item>A number cell is a rating (a number, a pair "400/690" or a range "380-415") in the header's unit, or a rating followed by a known unit
/// ("20 hp"), which is converted. A list cell must be one of the options (any case; the option's own spelling is kept).</item>
/// <item>An empty cell leaves the value as it is; a single "-" clears it.</item>
/// <item>A value outside the field's usual range is saved and reported as a note (ruling R26: a row result has no warnings).</item>
/// <item>Brand and model take the asset sheet's path (ruling R27): changed names unlink the list entries, and the reconcile at the end of the
/// run links them again.</item>
/// </list>
/// </summary>
internal sealed class SpecificationImporter(IReadOnlyList<CustomFieldDefinition> fields) : RecordImporter<Asset>
{
    private const string Prefix = "spec:";
    private static readonly string[] TextColumns = ["brand", "model", "serialNumber", "alsoOnPlate"];
    private static readonly string[] Dates = ["yyyy-MM-dd", "yyyy-M-d"];

    public override string Sheet => "Specifications";
    public override IReadOnlyList<string> KeyColumns => ["assetNumber"];
    protected override string Shown(ImportRow row) => row.Get<string>("assetNumber") ?? "";

    /// <summary>Out-of-range notes of a row, kept until the row is known to have been saved.</summary>
    private readonly Dictionary<ImportRow, List<string>> _warnings = [];

    // ---- the sheet's columns ----

    /// <summary>"Power (kW)", or "Frame size" when the field has no unit; the Arabic heading uses the Arabic label when there is one.</summary>
    public static ColumnDef Column(CustomFieldDefinition f) =>
        new(Prefix + f.Key, Heading(f.Label, f.Unit), Heading(f.LabelAr.Clean() ?? f.Label, f.Unit), ValueKind.Text);

    private static string Heading(string label, string? unit) => unit.Clean() is { } u ? $"{label} ({u})" : label;

    /// <summary>The field's name in the request's language, for the messages.</summary>
    private static string Label(CustomFieldDefinition f) => Translator.CurrentLanguage == "ar" && f.LabelAr.Clean() is { } ar ? ar : f.Label;

    private static bool Applies(CustomFieldDefinition f, Asset a) => f.CategoryIds.Count == 0 || (a.CategoryId is { } c && f.CategoryIds.Contains(c));

    // ---- the assets as the sheet sees them (also what the download holds) ----

    protected override Dictionary<string, object?> Values(ImportContext c, Asset a) => Row(fields, a);

    internal static Dictionary<string, object?> Row(IReadOnlyList<CustomFieldDefinition> specFields, Asset a)
    {
        var v = new Dictionary<string, object?>
        {
            ["assetNumber"] = a.AssetNumber, ["assetName"] = a.Name, ["brand"] = a.Manufacturer, ["model"] = a.Model, ["serialNumber"] = a.SerialNumber,
            ["alsoOnPlate"] = a.NameplateText,
        };
        // A value of a field that doesn't apply to the asset's category stays on the asset but isn't part of the sheet.
        foreach (var f in specFields) v[Prefix + f.Key] = Applies(f, a) ? Stored(f, a.CustomFields.GetValueOrDefault(f.Key)) : null;
        return v;
    }

    /// <summary>A stored value in the one form the sheet compares by: a rating in its canonical text.</summary>
    private static string? Stored(CustomFieldDefinition f, string? text) =>
        text.Clean() is not { } t ? null : f.DataType == CustomFieldType.Number && Rating.TryParse(t, out var r) ? r.ToStored() : t;

    /// <summary>One download row in the sheet's column order: a single number as a number, Yes/No in the request's language, the rest as text.</summary>
    internal static object?[] Cells(SheetDef def, IReadOnlyList<CustomFieldDefinition> specFields, Asset a)
    {
        var values = Row(specFields, a);
        return def.Columns.Select(col => values.GetValueOrDefault(col.Key) is string text ? Cell(specFields.FirstOrDefault(f => Prefix + f.Key == col.Key), text) : null).ToArray();
    }

    private static object Cell(CustomFieldDefinition? f, string text) => f?.DataType switch
    {
        CustomFieldType.Number when Rating.TryParse(text, out var r) && r.Shape == RatingShape.Single => r.Values[0],
        CustomFieldType.Boolean when text is "true" or "false" => YesNo(text == "true"),
        _ => text,
    };

    private static string YesNo(bool b) => Translator.T(b ? "Yes" : "No");

    // ---- reading the sheet ----

    public override async Task LoadAsync(ImportContext c, IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var numbers = Codes(rows, "assetNumber");
        Keep(await ByKey(c.Db.Assets.Where(a => numbers.Contains(a.AssetNumber)), a => a.AssetNumber, ct));
        if (c.Db.CurrentSiteIds is not null) Hide(await c.Db.Assets.AllSites().Where(a => numbers.Contains(a.AssetNumber)).Select(a => a.AssetNumber).ToListAsync(ct));
    }

    /// <summary>Puts the row's cells in the form the asset stores (a bad one is a problem of the row, and nothing of the row is saved), then compares as usual.</summary>
    public override async Task<RowResult> ImportAsync(ImportContext c, ImportRow row, CancellationToken ct)
    {
        row.Set("assetName", null);   // a reference to read by, never imported
        foreach (var k in TextColumns.Where(k => row.Get<string>(k)?.Trim() == "-")) row.Set(k, "");

        var key = KeyOf(row);
        if (Existing.TryGetValue(key, out var asset))
            foreach (var f in fields.Where(f => row.Has(Prefix + f.Key))) Normalise(row, asset, f);
        if (row.HasProblems) return ImportRun.Problem(row, key);

        var result = await base.ImportAsync(c, row, ct);
        if (result.Outcome == RowOutcome.Changed && _warnings.Remove(row, out var warnings)) foreach (var w in warnings) c.Note(w);
        return result;
    }

    private void Normalise(ImportRow row, Asset asset, CustomFieldDefinition f)
    {
        var column = Prefix + f.Key;
        var label = Label(f);
        var text = row.Get<string>(column)!.Trim();
        if (!Applies(f, asset)) { row.Problem(Translator.T($"{label} doesn't apply to this asset's category.")); return; }
        if (text == "-") { row.Set(column, ""); return; }

        switch (f.DataType)
        {
            case CustomFieldType.Number:
                if (ReadRating(row, f, label, text) is not { } rating) return;
                var stored = rating.ToStored();
                row.Set(column, stored);
                // A value outside the usual range is saved, and noted once it really changes.
                if (rating.OutsideOf(f.Min, f.Max) && stored != Stored(f, asset.CustomFields.GetValueOrDefault(f.Key)))
                    Warn(row, asset, f, label, rating.ToDisplay(f.Unit));
                return;
            case CustomFieldType.Select:
                if (f.Options.FirstOrDefault(o => string.Equals(o, text, StringComparison.OrdinalIgnoreCase)) is { } option) row.Set(column, option);
                else row.Problem(Translator.T($"{label} must be one of: {string.Join(", ", f.Options)}."));
                return;
            case CustomFieldType.Boolean:
                var low = text.ToLowerInvariant();
                if (low is "yes" or "true" or "1" or "y" or "نعم") row.Set(column, "true");
                else if (low is "no" or "false" or "0" or "n" or "لا") row.Set(column, "false");
                else row.Problem(Translator.T($"{label} must be Yes or No."));
                return;
            case CustomFieldType.Date:
                if (DateOnly.TryParseExact(text, Dates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) row.Set(column, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                else row.Problem(Translator.T($"{label} must be a date (yyyy-mm-dd)."));
                return;
            default:
                row.Set(column, text);
                return;
        }
    }

    /// <summary>
    /// A rating in the field's unit: the cell as it is, or a rating followed by a unit that is known and converts to the field's unit (every
    /// value is converted). Anything else is a problem of the row (null).
    /// </summary>
    private static Rating? ReadRating(ImportRow row, CustomFieldDefinition f, string label, string text)
    {
        if (Rating.TryParse(text, out var plain)) return plain;
        // The longest start that reads as a rating, and what follows it as the unit ("1450 1/min": 1450, then 1/min).
        for (var i = text.Length - 1; i > 0; i--)
        {
            var head = text[..i].TrimEnd();
            var unit = text[i..].Trim();
            // A unit starts with a letter, a digit ("1/min"), ° or %: "12,5" is a badly written number, not 12 and a unit ",5".
            // A digit starts a unit only after a space, never in the middle of a number.
            if (head.Length == 0 || unit.Length == 0 || !(char.IsLetterOrDigit(unit[0]) || unit[0] is '°' or '%') || char.IsDigit(unit[0]) && !char.IsWhiteSpace(text[i - 1])
                || !Rating.TryParse(head, out var rating)) continue;

            var own = f.Unit.Clean();
            if (own is null) { row.Problem(Translator.T($"{label} has no unit; enter the number alone.")); return null; }
            if (string.Equals(unit, own, StringComparison.OrdinalIgnoreCase)) return rating;
            if (Units.Normalize(unit) is null) { row.Problem(Translator.T($"{label}: the unit {unit} is not known.")); return null; }

            var failed = false;
            var converted = rating.Map(v =>
            {
                if (Units.TryConvert(v, unit, own, out var result)) return result;
                failed = true;
                return 0m;
            });
            if (failed) { row.Problem(Translator.T($"{label}: {unit} can't be converted to {own}.")); return null; }
            return converted;
        }
        row.Problem(Translator.T($"{label} must be a number, a pair (400/690) or a range (380-415), with a unit if you like."));
        return null;
    }

    private void Warn(ImportRow row, Asset asset, CustomFieldDefinition f, string label, string shown)
    {
        var number = asset.AssetNumber;
        var note = (f.Min, f.Max) switch
        {
            ({ } min, { } max) => Translator.T($"{number}: {label} is {shown}, outside the usual range {Plain(min)} to {Plain(max)}."),
            ({ } min, null) => Translator.T($"{number}: {label} is {shown}, below the usual minimum {Plain(min)}."),
            (null, { } max) => Translator.T($"{number}: {label} is {shown}, above the usual maximum {Plain(max)}."),
            _ => null,
        };
        if (note is null) return;
        if (!_warnings.TryGetValue(row, out var list)) _warnings[row] = list = [];
        list.Add(note);
    }

    private static string Plain(decimal v) => ImportValues.Plain(v);

    // ---- saving ----

    protected override async Task<Asset?> SaveAsync(ImportContext c, ImportRow row, Asset? existing, Dictionary<string, object?> v, CancellationToken ct)
    {
        // The sheet never creates an asset.
        if (existing is null) { row.Problem(Translator.T($"Asset {S(v, "assetNumber")} not found.")); return null; }

        var brand = S(v, "brand"); var model = S(v, "model"); var serial = S(v, "serialNumber"); var plate = S(v, "alsoOnPlate");
        var rules = new Validator().MaxLength("brand", brand, "Brand", 200).MaxLength("model", model, "Model", 200).MaxLength("serialNumber", serial, "Serial number", 200)
            .MaxLength("alsoOnPlate", plate, "Also on the plate", 4000);
        if (row.Has("serialNumber") && existing.PartId is { } unitPart)
        {
            // A unit (0.24.0) keeps a serial number of its own within its part, as on the asset sheet.
            if (serial is null) rules.Add("serialNumber", "A unit needs a serial number.");
            else if (await c.Db.Assets.AllSites().AnyAsync(a => a.PartId == unitPart && a.Id != existing.Id && a.SerialNumber == serial, ct))
                rules.Add("serialNumber", $"Serial number {serial} is already used by a unit of this part.");
        }

        // The specification values by the rules of the asset form (a rating for a number, an option for a list, required fields).
        var chosen = fields.Where(f => row.Has(Prefix + f.Key)).ToList();
        var typed = chosen.ToDictionary(f => f.Key, f => S(v, Prefix + f.Key));
        var kept = AssetEndpoints.CustomFieldValues(rules, chosen, existing.CategoryId, typed, "");
        if (!Accept(row, rules)) return null;

        if (row.Has("brand") || row.Has("model"))
        {
            AssetEndpoints.UnlinkChangedMaker(existing, brand, model);
            existing.Manufacturer = brand;
            existing.Model = model;
        }
        if (row.Has("serialNumber")) existing.SerialNumber = serial;
        if (row.Has("alsoOnPlate")) existing.NameplateText = plate;
        if (chosen.Count > 0)
        {
            var map = new Dictionary<string, string?>(existing.CustomFields);
            foreach (var f in chosen)
                if (kept.TryGetValue(f.Key, out var value)) map[f.Key] = value; else map.Remove(f.Key);
            existing.CustomFields = map;
        }
        return null;
    }
}
