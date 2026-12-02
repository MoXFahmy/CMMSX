using System.Globalization;
using System.Security.Claims;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>What the person asked for on the sign-in form, carried through the second step (0.30.0).</summary>
public sealed record SignInOptions(bool RememberMe, bool Technician, bool EndOtherSessions);

/// <summary>How the person proved who they are before the gate.</summary>
public enum FirstStep { Password, Passkey, EmailLink }

/// <summary>
/// The one gate every client sign-in goes through (0.30.0, design §6.4): the password (or a passkey, or the sign-up owner's e-mailed link),
/// then the second step when the person has two-step or their organization requires it, then the device session. Nothing else in the
/// API signs a person in or starts a session (<c>SignInPathGuardTests</c>).
/// <para>Between the steps the person holds a <b>pending ticket</b>, not a session: the <see cref="PendingScheme"/> cookie
/// <see cref="CookieName"/> on <see cref="CookiePath"/> only, 5 minutes from the password, HttpOnly, SameSite Strict, secure like the app's
/// cookie (the console's pattern, <see cref="OperatorAuth.PendingScheme"/>). It names the person, when the first step passed, their security
/// stamp then, and the form's choices. It is good for one sign-in: a ticket from before the person's last sign-in, or from before their
/// password (or anything else guarding their sign-in) changed, is refused. Every step that can end in a session holds the person's row
/// (<c>UPDLOCK</c>) until it is done, so a code sent twice at once signs in once.</para>
/// <para>Wrong codes count toward the person's lockout (Identity's 8 tries, 10 minutes) and the per-address guard, atomically
/// (<see cref="TwoStepUser.CountFailureAsync"/>, R25); a right password never resets that count, only a finished sign-in does (R24).</para>
/// </summary>
public static class SignInGate
{
    public const string PendingScheme = "TwoStepPending";
    public const string CookieName = "cmx.2step";
    public const string CookiePath = "/api/auth/two-step";
    public static readonly TimeSpan PendingLife = TimeSpan.FromMinutes(5);

    /// <summary>The ticket's claims: the person, when the first step passed (UTC ticks), their security stamp then, and the flags.</summary>
    public const string UserClaim = "user";
    public const string PasswordAtClaim = "passwordAt";
    public const string StampClaim = "stamp";
    public const string RememberClaim = "remember";
    public const string TechnicianClaim = "technician";
    public const string EndOthersClaim = "endOthers";
    /// <summary>The second step has passed; only the one-session question (or showing new recovery codes) is left.</summary>
    public const string VerifiedClaim = "verified";
    /// <summary>The person must set up the authenticator app before signing in.</summary>
    public const string SetupClaim = "setup";
    /// <summary>
    /// The person must choose a new password before signing in (R27): their password expired, no longer meets the organization's rules, or an
    /// administrator reset it, and they have two-step, so the new one is saved only once the second step has passed. A passkey sign-in sets it
    /// too when the password expired or an administrator reset it (§6.4.7): the passkey proved the person, so no old password is asked.
    /// </summary>
    public const string NewPasswordClaim = "newPassword";
    /// <summary>When the setup at sign-in started (UTC ticks), on a setup ticket: from then the ticket lasts <see cref="SetupTicketLife"/> (R28).</summary>
    public const string SetupStartedClaim = "setupAt";
    /// <summary>R28: room to install an authenticator app. The 10-minute setup token is unchanged.</summary>
    public static readonly TimeSpan SetupTicketLife = TimeSpan.FromMinutes(15);

    public const string EnterCode = "Enter the code from your authenticator app.";
    public const string SetUpFirst = "Set up two-step sign-in to continue.";
    public const string SignInAgain = "Your sign-in timed out. Enter your e-mail and password again.";
    public const string CheckTime = "Check that the time on your phone is set automatically, then try again.";
    public const string ChooseNewPassword = "Choose a new password.";
    public const string NothingUsableHere = "Sign in on the web with your passkey, or use a recovery code.";

    /// <summary>How long "Keep me signed in" lasts on a technician device (Android app or technician view) without use.</summary>
    private static readonly TimeSpan TechnicianSignIn = TimeSpan.FromDays(30);

    public sealed record CodeRequest(string? Code, string? RecoveryCode);
    public sealed record FinishRequest(bool EndOtherSessions);
    public sealed record NewPasswordRequest(string? Password);

    /// <summary>What a pending ticket says.</summary>
    private sealed record Ticket(Guid UserId, DateTimeOffset PasswordAt, string Stamp, SignInOptions Options, bool Verified, bool Setup, bool NewPassword,
        DateTimeOffset? SetupStartedAt = null)
    {
        /// <summary>Five minutes from the first step, or 15 from the start of the setup at sign-in; never renewed otherwise.</summary>
        public DateTimeOffset Deadline => SetupStartedAt is { } started ? started + SetupTicketLife : PasswordAt + PendingLife;
    }

    /// <summary>
    /// Whether the person has any second step at all (R29): two-step turned on, an authenticator, recovery codes, or a passkey (a row in
    /// Identity's passkeys table counts on its own). Then the password alone never reaches the setup at sign-in, and a new password waits for
    /// the second step (R27). Anything that says two-step is on counts, so a half-cleared person is refused rather than let through.
    /// </summary>
    public static async Task<bool> HasTwoStepAsync(UserManager<AppUser> users, AppUser user) =>
        user.TwoStepEnabledAt is not null || user.ProtectedTotpSecret is not null || user.RecoveryCodeHashes.Count > 0 || await HasPasskeyAsync(users, user);

