using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Safety;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>Another live permit that relies on one of this permit's isolation points (a warning, never a block).</summary>
public sealed record BoardConflict(Guid PermitId, string Number, string PointCode);

/// <summary>One live permit on the board: where it stands, its work, holder, time left, how many of its work order's locks are on, and its conflicts.</summary>
public sealed record BoardPermit(Guid Id, string Number, string TypeName, PermitStatus Status, bool Expired, Guid WorkOrderId, string WorkOrderNumber, string? AssetName,
    string HolderName, string? HolderCompany, DateTimeOffset? ValidTo, int? EndsInMinutes, int LocksOn, int LocksTotal, List<BoardConflict> Conflicts);

/// <summary>An area of a site: the top-level location of its permits' work orders, or "No area" (<c>LocationId</c> null).</summary>
public sealed record BoardArea(Guid? LocationId, string Name, List<BoardPermit> Permits);

public sealed record BoardSite(Guid SiteId, string SiteName, List<BoardArea> Areas);

public sealed record PermitBoardView(List<BoardSite> Sites);

/// <summary>
/// 0.40.0 permit board (spec §1 Board): the live permits by site and area. Everything is read through the person's own filters (a permit follows its
/// work order) and only for work orders that are not deleted: a deleted work order keeps its isolation rows, which must not show as an orphan or a
/// conflict. A conflict is two live permits on different work orders whose unremoved isolation rows sit on one point.
/// </summary>
public static class PermitBoard
{
    internal const string NoArea = "No area";

    public static void Map(RouteGroupBuilder api) =>
        api.MapGet("/permits/board", BoardAsync).WithTags("Permits").RequirePermission(Permissions.WorkOrdersView);

    private static async Task<PermitBoardView> BoardAsync(Guid? siteId, CmmsDbContext db, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var live = from p in db.Permits.AsNoTracking()
                   join w in db.WorkOrders.AsNoTracking() on p.WorkOrderId equals w.Id
                   where !p.IsDeleted && !w.IsDeleted
                         && (p.Status == PermitStatus.Requested || p.Status == PermitStatus.Approved || p.Status == PermitStatus.Issued || p.Status == PermitStatus.Suspended)
                   select new { p, w };
        if (siteId is { } only) live = live.Where(x => x.p.SiteId == only);
        var found = await live.Select(x => new
        {
            x.p.Id, x.p.Number, x.p.Status, x.p.PermitTypeId, x.p.SiteId, x.p.HolderName, x.p.HolderCompanyId, x.p.ValidTo,
            x.p.WorkOrderId, WorkOrderNumber = x.w.Number, x.w.AssetId, x.w.LocationId,
        }).ToListAsync(ct);
        if (found.Count == 0) return new PermitBoardView([]);

        var types = await TypeNamesAsync(db, found.Select(p => p.PermitTypeId).Distinct().ToList(), ct);
        var siteIds = found.Select(p => p.SiteId).Distinct().ToList();
        var sites = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var companies = await CompanyNamesAsync(db, found.Where(p => p.HolderCompanyId != null).Select(p => p.HolderCompanyId!.Value).Distinct().ToList(), ct);
        var assets = await AssetNamesAsync(db, found.Where(p => p.AssetId != null).Select(p => p.AssetId!.Value).Distinct().ToList(), ct);
        var areas = await AreasAsync(db, found.Where(p => p.LocationId != null).Select(p => p.LocationId!.Value).Distinct().ToList(), ct);

        var workIds = found.Select(p => p.WorkOrderId).Distinct().ToList();
        var counts = await db.WorkOrderIsolations.AsNoTracking().Where(i => workIds.Contains(i.WorkOrderId))
            .GroupBy(i => i.WorkOrderId)
            .Select(g => new { WorkOrderId = g.Key, Total = g.Count(), On = g.Count(i => i.AppliedAt != null && i.RemovedAt == null) })
            .ToDictionaryAsync(g => g.WorkOrderId, ct);
        var open = (await db.WorkOrderIsolations.AsNoTracking().Where(i => workIds.Contains(i.WorkOrderId) && i.RemovedAt == null)
            .Select(i => new { i.WorkOrderId, i.IsolationPointId, i.Code }).ToListAsync(ct)).ToLookup(i => i.IsolationPointId);
        var permitsOfWork = found.ToLookup(p => p.WorkOrderId);

        var cards = found.Select(p =>
        {
            var expired = p.Status == PermitStatus.Issued && p.ValidTo is { } to && to <= now;
            // Each other live permit relying on a point this work order still holds, once per point.
            var conflicts = new List<BoardConflict>();
            foreach (var point in open)
            {
                if (point.FirstOrDefault(r => r.WorkOrderId == p.WorkOrderId) is not { } mine) continue;
                foreach (var other in point.Select(r => r.WorkOrderId).Distinct().Where(w => w != p.WorkOrderId))
                    conflicts.AddRange(permitsOfWork[other].Select(q => new BoardConflict(q.Id, q.Number, mine.Code)));
            }
            conflicts = conflicts.OrderBy(c => c.Number, StringComparer.Ordinal).ThenBy(c => c.PointCode, StringComparer.Ordinal).ToList();
            var area = p.LocationId is { } l ? areas.GetValueOrDefault(l) : null;
            var card = new BoardPermit(p.Id, p.Number, types.GetValueOrDefault(p.PermitTypeId) ?? "", p.Status, expired, p.WorkOrderId, p.WorkOrderNumber,
                p.AssetId is { } a ? assets.GetValueOrDefault(a) : null, p.HolderName,
                p.HolderCompanyId is { } c ? companies.GetValueOrDefault(c) : null, p.ValidTo,
                p.Status == PermitStatus.Issued && p.ValidTo is { } end ? (int)Math.Round((end - now).TotalMinutes, MidpointRounding.AwayFromZero) : null,
                counts.TryGetValue(p.WorkOrderId, out var n) ? n.On : 0, n?.Total ?? 0, conflicts);
            return (p.SiteId, Area: area, Card: card);
        }).ToList();

        var noArea = Translator.T(NoArea);
        var view = cards.GroupBy(c => c.SiteId)
            .Select(site => new BoardSite(site.Key, sites.GetValueOrDefault(site.Key) ?? "",
                site.GroupBy(c => c.Area?.Id).Select(area => new BoardArea(area.Key, area.First().Area?.Name ?? noArea,
                        area.Select(c => c.Card).OrderBy(c => c.Number, StringComparer.Ordinal).ToList()))
                    .OrderBy(a => a.LocationId is null).ThenBy(a => a.Name, StringComparer.CurrentCulture).ToList()))
            .OrderBy(s => s.SiteName, StringComparer.CurrentCulture).ToList();
        return new PermitBoardView(view);
    }

