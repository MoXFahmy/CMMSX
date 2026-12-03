using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Specifications;

/// <summary>One ticked value: the field ("brand", "model", "serial" or a specification field's key), its text, and the list entry it was matched to (brand and model only).</summary>
public sealed record SaveValue(string Field, string? Value, Guid? MatchedId);

/// <summary>What the person ticked on a ready reading. <c>AlsoOnPlate</c> null leaves the asset's text as it is, "" clears it.</summary>
public sealed record NameplateSaveInput(List<SaveValue> Values, string? AlsoOnPlate);

/// <summary>
/// Saving a checked nameplate reading (0.32.0, spec section 3 step 4): only the ticked values reach the asset, the reading's photos become the
/// asset's nameplate photos and the reading closes, in one save so the activity log has one change. Nothing outside the brand, model, serial number,
/// the specification fields of the asset's current category and "Also on the plate" is written here, whatever the person may edit otherwise.
/// </summary>
public static class NameplateSave
{
    public const string NotReady = "This reading isn't ready to save.";
    private const string NotAField = "This field can't be saved from a nameplate reading.";
    private const string Twice = "Each field can be sent only once.";
    private const string TextChanged = "The text changed since the reading. Open the asset to see it.";
    private const string ChangedMeanwhile = "This record was changed by someone else. Reload it and try again.";

