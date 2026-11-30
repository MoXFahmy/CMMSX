using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Sign-ups never confirmed (0.29.0) are removed after <see cref="Keep"/>: every row their organization has, in every table, then the
/// organization itself. The address is then free to sign up again, and the old link fails like any used one.
/// </summary>
public static class PendingSignUps
{
    /// <summary>How long an organization waits for its owner's e-mail link before it is removed.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);

    /// <summary>
    /// Removes each organization whose sign-up has been pending since before <paramref name="now"/> minus <see cref="Keep"/>, each in one
    /// transaction of its own, and writes one <c>PendingSignUpRemoved</c> line per organization (its id only: no name, no address).
    /// One that can't be removed doesn't stop the others; the failures are thrown together at the end. Returns how many were removed.
    /// </summary>
    public static async Task<int> PurgeAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct, ILogger? log = null)
    {
        var cutoff = now - Keep;
        var due = await db.Tenants.AsNoTracking().Where(t => t.SignUpPendingSince != null && t.SignUpPendingSince < cutoff)
            .OrderBy(t => t.SignUpPendingSince).Select(t => t.Id).ToListAsync(ct);
        if (due.Count == 0) return 0;
        var removed = 0;
        List<Exception>? failed = null;
        foreach (var id in due)
        {
            try
            {
                if (!await RemoveAsync(db, id, cutoff, ct)) continue;
                removed++;
                log?.LogInformation("PendingSignUpRemoved {TenantId}", id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                (failed ??= []).Add(new InvalidOperationException($"Couldn't remove unconfirmed organization {id}.", ex));
            }
        }
        if (failed is not null) throw new AggregateException($"{failed.Count} unconfirmed organization(s) couldn't be removed; {removed} were.", failed);
        return removed;
    }

    /// <summary>
    /// One organization, in one transaction (<see cref="OrganizationEraser.EraseAsync"/>). Its row is claimed first, still pending and still old
    /// enough (so one confirmed meanwhile is left alone); that write holds the row to the end, so a link used at the same moment either confirmed it
    /// first or finds it gone.
    /// </summary>
    private static Task<bool> RemoveAsync(CmmsDbContext db, Guid tenantId, DateTimeOffset cutoff, CancellationToken ct) =>
        OrganizationEraser.EraseAsync(db, tenantId, async tk => await db.Tenants
            .Where(t => t.Id == tenantId && t.SignUpPendingSince != null && t.SignUpPendingSince < cutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.SignUpTokenHash, (string?)null), tk) > 0, ct);
}
