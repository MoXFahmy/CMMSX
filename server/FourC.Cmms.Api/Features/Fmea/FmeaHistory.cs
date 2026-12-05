using System.Linq.Expressions;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Fmea;

/// <summary>
/// What the last 12 months say about a category's failures (0.39.0): breakdowns that carry a linked cause code, on the category's counted assets.
/// An FMEA belongs to the whole organization, so these are organization-wide totals (C14): the queries lift the site filter, and only numbers
/// leave them, never an asset or a work order of a site the person can't see.
/// </summary>
/// <param name="PerAssetYear">Breakdowns per counted asset, unrounded; null when no cause code is linked or no asset is counted.</param>
/// <param name="SuggestedOccurrence">The occurrence rating the history suggests (1-10); null in the same cases.</param>
public sealed record FmeaHistoryView(int Breakdowns, int CountedAssets, decimal? PerAssetYear, int? SuggestedOccurrence);

internal static class FmeaHistory
{
    /// <summary>The reliability rule of the failure analysis report, without its window: a work order on an asset, not cancelled, that is a breakdown or had the asset down.</summary>
    internal static readonly Expression<Func<WorkOrder, bool>> Breakdown =
        w => w.AssetId != null && w.Status != WorkOrderStatus.Cancelled && (w.Type == WorkType.Breakdown || w.AssetWasDown);

    /// <summary>The 12 months ending today in the organization's time zone: today-364 to today, as instants (to is the start of tomorrow, excluded).</summary>
    internal static async Task<(DateTimeOffset From, DateTimeOffset To, DateOnly Today)> WindowAsync(CmmsDbContext db, CancellationToken ct)
    {
        var zone = await OrganizationTime.ZoneOfAsync(db, ct);
        var tz = Sla.Zone(zone);
        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, zone);
        return (DowntimeMath.Midnight(today.AddDays(-364), tz), DowntimeMath.Midnight(today.AddDays(1), tz), today);
    }

    /// <summary>The category's counted assets (not disposed, not spare units) at every site.</summary>
    internal static IQueryable<Asset> Counted(CmmsDbContext db, Guid categoryId) =>
        db.Assets.AllSites().Where(a => a.CategoryId == categoryId && a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit);

    /// <summary>How many assets the category has now that count (at every site).</summary>
    internal static Task<int> CountedAssetsAsync(CmmsDbContext db, Guid categoryId, CancellationToken ct) => Counted(db, categoryId).CountAsync(ct);

    /// <summary>
    /// Breakdowns in the window per failure mode, in one query: a mode's count is the breakdowns on the counted assets of its category
    /// whose cause code is one of its linked codes. A mode with none is missing from the answer (read it as 0).
    /// </summary>
    internal static async Task<Dictionary<Guid, int>> BreakdownsByModeAsync(CmmsDbContext db, IReadOnlyCollection<Guid> modeIds, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (modeIds.Count == 0) return [];
        var counts = await (from link in db.FailureModeCodes
                            join m in db.FailureModes on link.FailureModeId equals m.Id
                            join w in db.WorkOrders.AllSites().Where(Breakdown) on link.FailureCodeId equals w.FailureCodeId
                            where modeIds.Contains(m.Id) && w.CreatedAt >= @from && w.CreatedAt < to
                                  && db.Assets.AllSites().Where(a => a.CategoryId == m.AssetCategoryId && a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit)
                                      .Any(a => a.Id == w.AssetId)
                            group w by m.Id into g
                            select new { g.Key, Count = g.Count() }).ToListAsync(ct);
        return counts.ToDictionary(c => c.Key, c => c.Count);
    }

    /// <summary>The history line of a category with the given cause codes linked (a mode's own, or the ones being picked in the editor).</summary>
    internal static async Task<FmeaHistoryView> HistoryAsync(CmmsDbContext db, Guid categoryId, IReadOnlyCollection<Guid> codeIds, CancellationToken ct)
    {
        var counted = await CountedAssetsAsync(db, categoryId, ct);
        var codes = codeIds.Distinct().ToList();
        if (codes.Count == 0) return new FmeaHistoryView(0, counted, null, null);
        var (from, to, _) = await WindowAsync(db, ct);
        var assets = Counted(db, categoryId);
        var breakdowns = await db.WorkOrders.AllSites().Where(Breakdown)
            .Where(w => w.CreatedAt >= from && w.CreatedAt < to && w.FailureCodeId != null && codes.Contains(w.FailureCodeId.Value) && assets.Any(a => a.Id == w.AssetId))
            .CountAsync(ct);
        return new FmeaHistoryView(breakdowns, counted, FmeaMath.PerAssetYear(breakdowns, counted), FmeaMath.SuggestedOccurrence(breakdowns, counted, hasLinkedCodes: true));
    }
}
