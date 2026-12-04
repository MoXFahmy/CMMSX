using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.StockOptimisation;

/// <summary>
/// The two stock-optimisation reports (0.38.0). "Stock level recommendations" reads the same query as the Stock levels list, so its rows and order equal the
/// list's; "Critical spares" reads the same rows as the critical-spares check. Both see the person's own sites, hold at most 5,000 rows ("the first 5,000"),
/// and count every matching row in their summary.
/// </summary>
internal static class StockOptimisationReports
{
    /// <summary>The recommendations report lists at most this many levels. Settable for tests only.</summary>
    internal static int RecommendationsMost = StockOptimisationReadEndpoints.MaxExport;

    /// <summary>The critical-spares report lists at most this many rows. Settable for tests only.</summary>
    internal static int SparesMost = StockOptimisationReadEndpoints.MaxExport;

    private const string Cut = "the first 5,000";

    private static string Word(Enum value) => Translator.T(TableExport.Words(value.ToString()));

    private static DateOnly Today(ReportArgs a) => OrganizationTime.Today(DateTimeOffset.UtcNow, a.Settings?.TimeZone);

    internal static async Task<ReportResult> RecommendationsAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct)
    {
        var filter = new StockFilter(a.SiteId, null, null, null, null, null, false);
        var most = RecommendationsMost;
        var found = await StockOptimisationReadEndpoints.RowsAsync(db, StockOptimisationReadEndpoints.Query(db, filter).Take(most + 1), ct);
        var cut = found.Count > most;
        var (total, totals) = await StockOptimisationReadEndpoints.TotalsAsync(db, filter, ct);
        var rows = found.Take(most).Select(r => Row(("part", $"{r.PartNumber} · {r.PartName}"), ("store", r.StoreName), ("site", r.SiteName),
            ("class", Lists.Name(a.Settings, r.Class)), ("serviceLevel", r.ServiceLevel), ("monthlyUse", r.MonthlyUse), ("leadTime", r.LeadTimeDays), ("leadSource", Word(r.LeadTimeSource)),
            ("currentMin", r.Current.Min), ("currentReorder", r.Current.Reorder), ("currentMax", r.Current.Max), ("currentQuantity", r.Current.ReorderQuantity),
            ("newMin", r.Recommended?.Min), ("newReorder", r.Recommended?.Reorder), ("newMax", r.Recommended?.Max), ("newQuantity", r.Recommended?.ReorderQuantity),
            ("valueBefore", r.ValueBefore), ("valueAfter", r.ValueAfter), ("excess", r.ExcessValue), ("kind", Translator.T(KindWord(r.Kind))))).ToList();
        return new("stock-recommendations", "Stock level recommendations", AsOf(Today(a), cut ? Cut : null),
            [new("part", "Part"), new("store", "Store"), new("site", "Site"), new("class", "Class"), new("serviceLevel", "Service level (%)", "number"),
             new("monthlyUse", "Use a month", "number"), new("leadTime", "Lead time (days)", "number"), new("leadSource", "Lead time from"),
             new("currentMin", "Minimum now", "number"), new("currentReorder", "Re-order level now", "number"), new("currentMax", "Maximum now", "number"),
             new("currentQuantity", "Re-order quantity now", "number"), new("newMin", "Recommended minimum", "number"), new("newReorder", "Recommended re-order level", "number"),
             new("newMax", "Recommended maximum", "number"), new("newQuantity", "Recommended re-order quantity", "number"), new("valueBefore", "Stock value now", "currency"),
             new("valueAfter", "Stock value after", "currency"), new("excess", "Excess value", "currency"), new("kind", "Kind")],
            rows, null,
            [new("Levels", total), new("To change", totals.ToChange), new("Stock value now", totals.ValueBefore, "currency"), new("Stock value after", totals.ValueAfter, "currency"),
             new("Excess value", totals.Excess, "currency"), new("Stock-outs a year now", totals.StockoutsBefore), new("Stock-outs a year after", totals.StockoutsAfter)]);
    }

    internal static async Task<ReportResult> CriticalSparesAsync(CmmsDbContext db, IServiceProvider sp, ReportArgs a, CancellationToken ct)
    {
        var found = await StockOptimisationReadEndpoints.CriticalSparesAsync(db, db.CurrentSiteIds, sp, a.SiteId, ct);
        var most = SparesMost;
        var rows = found.Take(most).Select(r => Row(("part", $"{r.PartNumber} · {r.PartName}"), ("site", r.SiteName),
            ("stores", string.Join(", ", r.Stores.Select(s => $"{s.StoreName} ({s.OnHand:0.####})"))), ("onHand", r.OnHand), ("requiredMinimum", r.RequiredMinimum),
            ("status", Status(r.Status)), ("why", Translator.T(r.ClassRule == "asset" ? "Used on a protected asset" : "Marked as a critical spare")),
            ("assets", string.Join(", ", r.ProtectedAssets) + (r.ProtectedAssetCount > r.ProtectedAssets.Count ? $" +{r.ProtectedAssetCount - r.ProtectedAssets.Count}" : "")),
            ("leadTime", r.LeadTimeDays), ("leadSource", Word(r.LeadTimeSource)))).ToList();
        return new("critical-spares", "Critical spares", AsOf(Today(a), found.Count > most ? Cut : null),
            [new("part", "Part"), new("site", "Site"), new("stores", "Stores"), new("onHand", "On hand", "number"), new("requiredMinimum", "Required minimum", "number"),
             new("status", "Status"), new("why", "Why"), new("assets", "Protected assets"), new("leadTime", "Lead time (days)", "number"), new("leadSource", "Lead time from")],
            rows, null,
            [new("Critical spares", found.Count), new("Below minimum", found.Count(r => r.Status == CriticalSpareStatus.BelowMinimum)),
             new("None held", found.Count(r => r.Status == CriticalSpareStatus.NoneHeld))]);
    }

    /// <summary>A kind in English, before translation, in the screen's words (web <c>stock.kind</c>); the report and the Excel use it.</summary>
    internal static string KindWord(StockKind kind) => kind switch
    {
        StockKind.Sporadic => "Irregular use",
        StockKind.CriticalInsurance => "Critical spare (insurance)",
        _ => TableExport.Words(kind.ToString()),
    };

    /// <summary>A critical spare's status in English, before translation, in the screen's words (web <c>stock.spare.status</c>).</summary>
    internal static string StatusWord(CriticalSpareStatus status) => status switch
    {
        CriticalSpareStatus.BelowMinimum => "Below minimum",
        CriticalSpareStatus.NoneHeld => "None held",
        _ => "OK",
    };

    private static string Status(CriticalSpareStatus status) => Translator.T(StatusWord(status));

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);
}