    private static async Task<bool> HasPasskeyAsync(UserManager<AppUser> users, AppUser user) =>
        users.SupportsUserPasskey && (await users.GetPasskeysAsync(user)).Count > 0;

    /// <summary>
    /// Removes a person's passkeys on <paramref name="db"/> itself, so the removal is saved with the caller's other changes. For the console,
    /// whose context is bound to the client (the request's own <see cref="UserManager{TUser}"/> isn't).
    /// </summary>
    public static async Task ClearPasskeysAsync(CmmsDbContext db, Guid userId, CancellationToken ct) =>
        db.RemoveRange(await db.Set<IdentityUserPasskey<Guid>>().Where(p => p.UserId == userId).ToListAsync(ct));

    /// <summary>
    /// Removes every passkey the person has (0.30.0): when they turn two-step off, and when an administrator (or CWorks support) resets it.
    /// Identity saves the person with each removal; one it can't save (the person no longer passes Identity's own checks) stays in the
    /// context, so the caller's next save carries it.
    /// </summary>
    public static async Task ClearPasskeysAsync(UserManager<AppUser> users, AppUser user)
    {
        if (!users.SupportsUserPasskey) return;
        foreach (var passkey in await users.GetPasskeysAsync(user)) await users.RemovePasskeyAsync(user, passkey.CredentialId);
    }

    // ---------------- Set-up ----------------

    /// <summary>The pending ticket's cookie scheme.</summary>
    public static IServiceCollection AddSignInGate(this IServiceCollection services)
    {
        services.AddAuthentication().AddCookie(PendingScheme, o =>
        {
            o.Cookie.Name = CookieName;
            o.Cookie.Path = CookiePath;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // as the app's own cookie: Secure behind HTTPS
            o.ExpireTimeSpan = PendingLife;
            o.SlidingExpiration = false;
            o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
        });
        return services;
    }