    /// <summary>The permit types' names in the reader's language. A type deleted since still names its permits (the organization matched by hand).</summary>
    internal static async Task<Dictionary<Guid, string>> TypeNamesAsync(CmmsDbContext db, List<Guid> typeIds, CancellationToken ct)
    {
        var tenant = db.CurrentTenantId;
        var types = await db.PermitTypes.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenant && typeIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Name, t.NameAr }).ToListAsync(ct);
        return types.ToDictionary(t => t.Id, t => Bilingual.Pick(t.Name, t.NameAr));
    }

    internal static async Task<Dictionary<Guid, string>> CompanyNamesAsync(CmmsDbContext db, List<Guid> ids, CancellationToken ct) =>
        ids.Count == 0 ? [] : await db.Suppliers.AsNoTracking().Where(s => ids.Contains(s.Id)).Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct);

    /// <summary>"{number} · {name}" of each asset. The work order's asset is already the reader's to see; a branch limit must not hide its name here.</summary>
    internal static async Task<Dictionary<Guid, string>> AssetNamesAsync(CmmsDbContext db, List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var assets = await db.Assets.AllSites().AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.AssetNumber, a.Name, a.NameAr }).ToListAsync(ct);
        return assets.ToDictionary(a => a.Id, a => $"{a.AssetNumber} · {Bilingual.Pick(a.Name, a.NameAr)}");
    }

    /// <summary>The top-level location of a location: itself at the top, else the first location of its path (C20).</summary>
    internal static Guid TopOf(Guid id, Guid? parentId, string path) =>
        parentId is null ? id : Guid.TryParseExact(path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), "N", out var root) ? root : id;

    /// <summary>The area (top-level location, named in the reader's language) of each of the given locations. Read past branch limits: the reader sees the work, and the area only names the top of the tree.</summary>
    internal static async Task<Dictionary<Guid, PermitPlace>> AreasAsync(CmmsDbContext db, List<Guid> locationIds, CancellationToken ct)
    {
        if (locationIds.Count == 0) return [];
        var locations = await db.Locations.AllSites().AsNoTracking().Where(l => locationIds.Contains(l.Id)).Select(l => new { l.Id, l.ParentId, l.Path }).ToListAsync(ct);
        var tops = locations.ToDictionary(l => l.Id, l => TopOf(l.Id, l.ParentId, l.Path));
        var topIds = tops.Values.Distinct().ToList();
        var names = await db.Locations.AllSites().AsNoTracking().Where(l => topIds.Contains(l.Id)).Select(l => new { l.Id, l.Name, l.NameAr }).ToDictionaryAsync(l => l.Id, ct);
        return tops.Where(t => names.ContainsKey(t.Value))
            .ToDictionary(t => t.Key, t => new PermitPlace(t.Value, Bilingual.Pick(names[t.Value].Name, names[t.Value].NameAr)));
    }
}
