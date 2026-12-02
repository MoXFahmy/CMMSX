using System.Security.Claims;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// Signed-in devices. The session id lives in the auth cookie's properties (not its claims), so it survives
/// <c>RefreshSignInAsync</c> (password change) and the security-stamp refresh, which rebuild the claims.
/// </summary>
public static class Sessions
{
    public const string Key = "sid";
    public const string RevokedHeader = "X-Session-Revoked";
    /// <summary>0.25.0: the person's password expired; the web and the phone ask for a new one (and keep the phone's queued changes).</summary>
    public const string PasswordExpiredHeader = "X-Password-Expired";
    /// <summary>0.30.0: the organization's session limit ended the sign-in: <c>idle</c> (no use for the set time) or <c>max</c> (the maximum length). The web says so at sign-in.</summary>
    public const string EndedHeader = "X-Session-Ended";
    /// <summary>0.30.0: with <see cref="EndedHeader"/>, the limit that was reached in whole minutes, so the sign-in page can say "after 30 minutes".</summary>
    public const string LimitHeader = "X-Session-Limit";
    /// <summary>
    /// 0.30.0 (R49, R75): the web sets this on requests a timer makes (polling). Under an idle limit they never count as use, so they can only make a
    /// session end sooner; without one they keep the session alive as before 0.30.0 (its cookie slides on them too).
    /// </summary>
    public const string BackgroundHeader = "X-Background";
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(10);
    /// <summary>How long an ordinary sign-in lasts without use (sliding); the Android app and technician view get 30 days.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(12);

    /// <summary>How often the last use is written: every 10 minutes, or a tenth of a short idle limit (0.30.0), so the limit is honoured to within 10%.</summary>
    public static TimeSpan TouchFor(TimeSpan? idle) => idle is { } i && i / 10 < TouchEvery ? i / 10 : TouchEvery;

    /// <summary>The latest the sign-in can run out: last use (known to within the touch interval) plus its lifetime, never past the maximum length.</summary>
    private static DateTimeOffset ExpiresAt(DateTimeOffset seen, TimeSpan lifetime, TimeSpan touch, DateTimeOffset? notAfter)
    {
        var at = seen + lifetime + touch;
        return notAfter is { } n && n < at ? n : at;
    }

    /// <summary>
    /// Whether to reissue a long sign-in's cookie now, so its 30 days count from the last use. The cookie handler alone only
    /// renews at half its life, so a phone used on day 14 and then on day 31 was signed out.
    /// </summary>
    public static bool RenewCookie(DateTimeOffset? issued, DateTimeOffset? expires, DateTimeOffset now) =>
        issued is { } i && expires is { } e && e - i > TimeSpan.FromDays(1) && now - i > TimeSpan.FromDays(1);

    private static TimeSpan LifetimeOf(AuthenticationProperties p) =>
        p.ExpiresUtc is { } e && p.IssuedUtc is { } i && e > i ? e - i : DefaultLifetime;

    /// <param name="Support">0.30.1: the CWorks support visit the session belongs to (<see cref="UserSession.SupportVisitId"/>) and what decides
    /// whether it goes on, read with the session's cached state.</param>
    private sealed record State(bool Active, DateTimeOffset LastSeenAt, bool PasswordExpired, bool AppSession, DateTimeOffset? NotAfter, DateTimeOffset CreatedAt, TimeSpan? Idle, TimeSpan? Max,
        SupportVisits.Check? Support);
    private static string CacheKey(Guid id) => $"session:{id}";

    public static bool IsAndroidApp(string? userAgent) => userAgent?.Contains("4CCMMS-Android/", StringComparison.Ordinal) == true;