    /// <summary>
    /// For every endpoint that signs someone in: the request acts for nobody. The browser may still hold someone else's cookie (another
    /// organization's person, even), and the request's database context takes its organization from it: it would then refuse the new person's
    /// sign-in entries and session ("Cross-tenant write blocked"), or file their notices under the other organization. Everything the gate
    /// writes names the person's own organization.
    /// </summary>
    public static TBuilder SignsIn<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
            return await next(context);
        });

    /// <summary>The steps on the ticket. Under <c>/api/auth</c>, so a read-only organization (or one in 0.29.7's setup stage) can still sign in.</summary>
    public static void MapSignInGateEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth/two-step").WithTags("Auth").AllowAnonymous().SignsIn();
        g.MapPost("", CodeStepAsync);
        g.MapPost("/finish", FinishAsync);
        g.MapPost("/setup/start", SetupStartAsync);
        g.MapPost("/setup/confirm", SetupConfirmAsync);
        g.MapPost("/new-password", NewPasswordAsync);
    }

    // ---------------- After the first step ----------------

    /// <summary>
    /// The first step passed (and every check before the gate). A person who neither has two-step nor is required to signs in now. A person
    /// with no second step at all who is required to have one sets up the authenticator app from the password alone (there is nothing to
    /// pass first): <c>403 { code: "two-step-setup" }</c>. Anyone with a second step must pass one first (R29): a ticket and
    /// <c>403 { code: "two-step", methods }</c>, and a required person without an authenticator sets it up only after that, on the verified
    /// ticket; when this device can use none of their methods (a passkey only, in the Android app), <c>403 { code: "two-step-unavailable" }</c>
    /// and no ticket. A passkey is a second step of its own (§6.2).
    /// </summary>
    public static Task<IResult> AfterFirstStepAsync(HttpContext http, AppUser user, SignInOptions opts, FirstStep how, CancellationToken ct) =>
        AfterFirstStepAsync(http, user, opts, how, newPassword: false, ct);

    /// <summary>
    /// As above; with <paramref name="newPassword"/> (R27) the person must choose a new password before the session, and it is saved only after
    /// the second step (<c>POST /api/auth/two-step/new-password</c>). With no second step to come (a passkey, or nobody asks for two-step) the
    /// ticket is verified at once and the answer is <c>403 { code: "new-password" }</c>.
    /// </summary>
    public static async Task<IResult> AfterFirstStepAsync(HttpContext http, AppUser user, SignInOptions opts, FirstStep how, bool newPassword, CancellationToken ct)
    {
        var services = http.RequestServices;
        var db = services.GetRequiredService<CmmsDbContext>();
        var users = services.GetRequiredService<UserManager<AppUser>>();
        var required = await TwoStepRules.RequiredAsync(db, services.GetRequiredService<PermissionService>(), user, ct);
        // A person who must use two-step must have the authenticator app (§6.2).
        var setup = required && user.ProtectedTotpSecret is null;
        Task Issue(bool verified) =>
            IssueTicketAsync(http, new Ticket(user.Id, DateTimeOffset.UtcNow, user.SecurityStamp ?? "", opts, Verified: verified, Setup: setup, NewPassword: newPassword));

        // Proven enough already: nothing to pass first (no second step at all), or a passkey was it. Setup, a new password, or the session.
        if (!await HasTwoStepAsync(users, user) || how == FirstStep.Passkey)
        {
            var verified = how == FirstStep.Passkey;
            if (setup)
            {
                await Issue(verified);
                return SetUpFirstAnswer();
            }
            if (newPassword)
            {
                await IssueTicketAsync(http, new Ticket(user.Id, DateTimeOffset.UtcNow, user.SecurityStamp ?? "", opts, Verified: true, Setup: false, NewPassword: true));
                return await NewPasswordFirstAsync(db, user, ct);
            }
            if (!verified) return await CompleteAsync(http, user, opts, ct);
            // A passkey was the second step (§6.4.4): one session per person asks its question on a verified ticket, answered at /finish
            // without the passkey again.
            var begun = await BeginSessionAsync(http, user, opts, secondStep: true, ct);
            if (begun.Session is { } session) return await SignInCookieAsync(http, user, opts, session);
            await Issue(verified: true);
            return begun.Asked!;
        }

        var methods = await MethodsAsync(http, users, user);
        if (methods.Count == 0)
            return Results.Problem(title: Translator.T(NothingUsableHere), statusCode: StatusCodes.Status403Forbidden,
                extensions: new Dictionary<string, object?> { ["code"] = "two-step-unavailable" });
        await Issue(verified: false);
        return Results.Problem(title: Translator.T(EnterCode), statusCode: StatusCodes.Status403Forbidden,
            extensions: new Dictionary<string, object?> { ["code"] = "two-step", ["methods"] = methods });
    }

    private static IResult SetUpFirstAnswer() =>
        Results.Problem(title: Translator.T(SetUpFirst), statusCode: StatusCodes.Status403Forbidden, extensions: new Dictionary<string, object?> { ["code"] = "two-step-setup" });

    /// <summary>The second steps this person has that this device can use: never a passkey in the Android app (D2).</summary>
    private static async Task<List<string>> MethodsAsync(HttpContext http, UserManager<AppUser> users, AppUser user)
    {
        var methods = new List<string>();
        if (user.ProtectedTotpSecret is not null) methods.Add("authenticator");
        if (user.RecoveryCodeHashes.Count > 0) methods.Add("recovery");
        if (!Sessions.IsAndroidApp(http.Request.Headers.UserAgent.ToString()) && await HasPasskeyAsync(users, user)) methods.Add("passkey");
        return methods;
    }

    // ---------------- The session ----------------

    /// <summary>
    /// Signs a person in once every step this sign-in needs has passed (0.25.0's <c>CompleteSignInAsync</c>): every sign-in is a device they
    /// (or an administrator) can sign out later. With one session per person on, another device still signed in is named (409
    /// <c>other-session</c>) and ended only when the person says so. Task 11's sign-in alerts and Task 12's session limits hook in here.
    /// Private: other features reach it only through <see cref="AfterFirstStepAsync(HttpContext, AppUser, SignInOptions, FirstStep, CancellationToken)"/>.
    /// </summary>
    private static async Task<IResult> CompleteAsync(HttpContext http, AppUser user, SignInOptions opts, CancellationToken ct)
    {
        var begun = await BeginSessionAsync(http, user, opts, secondStep: false, ct);
        return begun.Session is { } session ? await SignInCookieAsync(http, user, opts, session) : begun.Asked!;
    }

    /// <summary>A session started (with the person's cookie still to be written), or the one-session question.</summary>
    private sealed record Begun(UserSession? Session, IResult? Asked);

    /// <summary>
    /// The database half of <see cref="CompleteAsync"/>: the failed-attempt count starts again (R24: only here), the one-session question,
    /// the device session, the sign-in time and entry, and the language. The second step runs it inside its transaction, while it holds the
    /// person's row, and writes the cookie only once that has committed. <paramref name="secondStep"/>: this sign-in passed a second step (a
    /// code, a recovery code, a passkey, or the setup at sign-in, i.e. a verified ticket), which the session remembers (R31: a "fresh second
    /// step" for 15 minutes, <see cref="TwoStepEndpoints.FreshSecondStepAsync"/>).
    /// </summary>
    private static async Task<Begun> BeginSessionAsync(HttpContext http, AppUser user, SignInOptions opts, bool secondStep, CancellationToken ct)
    {
        var services = http.RequestServices;
        var db = services.GetRequiredService<CmmsDbContext>();
        var users = services.GetRequiredService<UserManager<AppUser>>();
        await users.ResetAccessFailedCountAsync(user);
        var now = DateTimeOffset.UtcNow;
        // One session per person (0.25.0): another device still signed in is named, and ended only when the person says so.
        if ((await PasswordRules.SettingsAsync(db, user.TenantId, ct)).OneSessionPerUser)
        {
            var others = db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == user.Id && s.RevokedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now));
            if (await others.OrderByDescending(s => s.LastSeenAt).Select(s => new { s.DeviceName, s.LastSeenAt }).FirstOrDefaultAsync(ct) is { } other)
            {
                if (!opts.EndOtherSessions)
                    return new Begun(null, Results.Problem(title: Translator.T("You're signed in on another device."), statusCode: StatusCodes.Status409Conflict,
                        extensions: new Dictionary<string, object?> { ["code"] = "other-session", ["device"] = other.DeviceName, ["lastSeenAt"] = other.LastSeenAt }));
                await Sessions.RevokeAsync(db, services.GetRequiredService<IMemoryCache>(), others, ct);
                AuditLog.Event(db, "AppUser", user.Id, "OtherSessionsEnded", AuthEndpoints.Device(http), user.TenantId, user.Id, user.FullName);
            }
        }
        var userAgent = http.Request.Headers.UserAgent.ToString();
        // The organization's session limits (0.30.0) apply to every browser sign-in, the technician view included; the Android app keeps its own.
        var session = await Sessions.StartAsync(db, user.Id, user.TenantId, userAgent, LongSignIn(opts, userAgent) ? TechnicianSignIn : Sessions.DefaultLifetime,
            VisitorCountry.Of(http, services.GetRequiredService<IConfiguration>()), await SessionLimits.OfAsync(db, user.TenantId, ct), ct, secondStep);
        user.LastLoginAt = DateTimeOffset.UtcNow;
        AuditLog.Event(db, "AppUser", user.Id, "SignedIn", AuthEndpoints.Device(http), user.TenantId, user.Id, user.FullName);
        // The device and country are remembered, and the person told when the organization asks for it and this one is new (0.30.0, Task 11).
        await SignInAlerts.RecordAsync(http, db, services.GetRequiredService<EmailOutbox>(), user, session, ct);
        // Someone who signs in in another language than their organization's, and hasn't chosen one yet, keeps it.
        if (user.Language is null)
        {
            var orgLanguage = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, ct)).Settings.DefaultLanguage;
            if (Translator.CurrentLanguage != Languages.Effective(null, orgLanguage)) user.Language = Translator.CurrentLanguage;
        }
        await users.UpdateAsync(user);
        return new Begun(session, null);
    }

    /// <summary>"Keep me signed in" on a technician device (the Android app or the technician view): 30 days without use.</summary>
    private static bool LongSignIn(SignInOptions opts, string userAgent) => opts.RememberMe && (opts.Technician || Sessions.IsAndroidApp(userAgent));

    /// <summary>The cookie half of <see cref="CompleteAsync"/>: the app's cookie, carrying the device session's id in its properties.</summary>
    private static async Task<IResult> SignInCookieAsync(HttpContext http, AppUser user, SignInOptions opts, UserSession session)
    {
        var props = new AuthenticationProperties { IsPersistent = opts.RememberMe };
        props.Items[Sessions.Key] = session.Id.ToString();
        var userAgent = http.Request.Headers.UserAgent.ToString();
        if (LongSignIn(opts, userAgent)) props.ExpiresUtc = DateTimeOffset.UtcNow.Add(TechnicianSignIn);
        // An idle limit (0.30.0) on a browser: the cookie outlasts it (twice as long, renewed as it is used), so the server's own check is what
        // ends the sign-in, with its reason, and not the cookie running out unseen.
        if (!session.AppSession && (await SessionLimits.OfAsync(http.RequestServices.GetRequiredService<CmmsDbContext>(), user.TenantId, http.RequestAborted)).Idle is { } idle)
            props.ExpiresUtc = DateTimeOffset.UtcNow + idle * 2;
        await http.RequestServices.GetRequiredService<SignInManager<AppUser>>().SignInWithClaimsAsync(user, props, []);
        return Results.Ok(new { ok = true });
    }

    /// <summary>
    /// 0.30.1: the client session of a CWorks support visit (spec §6.3), for the console's Open client, which has saved <paramref name="visit"/>
    /// and calls this last: the console starts no session itself (<c>SignInPathGuardTests</c>). The organization's hidden support
    /// <paramref name="account"/> gets a device session tied to the visit, with none of the organization's session limits (the console
    /// session's own rules govern a visit) and the console session's 8 hours as its lifetime, and this browser gets the app's cookie for it: a
    /// browser-session cookie, carrying the session's id in its properties, which replaces any client sign-in the browser held. A person's
    /// sign-in steps don't apply: no one-session question, no sign-in alert, no last sign-in time and no <c>SignedIn</c> entry (the visit's
    /// own entries, written by the caller, say who went in). Only for that: it throws unless, as saved, <paramref name="account"/> is its
    /// organization's support account and <paramref name="visit"/> is an open visit to the same organization with no session yet; and only the
    /// console's Open client calls it (<c>SignInPathGuardTests</c>).
    /// </summary>
    public static async Task<UserSession> StartSupportVisitAsync(HttpContext http, AppUser account, SupportVisit visit, CancellationToken ct)
    {
        var services = http.RequestServices;
        // A context of the client's own: the console request's context would take its organization and site limits from whatever client
        // cookie the browser also sends.
        await using var db = new CmmsDbContext(services.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(account.TenantId, account.Id, source: "Console"));
        // Read back, not taken from the objects passed in: this skips every sign-in step, so it must never sign in anyone else.
        var isSupport = await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Id == account.Id && u.TenantId == account.TenantId && u.IsSupportAccount, ct);
        var isOpen = await db.SupportVisits.IgnoreQueryFilters()
            .AnyAsync(v => v.Id == visit.Id && v.TenantId == account.TenantId && v.EndedAt == null && v.UserSessionId == null, ct);
        if (!isSupport || !isOpen)
            throw new InvalidOperationException("A support visit's session is only for the organization's support account and an open visit without one.");
        var session = await Sessions.StartAsync(db, account.Id, account.TenantId, http.Request.Headers.UserAgent.ToString(), OperatorAuth.SessionLife, null,
            new SessionLimits(null, null), ct);
        session.SupportVisitId = visit.Id;
        visit.UserSessionId = session.Id;
        db.SupportVisits.Attach(visit).Property(v => v.UserSessionId).IsModified = true;
        await db.SaveChangesAsync(ct); // the session and the visit name each other in one save
        var props = new AuthenticationProperties { IsPersistent = false, ExpiresUtc = DateTimeOffset.UtcNow + OperatorAuth.SessionLife };
        props.Items[Sessions.Key] = session.Id.ToString();
        await services.GetRequiredService<SignInManager<AppUser>>().SignInWithClaimsAsync(account, props, []);
        return session;
    }

    // ---------------- The steps on the ticket ----------------

    /// <summary>What a step on the ticket decided, inside its transaction; the cookies are written after it commits.</summary>
    /// <param name="Verified">The second step passed but no session yet (the one-session question, or the new password): the ticket comes back verified.</param>
    private sealed record Outcome(IResult? Answer, bool EndTicket = false, bool CountForAddress = false, AppUser? User = null, UserSession? Session = null, bool Verified = false);

    /// <summary>
    /// <c>POST /api/auth/two-step</c> <c>{ code?, recoveryCode? }</c>. In order: the address guard; the ticket (none, run out, or a setup or
    /// new-password ticket is refused); then, holding the person's row: still able to sign in, same security stamp; not already used for a
    /// sign-in (a repeat is "That code didn't work." without counting: it isn't a guess); not locked out; the code (or recovery code). A wrong
    /// one is logged (<c>TwoStepFailed</c>, never the code), counted, and answered with the clock hint when it is a code from 2 to 10 steps
    /// away; the eighth locks the person (429) and ends the ticket. A right one is saved (its step, or the spent recovery code,
    /// <c>RecoveryCodeUsed</c>) and the session starts; when one session per person asks its question, the ticket comes back verified for
    /// <c>/finish</c>.
    /// </summary>
    private static async Task<IResult> CodeStepAsync([Microsoft.AspNetCore.Mvc.FromBody] CodeRequest? req, HttpContext http, CmmsDbContext db, UserManager<AppUser> users,
        IDataProtectionProvider dp, SecurityKeys keys, SignInGuard guard, IConfiguration config, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config); // in memory only (0.29.0)
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        if (await ReadTicketAsync(http) is not { } ticket) return await EndTicketAsync(http, TimedOut());
        var recovery = !string.IsNullOrWhiteSpace(req?.RecoveryCode);
        var outcome = await db.InTransactionAsync(async tk =>
        {
            var user = await LockAsync(db, ticket.UserId, tk);
            if (await RefusalAsync(http, db, user, ticket, tk) is { } refused) return new Outcome(refused, EndTicket: true);
            if (user!.LastLoginAt > ticket.PasswordAt) return new Outcome(WrongCode(hint: false), EndTicket: true);
            if (await users.IsLockedOutAsync(user)) return new Outcome(Locked(), EndTicket: true, CountForAddress: true);
            // Nothing to check a code against (the setup at sign-in of a person with no second step yet): not a guess.
            if (!await HasTwoStepAsync(users, user)) return new Outcome(Results.Problem(title: Translator.T(TwoStepEndpoints.NotOn), statusCode: StatusCodes.Status400BadRequest));
            var hint = false;
            var check = recovery
                ? TwoStepUser.UseRecoveryCode(user, req!.RecoveryCode, keys) ? TwoStepUser.CodeCheck.Right : TwoStepUser.CodeCheck.Wrong
                : TwoStepUser.Verify(user, req?.Code, dp, DateTimeOffset.UtcNow, TwoStepUser.Log(http), out hint);
            // R76: the authenticator secret can't be opened on this server. Refused, but not a guess: not logged as a failure or counted, and the
            // ticket stays, so a recovery code can be used.
            if (check == TwoStepUser.CodeCheck.Unavailable) return new Outcome(TwoStepUser.Unavailable());
            if (check != TwoStepUser.CodeCheck.Right)
            {
                AuditLog.Event(db, "AppUser", user.Id, "TwoStepFailed", AuthEndpoints.Device(http), user.TenantId, user.Id, user.FullName);
                await db.SaveChangesAsync(tk);
                var failed = await TwoStepUser.CountFailureAsync(db, user.Id, tk);
                if (failed.LockedByThis)
                {
                    AuditLog.Event(db, "AppUser", user.Id, "LockedOut", AuthEndpoints.Device(http), user.TenantId, user.Id, user.FullName);
                    await db.SaveChangesAsync(tk);
                }
                return failed.Locked ? new Outcome(Locked(), EndTicket: true, CountForAddress: true) : new Outcome(WrongCode(hint), CountForAddress: true);
            }
            if (recovery) AuditLog.Event(db, "AppUser", user.Id, "RecoveryCodeUsed", AuthEndpoints.Device(http), user.TenantId, user.Id, user.FullName);
            await db.SaveChangesAsync(tk); // the code's step, or the spent recovery code
            // R29: a required person without an authenticator sets it up now, on the verified ticket.
            if (ticket.Setup && user.ProtectedTotpSecret is null) return new Outcome(SetUpFirstAnswer(), Verified: true);
            // R27: the new password comes next, on the verified ticket; nothing about the password has changed yet.
            if (ticket.NewPassword) return new Outcome(await NewPasswordFirstAsync(db, user, tk), Verified: true);
            var begun = await BeginSessionAsync(http, user, ticket.Options, secondStep: true, tk);
            return new Outcome(begun.Asked, User: user, Session: begun.Session, Verified: begun.Asked is not null);
        }, ct);
        if (outcome.CountForAddress) guard.Failed(address);
        return await AfterAsync(http, ticket, outcome);
    }

    /// <summary>
    /// <c>POST /api/auth/two-step/finish</c> <c>{ endOtherSessions }</c>: only with a verified ticket (the code passed, or the setup was
    /// confirmed). Answers the one-session question without the code again; the same checks on the ticket as the code step.
    /// </summary>
    private static async Task<IResult> FinishAsync([Microsoft.AspNetCore.Mvc.FromBody] FinishRequest? req, HttpContext http, CmmsDbContext db, UserManager<AppUser> users,
        SignInGuard guard, IConfiguration config, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config);
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        if (await ReadTicketAsync(http) is not { Verified: true } ticket) return await EndTicketAsync(http, TimedOut());
        var opts = ticket.Options with { EndOtherSessions = ticket.Options.EndOtherSessions || req?.EndOtherSessions == true };
        var outcome = await db.InTransactionAsync(async tk =>
        {
            var user = await LockAsync(db, ticket.UserId, tk);
            if (await RefusalAsync(http, db, user, ticket, tk) is { } refused) return new Outcome(refused, EndTicket: true);
            if (user!.LastLoginAt > ticket.PasswordAt) return new Outcome(TimedOut(), EndTicket: true);
            if (await users.IsLockedOutAsync(user)) return new Outcome(Locked(), EndTicket: true);
            if (ticket.Setup && user.ProtectedTotpSecret is null) return new Outcome(SetUpFirstAnswer(), Verified: true); // no session before the setup
            if (ticket.NewPassword) return new Outcome(await NewPasswordFirstAsync(db, user, tk), Verified: true); // nor before the new password
            var begun = await BeginSessionAsync(http, user, opts, secondStep: true, tk);
            return new Outcome(begun.Asked, User: user, Session: begun.Session, Verified: begun.Asked is not null);
        }, ct);
        return await AfterAsync(http, ticket, outcome);
    }

    /// <summary>
    /// <c>POST /api/auth/two-step/new-password</c> <c>{ password }</c> (R27): only with a verified new-password ticket (the second step passed,
    /// or a passkey). The old password isn't asked again: it was checked when the ticket was issued. The organization's rules and password
    /// history apply (refusals keep the ticket). Holding the person's row: the password is saved as renewing does (history, expiry clock,
    /// <c>MustChangePassword</c> cleared, e-mailed links ended, <c>PasswordRenewed</c>), every other session is signed out, then the session.
    /// A setup still pending on the ticket (R29) is answered <c>two-step-setup</c> first, with nothing saved.
    /// </summary>
    private static async Task<IResult> NewPasswordAsync(NewPasswordRequest req, HttpContext http, CmmsDbContext db, UserManager<AppUser> users, IMemoryCache cache,
        SignInGuard guard, IConfiguration config, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config);
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        if (await ReadTicketAsync(http) is not { Verified: true, NewPassword: true } ticket) return await EndTicketAsync(http, TimedOut());
        var password = req.Password ?? "";
        var outcome = await db.InTransactionAsync(async tk =>
        {
            var user = await LockAsync(db, ticket.UserId, tk);
            if (await RefusalAsync(http, db, user, ticket, tk) is { } refused) return new Outcome(refused, EndTicket: true);
            if (user!.LastLoginAt > ticket.PasswordAt) return new Outcome(TimedOut(), EndTicket: true);
            if (await users.IsLockedOutAsync(user)) return new Outcome(Locked(), EndTicket: true);
            // A pending setup comes first (R29), as at /finish: no session for a required person without an authenticator.
            if (ticket.Setup && user.ProtectedTotpSecret is null) return new Outcome(SetUpFirstAnswer(), Verified: true);
            var v = new Validator();
            foreach (var pv in users.PasswordValidators)
                foreach (var e in (await pv.ValidateAsync(users, user, password)).Errors) v.Add("password", e.Description);
            if (v.IsValid) foreach (var problem in await PasswordRules.ProblemsAsync(db, users.PasswordHasher, user, password, tk)) v.Add("password", problem);
            if (!v.IsValid) return new Outcome(v.Problem());
            var now = DateTimeOffset.UtcNow;
            user.PasswordHash = users.PasswordHasher.HashPassword(user, password);
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MustChangePassword = false;
            await PasswordRules.RecordAsync(db, user, tk);
            await PasswordLinks.EndAllAsync(db, user.Id, now, tk); // a link e-mailed earlier can't undo this password
            AuditLog.Event(db, "AppUser", user.Id, "PasswordRenewed", tenantId: user.TenantId, userId: user.Id, userName: user.FullName);
            await db.SaveChangesAsync(tk);
            // A new password signs every other device out, as renewing does; one session per person then has nothing to ask.
            await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == user.Id), tk);
            var begun = await BeginSessionAsync(http, user, ticket.Options, secondStep: true, tk);
            return new Outcome(begun.Asked, User: user, Session: begun.Session, Verified: begun.Asked is not null);
        }, ct);
        return await AfterAsync(http, ticket, outcome);
    }

    /// <summary>
    /// <c>403 { code: "new-password" }</c>, titled with the reason the database can tell (an administrator's reset, an expired password),
    /// else "Choose a new password." (a password below today's rules, or a renewal the person asked for).
    /// </summary>
    private static async Task<IResult> NewPasswordFirstAsync(CmmsDbContext db, AppUser user, CancellationToken ct)
    {
        var rules = await PasswordRules.SettingsAsync(db, user.TenantId, ct);
        var title = user.MustChangePassword ? PasswordRules.ResetByAdmin
            : PasswordRules.IsExpired(user, rules, DateTimeOffset.UtcNow) ? PasswordRules.Expired : ChooseNewPassword;
        return Results.Problem(title: Translator.T(title), statusCode: StatusCodes.Status403Forbidden, extensions: new Dictionary<string, object?> { ["code"] = "new-password" });
    }

    /// <summary>
    /// <c>POST /api/auth/two-step/setup/start</c>: a new authenticator secret, as in My account (<see cref="TwoStepEndpoints.NewSetupAsync"/>), for the
    /// person on a setup ticket who has no authenticator yet. R29: on a verified ticket, or for a person with no second step at all (else the
    /// password alone would replace a second step the person has). Nothing is saved. The first start gives the ticket 15 minutes from then
    /// (R28); later starts don't move it.
    /// </summary>
    private static async Task<IResult> SetupStartAsync(HttpContext http, CmmsDbContext db, UserManager<AppUser> users, IDataProtectionProvider dp,
        SignInGuard guard, IConfiguration config, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config);
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        if (await ReadTicketAsync(http) is not { Setup: true } ticket) return await EndTicketAsync(http, TimedOut());
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ticket.UserId, ct);
        if (await RefusalAsync(http, db, user, ticket, ct) is { } refused) return await EndTicketAsync(http, refused);
        // Set up meanwhile (another tab), or the ticket already led to a sign-in: from the password again, which then asks for the code.
        if (user!.LastLoginAt > ticket.PasswordAt || user.ProtectedTotpSecret is not null) return await EndTicketAsync(http, TimedOut());
        if (!ticket.Verified && await HasTwoStepAsync(users, user)) return await EndTicketAsync(http, TimedOut());
        if (await users.IsLockedOutAsync(user)) return await EndTicketAsync(http, Locked());
        // R28: installing an authenticator app takes time; the ticket lasts 15 minutes from the first start.
        if (ticket.SetupStartedAt is null) await IssueTicketAsync(http, ticket with { SetupStartedAt = DateTimeOffset.UtcNow });
        return Results.Ok(await TwoStepEndpoints.NewSetupAsync(db, user, dp, ct));
    }

    /// <summary>
    /// <c>POST /api/auth/two-step/setup/confirm</c> <c>{ setupToken, code }</c>: the same confirmation as My account
    /// (<see cref="TwoStepEndpoints.ConfirmSetupAsync"/>, which answers with the recovery codes), holding the person's row; the same R29 rule as
    /// the start. Once confirmed the ticket comes back verified, so <c>/finish</c> signs in after the person has seen their codes.
    /// </summary>
    private static async Task<IResult> SetupConfirmAsync(TwoStepEndpoints.ConfirmRequest req, HttpContext http, CmmsDbContext db, UserManager<AppUser> users,
        IDataProtectionProvider dp, SecurityKeys keys, EmailOutbox mail, SignInGuard guard, IConfiguration config, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config);
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        if (await ReadTicketAsync(http) is not { Setup: true } ticket) return await EndTicketAsync(http, TimedOut());
        var (answer, end, done) = await db.InTransactionAsync<(IResult Answer, bool End, bool Done)>(async tk =>
        {
            var user = await LockAsync(db, ticket.UserId, tk);
            if (await RefusalAsync(http, db, user, ticket, tk) is { } refused) return (refused, true, false);
            if (user!.LastLoginAt > ticket.PasswordAt) return (TimedOut(), true, false);
            if (await users.IsLockedOutAsync(user)) return (Locked(), true, false);
            // R29, as at the start; a repeat of a confirmation that already went through (double tap) still answers "done".
            if (!ticket.Verified && await HasTwoStepAsync(users, user) && !await TwoStepEndpoints.SetupAlreadyConfirmedAsync(user, req.SetupToken, dp))
                return (TimedOut(), true, false);
            var (confirmed, ok) = await TwoStepEndpoints.ConfirmSetupAsync(db, user, req, dp, keys, mail, tk);
            return (confirmed, false, ok);
        }, ct);
        if (end) await http.SignOutAsync(PendingScheme);
        else if (done && !ticket.Verified) await IssueTicketAsync(http, ticket with { Verified = true });
        return answer;
    }

    /// <summary>After a step's transaction: the session's cookie (and the ticket ends), the verified ticket for what is left, or the refusal.</summary>
    private static async Task<IResult> AfterAsync(HttpContext http, Ticket ticket, Outcome outcome)
    {
        if (outcome.Session is { } session)
        {
            await http.SignOutAsync(PendingScheme);
            return await SignInCookieAsync(http, outcome.User!, ticket.Options, session);
        }
        if (outcome.Verified)
        {
            if (!ticket.Verified) await IssueTicketAsync(http, ticket with { Verified = true });
            return outcome.Answer!;
        }
        if (outcome.EndTicket) await http.SignOutAsync(PendingScheme);
        return outcome.Answer!;
    }

    /// <summary>
    /// Why a ticket can't be used now, or null: the person can no longer sign in (gone, deactivated, anonymised, a service account, their
    /// organization switched off or suspended), or their security stamp changed since the first step (a new password, an administrator's reset),
    /// or they are an office user now outside the organization's allowed networks (the ticket was started inside them).
    /// </summary>
    private static async Task<IResult?> RefusalAsync(HttpContext http, CmmsDbContext db, AppUser? user, Ticket ticket, CancellationToken ct)
    {
        if (user is null || !user.IsActive || user.IsServiceAccount || user.IsSupportAccount || user.AnonymisedAt is not null) return TimedOut();
        var standing = await AuthEndpoints.StandingAsync(db, user, ct);
        if (!standing.CanTry) return TimedOut();
        if (standing.Suspended) return AuthEndpoints.SubscriptionEnded();
        if ((user.SecurityStamp ?? "") != ticket.Stamp) return TimedOut();
        // The person left the allowed networks between the steps (0.30.0): no session from there either.
        return await OrgNetworks.CheckSignInAsync(http, db, user, ct);
    }

    /// <summary>Takes the person's row for this transaction (other steps for the same person wait), then reads it fresh, tracked.</summary>
    private static async Task<AppUser?> LockAsync(CmmsDbContext db, Guid userId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM AspNetUsers WITH (UPDLOCK, ROWLOCK) WHERE Id = {userId}", ct);
        db.ChangeTracker.Clear();
        return await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
    }

    // ---------------- The ticket ----------------

    private static Task IssueTicketAsync(HttpContext http, Ticket t)
    {
        static Claim Flag(string type, bool on) => new(type, on ? "true" : "false");
        var identity = new ClaimsIdentity(
        [
            new Claim(UserClaim, t.UserId.ToString()),
            new Claim(PasswordAtClaim, t.PasswordAt.UtcTicks.ToString(CultureInfo.InvariantCulture)),
            new Claim(StampClaim, t.Stamp),
            Flag(RememberClaim, t.Options.RememberMe), Flag(TechnicianClaim, t.Options.Technician), Flag(EndOthersClaim, t.Options.EndOtherSessions),
            Flag(VerifiedClaim, t.Verified), Flag(SetupClaim, t.Setup), Flag(NewPasswordClaim, t.NewPassword),
        ], PendingScheme);
        if (t.SetupStartedAt is { } started) identity.AddClaim(new Claim(SetupStartedClaim, started.UtcTicks.ToString(CultureInfo.InvariantCulture)));
        // A re-issued ticket (verified) keeps its deadline; only the start of a setup at sign-in moves it (R28).
        return http.SignInAsync(PendingScheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = false, ExpiresUtc = t.Deadline });
    }

    /// <summary>The request's ticket, or null: none, unreadable, run out by the cookie's clock or by the time inside it.</summary>
    private static async Task<Ticket?> ReadTicketAsync(HttpContext http)
    {
        var auth = await http.AuthenticateAsync(PendingScheme);
        if (!auth.Succeeded || auth.Principal is not { } p) return null;
        if (!Guid.TryParse(p.FindFirstValue(UserClaim), out var userId)) return null;
        if (Time(p.FindFirstValue(PasswordAtClaim)) is not { } at) return null;
        DateTimeOffset? started = null;
        if (p.FindFirstValue(SetupStartedClaim) is { } raw && (started = Time(raw)) is null) return null;
        if (p.FindFirstValue(StampClaim) is not { } stamp) return null;
        bool Flag(string type) => p.FindFirstValue(type) == "true";
        var ticket = new Ticket(userId, at, stamp, new SignInOptions(Flag(RememberClaim), Flag(TechnicianClaim), Flag(EndOthersClaim)),
            Flag(VerifiedClaim), Flag(SetupClaim), Flag(NewPasswordClaim), started);
        // The time inside the ticket, whatever the cookie says: never from the future, and not past its deadline.
        var now = DateTimeOffset.UtcNow;
        // A setup starts within the password's own 5 minutes, once (R28): no ticket lives longer than 5 + 15 minutes.
        if (at > now.AddMinutes(1) || started > now.AddMinutes(1) || started < at || started > at + PendingLife || (started is not null && !ticket.Setup)
            || now > ticket.Deadline) return null;
        return ticket;

        static DateTimeOffset? Time(string? value) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks <= DateTimeOffset.MaxValue.UtcTicks
                ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    }

    private static async Task<IResult> EndTicketAsync(HttpContext http, IResult answer)
    {
        await http.SignOutAsync(PendingScheme);
        return answer;
    }

    // ---------------- Answers ----------------

    /// <summary>The ticket can't be used: back to the e-mail and password.</summary>
    private static IResult TimedOut() => Results.Problem(title: Translator.T(SignInAgain), statusCode: StatusCodes.Status401Unauthorized);

    private static IResult Locked() => Results.Problem(title: Translator.T(TwoStepEndpoints.LockedOut), statusCode: StatusCodes.Status429TooManyRequests);

    /// <summary>"That code didn't work." With <paramref name="hint"/> (a code from 2 to 10 steps away): <c>hint: "check-time"</c> and a line about the phone's clock.</summary>
    private static IResult WrongCode(bool hint) => hint
        ? Results.Problem(title: Translator.T(TwoStepUser.WrongCode), detail: Translator.T(CheckTime), statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?> { ["hint"] = "check-time" })
        : Results.Problem(title: Translator.T(TwoStepUser.WrongCode), statusCode: StatusCodes.Status400BadRequest);
}
