using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Support;

/// <summary>One CWorks support visit as an access review lists it (0.30.1): who, when, why and how many changes they made.</summary>
public sealed record ReviewVisit(string OperatorName, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string? Reason, int Changes);

/// <summary>
/// Telling the client about CWorks support visits (0.30.1, spec §6.5): the e-mail to its administrators (at most one a day), and the visits an
/// access review lists.
/// </summary>
public static class SupportNotice
{
    public const string EventKey = "support.visit";

    /// <summary>How far back a first review looks when no review was signed off before it.</summary>
    public const int FirstReviewDays = 90;

    /// <summary>
    /// A system e-mail to the active people who hold <c>settings.manage</c> that CWorks support opened the organization (each in their own
    /// language, else the organization's). None for an internal organization, one still in setup, or when an e-mail about a visit was already queued
    /// the same day in its time zone. <paramref name="db"/> is bound to the organization; the e-mails are saved here.
    /// </summary>
    public static async Task QueueAsync(CmmsDbContext db, EmailOutbox outbox, Tenant tenant, string operatorName, string? reason, DateTimeOffset at, CancellationToken ct)
    {
        if (!outbox.Available || tenant.Kind == PlanKind.Internal || tenant.SetupSince != null) return;
        var zone = tenant.Settings.TimeZone;
        var today = SubscriptionRules.Today(zone, at);
        // One a day counts e-mails, not visits: a visit whose e-mail failed to queue must not silence the rest of the day.
        var sent = await db.OutboundEmails.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.TenantId == tenant.Id && e.EventKey == EventKey && e.CreatedAt >= at.AddDays(-2) && e.CreatedAt <= at.AddDays(2))
            .Select(e => e.CreatedAt).ToListAsync(ct);
        if (sent.Any(c => SubscriptionRules.Today(zone, c) == today)) return;

        var ids = await EmailOutbox.UserIdsWithPermissionAsync(db, Permissions.SettingsManage, ct);
        var admins = await db.Users.AsNoTracking().People()
            .Where(u => ids.Contains(u.Id) && u.IsActive && u.AnonymisedAt == null)
            .Select(u => new EmailRecipient(u.Email, u.FullName, u.Id)).ToListAsync(ct);
        await outbox.QueueAsync(db, new FixedTenantContext(tenant.Id, source: "Job"), EventKey, admins,
            org => EmailTemplates.SupportVisitStarted(org, operatorName, at, reason, zone), "Tenant", tenant.Id, ct,
            ignoreToggles: true, ignoreEnabled: true, keepActor: true, system: true);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The visits that began between <paramref name="from"/> and <paramref name="to"/>, oldest first, each with the number of changes the support
    /// account made in it: its activity-log entries under the visit's own name ("CWorks (operator)") from the visit's start to its end (or
    /// <paramref name="to"/>), not counting the visit's own start and end lines. <paramref name="db"/> is bound to the organization.
    /// </summary>
    public static async Task<List<ReviewVisit>> ReviewVisitsAsync(CmmsDbContext db, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var tenantId = db.CurrentTenantId!.Value;
        var visits = await db.SupportVisits.IgnoreQueryFilters().AsNoTracking()
            .Where(v => v.TenantId == tenantId && v.StartedAt >= from && v.StartedAt <= to).OrderBy(v => v.StartedAt).ToListAsync(ct);
        if (visits.Count == 0) return [];
        var account = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.TenantId == tenantId && u.IsSupportAccount).Select(u => u.Id).FirstOrDefaultAsync(ct);
        var result = new List<ReviewVisit>();
        foreach (var v in visits)
        {
            var until = v.EndedAt ?? to;
            var actor = SupportAccounts.ActorName(v.OperatorName);
            var changes = await db.AuditEntries.IgnoreQueryFilters().AsNoTracking().CountAsync(a => a.TenantId == tenantId && a.UserId == account && a.UserName == actor
                && a.Timestamp >= v.StartedAt && a.Timestamp <= until && a.Action != "SupportVisitStarted" && a.Action != "SupportVisitEnded", ct);
            result.Add(new ReviewVisit(v.OperatorName, v.StartedAt, v.EndedAt, v.Reason, changes));
        }
        return result;
    }
}
