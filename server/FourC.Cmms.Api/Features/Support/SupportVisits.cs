using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features.Support;

/// <summary>What a request on a support session is (0.30.1): its visit, and the name its changes are recorded under ("CWorks (Mona)").</summary>
public sealed record SupportRequest(Guid VisitId, string ActorName);

/// <summary>
/// CWorks support visits (0.30.1, spec §6.3): a console operator working inside a client organization as its hidden support account. The
/// console's Open client starts one (<see cref="SignInGate.StartSupportVisitAsync"/>); <see cref="Sessions.ValidateAsync"/> marks every
/// request of its session with <see cref="ItemKey"/> and <see cref="VisitHeader"/>; <see cref="EndAsync"/> ends it, however it ends.
/// </summary>
public static class SupportVisits
{
    /// <summary>The request item (a <see cref="SupportRequest"/>) set on every request of a support session.</summary>
    public const string ItemKey = "cmx.support";

    /// <summary>
    /// The response header every request of a support session carries: the visit's id. The browser holds one client sign-in, so after Open
    /// another client a tab still showing the first visit sees a different id and reloads instead of saving into the wrong organization.
    /// </summary>
    public const string VisitHeader = "X-Support-Visit";

    /// <summary>This request's support visit, or null for anyone else's request.</summary>
    public static SupportRequest? Of(HttpContext http) => http.Items.TryGetValue(ItemKey, out var item) ? item as SupportRequest : null;

    private sealed record Open(Guid Id, Guid TenantId, Guid OperatorId, string OperatorName, DateTimeOffset StartedAt, Guid? UserSessionId);

    /// <summary>
    /// Ends the open visits among <paramref name="which"/> (<paramref name="how"/>: one of <see cref="SupportVisitEnds"/>): each gets its end
    /// time and reason, its client session is signed out, and the end goes in both logs: <c>SupportVisitEnded</c> in the client's activity log
    /// under the visit's actor name and <c>ClientVisitEnded</c> in the operator log, each with how it ended and its length in minutes. A visit
    /// already ended (here, or by another request at the same moment) is skipped and writes nothing. <paramref name="db"/> must see the
    /// visits' organizations (bound to the one organization, or to none); it is saved, with anything else the caller left pending in it.
    /// </summary>
    public static async Task EndAsync(CmmsDbContext db, IMemoryCache cache, IQueryable<SupportVisit> which, string how, CancellationToken ct)
    {
        var open = await which.AsNoTracking().Where(v => v.EndedAt == null)
            .Select(v => new Open(v.Id, v.TenantId, v.OperatorId, v.OperatorName, v.StartedAt, v.UserSessionId)).ToListAsync(ct);
        if (open.Count == 0) return;
        var clientIds = open.Select(v => v.TenantId).Distinct().ToList();
        var clients = await db.Tenants.AsNoTracking().Where(t => clientIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var accounts = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.IsSupportAccount && clientIds.Contains(u.TenantId))
            .ToDictionaryAsync(u => u.TenantId, u => u.Id, ct);
        var lines = new List<object>();
        var ended = await db.InTransactionAsync(async tk =>
        {
            // A retry starts again from what is saved: the lines of a failed attempt are dropped, its claims were rolled back.
            foreach (var line in lines) db.Entry(line).State = EntityState.Detached;
            lines.Clear();
            var now = DateTimeOffset.UtcNow;
            var sessions = new List<Guid>();
            foreach (var v in open)
            {
                // Claimed only while still open, so two requests ending the same visit write its end once.
                var claimed = await db.SupportVisits.IgnoreQueryFilters().Where(x => x.Id == v.Id && x.EndedAt == null)
                    .ExecuteUpdateAsync(x => x.SetProperty(s => s.EndedAt, now).SetProperty(s => s.EndedHow, how), tk);
                if (claimed == 0) continue;
                var minutes = (int)Math.Round((now - v.StartedAt).TotalMinutes, MidpointRounding.AwayFromZero);
                if (accounts.TryGetValue(v.TenantId, out var account))
                    lines.Add(AuditLog.Event(db, "AppUser", account, "SupportVisitEnded", new { how, minutes }, v.TenantId, account, SupportAccounts.ActorName(v.OperatorName))!);
                lines.Add(OperatorLog.Add(db, v.OperatorName, v.OperatorId, "ClientVisitEnded", v.TenantId, clients.GetValueOrDefault(v.TenantId), new { how, minutes }));
                if (v.UserSessionId is { } sid) sessions.Add(sid);
            }
            await db.SaveChangesAsync(tk);
            return sessions;
        }, ct);
        if (ended.Count > 0) await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => ended.Contains(s.Id)), ct);
    }
}