    /// <summary>"Android app 0.4.0", "Chrome on Windows", "Safari on iPhone"…; "Browser" when nothing is recognized.</summary>
    public static string DeviceName(string? userAgent)
    {
        var ua = userAgent ?? "";
        var app = ua.IndexOf("4CCMMS-Android/", StringComparison.Ordinal);
        if (app >= 0) return $"Android app {ua[(app + "4CCMMS-Android/".Length)..].Split(' ')[0]}".Trim();
        string? browser = ua.Contains("Edg/") ? "Edge" : ua.Contains("Firefox/") ? "Firefox" : ua.Contains("Chrome/") ? "Chrome" : ua.Contains("Safari/") ? "Safari" : null;
        string? os = ua.Contains("Windows") ? "Windows" : ua.Contains("iPhone") ? "iPhone" : ua.Contains("iPad") ? "iPad" : ua.Contains("Android") ? "Android"
            : ua.Contains("Mac OS X") || ua.Contains("Macintosh") ? "macOS" : ua.Contains("Linux") ? "Linux" : null;
        var name = browser is null ? "Browser" : os is null ? browser : $"{browser} on {os}";
        return name.Length > 120 ? name[..120] : name;
    }

    /// <summary>
    /// A new device session, saved. <paramref name="limits"/> (0.30.0): the organization's session rules. The Android app (recognised here, once, by its
    /// user agent: <see cref="UserSession.AppSession"/>) is exempt; any other session ends at <c>now + limits.Max</c> whatever its use
    /// (<see cref="UserSession.NotAfter"/>), and when an idle limit is set its sliding lifetime is that limit. <paramref name="country"/>: the two letters the edge named for the visitor (<see cref="VisitorCountry"/>), kept
    /// for the new-country alert; null = unknown. <paramref name="secondStep"/>: this sign-in passed a second step (0.30.0, R31), so the session
    /// remembers when (<see cref="UserSession.SecondStepAt"/>).
    /// </summary>
    public static async Task<UserSession> StartAsync(CmmsDbContext db, Guid userId, Guid tenantId, string? userAgent, TimeSpan lifetime, string? country,
        SessionLimits limits, CancellationToken ct = default, bool secondStep = false)
    {
        var now = DateTimeOffset.UtcNow;
        var app = IsAndroidApp(userAgent);
        var notAfter = !app && limits.Max is { } max ? now + max : (DateTimeOffset?)null;
        if (!app && limits.Idle is { } idle) lifetime = idle;
        var s = new UserSession
        {
            TenantId = tenantId, UserId = userId, DeviceName = DeviceName(userAgent), CreatedAt = now, LastSeenAt = now,
            ExpiresAt = ExpiresAt(now, lifetime, TouchFor(app ? null : limits.Idle), notAfter),
            Country = country, SecondStepAt = secondStep ? now : null, AppSession = app, NotAfter = notAfter,
        };
        db.UserSessions.Add(s);
        await db.SaveChangesAsync(ct);
        return s;
    }

    /// <summary>The session id in the current request's auth cookie, if any.</summary>
    public static async Task<Guid?> CurrentAsync(HttpContext http)
    {
        var auth = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        return auth.Properties?.Items.TryGetValue(Key, out var raw) == true && Guid.TryParse(raw, out var id) ? id : null;
    }

    /// <summary>Marks sessions signed out and forgets their cached state, so this server refuses them at once.</summary>
    public static async Task RevokeAsync(CmmsDbContext db, IMemoryCache cache, IQueryable<UserSession> which, CancellationToken ct = default)
    {
        var ids = await which.Where(s => s.RevokedAt == null).Select(s => s.Id).ToListAsync(ct);
        if (ids.Count == 0) return;
        var now = DateTimeOffset.UtcNow;
        // A signed-out device gets no more push notifications (0.11.0).
        await db.UserSessions.IgnoreQueryFilters().Where(s => ids.Contains(s.Id)).ExecuteUpdateAsync(x => x.SetProperty(s => s.RevokedAt, now).SetProperty(s => s.PushToken, (string?)null), ct);
        foreach (var id in ids) cache.Remove(CacheKey(id));
    }

