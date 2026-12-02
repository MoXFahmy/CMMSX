using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Settings › Security › Overview (0.30.0): who has two-step, who runs the organization, which API keys are old, who has gone quiet,
/// who is signed in without the two-step a rule asks for, and when the access review is due.
/// </summary>
public static class SecurityOverview
{
    public const string OnlyEverySite = "Only administrators who see every site can open this page.";

    /// <summary>An API key made this long ago is flagged. An account unused this long, or an invitation unused for <see cref="InvitationDays"/>, is listed.</summary>
    public const int OldKeyDays = 90, InactiveDays = 90, InvitationDays = 30;

    /// <summary>The access review is due this many months after its last sign-off (D1: never before the first).</summary>
    public const int ReviewMonths = 3;

    public sealed record PersonRef(Guid Id, string Name);

    private sealed record Person(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset? LastSignInAt, DateTimeOffset? InvitedAt, bool Pending, bool TwoStep, HashSet<string> Permissions);

    public static bool Limited(HttpContext http) => Access.Of(http) is { Limited: true };

    public static IResult Refused() => Results.Problem(title: Translator.T(OnlyEverySite), statusCode: StatusCodes.Status403Forbidden);

    /// <summary>The active people who can sign in (not service accounts, deactivated or anonymised), with whether each has two-step. Same meaning as <see cref="SignInGate.HasTwoStepAsync"/>, for many at once.</summary>
    private static async Task<List<Person>> PeopleAsync(CmmsDbContext db, PermissionService perms, CancellationToken ct)
    {
        var tenantId = db.CurrentTenantId;
        var rows = await db.Users.AsNoTracking().People().Where(u => u.TenantId == tenantId && u.IsActive && u.AnonymisedAt == null)
            .OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName, u.CreatedAt, u.LastLoginAt, u.InvitedAt, Pending = u.PasswordHash == null, u.TwoStepEnabledAt, u.ProtectedTotpSecret, u.RecoveryCodeHashes }).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var passkeys = (await db.Set<IdentityUserPasskey<Guid>>().AsNoTracking().Where(p => ids.Contains(p.UserId)).Select(p => p.UserId).Distinct().ToListAsync(ct)).ToHashSet();
        var people = new List<Person>(rows.Count);
        foreach (var r in rows)
        {
            var twoStep = r.TwoStepEnabledAt is not null || r.ProtectedTotpSecret is not null || r.RecoveryCodeHashes.Count > 0 || passkeys.Contains(r.Id);
            people.Add(new Person(r.Id, r.FullName, r.CreatedAt, r.LastLoginAt, r.InvitedAt, r.Pending, twoStep, await perms.GetAsync(r.Id)));
        }
        return people;
    }

    /// <summary>The people signed in now (a session not signed out or run out) whom a ticked rule covers but who have no two-step.</summary>
    private static async Task<List<PersonRef>> SignedInWithoutTwoStepAsync(CmmsDbContext db, List<Person> people, TwoStepGroups groups, DateTimeOffset now, CancellationToken ct)
    {
        if (groups == TwoStepGroups.None) return [];
        var uncovered = people.Where(p => !p.TwoStep && TwoStepRules.Covers(groups, p.Permissions)).ToList();
        if (uncovered.Count == 0) return [];
        var ids = uncovered.Select(p => p.Id).ToList();
        var signedIn = (await db.UserSessions.AsNoTracking()
            .Where(s => ids.Contains(s.UserId) && s.RevokedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now) && (s.NotAfter == null || s.NotAfter > now))
            .Select(s => s.UserId).Distinct().ToListAsync(ct)).ToHashSet();
        return [.. uncovered.Where(p => signedIn.Contains(p.Id)).Select(p => new PersonRef(p.Id, p.Name))];
    }

    public static async Task<object> BuildAsync(CmmsDbContext db, PermissionService perms, DateTimeOffset now, CancellationToken ct)
    {
        var groups = await TwoStepRules.GroupsAsync(db, db.CurrentTenantId!.Value, ct);
        var people = await PeopleAsync(db, perms, ct);

        var missingByGroup = new List<object>();
        foreach (var name in TwoStepRules.ToNames(groups))
        {
            var group = TwoStepRules.Parse([name])!.Value;
            missingByGroup.Add(new { group = name, people = people.Where(p => !p.TwoStep && TwoStepRules.Covers(group, p.Permissions)).Select(p => new PersonRef(p.Id, p.Name)).ToList() });
        }

        var admins = people.Where(p => TwoStepRules.IsAdministrator(p.Permissions)).Select(p => new { id = p.Id, name = p.Name, twoStep = p.TwoStep, lastSignInAt = p.LastSignInAt }).ToList();

        var keys = await db.ApiKeys.AsNoTracking().Where(k => k.RevokedAt == null).OrderBy(k => k.CreatedAt).ToListAsync(ct);
        var accounts = await db.Users.AsNoTracking().Where(u => u.TenantId == db.CurrentTenantId && u.IsServiceAccount).Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var oldBefore = now.AddDays(-OldKeyDays);
        var apiKeys = keys.Select(k => new
        {
            id = k.Id, name = k.Name, prefix = k.Prefix, serviceAccount = accounts.GetValueOrDefault(k.ServiceAccountId), createdAt = k.CreatedAt,
            lastUsedAt = k.LastUsedAt, expiresAt = k.ExpiresAt, old = k.CreatedAt < oldBefore,
        }).ToList();

        // An invitation that was never used is listed by that; a person never signed in to and never invited counts from when the account was made.
        var quiet = now.AddDays(-InactiveDays);
        var unusedInvitation = now.AddDays(-InvitationDays);
        var inactive = new List<object>();
        foreach (var p in people)
        {
            // Unused = invited and no password chosen yet (the Users list's own test); someone who chose one but never signed in counts as quiet from when the account was made.
            if (p.LastSignInAt is null && p.Pending && p.InvitedAt is { } invited)
            {
                if (invited < unusedInvitation) inactive.Add(new { id = p.Id, name = p.Name, lastSignInAt = (DateTimeOffset?)null, invitedAt = (DateTimeOffset?)invited, kind = "invitation" });
            }
            else if ((p.LastSignInAt ?? p.CreatedAt) < quiet)
                inactive.Add(new { id = p.Id, name = p.Name, lastSignInAt = p.LastSignInAt, invitedAt = p.InvitedAt, kind = "no-sign-in" });
        }

        return new
        {
            twoStep = new { people = people.Count, @using = people.Count(p => p.TwoStep), missingByGroup },
            administrators = admins,
            apiKeys,
            inactive,
            signedInWithoutTwoStep = await SignedInWithoutTwoStepAsync(db, people, groups, now, ct),
            accessReview = await AccessReviewAsync(db, now, ct),
            // 0.30.1: the hidden CWorks support account's id (null until the first visit), for the Settings > Security line.
            supportAccountId = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.TenantId == db.CurrentTenantId && u.IsSupportAccount).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct),
        };
    }

    /// <summary>
    /// Due three months after the last sign-off, by the organization's own date (R58: <see cref="AccessReviews.DueOn"/>, the one rule the reminder uses too).
    /// An organization that never reviewed is not overdue: reminders start after the first sign-off.
    /// </summary>
    private static async Task<object> AccessReviewAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var last = await db.AccessReviews.AsNoTracking().Where(r => r.SignedOffAt != null).MaxAsync(r => r.SignedOffAt, ct);
        if (last is not { } at) return new { lastSignedOffAt = (DateTimeOffset?)null, dueOn = (DateOnly?)null, overdue = false };
        var zone = await OrganizationTime.ZoneOfAsync(db, ct);
        var due = AccessReviews.DueOn(at, zone);
        return new { lastSignedOffAt = (DateTimeOffset?)at, dueOn = (DateOnly?)due, overdue = OrganizationTime.Today(now, zone) > due };
    }

    /// <summary>Ends every session of the people the overview lists as signed in without the two-step a rule asks for; one activity entry each, except the caller (R56). Returns how many people.</summary>
    public static async Task<int> SignOutUncoveredAsync(CmmsDbContext db, PermissionService perms, IMemoryCache cache, Guid? except, DateTimeOffset now, CancellationToken ct)
    {
        var groups = await TwoStepRules.GroupsAsync(db, db.CurrentTenantId!.Value, ct);
        var who = await SignedInWithoutTwoStepAsync(db, await PeopleAsync(db, perms, ct), groups, now, ct);
        // R56: never the administrator who pressed it; they stay listed and set up two-step themselves.
        who = [.. who.Where(p => p.Id != except)];
        foreach (var p in who)
        {
            await Sessions.RevokeAsync(db, cache, db.UserSessions.Where(s => s.UserId == p.Id), ct);
            AuditLog.Event(db, "AppUser", p.Id, "SignedOutEverywhere");
        }
        await db.SaveChangesAsync(ct);
        return who.Count;
    }
}