    public static async Task<IResult> SaveAsync(CmmsDbContext db, ITenantContext ctx, Guid readingId, NameplateSaveInput input, IReadOnlySet<string> perms, CancellationToken ct)
    {
        if (!NameplateAccess.CanRecord(perms)) return Results.Forbid();
        var reading = await db.NameplateReadings.FirstOrDefaultAsync(r => r.Id == readingId, ct);
        if (reading is null || !await NameplateEndpoints.AssetVisibleAsync(db, reading.AssetId, ct)) return Results.NotFound();
        if (reading.Status is NameplateStatus.Saved or NameplateStatus.Discarded) return Refuse(NameplateEndpoints.AlreadyClosed);
        if (reading.Status != NameplateStatus.Ready) return Refuse(NotReady);
        var asset = await db.Assets.FirstOrDefaultAsync(a => a.Id == reading.AssetId, ct);
        if (asset is null) return Results.NotFound();

        // Which fields may be saved: the asset's own three, and the specification fields of its category as it is now.
        var defs = (await db.CustomFields.AsNoTracking().Where(c => c.EntityType == "Asset" && c.IsSpecification).ToListAsync(ct))
            .Where(d => d.CategoryIds.Count == 0 || (asset.CategoryId is { } cat && d.CategoryIds.Contains(cat))).ToList();
        var specs = defs.ToDictionary(d => d.Key, StringComparer.Ordinal);
        var v = new Validator();
        var sent = new Dictionary<string, SaveValue>(StringComparer.Ordinal);
        foreach (var s in input.Values ?? [])
        {
            var field = s.Field ?? "";
            var key = $"values.{field}";
            if (field is not ("brand" or "model" or "serial") && !specs.ContainsKey(field)) v.Add(key, NotAField);
            else if (!sent.TryAdd(field, s)) v.Add(key, Twice);
        }
        v.MaxLength("alsoOnPlate", input.AlsoOnPlate, "Also on the plate", 4000);
        RefuseStale(v, asset, NameplateProposalJson.Deserialize(reading.ProposalJson), sent, input.AlsoOnPlate);

        // Specification values, by the rules of the asset form (a rating for a number, one of the options for a select); a blank one clears.
        var custom = sent.Where(p => specs.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => (string?)p.Value.Value, StringComparer.Ordinal);
        foreach (var d in defs.Where(d => d.DataType == CustomFieldType.Select && custom.ContainsKey(d.Key)))
            if (custom[d.Key].Clean() is { } typed && d.Options.FirstOrDefault(o => string.Equals(o, typed, StringComparison.OrdinalIgnoreCase)) is { } option) custom[d.Key] = option;
        var kept = AssetEndpoints.CustomFieldValues(v, defs.Where(d => custom.ContainsKey(d.Key)).ToList(), asset.CategoryId, custom, "values.");

        string? serial = null;
        if (sent.TryGetValue("serial", out var serialIn))
        {
            serial = serialIn.Value.Clean();
            v.MaxLength("values.serial", serial, "Serial number", 200);
            // A unit keeps a serial number of its own within its part (ruling R17), as the asset form requires.
            if (asset.PartId is { } unitPart)
            {
                if (serial is null) v.Add("values.serial", "A unit needs a serial number.");
                else if (await db.Assets.AllSites().AnyAsync(a => a.PartId == unitPart && a.Id != asset.Id && a.SerialNumber == serial, ct))
                    v.Add("values.serial", $"Serial number {serial} is already used by a unit of this part.");
            }
        }

        var maker = await ResolveAsync(db, v, asset, sent.GetValueOrDefault("brand"), sent.GetValueOrDefault("model"), ct);
        if (!v.IsValid) return v.Problem();

        // All good: write.
        if (maker is not null)
        {
            if (maker.Brand.IsNew) db.Brands.Add(new Brand { Id = maker.Brand.Id, Name = maker.Brand.Name });
            if (maker.Model is { IsNew: true } m) db.BrandModels.Add(new BrandModel { Id = m.Id, BrandId = maker.Brand.Id, Name = m.Name });
            await BrandEndpoints.SetAsync(db, asset, maker.Brand.Id, maker.ModelId, ct);
        }
        if (serialIn is not null) asset.SerialNumber = serial;
        if (custom.Count > 0)
        {
            var fields = new Dictionary<string, string?>(asset.CustomFields);
            foreach (var key in custom.Keys)
                if (kept.TryGetValue(key, out var value)) fields[key] = value; else fields.Remove(key);
            asset.CustomFields = fields;
        }
        if (input.AlsoOnPlate is not null) asset.NameplateText = input.AlsoOnPlate.Clean();
        foreach (var photo in await db.Attachments.Where(a => a.NameplateReadingId == readingId).ToListAsync(ct)) photo.IsNameplate = true;
        reading.Status = NameplateStatus.Saved;
        reading.ClosedById = ctx.UserId;
        reading.ClosedAt = DateTimeOffset.UtcNow;

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e)
        {
            // Nothing was saved (one save). Someone saved or discarded the reading first (its version moved on), or the asset changed in between.
            db.ChangeTracker.Clear();
            var now = await db.NameplateReadings.AsNoTracking().Where(r => r.Id == readingId).Select(r => (NameplateStatus?)r.Status).FirstOrDefaultAsync(ct);
            if (now is NameplateStatus.Saved or NameplateStatus.Discarded) return Refuse(NameplateEndpoints.AlreadyClosed);
            if (e is DbUpdateConcurrencyException) return Refuse(ChangedMeanwhile);
            throw;
        }
        return Results.Ok(new { reading.Id, reading.AssetId, Status = reading.Status.ToString() });
    }

    /// <summary>
    /// Ruling R32: a reading can wait for days, so the asset may have changed since. A sent value whose row of the stored proposal shows another
    /// "current" than the asset has now is refused (nothing to compare for a field with no row), and so is "Also on the plate" when the asset's text
    /// has a line that is in neither the sent text nor the proposal's (the save would drop a line nobody saw). No proposal stored: nothing to compare.
    /// </summary>
    private static void RefuseStale(Validator v, Asset asset, Proposal? proposal, IReadOnlyDictionary<string, SaveValue> sent, string? alsoOnPlate)
    {
        if (proposal is null) return;
        foreach (var row in proposal.Rows)
        {
            if (!sent.ContainsKey(row.Field)) continue;
            var live = row.Field switch
            {
                "brand" => asset.Manufacturer,
                "model" => asset.Model,
                "serial" => asset.SerialNumber,
                _ => asset.CustomFields.GetValueOrDefault(row.Field),
            };
            if (!string.Equals((live ?? "").Trim(), (row.Current ?? "").Trim(), StringComparison.Ordinal))
                v.Add($"values.{row.Field}", $"Changed since the reading: now {(string.IsNullOrWhiteSpace(live) ? "-" : live.Trim())}.");
        }
        if (alsoOnPlate is null) return;
        var known = Lines(alsoOnPlate).Concat(Lines(proposal.AlsoOnPlate)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Lines(asset.NameplateText).Any(l => !known.Contains(l))) v.Add("alsoOnPlate", TextChanged);
    }

    private static IEnumerable<string> Lines(string? text) => (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    private static IResult Refuse(string english) => NameplateEndpoints.Refuse(StatusCodes.Status409Conflict, Translator.T(english));

    /// <summary>A list entry to link: one that exists, or a new one (its id already chosen) to add when the save goes through.</summary>
    private sealed record Pick(Guid Id, string Name, bool IsNew);

    private sealed record Maker(Pick Brand, Pick? Model, Guid? ModelId);

    /// <summary>
    /// The brand and model to link (ruling R16), or null when neither was sent or something is wrong (added to <paramref name="v"/>). A name is
    /// found by its normalised form among the organization's brands (a model among that brand's models) or becomes a new entry; a model alone goes
    /// under the asset's brand, else under the brand of its maker text. Nothing is added to the context here.
    /// </summary>
    private static async Task<Maker?> ResolveAsync(CmmsDbContext db, Validator v, Asset asset, SaveValue? brandIn, SaveValue? modelIn, CancellationToken ct)
    {
        if (brandIn is null && modelIn is null) return null;
        var brandName = brandIn is { MatchedId: null } ? NameOf(v, "values.brand", brandIn.Value, "Brand") : null;
        var modelName = modelIn is { MatchedId: null } ? NameOf(v, "values.model", modelIn.Value, "Model") : null;
        var brands = await db.Brands.AsNoTracking().OrderByDescending(b => b.IsActive).ThenBy(b => b.Name).Select(b => new Pick(b.Id, b.Name, false)).ToListAsync(ct);

        Pick? brand = null;
        if (brandIn is { MatchedId: { } bid })
        {
            brand = brands.FirstOrDefault(b => b.Id == bid);
            if (brand is null) v.Add("values.brand", "Choose a brand from the list.");
        }
        else if (brandIn is not null) brand = brandName is null ? null : ByName(brands, brandName);
        else if (asset.BrandId is { } own && brands.FirstOrDefault(b => b.Id == own) is { } linked) brand = linked;
        else if (asset.Manufacturer.Clean() is { } text) brand = ByName(brands, text);
        else v.Add("values.model", "Choose a brand for this model.");

        Pick? model = null;
        if (modelIn is not null && brand is not null)
        {
            var known = brand.IsNew ? new List<Pick>() : await db.BrandModels.AsNoTracking().Where(m => m.BrandId == brand.Id)
                .OrderByDescending(m => m.IsActive).ThenBy(m => m.Name).Select(m => new Pick(m.Id, m.Name, false)).ToListAsync(ct);
            if (modelIn.MatchedId is { } mid)
            {
                model = known.FirstOrDefault(m => m.Id == mid);
                if (model is null) v.Add("values.model", "Choose a model of the chosen brand.");
            }
            else if (modelName is not null) model = ByName(known, modelName);
        }

        if (brand is null || (modelIn is not null && model is null)) return null;
        // No model sent: it stays while the brand is the same, and goes when the brand changes (it was the old brand's).
        return new Maker(brand, model, model?.Id ?? (asset.BrandId == brand.Id ? asset.ModelId : null));
    }

    /// <summary>A typed name, trimmed; blank or over 200 characters is a mistake (null).</summary>
    private static string? NameOf(Validator v, string field, string? value, string label)
    {
        var name = value.Clean();
        v.Required(field, name, label, 200);
        return name is { Length: <= 200 } ? name : null;
    }

    /// <summary>The entry with the same normalised name (an active one first, as the list is ordered), else a new one named as typed.</summary>
    private static Pick ByName(IReadOnlyList<Pick> list, string typed)
    {
        var key = NameplateProposal.NormalizeMaker(typed);
        return key.Length > 0 && list.FirstOrDefault(x => NameplateProposal.NormalizeMaker(x.Name) == key) is { } hit
            ? hit
            : new Pick(Guid.CreateVersion7(), ReferenceLists.Tidy(typed), true);
    }
}
