using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Specifications;

public sealed record AttachInput(List<Guid> CategoryIds, List<string> RatingKeys);

/// <summary>0.32.0: the starter specification templates and attaching one to asset categories.</summary>
public static class SpecificationEndpoints
{
    public static void MapSpecificationEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/specifications").WithTags("Specifications");

        // The starters in the reader's language (the same language switch the translator uses everywhere).
        g.MapGet("/starters", () =>
        {
            var arabic = Translator.CurrentLanguage == "ar";
            return SpecStarters.All.Select(s => new
            {
                s.Key,
                Name = arabic ? s.NameAr : s.Name,
                Ratings = s.Ratings.Select(r => new { r.Key, Label = arabic ? r.LabelAr : r.Label, r.Type, r.Unit, r.Options }),
            });
        }).RequireAuthorization();

        g.MapPost("/starters/{key}/attach", async (string key, AttachInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var starter = SpecStarters.Find(key);
            if (starter is null) return Results.NotFound();

            var categoryIds = (input.CategoryIds ?? []).Distinct().ToList();
            var ratingKeys = (input.RatingKeys ?? []).Distinct().ToList();
            var v = new Validator()
                .When(categoryIds.Count == 0, "categoryIds", "Pick at least one category.")
                .When(ratingKeys.Count == 0, "ratingKeys", "Pick at least one rating.")
                .When(ratingKeys.Any(k => starter.Ratings.All(r => r.Key != k)), "ratingKeys", "One of the ratings is not in this template.");
            if (v.IsValid && await db.AssetCategories.CountAsync(c => categoryIds.Contains(c.Id), ct) != categoryIds.Count)
                v.Add("categoryIds", "One of the categories was not found.");
            if (!v.IsValid) return v.Problem();

            var fields = await db.CustomFields.Where(c => c.EntityType == "Asset").ToListAsync(ct);
            var taken = fields.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sortOrder = fields.Count == 0 ? 0 : fields.Max(f => f.SortOrder);
            int created = 0, reused = 0;

            foreach (var rating in starter.Ratings.Where(r => ratingKeys.Contains(r.Key)))
            {
                // A field this rating already made (even for another category) takes the new categories; its label, unit and options stay as an admin left them.
                if (fields.FirstOrDefault(f => f.StarterKey == rating.Key) is { } existing)
                {
                    existing.CategoryIds = existing.CategoryIds.Union(categoryIds).ToList();
                    reused++;
                    continue;
                }

                var fieldKey = $"spec_{rating.Key}";
                for (var n = 2; taken.Contains(fieldKey); n++) fieldKey = $"spec_{rating.Key}_{n}";
                taken.Add(fieldKey);
                var field = new CustomFieldDefinition
                {
                    EntityType = "Asset", Key = fieldKey, Label = rating.Label, LabelAr = rating.LabelAr, DataType = rating.Type,
                    Options = rating.Options?.ToList() ?? [], Unit = rating.Unit, IsSpecification = true, StarterKey = rating.Key,
                    CategoryIds = categoryIds.ToList(), SortOrder = ++sortOrder,
                };
                db.CustomFields.Add(field);
                fields.Add(field);
                created++;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { created, reused });
        }).RequirePermission(Permissions.SettingsManage);
    }
}
