using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Who must sign in with two-step (0.30.0): the organization picks groups, and a group is what a person's permissions add up to, never a role's name.</summary>
public static class TwoStepRules
{
    private static readonly (string Name, TwoStepGroups Group)[] Names =
        [("administrators", TwoStepGroups.Administrators), ("approvers", TwoStepGroups.Approvers), ("buyers", TwoStepGroups.Buyers), ("everyone", TwoStepGroups.Everyone)];

    /// <summary>The names the API speaks; "everyone" covers every other group, so it stands alone.</summary>
    public static string[] ToNames(TwoStepGroups groups) =>
        groups.HasFlag(TwoStepGroups.Everyone) ? ["everyone"] : [.. Names.Where(n => groups.HasFlag(n.Group)).Select(n => n.Name)];

    /// <summary>The groups for these names; null when one isn't a group CMX has.</summary>
    public static TwoStepGroups? Parse(IEnumerable<string>? names)
    {
        var groups = TwoStepGroups.None;
        foreach (var raw in names ?? [])
        {
            var hit = Names.FirstOrDefault(n => n.Name == raw?.Trim().ToLowerInvariant());
            if (hit.Name is null) return null;
            groups |= hit.Group;
        }
        return groups.HasFlag(TwoStepGroups.Everyone) ? TwoStepGroups.Everyone : groups;
    }

    /// <summary>The Administrators group (R53): whoever holds any of these. The console's "client administrators" use the same rule.</summary>
    public static readonly string[] AdministratorPermissions = [Permissions.UsersManage, Permissions.SettingsManage];

    /// <summary>Whether a person holding these permissions is in the Administrators group.</summary>
    public static bool IsAdministrator(IReadOnlySet<string> permissions) => AdministratorPermissions.Any(permissions.Contains);

    /// <summary>Whether a person holding these permissions is in one of the groups.</summary>
    public static bool Covers(TwoStepGroups groups, IReadOnlySet<string> permissions)
    {
        if (groups.HasFlag(TwoStepGroups.Everyone)) return true;
        if (groups.HasFlag(TwoStepGroups.Administrators) && IsAdministrator(permissions)) return true;
        if (groups.HasFlag(TwoStepGroups.Approvers) && (permissions.Contains(Permissions.PurchasingApprove) || permissions.Contains(Permissions.PurchasingApproveRequests))) return true;
        return groups.HasFlag(TwoStepGroups.Buyers) && permissions.Contains(Permissions.PurchasingCreate);
    }

    /// <summary>The organization's groups.</summary>
    public static async Task<TwoStepGroups> GroupsAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) =>
        (await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Settings).FirstOrDefaultAsync(ct))?.Security.RequireTwoStepFor ?? TwoStepGroups.None;

    /// <summary>Whether this person must use two-step. Service accounts (API keys) and the support account never do.</summary>
    public static async Task<bool> RequiredAsync(CmmsDbContext db, PermissionService perms, AppUser user, CancellationToken ct)
    {
        if (user.IsServiceAccount || user.IsSupportAccount) return false;
        var groups = await GroupsAsync(db, user.TenantId, ct);
        if (groups == TwoStepGroups.None) return false;
        return groups.HasFlag(TwoStepGroups.Everyone) || Covers(groups, await perms.GetAsync(user.Id));
    }

    /// <summary>The active people these groups cover: how many still have to set it up and how many already have.</summary>
    public static async Task<(int Asked, int Already)> PreviewAsync(CmmsDbContext db, TwoStepGroups groups, CancellationToken ct)
    {
        if (groups == TwoStepGroups.None) return (0, 0);
        var tenantId = db.CurrentTenantId;
        var people = await db.Users.AsNoTracking().People().Where(u => u.TenantId == tenantId && u.IsActive && u.AnonymisedAt == null)
            .Select(u => new { u.Id, u.TwoStepEnabledAt, u.ProtectedTotpSecret, u.RecoveryCodeHashes }).ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToList();
        // Two-step as the sign-in gate and the Overview mean it (SignInGate.HasTwoStepAsync): a passkey-only person has it too (E6).
        var passkeys = (await db.Set<IdentityUserPasskey<Guid>>().AsNoTracking().Where(p => ids.Contains(p.UserId)).Select(p => p.UserId).Distinct().ToListAsync(ct)).ToHashSet();
        var links = (await db.UserRoles.AsNoTracking().Where(r => ids.Contains(r.UserId)).Select(r => new { r.UserId, r.RoleId }).ToListAsync(ct)).ToLookup(l => l.UserId, l => l.RoleId);
        // The system Administrator role always holds every permission, including those later releases add.
        var roles = await db.Roles.AsNoTracking().Select(r => new { r.Id, r.IsSystem, r.Permissions }).ToDictionaryAsync(r => r.Id, ct);
        int asked = 0, already = 0;
        foreach (var p in people)
        {
            var held = links[p.Id].Select(id => roles.GetValueOrDefault(id)).Where(r => r is not null).ToList();
            var set = held.Any(r => r!.IsSystem) ? Permissions.All.Select(x => x.Code).ToHashSet() : held.SelectMany(r => r!.Permissions).ToHashSet();
            if (!Covers(groups, set)) continue;
            var has = p.TwoStepEnabledAt is not null || p.ProtectedTotpSecret is not null || p.RecoveryCodeHashes.Count > 0 || passkeys.Contains(p.Id);
            if (has) already++; else asked++;
        }
        return (asked, already);
    }
}
