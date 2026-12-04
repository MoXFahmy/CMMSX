using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// Who sees what an owner keeps and shares with roles (0.36.0): saved reports, dashboards and report schedules. The owner always does;
/// anyone else only through a role the owner shared it with.
/// </summary>
public static class TargetAccess
{
    public static bool CanSee(Guid userId, IReadOnlyCollection<Guid> userRoleIds, Guid ownerId, IReadOnlyList<Guid> sharedRoleIds) =>
        userId == ownerId || sharedRoleIds.Any(userRoleIds.Contains);

    /// <summary>The roles a person holds.</summary>
    public static Task<List<Guid>> RoleIdsAsync(CmmsDbContext db, Guid userId, CancellationToken ct) =>
        db.UserRoles.Where(r => r.UserId == userId).Select(r => r.RoleId).ToListAsync(ct);
}
