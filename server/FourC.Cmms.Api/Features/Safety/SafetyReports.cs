using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Safety;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>
/// 0.40.0: the "Permit register" and the "Lock-out log" (spec §1 Reports). Both read through the person's own filters, only for work orders that
/// are not deleted (a deleted work order keeps its safety rows, which must not show), show times in the organization's zone and hold at most 5,000
/// rows ("the first 5,000"); their summary counts every matching row.
/// </summary>
internal static class SafetyReports
{
    /// <summary>Each report lists at most this many rows. Settable for tests only.</summary>
    internal static int Most = 5000;

    private const string Cut = "the first 5,000";

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);

    private static string Word(Enum value) => Translator.T(TableExport.Words(value.ToString()));

    private static DateTimeOffset? Local(DateTimeOffset? at, TimeZoneInfo tz) => at is { } t ? TimeZoneInfo.ConvertTime(t, tz) : null;

    /// <summary>Hours from <paramref name="from"/> to <paramref name="to"/> (now when still open), one decimal; null when it never began.</summary>
    private static decimal? Hours(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now) =>
        from is { } start ? Math.Round((decimal)Math.Max(((to ?? now) - start).TotalHours, 0), 1) : null;

    internal static async Task<ReportResult> PermitRegisterAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct)
    {
        var (tz, s, e) = await LocalPeriodAsync(db, a, ct);
        var now = DateTimeOffset.UtcNow;
        var q = from p in db.Permits.AsNoTracking()
                join w in db.WorkOrders.AsNoTracking() on p.WorkOrderId equals w.Id
                where !p.IsDeleted && !w.IsDeleted && p.RequestedAt >= s && p.RequestedAt < e
                select new { p, w };
        if (a.SiteId is { } site) q = q.Where(x => x.p.SiteId == site);
        var most = Most;
        var found = await q.OrderBy(x => x.p.RequestedAt).ThenBy(x => x.p.Number).Take(most + 1)
            .Select(x => new
            {
                x.p.Number, x.p.PermitTypeId, x.p.Status, x.p.SiteId, x.p.HolderName, x.p.HolderCompanyId, x.p.RequestedAt, x.p.ApprovedAt, x.p.IssuedByName, x.p.IssuedAt,
                x.p.FirstIssuedAt, x.p.ValidTo, x.p.TimesSuspended, x.p.ClosedByName, x.p.ClosedAt, x.p.SuspendedAt, WorkOrderNumber = x.w.Number, x.w.AssetId, x.w.LocationId,
            }).ToListAsync(ct);
        var cut = found.Count > most;
        if (cut) found = found.Take(most).ToList();
        var totals = await q.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(), Issued = g.Count(x => x.p.FirstIssuedAt != null), Suspended = g.Count(x => x.p.TimesSuspended > 0), Expired = g.Count(x => x.p.TimesExpired > 0),
            Live = g.Count(x => x.p.Status == PermitStatus.Requested || x.p.Status == PermitStatus.Approved || x.p.Status == PermitStatus.Issued || x.p.Status == PermitStatus.Suspended),
        }).FirstOrDefaultAsync(ct);

        var types = await PermitBoard.TypeNamesAsync(db, found.Select(p => p.PermitTypeId).Distinct().ToList(), ct);
        var siteIds = found.Select(p => p.SiteId).Distinct().ToList();
        var sites = await db.Sites.AsNoTracking().Where(x => siteIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var companies = await PermitBoard.CompanyNamesAsync(db, found.Where(p => p.HolderCompanyId != null).Select(p => p.HolderCompanyId!.Value).Distinct().ToList(), ct);
        var assets = await PermitBoard.AssetNamesAsync(db, found.Where(p => p.AssetId != null).Select(p => p.AssetId!.Value).Distinct().ToList(), ct);
        var areas = await PermitBoard.AreasAsync(db, found.Where(p => p.LocationId != null).Select(p => p.LocationId!.Value).Distinct().ToList(), ct);
        var (noArea, noAsset) = (Translator.T(PermitBoard.NoArea), Translator.T("No asset"));

        var rows = found.Select(p => Row(("number", p.Number), ("type", types.GetValueOrDefault(p.PermitTypeId) ?? ""),
            ("status", StatusWord(p.Status, p.Status == PermitStatus.Issued && p.ValidTo is { } to && to <= now)), ("workOrder", p.WorkOrderNumber),
            ("site", sites.GetValueOrDefault(p.SiteId) ?? ""), ("area", p.LocationId is { } l && areas.TryGetValue(l, out var area) ? area.Name : noArea),
            ("asset", p.AssetId is { } asset ? assets.GetValueOrDefault(asset) ?? noAsset : noAsset), ("holder", p.HolderName),
            ("company", p.HolderCompanyId is { } c ? companies.GetValueOrDefault(c) : null), ("requested", Local(p.RequestedAt, tz)), ("approved", Local(p.ApprovedAt, tz)),
            ("issuedBy", p.IssuedByName), ("issuedAt", Local(p.IssuedAt, tz)), ("validTo", Local(p.ValidTo, tz)), ("timesSuspended", p.TimesSuspended),
            ("closedBy", p.ClosedByName), ("closedAt", Local(p.ClosedAt, tz)), ("hours", Hours(p.FirstIssuedAt, p.Status == PermitStatus.Suspended ? p.SuspendedAt : p.ClosedAt, now)))).ToList(); // a suspended permit stopped counting when it was suspended
        return new("permit-register", "Permit register", cut ? $"{Period(a)} · {Cut}" : Period(a),
            [new("number", "Permit"), new("type", "Type"), new("status", "Status"), new("workOrder", "Work order"), new("site", "Site"), new("area", "Area"), new("asset", "Asset"),
             new("holder", "Holder"), new("company", "Company"), new("requested", "Requested at", "datetime"), new("approved", "Approved at", "datetime"), new("issuedBy", "Issued by"),
             new("issuedAt", "Issued at", "datetime"), new("validTo", "Valid until", "datetime"), new("timesSuspended", "Times suspended", "number"), new("closedBy", "Closed by"),
             new("closedAt", "Closed at", "datetime"), new("hours", "Hours issued", "hours")],
            rows, null,
            [new("Issued", totals?.Issued ?? 0), new("Suspended at least once", totals?.Suspended ?? 0), new("Expired", totals?.Expired ?? 0), new("Live now", totals?.Live ?? 0)]);
    }

    internal static async Task<ReportResult> LockoutLogAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct)
    {
        var (tz, s, e) = await LocalPeriodAsync(db, a, ct);
        var now = DateTimeOffset.UtcNow;
        var q = from i in db.WorkOrderIsolations.AsNoTracking()
                join w in db.WorkOrders.AsNoTracking() on i.WorkOrderId equals w.Id
                where !w.IsDeleted && i.AppliedAt >= s && i.AppliedAt < e
                select new { i, w };
        if (a.SiteId is { } site) q = q.Where(x => x.w.SiteId == site);
        var most = Most;
        var found = await q.OrderBy(x => x.i.AppliedAt).ThenBy(x => x.w.Number).ThenBy(x => x.i.Sequence).Take(most + 1)
            .Select(x => new
            {
                WorkOrderNumber = x.w.Number, x.i.Code, x.i.Where, x.i.WhereAr, x.i.EnergyType, x.i.LockNumber, x.i.AppliedByName, x.i.AppliedAt, x.i.VerifiedByName, x.i.VerifiedAt,
                x.i.RemovedByName, x.i.RemovedAt, x.i.SignedOffByName, x.i.SignedOffAt,
            }).ToListAsync(ct);
        var cut = found.Count > most;
        if (cut) found = found.Take(most).ToList();
        var totals = await q.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(), On = g.Count(x => x.i.RemovedAt == null), SignedOff = g.Count(x => x.i.SignedOffAt != null),
        }).FirstOrDefaultAsync(ct);

        var rows = found.Select(r => Row(("workOrder", r.WorkOrderNumber), ("point", $"{r.Code} · {Bilingual.Pick(r.Where, r.WhereAr)}"), ("energy", Word(r.EnergyType)),
            ("lockNumber", r.LockNumber), ("appliedBy", r.AppliedByName), ("appliedAt", Local(r.AppliedAt, tz)), ("checkedBy", r.VerifiedByName), ("checkedAt", Local(r.VerifiedAt, tz)),
            ("removedBy", r.RemovedByName), ("removedAt", Local(r.RemovedAt, tz)), ("signedOffBy", r.SignedOffByName), ("signedOffAt", Local(r.SignedOffAt, tz)),
            ("hours", Hours(r.AppliedAt, r.RemovedAt, now)))).ToList();
        return new("lockout-log", "Lock-out log", cut ? $"{Period(a)} · {Cut}" : Period(a),
            [new("workOrder", "Work order"), new("point", "Point"), new("energy", "Energy"), new("lockNumber", "Lock number"), new("appliedBy", "Applied by"),
             new("appliedAt", "Applied at", "datetime"), new("checkedBy", "Checked by"), new("checkedAt", "Checked at", "datetime"), new("removedBy", "Removed by"),
             new("removedAt", "Removed at", "datetime"), new("signedOffBy", "Signed off by"), new("signedOffAt", "Signed off at", "datetime"), new("hours", "Hours locked", "hours")],
            rows, null,
            [new("Locks applied", totals?.Count ?? 0), new("Still on", totals?.On ?? 0), new("Signed off", totals?.SignedOff ?? 0)]);
    }

    /// <summary>A permit's status in the reader's language; an Issued permit past its validity reads "Expired" until the sweep suspends it.</summary>
    internal static string StatusWord(PermitStatus status, bool expired) => Translator.T(expired ? "Expired" : TableExport.Words(status.ToString()));
}
