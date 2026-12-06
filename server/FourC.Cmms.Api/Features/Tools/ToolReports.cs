using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Tools;

/// <summary>
/// 0.41.0: the "Tool use" report. Every checkout that went out in the period (a checkout still open from before the period is not listed), on the
/// person's own sites, with who held it, the job, the hours used and the charge written when it came back. The hours are the checkout's own; the rate and the charge are those
/// of its cost line, so a tool returned on closed work, which was not charged, shows its hours but no rate or charge. Times are the organization's.
/// </summary>
internal static class ToolReports
{
    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);

    private static DateTimeOffset? Local(DateTimeOffset? at, TimeZoneInfo tz) => at is { } t ? TimeZoneInfo.ConvertTime(t, tz) : null;

    internal static async Task<ReportResult> ToolUseAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct)
    {
        var (tz, s, e) = await LocalPeriodAsync(db, a, ct);
        var now = DateTimeOffset.UtcNow;
        var q = db.ToolCheckouts.AsNoTracking().Where(c => c.OutAt >= s && c.OutAt < e);
        var lostQ = db.ToolCheckouts.AsNoTracking().Where(c => c.LostAt >= s && c.LostAt < e);
        if (a.SiteId is { } site) { q = q.Where(c => c.SiteId == site); lostQ = lostQ.Where(c => c.SiteId == site); }
        var found = await q.OrderBy(c => c.OutAt).ThenBy(c => c.Id).ToListAsync(ct);
        var lost = await lostQ.CountAsync(ct);

        var ids = found.Select(c => (Guid?)c.Id).ToList();
        var charges = ids.Count == 0 ? [] : await db.WorkOrderCosts.AsNoTracking().Where(x => ids.Contains(x.ToolCheckoutId)).ToDictionaryAsync(x => x.ToolCheckoutId!.Value, x => x, ct);
        var partIds = found.Select(c => c.PartId).Distinct().ToList();
        var parts = partIds.Count == 0 ? [] : await db.Parts.AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => $"{p.PartNumber} · {Bilingual.Pick(p.Name, p.NameAr)}", ct);
        var unitIds = found.Select(c => c.UnitId).Distinct().ToList();
        var units = unitIds.Count == 0 ? [] : await db.Assets.AsNoTracking().Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.AssetNumber, ct);
        var storeIds = found.Select(c => c.StoreId).Distinct().ToList();
        var stores = storeIds.Count == 0 ? [] : await db.Stores.AsNoTracking().Where(x => storeIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var (people, jobs) = await ToolDesk.NamesAsync(db, found.Select(c => c.EmployeeId), found.Select(c => c.WorkOrderId), ct);

        var rows = found.Select(c =>
        {
            var line = charges.GetValueOrDefault(c.Id);
            // These one-word states are translated by exact key ("Lost", "Returned", "Checked out" in ar.json take the feminine form of "أداة"), so the
            // same bare word anywhere else in the server gets that form too. Give a new state word its own specific key (e.g. "Tool lost") instead.
            var state = c.LostAt is not null ? "Lost" : c.ReturnedAt is not null ? "Returned" : c.DueBackAt < now ? "Overdue" : "Checked out";
            return (Charged: line is null ? 0m : line.Quantity, Charge: line is null ? (decimal?)null : ToolRules.Charge(line.Quantity, line.UnitCost), Overdue: state == "Overdue",
                Cells: Row(("tool", parts.GetValueOrDefault(c.PartId) ?? ""), ("unit", units.GetValueOrDefault(c.UnitId)), ("store", stores.GetValueOrDefault(c.StoreId)),
                    ("heldBy", c.EmployeeId is { } emp ? people.GetValueOrDefault(emp) : null), ("workOrder", c.WorkOrderId is { } w ? jobs.GetValueOrDefault(w) : null),
                    ("out", Local(c.OutAt, tz)), ("dueBack", Local(c.DueBackAt, tz)), ("back", Local(c.ReturnedAt, tz)), ("hours", c.Hours), ("rate", line?.UnitCost),
                    ("charge", line is null ? null : ToolRules.Charge(line.Quantity, line.UnitCost)), ("state", Translator.T(state))));
        }).ToList();

        return new("tool-use", "Tool use", Period(a),
            [new("tool", "Tool"), new("unit", "Unit"), new("store", "Store"), new("heldBy", "Held by"), new("workOrder", "Work order"), new("out", "Out at", "datetime"),
             new("dueBack", "Due back", "datetime"), new("back", "Returned at", "datetime"), new("hours", "Hours used", "hours"), new("rate", "Hourly charge", "currency"),
             new("charge", "Charge", "currency"), new("state", "Status")],
            rows.Select(r => r.Cells).ToList(), null,
            [new("Checkouts", rows.Count), new("Hours charged", rows.Sum(r => r.Charged), "hours"), new("Charges", rows.Sum(r => r.Charge ?? 0m), "currency"),
             new("Overdue now", rows.Count(r => r.Overdue)), new("Lost in the period", lost)]);
    }
}
