using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// E-mailed links for choosing a password (0.29.4): an invitation (7 days) for someone who never set one, a reset (1 hour) for someone
/// who forgot theirs. The token is random and only its hash is kept (as for the sign-up link, <see cref="SignUpConfirmation"/>); a link
/// works once, and a new link for the same person ends their earlier ones.
/// </summary>
public static class PasswordLinks
{
    public static readonly TimeSpan InviteLife = TimeSpan.FromDays(7);
    public static readonly TimeSpan ResetLife = TimeSpan.FromHours(1);

    public static TimeSpan Life(PasswordLinkPurpose purpose) => purpose == PasswordLinkPurpose.Invite ? InviteLife : ResetLife;

    /// <summary>
    /// Adds a new link for <paramref name="user"/> to <paramref name="db"/> and returns its token (the caller saves, together with the
    /// e-mail that carries it). The person's earlier unused links are marked used, so only the latest e-mail works.
    /// </summary>
    public static async Task<string> IssueAsync(CmmsDbContext db, AppUser user, PasswordLinkPurpose purpose, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var old in await db.PasswordLinks.IgnoreQueryFilters().Where(l => l.UserId == user.Id && l.UsedAt == null).ToListAsync(ct)) old.UsedAt = now;
        var token = SignUpConfirmation.NewToken();
        db.PasswordLinks.Add(new PasswordLink
        {
            TenantId = user.TenantId, UserId = user.Id, Purpose = purpose, TokenHash = SignUpConfirmation.Hash(token), CreatedAt = now, ExpiresAt = now + Life(purpose),
        });
        return token;
    }

    /// <summary>How long after one link a person's next anonymous request (Forgot password) is answered with silence (0.30.0).</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(5);

    /// <summary>True when a link was made for this person less than 5 minutes ago (any link, by <see cref="PasswordLink.CreatedAt"/>).</summary>
    public static Task<bool> CoolingDownAsync(CmmsDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.PasswordLinks.IgnoreQueryFilters().AsNoTracking().AnyAsync(l => l.UserId == userId && l.CreatedAt > now - Cooldown, ct);

    /// <summary>Ends every unused link of a person (at once, not with the caller's save): their address, status or password changed, so links e-mailed before no longer count.</summary>
    public static Task<int> EndAllAsync(CmmsDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.PasswordLinks.IgnoreQueryFilters().Where(l => l.UserId == userId && l.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, (DateTimeOffset?)now), ct);

    /// <summary>The link a token belongs to if it is still unused and unexpired, whichever organization it is in; null otherwise.</summary>
    public static Task<PasswordLink?> FindAsync(CmmsDbContext db, string token, DateTimeOffset now)
    {
        var hash = SignUpConfirmation.Hash(token ?? "");
        return db.PasswordLinks.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(l => l.TokenHash == hash && l.UsedAt == null && l.ExpiresAt > now);
    }

    /// <summary>
    /// Whether this person can use a password link at all: an active, ordinary (not a service account, not anonymised) person of an
    /// organization that is switched on, not suspended and not still waiting for its sign-up e-mail check.
    /// </summary>
    public static async Task<bool> UsableAsync(CmmsDbContext db, AppUser? user, CancellationToken ct)
    {
        if (user is null || !user.IsActive || user.IsServiceAccount || user.IsSupportAccount || user.AnonymisedAt is not null) return false;
        return await db.Tenants.AsNoTracking().AnyAsync(t => t.Id == user.TenantId && t.IsActive && t.State < SubscriptionState.Suspended && t.SignUpPendingSince == null, ct);
    }
}
