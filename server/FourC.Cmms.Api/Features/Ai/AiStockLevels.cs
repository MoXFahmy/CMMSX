using System.Globalization;
using System.Text;
using System.Text.Json;
using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Ai;

/// <summary>A stock level's AI explanation: the words, and whether they came from the cache.</summary>
public sealed record StockExplanation(string Text, bool Cached);

/// <summary>
/// The AI explanation of one stock level recommendation (0.38.0). AI only explains: the prompt holds this level's numbers and the "why" lines
/// the detail shows, and the answer is stored on the recommendation (until a recalculation changes its numbers). Needs inventory.view.
/// </summary>
public static class AiStockLevels
{
    public const string NoNumbers = "There are no recommended levels to explain for this part yet.";
    public const string Refused = "The AI assistant couldn't explain these levels.";
    public const int MaxText = 2000;

    private const string Instructions = """
        You explain one stock level recommendation from a maintenance spare-parts system to a storekeeper, in plain words.
        Answer only with the requested JSON.
        - text: at most 3 short sentences, in the language asked for, that say why the recommended levels are what they are, using only the numbers and reasons given below.
        - Use only numbers that appear in the data below; never work out or add a new number.
        - Never change or question the recommendation, and never advise anything beyond it.
        - Do not use technical terms such as SKU, EOQ or standard deviation.
        """;

    private static readonly System.Text.Json.Nodes.JsonObject Schema = AiText.Obj(("text", AiText.Str()));
    private sealed record Answer(string? Text);

    public static void Map(RouteGroupBuilder api) =>
        api.MapPost("/stock-optimisation/{stockLevelId:guid}/explain", (Guid stockLevelId, CmmsDbContext db, AiService ai, CancellationToken ct) =>
            AiEndpoints.Guard(() => ExplainAsync(db, ai, stockLevelId, ct))).WithTags("AI assistant").RequirePermission(Permissions.InventoryView);

    private static async Task<IResult> ExplainAsync(CmmsDbContext db, AiService ai, Guid stockLevelId, CancellationToken ct)
    {
        var rec = await db.StockRecommendations.AsNoTracking().FirstOrDefaultAsync(r => r.StockLevelId == stockLevelId, ct);
        var row = rec is null ? null : (await StockOptimisationReadEndpoints.RowsAsync(db, db.StockRecommendations.AsNoTracking().Where(r => r.Id == rec.Id), ct)).FirstOrDefault();
        if (rec is null || row is null) return Results.NotFound();
        if (rec.Kind is StockKind.New or StockKind.NotEnoughHistory) return AiEndpoints.Problem(StatusCodes.Status400BadRequest, NoNumbers);
        // Switched off means no AI text at all, a saved one included (409, as for a new call).
        await ai.EnsureSwitchedOnAsync(ct);

        var language = Translator.CurrentLanguage;
        if (!string.IsNullOrWhiteSpace(rec.AiText) && rec.AiLanguage == language) return Results.Ok(new StockExplanation(rec.AiText, true));

        var why = StockWhy.Lines(rec, StockOptimisationReadEndpoints.FactsOf(rec.Facts));
        var ask = new AiAsk(AiFeature.StockLevels, Instructions, "", Prompt(row, why, language == "ar" ? "Arabic" : "English"), Schema, AiEffort.Low, 2000);
        var run = await ai.RunAsync(AiFeature.StockLevels, null, null, rec.PartId, ask, ct);
        if (run.Reply.Refused || run.Reply.Json is null) return AiEndpoints.Problem(StatusCodes.Status422UnprocessableEntity, Refused);
        Answer? a;
        try { a = JsonSerializer.Deserialize<Answer>(run.Reply.Json, AiText.Read); }
        catch (JsonException) { a = null; }
        var text = AiText.Clip(a?.Text, MaxText);
        if (text.Length == 0) return AiEndpoints.Problem(StatusCodes.Status502BadGateway, AiService.NoAnswer);

        // Keyed by the level, and only while it still holds the numbers that were explained: a recalculation that ran meanwhile has cleared
        // the cache for new numbers, and this text would be about the old ones. Nothing updated is fine; the person still gets the text.
        var (kind, min, reorder, max, quantity, service) = (rec.Kind, rec.MinLevel, rec.ReorderLevel, rec.MaxLevel, rec.ReorderQuantity, rec.ServiceLevel);
        var now = DateTimeOffset.UtcNow;
        await db.StockRecommendations.Where(r => r.StockLevelId == stockLevelId && r.Kind == kind && r.MinLevel == min && r.ReorderLevel == reorder
                && r.MaxLevel == max && r.ReorderQuantity == quantity && r.ServiceLevel == service)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.AiText, text).SetProperty(r => r.AiLanguage, language).SetProperty(r => r.AiAt, now), ct);
        return Results.Ok(new StockExplanation(text, false));
    }

    private static string N(decimal? v) => v is { } d ? d.ToString("0.##", CultureInfo.InvariantCulture) : "none";

    private static string Prompt(StockRow r, IReadOnlyList<WhyLine> why, string language)
    {
        var b = new StringBuilder()
            .Append($"Kind: {r.Kind}\nClass: {r.Class}\nService level: {N(r.ServiceLevel)}%\nUse a month: {N(r.MonthlyUse)}\n")
            .Append($"Lead time: {N(r.LeadTimeDays)} days ({r.LeadTimeSource}, {r.LeadTimeSamples} deliveries)\nOn hand: {N(r.OnHand)}\n")
            .Append($"Levels today: minimum {N(r.Current.Min)}, re-order level {N(r.Current.Reorder)}, maximum {N(r.Current.Max)}, re-order quantity {N(r.Current.ReorderQuantity)}\n");
        b.Append(r.Recommended is { } x
            ? $"Recommended levels: minimum {N(x.Min)}, re-order level {N(x.Reorder)}, maximum {N(x.Max)}, re-order quantity {N(x.ReorderQuantity)}\n"
            : "Recommended levels: none\n");
        b.Append($"Average stock value: {N(r.ValueBefore)} today, {N(r.ValueAfter)} recommended; stock above the recommended maximum: {N(r.ExcessValue)}\n")
         .Append($"Expected stock-outs a year: {N(r.StockoutsBefore)} today, {N(r.StockoutsAfter)} recommended\n\nWhy these levels (reason: values):\n")
         .Append(AiText.Lines(why, l => $"{l.Key}: {string.Join(", ", l.Values.Select(v => $"{v.Key}={v.Value}"))}"));
        return b.Append($"\n\nWrite the text in {language}.").ToString();
    }
}
