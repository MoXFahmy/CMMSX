using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>What a person is for the plan's user limits (0.29.4).</summary>
public enum UserType { Requester = 1, Technician = 2, Office = 3 }

public sealed record SeatCounts(int Office, int Technicians, int Requesters);

/// <summary>
/// The plan's per-type user limits (0.29.4). A person's type comes from what their roles let them do: only requester permissions makes a requester,
/// only technician (or viewer) permissions a technician, anything beyond an office user. Inactive and anonymised people and service accounts don't
/// count; invited people (active, no password yet) do. A limit stops adding people to a type; it never deactivates anyone.
/// </summary>
public static class Seats
{
    public static readonly IReadOnlySet<string> RequesterPermissions = DefaultSet("Requester");
    public static readonly IReadOnlySet<string> TechnicianPermissions = DefaultSet("Technician", "Viewer");

    private static HashSet<string> DefaultSet(params string[] roles) =>
        TenantProvisioning.DefaultRoles.Where(r => roles.Contains(r.Name)).SelectMany(r => r.Permissions).ToHashSet();

    /// <summary>The type the permissions add up to; no permissions at all is a requester.</summary>
    public static UserType Classify(IEnumerable<string> permissions)
    {
        var all = permissions.ToHashSet();
        if (all.IsSubsetOf(RequesterPermissions)) return UserType.Requester;
        return all.IsSubsetOf(TechnicianPermissions) ? UserType.Technician : UserType.Office;
    }

    /// <summary>One counted person: their roles' ids and the permissions each gives.</summary>
    private sealed record Seat(Guid? UserId, IReadOnlyCollection<Guid> RoleIds);

    private sealed record Snapshot(List<Seat> Seats, Dictionary<Guid, List<string>> RolePermissions, int? OfficeLimit, int? TechnicianLimit);

    private static async Task<Snapshot> LoadAsync(CmmsDbContext db, CancellationToken ct)
    {
        var tenantId = db.CurrentTenantId;
        var people = await db.Users.AsNoTracking().People()
            .Where(u => u.TenantId == tenantId && u.IsActive && u.AnonymisedAt == null).Select(u => u.Id).ToListAsync(ct);
        var links = await db.UserRoles.AsNoTracking().Where(r => people.Contains(r.UserId)).Select(r => new { r.UserId, r.RoleId }).ToListAsync(ct);
        var byPerson = links.ToLookup(l => l.UserId, l => l.RoleId);
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Permissions, ct);
        var limits = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => new { t.OfficeUserLimit, t.TechnicianLimit }).FirstOrDefaultAsync(ct);
        return new Snapshot([.. people.Select(p => new Seat(p, byPerson[p].ToList()))], roles, limits?.OfficeUserLimit, limits?.TechnicianLimit);
    }

    private static SeatCounts Count(IEnumerable<Seat> seats, Dictionary<Guid, List<string>> rolePermissions)
    {
        int office = 0, technicians = 0, requesters = 0;
        foreach (var seat in seats)
            switch (Classify(seat.RoleIds.SelectMany(r => rolePermissions.GetValueOrDefault(r) ?? [])))
            {
                case UserType.Office: office++; break;
                case UserType.Technician: technicians++; break;
                default: requesters++; break;
            }
        return new SeatCounts(office, technicians, requesters);
    }

    public static async Task<SeatCounts> CountAsync(CmmsDbContext db, CancellationToken ct)
    {
        var s = await LoadAsync(db, ct);
        return Count(s.Seats, s.RolePermissions);
    }

    /// <summary>The organization's limits (null = no limit), with the counts, for Settings › Users.</summary>
    public static async Task<(SeatCounts Counts, int? OfficeLimit, int? TechnicianLimit)> StateAsync(CmmsDbContext db, CancellationToken ct)
    {
        var s = await LoadAsync(db, ct);
        return (Count(s.Seats, s.RolePermissions), s.OfficeLimit, s.TechnicianLimit);
    }

    /// <summary>
    /// Refuses adding or changing a person when it would put a type over its limit. <paramref name="userId"/> is null for a new person; the
    /// person's own seat is taken out before the new one is counted, so editing someone who already holds a seat is never a rise.
    /// </summary>
    public static async Task<string?> PersonProblemAsync(CmmsDbContext db, Guid? userId, bool active, IReadOnlyCollection<Guid> roleIds, CancellationToken ct)
    {
        var s = await LoadAsync(db, ct);
        var before = Count(s.Seats, s.RolePermissions);
        var after = Count(s.Seats.Where(x => userId is null || x.UserId != userId).Concat(active ? [new Seat(userId, roleIds)] : []), s.RolePermissions);
        return Problem(before, after, s, roleEdit: false);
    }

    /// <summary>Refuses a role's new permissions when they would move enough of its people into a type to put it over its limit.</summary>
    public static async Task<string?> RoleProblemAsync(CmmsDbContext db, Guid roleId, IReadOnlyCollection<string> permissions, CancellationToken ct)
    {
        var s = await LoadAsync(db, ct);
        var before = Count(s.Seats, s.RolePermissions);
        var changed = new Dictionary<Guid, List<string>>(s.RolePermissions) { [roleId] = [.. permissions] };
        return Problem(before, Count(s.Seats, changed), s, roleEdit: true);
    }

    private static string? Problem(SeatCounts before, SeatCounts after, Snapshot s, bool roleEdit)
    {
        if (after.Office > before.Office && s.OfficeLimit is { } o && after.Office > o)
            return roleEdit
                ? after.Office - before.Office == 1 ? $"This change would make 1 more person an office user, and your plan includes {o}. Ask CWorks to add more."
                    : $"This change would make {after.Office - before.Office} more people office users, and your plan includes {o}. Ask CWorks to add more."
                : o == 1 ? "Your plan includes 1 office user. Ask CWorks to add more." : $"Your plan includes {o} office users. Ask CWorks to add more.";
        if (after.Technicians > before.Technicians && s.TechnicianLimit is { } t && after.Technicians > t)
            return roleEdit
                ? after.Technicians - before.Technicians == 1 ? $"This change would make 1 more person a technician, and your plan includes {t}. Ask CWorks to add more."
                    : $"This change would make {after.Technicians - before.Technicians} more people technicians, and your plan includes {t}. Ask CWorks to add more."
                : t == 1 ? "Your plan includes 1 technician. Ask CWorks to add more." : $"Your plan includes {t} technicians. Ask CWorks to add more.";
        return null;
    }

    public static void MapSeatEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/users/seats", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var (c, officeLimit, technicianLimit) = await StateAsync(db, ct);
            return new { office = c.Office, officeLimit, technicians = c.Technicians, technicianLimit, requesters = c.Requesters };
        }).WithTags("Users").RequirePermission(Permissions.UsersManage);
}
