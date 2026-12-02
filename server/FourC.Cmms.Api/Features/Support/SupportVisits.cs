using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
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
    /// The response header every request of a support session carries: the visit's id, for diagnosis and tests only; the web doesn't read it.
    /// An old tab is stopped before anything runs by <see cref="SupportVisitGuard"/> (its <c>X-Expected-Visit</c> and <c>X-Expected-User</c>
    /// request headers), so it reloads instead of saving into the wrong organization.
    /// </summary>
    public const string VisitHeader = "X-Support-Visit";

    /// <summary>What support is told while a 4CSQL import runs into the client (423, <see cref="ImportRunningCode"/>): it can look, not change.</summary>
    public const string ImportRunning = "A 4CSQL import is running into this organization. Changes open when it ends.";
    public const string ImportRunningCode = "support-import-running";

    /// <summary>Why "Send me a test e-mail" is refused in a visit: the support account has no address to send it to.</summary>
    public const string NoTestEmail = "CWorks support has no e-mail address to send a test to. Ask one of the organization's administrators to send it.";

    /// <summary>Why saving the client's allowed networks in a visit needs the tick (<c>confirmClientNetworks</c>).</summary>
    public const string ConfirmClientNetworks = "Confirm that this list includes the client's office networks.";

    /// <summary>
    /// The operators now inside the organization (the banner, 0.30.1): the open visits whose console session can still be used
    /// (<see cref="Check.StaleEnd"/> is null: console session usable, operator active, client session not over, client open), by name, each once, in order.
    /// </summary>
    public static async Task<string[]> ActiveNamesAsync(CmmsDbContext db, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var open = await Checks(db, db.SupportVisits.IgnoreQueryFilters().Where(v => v.TenantId == tenantId && v.EndedAt == null)).ToListAsync(ct);
        return open.Where(v => v.StaleEnd(now) is null).Select(v => v.OperatorName).Distinct().Order(StringComparer.CurrentCulture).ToArray();
    }

    /// <summary>Whether a 4CSQL import is running into the organization (starting, running or stopping; a check, or one still waiting, is not).</summary>
    public static Task<bool> ImportRunningAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) =>
        db.LegacyImportJobs.IgnoreQueryFilters().AnyAsync(j => j.TenantId == tenantId && j.Kind == LegacyJobKind.Import
            && (j.Status == LegacyJobStatus.Starting || j.Status == LegacyJobStatus.Running || j.Status == LegacyJobStatus.Stopping), ct);

    /// <summary>This request's support visit, or null for anyone else's request.</summary>
    public static SupportRequest? Of(HttpContext http) => http.Items.TryGetValue(ItemKey, out var item) ? item as SupportRequest : null;

    /// <summary>
    /// What decides whether a visit goes on (spec §6.3), read in one query (<see cref="Checks"/>): the visit; its client session (<c>Session…</c>,
    /// null when that row is gone); the console session it was opened from (<c>Console…</c>, null when that row is gone); whether its operator is
    /// still active and when they last finished setting up their sign-in; and whether the client is still open to it: switched on, below
    /// Suspended and not being deleted. A visit skips the client's network rule entirely, "can't tell" included: only CWorks' own list counts.
    /// </summary>
    public sealed record Check(Guid Id, string OperatorName, Guid OperatorSessionId, DateTimeOffset? EndedAt,
        Guid? UserSessionId, bool SessionFound, DateTimeOffset? SessionRevokedAt, DateTimeOffset? SessionExpiresAt,
        DateTimeOffset? ConsoleRevokedAt, DateTimeOffset? ConsoleExpiresAt, DateTimeOffset? ConsoleLastSeenAt, DateTimeOffset? ConsoleCreatedAt,
        bool OperatorActive, DateTimeOffset? OperatorSetUpAt, bool ClientAvailable)
    {
        /// <summary>
        /// Whether the console session can still be used at <paramref name="now"/>, as the console itself judges it (<see cref="OperatorAuth.Usable"/>):
        /// there, not signed out, inside its 8 hours, used in the last 30 minutes (in the console or in the client), and its operator still active.
        /// </summary>
        public bool ConsoleUsable(DateTimeOffset now) =>
            OperatorActive && ConsoleExpiresAt is { } expires && ConsoleLastSeenAt is { } seen && OperatorAuth.Usable(ConsoleRevokedAt, expires, seen, now);

        /// <summary>
        /// How the visit ends when its console session can't be used: <see cref="SupportVisitEnds.OperatorChanged"/> when the operator was
        /// deactivated or their sign-in was reset since that session began (a reset clears their setup, and a new setup comes after it),
        /// else <see cref="SupportVisitEnds.ConsoleSessionEnded"/>.
        /// </summary>
        public string ConsoleEnd => !OperatorActive || OperatorSetUpAt is null || ConsoleCreatedAt is { } began && OperatorSetUpAt > began
            ? SupportVisitEnds.OperatorChanged
            : SupportVisitEnds.ConsoleSessionEnded;

        /// <summary>Whether the visit's client session is over: signed out, run out or gone (a visit whose session isn't made yet is still opening).</summary>
        public bool SessionEnded(DateTimeOffset now) => UserSessionId is not null && (!SessionFound || SessionRevokedAt is not null || SessionExpiresAt <= now);

        /// <summary>
        /// How a visit that nobody is in to be refused ends (the hourly <see cref="CloseStaleAsync"/>), or null while it can go on. It is over when
        /// its client session is, when its console session can't be used, or when the client isn't open to it; the reason is the strongest
        /// evidence: <see cref="SupportVisitEnds.ClientUnavailable"/>, then the operator changed, then the console session ended.
        /// </summary>
        public string? StaleEnd(DateTimeOffset now) =>
            !SessionEnded(now) && ConsoleUsable(now) && ClientAvailable ? null : !ClientAvailable ? SupportVisitEnds.ClientUnavailable : ConsoleEnd;
    }

    /// <summary><see cref="Check"/> for each of <paramref name="which"/> (past the organization filters: a client request is checked before its organization is known).</summary>
    public static IQueryable<Check> Checks(CmmsDbContext db, IQueryable<SupportVisit> which) =>
        from v in which
        join u in db.UserSessions.IgnoreQueryFilters() on v.UserSessionId equals (Guid?)u.Id into clientSessions
        from u in clientSessions.DefaultIfEmpty()
        join s in db.OperatorSessions on v.OperatorSessionId equals s.Id into consoleSessions
        from s in consoleSessions.DefaultIfEmpty()
        join o in db.Operators on v.OperatorId equals o.Id into operators
        from o in operators.DefaultIfEmpty()
        select new Check(v.Id, v.OperatorName, v.OperatorSessionId, v.EndedAt,
            v.UserSessionId, u != null, u == null ? null : u.RevokedAt, u == null ? null : u.ExpiresAt,
            s == null ? null : s.RevokedAt, s == null ? null : (DateTimeOffset?)s.ExpiresAt, s == null ? null : (DateTimeOffset?)s.LastSeenAt,
            s == null ? null : (DateTimeOffset?)s.CreatedAt,
            o != null && o.IsActive, o == null ? null : o.TotpConfirmedAt,
            db.Tenants.Any(t => t.Id == v.TenantId && t.IsActive && t.State < SubscriptionState.Suspended) && !db.ClientDeletions.Any(d => d.ClientId == v.TenantId));

    /// <summary>
    /// The hourly closing (from <see cref="PlatformJobs"/>, "Closing ended support visits"): ends every open visit that is over but that no
    /// request was there to end (<see cref="Check.StaleEnd"/>), through <see cref="EndAsync"/>, so its end lines are written. This is the fallback:
    /// suspension ends its client's visits at once (<see cref="Subscriptions.ApplyAsync"/>), and the closing ends them only when that failed,
    /// or when the operator simply walks away. Safe to repeat: a visit already ended writes nothing. Returns how many visits it ended.
    /// </summary>
    public static async Task<int> CloseStaleAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var cache = sp.GetRequiredService<IMemoryCache>();
        await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
        var open = await Checks(db, db.SupportVisits.IgnoreQueryFilters().Where(v => v.EndedAt == null)).ToListAsync(ct);
        var ended = 0;
        foreach (var group in open.Select(v => (v.Id, How: v.StaleEnd(now))).Where(v => v.How is not null).GroupBy(v => v.How!))
        {
            var ids = group.Select(v => v.Id).ToList();
            ended += await EndAsync(db, cache, db.SupportVisits.IgnoreQueryFilters().Where(v => ids.Contains(v.Id)), group.Key, ct);
        }
        return ended;
    }

    /// <summary>
    /// Runs <paramref name="open"/> (the console's Open client sign-in) for the saved visit <paramref name="visitId"/>. If it fails for any
    /// reason, a cancelled request included, the visit is ended as <see cref="SupportVisitEnds.OpenFailed"/> so it is not left open with no
    /// session; that end runs on its own platform context and ignores the request's cancellation. A failure of that end is logged (ids only)
    /// and the first error is rethrown.
    /// </summary>
    public static async Task OpenOrEndAsync(IServiceProvider sp, IMemoryCache cache, Guid visitId, Func<Task> open)
    {
        try { await open(); }
        catch
        {
            try
            {
                await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
                await EndAsync(db, cache, db.SupportVisits.IgnoreQueryFilters().Where(v => v.Id == visitId), SupportVisitEnds.OpenFailed, CancellationToken.None);
            }
            catch (Exception end)
            {
                sp.GetRequiredService<ILoggerFactory>().CreateLogger("SupportVisits").LogError("SupportVisitOpenEndFailed {VisitId} ({Error})", visitId, end.GetType().Name);
            }
            throw;
        }
    }

    private sealed record Open(Guid Id, Guid TenantId, Guid OperatorId, string OperatorName, DateTimeOffset StartedAt, Guid? UserSessionId);

    /// <summary>
    /// Ends the open visits among <paramref name="which"/> (<paramref name="how"/>: one of <see cref="SupportVisitEnds"/>): each gets its end
    /// time and reason, its client session is signed out, and the end goes in both logs: <c>SupportVisitEnded</c> in the client's activity log
    /// under the visit's actor name and <c>ClientVisitEnded</c> in the operator log, each with how it ended and its length in minutes. A visit
    /// already ended (here, or by another request at the same moment) is skipped and writes nothing. An organization whose deletion has
    /// started (0.29.7) gets no line of its own while its rows go: the operator log keeps the end. <paramref name="db"/> must see the
    /// visits' organizations (bound to the one organization, or to none); it is saved, with anything else the caller left pending in it.
    /// Returns how many visits it ended.
    /// </summary>
    public static async Task<int> EndAsync(CmmsDbContext db, IMemoryCache cache, IQueryable<SupportVisit> which, string how, CancellationToken ct)
    {
        var open = await which.AsNoTracking().Where(v => v.EndedAt == null)
            .Select(v => new Open(v.Id, v.TenantId, v.OperatorId, v.OperatorName, v.StartedAt, v.UserSessionId)).ToListAsync(ct);
        if (open.Count == 0) return 0;
        var clientIds = open.Select(v => v.TenantId).Distinct().ToList();
        var clients = await db.Tenants.AsNoTracking().Where(t => clientIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var deleting = await db.ClientDeletions.AsNoTracking().Where(d => clientIds.Contains(d.ClientId)).Select(d => d.ClientId).ToListAsync(ct);
        var accounts = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.IsSupportAccount && clientIds.Contains(u.TenantId))
            .ToDictionaryAsync(u => u.TenantId, u => u.Id, ct);
        var lines = new List<object>();
        var (ended, sessions) = await db.InTransactionAsync(async tk =>
        {
            // A retry starts again from what is saved: the lines of a failed attempt are dropped, its claims were rolled back.
            foreach (var line in lines) db.Entry(line).State = EntityState.Detached;
            lines.Clear();
            var now = DateTimeOffset.UtcNow;
            var count = 0;
            var signedIn = new List<Guid>();
            foreach (var v in open)
            {
                // Claimed only while still open, so two requests ending the same visit write its end once.
                var claimed = await db.SupportVisits.IgnoreQueryFilters().Where(x => x.Id == v.Id && x.EndedAt == null)
                    .ExecuteUpdateAsync(x => x.SetProperty(s => s.EndedAt, now).SetProperty(s => s.EndedHow, how), tk);
                if (claimed == 0) continue;
                count++;
                var minutes = (int)Math.Round((now - v.StartedAt).TotalMinutes, MidpointRounding.AwayFromZero);
                if (!deleting.Contains(v.TenantId) && accounts.TryGetValue(v.TenantId, out var account))
                    lines.Add(AuditLog.Event(db, "AppUser", account, "SupportVisitEnded", new { how, minutes }, v.TenantId, account, SupportAccounts.ActorName(v.OperatorName))!);
                lines.Add(OperatorLog.Add(db, v.OperatorName, v.OperatorId, "ClientVisitEnded", v.TenantId, clients.GetValueOrDefault(v.TenantId), new { how, minutes }));
                if (v.UserSessionId is { } sid) signedIn.Add(sid);
            }
            await db.SaveChangesAsync(tk);
            return (count, signedIn);
        }, ct);
        if (sessions.Count > 0) await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => sessions.Contains(s.Id)), ct);
        return ended;
    }
}