    /// <summary>
    /// Refuses the request and says the device was signed out. The cookie is left in place so every later request (not
    /// just the first, which is usually the page load) carries the signal and the phone wipes its copy; signing in again
    /// replaces it.
    /// </summary>
    private static Task RejectAsync(CookieValidatePrincipalContext ctx)
    {
        ctx.RejectPrincipal();
        ctx.HttpContext.Response.Headers[RevokedHeader] = "1";
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether a limit-ended session is ended for good on this request (R77, R78): an /api endpoint of the app's own that requires a sign-in.
    /// Routing runs before authentication (WebApplication adds it first), so the endpoint is known here. Not a path outside /api, not an
    /// endpoint marked anonymous or with no authorization at all, not one that didn't match (no endpoint), and not the console's.
    /// </summary>
    private static bool EndsHere(HttpContext http) =>
        http.Request.Path.StartsWithSegments("/api") && !http.Request.Path.StartsWithSegments("/api/operator")
        && http.GetEndpoint() is { } endpoint && endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null
        && endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>() is not null;

    /// <summary>
    /// CWorks' rules for a request of a support visit (0.30.1, spec §6.3), in place of the organization's: in order, the console session the
    /// visit was opened from can still be used (<see cref="SupportVisits.Check.ConsoleUsable"/>), the request comes from CWorks' allowed
    /// networks (<see cref="NetworkAllowList"/>, when set), and the client is still open to it (switched on, below Suspended, not being
    /// deleted). The first that fails ends the visit with its reason (<see cref="SupportVisits.EndAsync"/>, which signs this session out and
    /// writes both end lines) and refuses the request with <see cref="RevokedHeader"/>. Otherwise the request is marked as the visit's, and
    /// working in the client counts as using the console: its session's last use is written at most once a minute, as the console writes it,
    /// so an hour inside a client doesn't trip the console's 30-minute idle limit. A timer's request (<see cref="BackgroundHeader"/>) is checked
    /// like any other but isn't the operator working, so an open client tab doesn't keep the console signed in. Like every session's, the
    /// state checked is at most 60 seconds old.
    /// </summary>
    private static async Task<bool> SupportAllowsAsync(CookieValidatePrincipalContext ctx, CmmsDbContext db, IMemoryCache cache, Guid sid, SupportVisits.Check visit,
        DateTimeOffset now, CancellationToken ct)
    {
        var http = ctx.HttpContext;
        if (visit.EndedAt is not null)
        {
            // Ended already (its end signs this session out; the cached state was a moment behind): refused, and signed out in case that failed.
            await RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == sid), ct);
            await RejectAsync(ctx);
            return false;
        }
        if (!visit.ConsoleUsable(now))
        {
            // The cached check may be a minute behind: the operator's use of the console since then (written without clearing this cache) must
            // count, or a live visit ends near the 30-minute mark. The decision is made on the database's own check.
            var fresh = await SupportVisits.Checks(db, db.SupportVisits.IgnoreQueryFilters().Where(v => v.Id == visit.Id)).FirstOrDefaultAsync(ct);
            if (fresh is { EndedAt: null } && fresh.ConsoleUsable(now))
            {
                cache.Remove(CacheKey(sid));
                visit = fresh;
            }
        }
        var how = !visit.ConsoleUsable(now) ? visit.ConsoleEnd
            : !http.RequestServices.GetRequiredService<NetworkAllowList>().Allows(VisitorAddress.Ip(http, http.RequestServices.GetRequiredService<IConfiguration>())) ? SupportVisitEnds.Network
            : !visit.ClientAvailable ? SupportVisitEnds.ClientUnavailable
            : null;
        if (how is not null)
        {
            await SupportVisits.EndAsync(db, cache, db.SupportVisits.IgnoreQueryFilters().Where(v => v.Id == visit.Id), how, ct);
            await RejectAsync(ctx);
            return false;
        }
        // Every request of a support visit names its visit: the changes it makes are the operator's ("CWorks (Mona)", whatever the claims
        // say after a security-stamp refresh). The header is for diagnosis and tests; an old tab is stopped by SupportVisitGuard before anything runs.
        http.Items[SupportVisits.ItemKey] = new SupportRequest(visit.Id, SupportAccounts.ActorName(visit.OperatorName));
        http.Response.Headers[SupportVisits.VisitHeader] = visit.Id.ToString();
        if (http.Request.Headers[BackgroundHeader] != "1" && now - visit.ConsoleLastSeenAt >= OperatorAuth.TouchEvery)
        {
            await db.OperatorSessions.Where(s => s.Id == visit.OperatorSessionId).ExecuteUpdateAsync(x => x.SetProperty(s => s.LastSeenAt, now), ct);
            cache.Remove(CacheKey(sid)); // the next request reads the new last use
        }
        return true;
    }

    /// <summary>
    /// Runs on every request with an auth cookie (after the security-stamp check). A cookie without a session (signed in
    /// before 0.4.0, or by sign-up) becomes a device; a signed-out device is refused with <see cref="RevokedHeader"/>.
    /// </summary>
    public static async Task ValidateAsync(CookieValidatePrincipalContext ctx)
    {
        var http = ctx.HttpContext;
        if (!Guid.TryParse(ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ||
            !Guid.TryParse(ctx.Principal?.FindFirstValue(ClaimNames.TenantId), out var tenantId)) return;
        var db = http.RequestServices.GetRequiredService<CmmsDbContext>();
        var cache = http.RequestServices.GetRequiredService<IMemoryCache>();
        var ct = http.RequestAborted;
        if (!ctx.Properties.Items.TryGetValue(Key, out var raw) || !Guid.TryParse(raw, out var sid))
        {
            // A sign-in from before "sign out other devices" was used is one of those other devices.
            var cutoff = await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.SignedOutBefore).FirstOrDefaultAsync(ct);
            if (cutoff is { } before && (ctx.Properties.IssuedUtc ?? DateTimeOffset.MinValue) < before)
            {
                await RejectAsync(ctx);
                return;
            }
            var adopted = await StartAsync(db, userId, tenantId, http.Request.Headers.UserAgent.ToString(), LifetimeOf(ctx.Properties), VisitorCountry.Of(http, http.RequestServices.GetRequiredService<IConfiguration>()),
                await SessionLimits.OfAsync(db, tenantId, ct), ct);
            ctx.Properties.Items[Key] = adopted.Id.ToString();
            ctx.ShouldRenew = true;
            return;
        }
        var state = await cache.GetOrCreateAsync(CacheKey(sid), async e =>
        {
            e.AbsoluteExpirationRelativeToNow = CacheFor;
            var session = await db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == sid && s.UserId == userId)
                .Select(s => new { Active = s.RevokedAt == null, s.LastSeenAt, s.AppSession, s.NotAfter, s.CreatedAt, s.SupportVisitId }).FirstOrDefaultAsync(ct);
            if (session is null) return null;
            // A support visit's session (0.30.1) works only with its visit, and by CWorks' rules instead of the organization's (spec §6.3, §6.6):
            // no idle or maximum limit and no password expiry; the visit's console session, network and client decide (SupportAllowsAsync).
            if (session.SupportVisitId is { } visitId)
            {
                var visit = await SupportVisits.Checks(db, db.SupportVisits.IgnoreQueryFilters().Where(v => v.Id == visitId)).FirstOrDefaultAsync(ct);
                return visit is null ? null : new State(session.Active, session.LastSeenAt, false, session.AppSession, session.NotAfter, session.CreatedAt, null, null, visit);
            }
            // Password expiry reaches devices already signed in (0.25.0), checked with the session's cached state.
            var changed = await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.PasswordChangedAt).FirstOrDefaultAsync(ct);
            var rules = await PasswordRules.SettingsAsync(db, tenantId, ct);
            var expired = rules.PasswordExpiryDays > 0 && changed is { } set && set.AddDays(rules.PasswordExpiryDays) <= DateTimeOffset.UtcNow;
            return new State(session.Active, session.LastSeenAt, expired, session.AppSession, session.NotAfter, session.CreatedAt, SessionLimits.Of(rules).Idle, SessionLimits.Of(rules).Max,
                null);
        });
        var now = DateTimeOffset.UtcNow;
        if (state is not { Active: true })
        {
            // This branch runs for a session that is no longer active (signed out; suspension reaches it because it signs sessions out). A support visit ends with its refused request (0.30.2), not at the
            // hourly closing. The cached check isn't trusted for that: the visit is read again, and only a visit that is over is ended.
            if (state?.Support is { } over)
            {
                var fresh = await SupportVisits.Checks(db, db.SupportVisits.IgnoreQueryFilters().Where(v => v.Id == over.Id)).FirstOrDefaultAsync(ct);
                if (fresh is { EndedAt: null } && fresh.StaleEnd(now) is { } how)
                    await SupportVisits.EndAsync(db, cache, db.SupportVisits.IgnoreQueryFilters().Where(v => v.Id == fresh.Id), how, ct);
            }
            await RejectAsync(ctx);
            return;
        }
        if (state.Support is { } support && !await SupportAllowsAsync(ctx, db, cache, sid, support, now, ct)) return;
        if (state.PasswordExpired)
        {
            ctx.RejectPrincipal();
            http.Response.Headers[PasswordExpiredHeader] = "1";
            return;
        }
        // The organization's session limits (0.30.0) end browser sessions; the Android app keeps its own lifetime. The cookie is left in place,
        // as for a signed-out device, so every later request says why and the web's sign-in page can tell the person.
        // The maximum is the organization's current one, counted from when the session started (so it reaches sessions started before it was set).
        var idle = state.AppSession ? null : state.Idle;
        var max = state.AppSession ? null : state.Max;
        DateTimeOffset? notAfter = max is { } m ? state.CreatedAt + m : null;
        var ended = notAfter is { } last && now > last ? "max" : idle is { } most && now - state.LastSeenAt > most ? "idle" : null;
        if (ended is not null)
        {
            // R77, R78: only a request that needs the person signed in ends it and says why. A page load (the app's HTML, any path outside
            // /api: nobody reads its headers), an anonymous /api call (sent in the same start-up burst as /api/auth/me: the trust link,
            // the sign-in options) and a console request are refused without revoking and with the cached state untouched, so the app's
            // first signed-in call still meets the limit and is told why.
            if (!EndsHere(http))
            {
                ctx.RejectPrincipal();
                return;
            }
            // Revoked for good, so raising the limit later can't bring it back (R46).
            await RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == sid), ct);
            ctx.RejectPrincipal();
            http.Response.Headers[EndedHeader] = ended;
            var reached = ended == "max" ? max!.Value : idle!.Value;
            http.Response.Headers[LimitHeader] = ((long)Math.Round(reached.TotalMinutes)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return;
        }
        if (RenewCookie(ctx.Properties.IssuedUtc, ctx.Properties.ExpiresUtc, now)) ctx.ShouldRenew = true;
        var touch = TouchFor(idle);
        // A request a timer made (X-Background, 0.30.0 R49) is checked above like any other. Under an idle limit it is not the person's use: the
        // last use stays as it was. Without one (R75) it is touched as before 0.30.0: the cookie slides on it anyway, so the session's end must too,
        // or a polling tab stays signed in while its session drops off the device list, one session per person and Sign them out.
        if (http.Request.Headers[BackgroundHeader] == "1" && idle is not null) return;
        if (now - state.LastSeenAt > touch)
        {
            var expires = ExpiresAt(now, idle ?? LifetimeOf(ctx.Properties), touch, notAfter);
            await db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == sid)
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.LastSeenAt, now).SetProperty(s => s.ExpiresAt, expires), ct);
            cache.Remove(CacheKey(sid));
        }
    }
}
