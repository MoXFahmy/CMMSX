using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>
/// 0.40.0: what the start and completion gates read for one work order: its 0.13.0 safety steps (tracked, so answers made in this request count),
/// the permit types it requires (named in the reader's language), its permits and its isolation rows. <see cref="EnglishRequirements"/> are the same
/// requirements in the same order with the types' English names, for lines CMX stores (the reopen hold note, B1): those stay English whatever the
/// request's language and are shown in the reader's (<c>StoredText</c>).
/// </summary>
public sealed record SafetyRowSet(IReadOnlyList<WorkOrderTask> Steps, IReadOnlyList<GateRequirement> Requirements, IReadOnlyList<GatePermit> Permits,
    IReadOnlyList<GateIsolation> Isolations, IReadOnlyList<GateRequirement> EnglishRequirements);

/// <summary>
/// 0.40.0: loads a work order's safety rows for the gate whatever the caller's scope (B5). A requester limited to a branch, or a refusal that
/// loaded the work order across sites, must not see fewer rows than are there: each query lifts the filters and matches the organization and the
/// work order by hand, leaving deleted permits out. Permit types are read whether or not they were deleted since, so a requirement never vanishes.
/// </summary>
public static class SafetyRows
{
    public static Task<SafetyRowSet> LoadAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct, bool gateOnly = false) =>
        LoadAsync(db, w.TenantId, w.Id, ct, gateOnly);

    /// <summary>
    /// <paramref name="gateOnly"/>: the rows are for the start or completion gate only, which reads permits only for the types the work requires; with
    /// none required the permits aren't read (one query fewer per move for an organization with no safety set-up). Cancel, delete, site and the
    /// detail view need every permit and leave it off.
    /// </summary>
    public static async Task<SafetyRowSet> LoadAsync(CmmsDbContext db, Guid tenantId, Guid workOrderId, CancellationToken ct, bool gateOnly = false)
    {
        // Tracking on purpose: the step answered earlier in this request (not yet saved) is the instance this query returns.
        var steps = await db.WorkOrderTasks.IgnoreQueryFilters()
            .Where(t => t.TenantId == tenantId && t.WorkOrderId == workOrderId && t.BeforeStart)
            .ToListAsync(ct);
        var typeIds = await db.WorkOrderPermitRequirements.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.TenantId == tenantId && r.WorkOrderId == workOrderId)
            .Select(r => r.PermitTypeId)
            .ToListAsync(ct);
        var requirements = new List<GateRequirement>();
        var english = new List<GateRequirement>();
        if (typeIds.Count > 0)
        {
            var types = await db.PermitTypes.IgnoreQueryFilters().AsNoTracking()
                .Where(t => t.TenantId == tenantId && typeIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Name, t.NameAr, t.Sequence })
                .ToListAsync(ct);
            var ordered = types
                .Select(t => new { t.Id, t.Name, t.Sequence, Picked = Bilingual.Pick(t.Name, t.NameAr) })
                .OrderBy(x => x.Sequence).ThenBy(x => x.Picked, StringComparer.CurrentCulture)
                .ToList();
            requirements = ordered.Select(x => new GateRequirement(x.Id, x.Picked)).ToList();
            english = ordered.Select(x => new GateRequirement(x.Id, x.Name)).ToList();
        }
        var permits = gateOnly && typeIds.Count == 0 ? [] : await db.Permits.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.WorkOrderId == workOrderId && !p.IsDeleted)
            .Select(p => new GatePermit(p.Id, p.PermitTypeId, p.Number, p.Status, p.IssuedAt, p.ValidTo, p.FirstIssuedAt))
            .ToListAsync(ct);
        var isolations = await db.WorkOrderIsolations.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.TenantId == tenantId && i.WorkOrderId == workOrderId)
            .OrderBy(i => i.Sequence)
            .Select(i => new GateIsolation(i.Id, i.Code, i.AppliedAt, i.VerifiedAt, i.RemovedAt, i.SignedOffAt))
            .ToListAsync(ct);
        return new SafetyRowSet(steps, requirements, permits, isolations, english);
    }
}
