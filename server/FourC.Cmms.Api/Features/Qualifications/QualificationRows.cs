using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Qualifications;

/// <summary>A permit type a work order requires, with the qualifications it needs now (its live list, not a copy).</summary>
public sealed record PermitTypeNeed(Guid PermitTypeId, string Name, string? NameAr, IReadOnlyList<Guid> QualificationIds);

/// <summary>What a work order's qualification check reads: its own list (Warn) and its required permit types (Block), in their order.</summary>
public sealed record QualificationRowSet(IReadOnlyList<Guid> Own, IReadOnlyList<PermitTypeNeed> PermitTypes)
{
    public static QualificationRowSet Empty { get; } = new([], []);
}

/// <summary>
/// 0.41.0: a work order's qualification requirements, read whatever the caller's scope. The check guards a job, so a person limited to some sites
/// or a branch, or a background run, must see the same requirements as everyone else: each table is read with <c>IgnoreQueryFilters()</c> and the
/// organization and work order matched by hand. Permit types are read live (a type's list changed after the work was made applies at once, C6);
/// deleted types are left out, inactive ones kept (the work still requires them). Each statement reads one set, so no other limit is lifted with it.
/// </summary>
public static class QualificationRows
{
    public static async Task<QualificationRowSet> LoadAsync(CmmsDbContext db, Guid tenantId, Guid workOrderId, CancellationToken ct)
    {
        var own = await db.WorkOrders.IgnoreQueryFilters().AsNoTracking()
            .Where(w => w.TenantId == tenantId && w.Id == workOrderId && !w.IsDeleted)
            .Select(w => w.QualificationIds)
            .FirstOrDefaultAsync(ct);
        var typeIds = await db.WorkOrderPermitRequirements.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.TenantId == tenantId && r.WorkOrderId == workOrderId)
            .Select(r => r.PermitTypeId)
            .ToListAsync(ct);
        return new QualificationRowSet(own ?? [], await TypesAsync(db, tenantId, typeIds, ct));
    }

    /// <summary>The rows of several work orders at once (the board): one query per table, whatever the number of work orders.</summary>
    public static async Task<IReadOnlyDictionary<Guid, QualificationRowSet>> LoadManyAsync(CmmsDbContext db, Guid tenantId, IReadOnlyCollection<Guid> workOrderIds,
        CancellationToken ct)
    {
        var ids = workOrderIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, QualificationRowSet>();
        var own = await db.WorkOrders.IgnoreQueryFilters().AsNoTracking()
            .Where(w => w.TenantId == tenantId && ids.Contains(w.Id) && !w.IsDeleted)
            .Select(w => new { w.Id, w.QualificationIds })
            .ToListAsync(ct);
        var requirements = await db.WorkOrderPermitRequirements.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.TenantId == tenantId && ids.Contains(r.WorkOrderId))
            .Select(r => new { r.WorkOrderId, r.PermitTypeId })
            .ToListAsync(ct);
        var types = (await TypesAsync(db, tenantId, requirements.Select(r => r.PermitTypeId).ToList(), ct)).ToDictionary(t => t.PermitTypeId);
        return own.ToDictionary(w => w.Id, w =>
        {
            var required = requirements.Where(r => r.WorkOrderId == w.Id).Select(r => r.PermitTypeId).ToHashSet();
            return new QualificationRowSet(w.QualificationIds ?? [], types.Values.Where(t => required.Contains(t.PermitTypeId)).ToList());
        });
    }

    /// <summary>
    /// The permit types <paramref name="typeIds"/> of the organization with their lists, in the safety library's order (sequence, then code), deleted
    /// ones left out. Nothing is read for no ids.
    /// </summary>
    internal static async Task<IReadOnlyList<PermitTypeNeed>> TypesAsync(CmmsDbContext db, Guid tenantId, IReadOnlyCollection<Guid> typeIds, CancellationToken ct)
    {
        var ids = typeIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await db.PermitTypes.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.TenantId == tenantId && ids.Contains(t.Id) && !t.IsDeleted)
            .OrderBy(t => t.Sequence).ThenBy(t => t.Code)
            .Select(t => new { t.Id, t.Name, t.NameAr, t.QualificationIds })
            .ToListAsync(ct);
        return rows.Select(t => new PermitTypeNeed(t.Id, t.Name, t.NameAr, t.QualificationIds ?? [])).ToList();
    }
}
