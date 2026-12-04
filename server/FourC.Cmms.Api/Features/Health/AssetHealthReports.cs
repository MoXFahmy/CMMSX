using System.Text.Json.Nodes;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The two asset health reports (0.37.0), which are also dashboard widgets. Both read the current health rows through <see cref="HealthList"/>, so they see what the
/// ranked list sees: the person's own sites, no Disposed assets, no spare units.
/// </summary>
internal static class AssetHealthReports
{
    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);

    private static async Task<DateOnly> AsOfDayAsync(CmmsDbContext db, CancellationToken ct) => await db.AssetHealth.AsNoTracking().MaxAsync(h => (DateOnly?)h.Day, ct) ?? Today;

    /// <summary>The ranking lists at most this many assets (the first by rank), as the list's Excel file does. Settable for tests only.</summary>
    internal static int RiskMost = HealthList.MaxExport;

    /// <summary>Assets ranked as the list ranks them (risk, then health, then number), the first <see cref="RiskMost"/>; the summary counts every asset the filter matches.</summary>
    internal static async Task<ReportResult> RiskAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct)
    {
        var filter = new HealthListFilter(a.SiteId);
        var most = RiskMost;
        var (total, list) = await HealthList.QueryAsync(db, filter, 0, most, ct);
        var cut = total > most;
        // The summary reads only health and risk, over the whole filtered set (not just the rows shown).
        var sums = await HealthList.Rows(db, filter).Where(h => h.Health != null).GroupBy(h => 1)
            .Select(g => new { Scored = g.Count(), VeryHigh = g.Count(h => h.Risk >= 15), High = g.Count(h => h.Risk >= 10 && h.Risk <= 14), Average = g.Average(h => (double?)h.Health) }).FirstOrDefaultAsync(ct);
        var rows = list.Select(r => Row(("assetNumber", r.AssetNumber), ("name", r.Name), ("site", r.SiteName), ("category", r.CategoryName), ("criticality", Lists.Name(a.Settings, r.Criticality)),
            ("consequence", r.Consequence), ("health", r.Health), ("band", r.Band is { } hb ? AssetHealthReadEndpoints.HealthBandWord(hb) : null), ("likelihood", r.Likelihood), ("risk", r.Risk),
            ("riskBand", r.RiskBand is { } rb ? AssetHealthReadEndpoints.RiskBandWord(rb) : null), ("topContributor", r.TopContributor is { } c ? AssetHealthReadEndpoints.ContributorWord(c) : null))).ToList();
        return new("asset-risk", "Asset risk ranking", AsOf(await AsOfDayAsync(db, ct), cut ? "the first 5,000" : null),
            [new("assetNumber", "Asset number"), new("name", "Name"), new("site", "Site"), new("category", "Category"), new("criticality", "Level"), new("consequence", "Consequence", "number"),
             new("health", "Health", "number"), new("band", "Health band"), new("likelihood", "Likelihood", "number"), new("risk", "Risk", "number"), new("riskBand", "Risk band"),
             new("topContributor", "Biggest contributor")],
            rows, null,
            [new("Assets scored", sums?.Scored ?? 0), new("Very high", sums?.VeryHigh ?? 0), new("High", sums?.High ?? 0),
             new("Average health", sums?.Average is { } avg ? Math.Round(avg, 1) : null)]);
    }

    /// <summary>The ratio list shows at most this many assets (the highest ratios), as the ranking does. Settable for tests only.</summary>
    internal static int ReplacementMost = HealthList.MaxExport;

    /// <summary>
    /// Assets with a maintenance to replacement ratio, highest first, the first <see cref="ReplacementMost"/>; the summary counts every asset with a ratio.
    /// The figures are the ones the score stored with the row (its facts).
    /// </summary>
    internal static async Task<ReportResult> ReplacementAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct)
    {
        var flag = a.Settings?.Health?.MrrFlagPercent ?? new HealthSettings().MrrFlagPercent;
        var most = ReplacementMost;
        var withRatio = HealthList.Rows(db, new HealthListFilter(a.SiteId)).Where(h => h.Mrr != null);
        var total = await withRatio.CountAsync(ct);
        var flagged = await withRatio.CountAsync(h => h.Mrr >= flag, ct);
        var found = await (from h in withRatio
                           join x in db.Assets on h.AssetId equals x.Id
                           orderby h.Mrr descending, x.AssetNumber, h.AssetId
                           select new { x.AssetNumber, x.Name, x.NameAr, Mrr = h.Mrr!.Value, h.Facts }).Take(most).ToListAsync(ct);
        var rows = found.Select(r =>
        {
            var facts = FactsOf(r.Facts);
            var source = facts?["replacementSource"]?.GetValue<string>() switch { "replacement" => Translator.T("Replacement cost"), "purchase" => Translator.T("Purchase price"), _ => null };
            return Row(("assetNumber", r.AssetNumber), ("name", Bilingual.Pick(r.Name, r.NameAr)), ("replacementCost", Money(facts?["replacementCost"])), ("source", source),
                ("cost12", Money(facts?["c1"])), ("ratio", r.Mrr), ("flagged", r.Mrr >= flag ? Translator.T("Yes") : null));
        }).ToList();
        return new("maintenance-replacement", "Maintenance to replacement ratio", AsOf(await AsOfDayAsync(db, ct), total > found.Count ? "the first 5,000" : null),
            [new("assetNumber", "Asset number"), new("name", "Name"), new("replacementCost", "Replacement cost", "currency"), new("source", "Source"),
             new("cost12", "Cost in 12 months", "currency"), new("ratio", "Ratio", "percent"), new("flagged", "Flagged")],
            rows, null,
            [new("Assets with a ratio", total), new("Flagged", flagged)]);
    }

    private static JsonNode? FactsOf(string facts)
    {
        try { return JsonNode.Parse(facts); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static decimal? Money(JsonNode? node) => node is JsonValue v && v.TryGetValue<decimal>(out var d) ? R2(d) : null;
}
