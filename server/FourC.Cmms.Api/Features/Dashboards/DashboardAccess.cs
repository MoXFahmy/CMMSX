using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>Who may open a dashboard (0.36.0): its owner, and anyone in a role it is shared with. Home cards and schedules ask the same.</summary>
public static class DashboardAccess
{
    /// <summary>The dashboard exists (on the context's organization) and the person may open it.</summary>
    public static async Task<bool> CanSeeAsync(CmmsDbContext db, Guid userId, Guid dashboardId, CancellationToken ct = default) =>
        (await VisibleAsync(db, userId, [dashboardId], ct)).Contains(dashboardId);

    /// <summary>Of <paramref name="ids"/>, the dashboards that exist and that the person may open.</summary>
    public static async Task<HashSet<Guid>> VisibleAsync(CmmsDbContext db, Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return [];
        var rows = await db.Dashboards.AsNoTracking().Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.OwnerUserId, d.SharedRoleIds }).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var roles = await TargetAccess.RoleIdsAsync(db, userId, ct);
        return rows.Where(r => TargetAccess.CanSee(userId, roles, r.OwnerUserId, r.SharedRoleIds)).Select(r => r.Id).ToHashSet();
    }
}
