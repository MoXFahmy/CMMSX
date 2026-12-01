using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Passkeys on the web (0.30.0, design §6.2–§6.4): Identity 10's passkeys, the person always verified (fingerprint, face or PIN), bound to
/// <c>App:PublicUrl</c>'s host and accepted only from that site's own pages.
/// <list type="bullet">
/// <item>My account › Two-step sign-in: <c>/api/auth/me/passkeys</c> adds, renames and removes the person's own passkeys, each named (1–60
/// characters, kept in the name Identity's passkey record has). A passkey signs in on its own, so adding one needs the current password, and
/// proof of the second factor when two-step is already on (R31): a stolen session can't plant one. A passkey is two-step on its own (§6.2),
/// so the first one turns two-step on and removing the last one, with no authenticator and no recovery codes left, turns it off again (R30).</item>
/// <item>Sign-in: <c>/api/auth/passkey</c>, only after the e-mail is typed (no sign-in without it). The request options never list anyone's
/// passkeys (R32: discoverable credentials, the same for every address); the passkey's owner must be the typed address's person. The answer is
/// checked here with
/// <c>PerformPasskeyAssertionAsync</c>, never <c>PasskeySignInAsync</c>: the gate (<see cref="SignInGate"/>) signs in, told
/// <see cref="FirstStep.Passkey"/> (only this file and the gate may say that, R30). The person's standing is checked as at the password; a
/// failed answer counts toward the lockout like a wrong password (<see cref="TwoStepUser.CountFailureAsync"/>); a locked person is refused.</item>
/// </list>
/// Nothing about the credential (its id, its key, the authenticator's answers) is written to the activity log or the application log.
/// </summary>
public static class PasskeyEndpoints
{
    public const int NameMax = 60;
    public const string NameRule = "Give the passkey a name of up to 60 characters.";
    public const string NotAdded = "That passkey couldn't be added. Try again.";
    public const string NotFound = "That passkey wasn't found.";
    public const string DidntWork = "That passkey didn't work.";
    public const string TimedOut = "This passkey sign-in timed out. Try again.";

    /// <summary>
    /// The cookie that says whom a sign-in's options were made for (nobody, for an address that can't sign in) and when: 5 minutes, like the
    /// challenge Identity keeps in its own cookie, on <see cref="ChallengePath"/> only. A failed answer is counted against that person, and the
    /// options are good for one sign-in.
    /// </summary>
    public const string ChallengeCookie = "cmx.passkey";
    public const string ChallengePath = "/api/auth/passkey";
    public static readonly TimeSpan ChallengeLife = TimeSpan.FromMinutes(5);
    private const string ChallengePurpose = "Passkey.SignIn";

    /// <summary>A browser's answer is a few kilobytes at most; anything far bigger isn't one.</summary>
    private const int MaxCredentialJson = 64 * 1024;

    /// <summary>R31: the current password, and when two-step is already on a code or a recovery code (or none, in a fresh second step).</summary>
    public sealed record ProofRequest(string? Password, string? Code, string? RecoveryCode);
    public sealed record AddRequest(string? CredentialJson, string? Name);
    public sealed record NameRequest(string? Name);
    public sealed record OptionsRequest(string? Email);
    /// <param name="Technician">Signing in from the technician view; <paramref name="EndOtherSessions"/> answers one session per person ahead,
    /// as at the password (the question can also be answered at <c>/api/auth/two-step/finish</c> without the passkey again).</param>
    public sealed record SignInRequest(string? CredentialJson, bool RememberMe, bool Technician = false, bool EndOtherSessions = false);

    /// <summary>A passkey as My account lists it: its id (the credential's id, base64url), its name and when it was added. Never its key.</summary>
    public static object View(UserPasskeyInfo p) => new { id = Base64Url.EncodeToString(p.CredentialId), name = p.Name, createdAt = p.CreatedAt };

    // ---------------- Set-up ----------------

    /// <summary>
    /// Identity's passkey options: the relying party is <c>App:PublicUrl</c>'s host (the request's host when it isn't set), user verification
    /// is required, every passkey must be a discoverable credential (R34: sign-in never lists anyone's passkeys, R32, so a credential the
    /// authenticator couldn't find by itself could be added but never sign in), and the page's origin must be the site's own (not merely the request's
    /// <c>Origin</c> header, Identity's default): <c>App:PublicUrl</c>'s scheme, host and port, or the request's own when it isn't set.
    /// </summary>
    public static void Configure(IdentityPasskeyOptions o, IConfiguration config)
    {
        o.ServerDomain = PublicSite(config)?.Host; // null: Identity takes the request's host
        o.UserVerificationRequirement = "required";
        o.ResidentKeyRequirement = "required"; // R34
        o.ValidateOrigin = ctx => ValueTask.FromResult(!ctx.CrossOrigin && OriginAllowed(ctx.Origin, ctx.HttpContext.Request, config));
    }

    private static Uri? PublicSite(IConfiguration config) =>
        config["App:PublicUrl"] is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var site) ? site : null;

    internal static bool OriginAllowed(string? origin, HttpRequest request, IConfiguration config)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var from)) return false;
        if (PublicSite(config) is { } site) return Same(from, site.Scheme, site.Host, site.Port);
        return Same(from, request.Scheme, request.Host.Host, request.Host.Port ?? (request.IsHttps ? 443 : 80));

        static bool Same(Uri o, string scheme, string host, int port) =>
            o.Scheme.Equals(scheme, StringComparison.OrdinalIgnoreCase) && o.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && o.Port == port;
    }

    public static void MapPasskeyEndpoints(this RouteGroupBuilder api)
    {
        // My account: personal, so under /api/auth (exempt from the read-only gate, closed to API keys).
        var me = api.MapGroup("/auth/me/passkeys").WithTags("Auth").RequireAuthorization();
        me.MapPost("/options", CreationOptionsAsync);
        me.MapPost("", AddAsync);
        me.MapPut("/{id}", RenameAsync);
        me.MapDelete("/{id}", RemoveAsync);

        // Signing in: acts for nobody (SignsIn), whoever the browser may still be signed in as.
        var signIn = api.MapGroup("/auth/passkey").WithTags("Auth").AllowAnonymous().SignsIn();
        signIn.MapPost("/options", RequestOptionsAsync);
        signIn.MapPost("", AnswerAsync);
    }

    private static IResult Refuse(string text) => Results.Problem(title: Translator.T(text), statusCode: StatusCodes.Status400BadRequest);
    private static IResult Missing() => Results.Problem(title: Translator.T(NotFound), statusCode: StatusCodes.Status404NotFound);
    private static IResult NameProblem() => new Validator().When(true, "name", NameRule).Problem();

    /// <summary>The name trimmed, or null when it is empty or longer than <see cref="NameMax"/>.</summary>
    private static string? CleanName(string? name) => name?.Trim() is { Length: > 0 and <= NameMax } clean ? clean : null;

    private static Dictionary<string, object?> Named(string? name) => new() { ["Passkey"] = new { to = name } };

    // ---------------- My account ----------------

    /// <summary>
    /// <c>POST /api/auth/me/passkeys/options</c> <c>{ password, code?, recoveryCode? }</c>: creation options for the browser, its challenge kept
    /// in Identity's own 5-minute cookie. R31: a passkey signs in on its own, so the current password always, and when two-step is already on
    /// proof of the second factor too (<see cref="TwoStepEndpoints.ProofAsync"/>: a code, a recovery code, or a fresh second step). Checked
    /// here, before the browser asks the person to create anything: only these options let <c>POST /api/auth/me/passkeys</c> add a passkey
    /// (Identity accepts an answer only to its own creation challenge, bound to this person), so no passkey is left on a device when the
    /// password is wrong. A blank password or proof isn't counted; wrong ones count toward the lockout.
    /// </summary>
    private static async Task<IResult> CreationOptionsAsync([Microsoft.AspNetCore.Mvc.FromBody] ProofRequest? req, HttpContext http, ITenantContext ctx, CmmsDbContext db,
        UserManager<AppUser> users, SignInManager<AppUser> signIn, IDataProtectionProvider dp, SecurityKeys keys, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, ct);
        if (user is null) return Results.Unauthorized();
        if (user.IsServiceAccount) return Refuse(TwoStepEndpoints.NoServiceAccounts);
        if (await TwoStepEndpoints.PasswordAsync(db, user, req?.Password, users, ct) is { } wrongPassword) return wrongPassword;
        if (await SignInGate.HasTwoStepAsync(users, user)
            && await TwoStepEndpoints.ProofAsync(http, db, user, req?.Code, req?.RecoveryCode, users, dp, keys, ct) is { } refused)
            return refused;
        var options = await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = await users.GetUserIdAsync(user), Name = TwoStepEndpoints.AccountName(user), DisplayName = user.FullName,
        });
        return Results.Content(options, "application/json");
    }

    /// <summary>
    /// <c>POST /api/auth/me/passkeys</c> <c>{ credentialJson, name }</c>: the browser's answer to the creation options (which needed the
    /// password and proof, R31), checked by Identity (its own creation challenge for this person, origin, relying party, the person verified, a
    /// key nobody has added yet). Saved with its name; two-step is on from now; the
    /// activity entry <c>PasskeyAdded</c> and the notice. A wrong name is refused before the answer is used, so it can be sent again.
    /// </summary>
    private static async Task<IResult> AddAsync(AddRequest req, ITenantContext ctx, CmmsDbContext db, UserManager<AppUser> users, SignInManager<AppUser> signIn,
        EmailOutbox mail, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, ct);
        if (user is null) return Results.Unauthorized();
        if (user.IsServiceAccount) return Refuse(TwoStepEndpoints.NoServiceAccounts);
        if (CleanName(req.Name) is not { } name) return NameProblem();
        if (string.IsNullOrWhiteSpace(req.CredentialJson) || req.CredentialJson.Length > MaxCredentialJson) return Refuse(NotAdded);
        PasskeyAttestationResult result;
        try { result = await signIn.PerformPasskeyAttestationAsync(req.CredentialJson); }
        catch (InvalidOperationException) { return Refuse(TwoStepEndpoints.SetupExpired); } // no creation under way (its cookie ran out)
        if (!result.Succeeded || result.UserEntity.Id != await users.GetUserIdAsync(user)) return Refuse(NotAdded);

        var passkey = result.Passkey;
        passkey.Name = name;
        user.TwoStepEnabledAt ??= DateTimeOffset.UtcNow; // a passkey is two-step on its own (§6.2)
        AuditLog.Event(db, "AppUser", user.Id, "PasskeyAdded", Named(name));
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, ct);
        await mail.TwoStepNoticeAsync(db, tenant, user, TwoStepNotice.PasskeyAdded, null, ct);
        // Identity saves the person with the passkey: the entry and the notice go in the same save.
        if (!(await users.AddOrUpdatePasskeyAsync(user, passkey)).Succeeded) return Refuse(NotAdded);
        return Results.Ok(View(passkey));
    }

    /// <summary>The person's own passkey by its id (base64url), or null: not theirs, not there, or not an id at all.</summary>
    private static async Task<UserPasskeyInfo?> FindAsync(UserManager<AppUser> users, AppUser user, string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 2048) return null;
        byte[] credentialId;
        try { credentialId = Base64Url.DecodeFromChars(id); }
        catch (FormatException) { return null; }
        return credentialId.Length == 0 ? null : await users.GetPasskeyAsync(user, credentialId);
    }

    /// <summary><c>PUT /api/auth/me/passkeys/{id}</c> <c>{ name }</c>: renames one of the person's own passkeys.</summary>
    private static async Task<IResult> RenameAsync(string id, NameRequest req, ITenantContext ctx, CmmsDbContext db, UserManager<AppUser> users, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, ct);
        if (user is null) return Results.Unauthorized();
        if (await FindAsync(users, user, id) is not { } passkey) return Missing();
        if (CleanName(req.Name) is not { } name) return NameProblem();
        passkey.Name = name;
        if (!(await users.AddOrUpdatePasskeyAsync(user, passkey)).Succeeded) return Refuse(TwoStepEndpoints.Changed);
        return Results.Ok(View(passkey));
    }

    /// <summary>
    /// <c>DELETE /api/auth/me/passkeys/{id}</c>: removes one of the person's own passkeys (<c>PasskeyRemoved</c>). Holding the person's row, so
    /// two removals at once can't both miss that the last one went: when no passkey is left and neither an authenticator nor recovery codes,
    /// two-step is off again (R30: <c>TwoStepDisabled</c> and the "turned off" notice), never "on" with nothing to use.
    /// </summary>
    private static async Task<IResult> RemoveAsync(string id, ITenantContext ctx, CmmsDbContext db, UserManager<AppUser> users, EmailOutbox mail, CancellationToken ct)
    {
        return await db.InTransactionAsync(async tk =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM AspNetUsers WITH (UPDLOCK, ROWLOCK) WHERE Id = {ctx.UserId}", tk);
            db.ChangeTracker.Clear();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, tk);
            if (user is null) return Results.Unauthorized();
            if (await FindAsync(users, user, id) is not { } passkey) return Missing();
            AuditLog.Event(db, "AppUser", user.Id, "PasskeyRemoved", Named(passkey.Name));
            var others = (await users.GetPasskeysAsync(user)).Count(p => !p.CredentialId.AsSpan().SequenceEqual(passkey.CredentialId));
            if (others == 0 && user.ProtectedTotpSecret is null && user.RecoveryCodeHashes.Count == 0 && user.TwoStepEnabledAt is not null)
            {
                TwoStepUser.Clear(user);
                AuditLog.Event(db, "AppUser", user.Id, "TwoStepDisabled");
                var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, tk);
                await mail.TwoStepNoticeAsync(db, tenant, user, TwoStepNotice.TurnedOff, null, tk);
            }
            await users.RemovePasskeyAsync(user, passkey.CredentialId);
            await db.SaveChangesAsync(tk); // anything Identity's own save left (it refuses a person who no longer passes its checks)
            return Results.Ok(new { ok = true });
        }, ct);
    }

    // ---------------- Signing in ----------------

    /// <summary>
    /// <c>POST /api/auth/passkey/options</c> <c>{ email }</c>: request options for the browser. R32: always for discoverable credentials, with no
    /// list of anyone's passkeys, whatever the address: an unknown one, a person without passkeys and a person with some get the same options
    /// (only the challenge differs), so nobody learns whether an address has an account or passkeys. The options' cookie remembers the typed
    /// address's person (nobody for an unknown address or a person who can't sign in: switched off, anonymised, a service account, an
    /// organization that is off); the answer must come from that person's own passkey. Turned away while the address guard blocks the visitor.
    /// </summary>
    private static async Task<IResult> RequestOptionsAsync([Microsoft.AspNetCore.Mvc.FromBody] OptionsRequest? req, HttpContext http, CmmsDbContext db,
        UserManager<AppUser> users, SignInManager<AppUser> signIn, IDataProtectionProvider dp, SignInGuard guard, IConfiguration config, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config); // in memory only (0.29.0)
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        var email = req?.Email?.Trim();
        var user = string.IsNullOrEmpty(email) || email.Length > 256 ? null : await users.FindByEmailAsync(email);
        if (user is not null && !await CanTryAsync(db, user, ct)) user = null;
        var options = await signIn.MakePasskeyRequestOptionsAsync(null); // R32: no allow list, for anyone
        WriteChallenge(http, dp, user?.Id ?? Guid.Empty, DateTimeOffset.UtcNow);
        return Results.Content(options, "application/json");
    }

    /// <summary>Whether the person may try to sign in at all (as <c>/auth/login</c> decides before the password).</summary>
    private static async Task<bool> CanTryAsync(CmmsDbContext db, AppUser user, CancellationToken ct) =>
        user is { IsActive: true, IsServiceAccount: false, AnonymisedAt: null } && (await AuthEndpoints.StandingAsync(db, user, ct)).CanTry;

    /// <summary>
    /// <c>POST /api/auth/passkey</c> <c>{ credentialJson, rememberMe }</c>. In order: the address guard; the options' cookie (none, or run out:
    /// "timed out", not counted); the person the options were for, refused while locked out (429, as a right code would be); the answer, checked
    /// by Identity against the challenge, the site's origin, the relying party, the person verified, the stored key and its sign count. A failed
    /// answer counts toward that person's lockout and the address guard (<c>SignInFailed</c>, or <c>LockedOut</c> for the one that locks). Then,
    /// as at the password: the person can still sign in (else like an unknown address), a suspended organization (only now does the visitor
    /// learn why), a sign-up still waiting for its e-mail, (allowed networks, Task 10). The options are good for one sign-in: a repeat of the
    /// same answer, or options from before the person's last sign-in, is "timed out" and isn't counted. The passkey's sign count is kept,
    /// <c>SignedInWithPasskey</c> is logged, and the gate takes over: a password that expired or that an administrator reset is replaced first
    /// without the old one (403 <c>new-password</c>, then <c>/api/auth/two-step/new-password</c>, §6.4.7); otherwise the session.
    /// </summary>
    private static async Task<IResult> AnswerAsync([Microsoft.AspNetCore.Mvc.FromBody] SignInRequest? req, HttpContext http, CmmsDbContext db,
        UserManager<AppUser> users, SignInManager<AppUser> signIn, IDataProtectionProvider dp, SignInGuard guard, IConfiguration config, EmailOutbox mail,
        ILoggerFactory logs, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config);
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        var challenge = ReadChallenge(http, dp);
        EndChallenge(http); // good for one answer, whatever happens next
        if (challenge is null)
        {
            await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme); // Identity's half of the challenge goes too
            return Expired();
        }
        var expected = challenge.UserId == Guid.Empty ? null : await users.FindByIdAsync(challenge.UserId.ToString());
        if (expected is not null && await users.IsLockedOutAsync(expected))
        {
            await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            guard.Failed(address); // a locked account counts too, as at the password
            return Locked();
        }

        PasskeyAssertionResult<AppUser>? result = null;
        if (req?.CredentialJson is { Length: > 0 and <= MaxCredentialJson } json)
        {
            try { result = await signIn.PerformPasskeyAssertionAsync(json); }
            catch (InvalidOperationException) { return Expired(); } // Identity has no challenge under way (its cookie ran out)
        }
        else await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
        // No sign-in without the person's own e-mail (R32): Identity found the passkey's owner from the answer's user handle; anyone but the
        // typed address's person (or any answer for an address that can't sign in) fails like a wrong passkey, counted against that person.
        if (result is not { Succeeded: true } || expected is null || result.User.Id != expected.Id)
            return await FailedAsync(http, db, expected, guard, address, ct);

        var user = result.User;
        var standing = await AuthEndpoints.StandingAsync(db, user, ct);
        if (!await CanTryAsync(db, user, ct)) return await FailedAsync(http, db, null, guard, address, ct);
        if (standing.Suspended) return AuthEndpoints.SubscriptionEnded(); // only a right passkey learns why, as with the password
        if (await AuthEndpoints.PendingGateAsync(db, user, config, mail, logs, ct) is { } waiting) return waiting;
        // Allowed networks (Task 10) are checked here.

        // Good for one sign-in: taken only while the person hasn't signed in since the options were made. A captured answer sent again with
        // its cookies (from a passkey whose sign count stays at 0, as many do) is turned away.
        var now = DateTimeOffset.UtcNow;
        if (await db.Users.IgnoreQueryFilters().Where(u => u.Id == user.Id && (u.LastLoginAt == null || u.LastLoginAt <= challenge.At))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastLoginAt, now), ct) != 1)
            return Expired();
        user.LastLoginAt = now; // the copy Identity saves below

        var details = AuthEndpoints.Device(http);
        details["Passkey"] = new { to = result.Passkey.Name };
        AuditLog.Event(db, "AppUser", user.Id, "SignedInWithPasskey", details, user.TenantId, user.Id, user.FullName);
        // The new sign count and backed-up flag: a cloned key shows itself by a count that goes back. Saved with the entry.
        if (!(await users.AddOrUpdatePasskeyAsync(user, result.Passkey)).Succeeded) return DidntWorkAnswer();

        var rules = await PasswordRules.SettingsAsync(db, user.TenantId, ct);
        var newPassword = user.MustChangePassword || PasswordRules.IsExpired(user, rules, now);
        var opts = new SignInOptions(req!.RememberMe, req.Technician, req.EndOtherSessions);
        return await SignInGate.AfterFirstStepAsync(http, user, opts, FirstStep.Passkey, newPassword, ct);
    }

    /// <summary>
    /// A failed answer: counted by the address guard, and toward the lockout of the person the options were for (when there is one), in one
    /// statement like a wrong password (R25). The eighth locks them (429).
    /// </summary>
    private static async Task<IResult> FailedAsync(HttpContext http, CmmsDbContext db, AppUser? person, SignInGuard guard, string address, CancellationToken ct)
    {
        guard.Failed(address);
        if (person is null) return DidntWorkAnswer();
        var failed = await TwoStepUser.CountFailureAsync(db, person.Id, ct);
        AuditLog.Event(db, "AppUser", person.Id, failed.LockedByThis ? "LockedOut" : "SignInFailed", AuthEndpoints.Device(http), person.TenantId, person.Id, person.FullName);
        await db.SaveChangesAsync(ct);
        return failed.Locked ? Locked() : DidntWorkAnswer();
    }

    private static IResult DidntWorkAnswer() => Results.Problem(title: Translator.T(DidntWork), statusCode: StatusCodes.Status401Unauthorized);
    private static IResult Expired() => Results.Problem(title: Translator.T(TimedOut), statusCode: StatusCodes.Status401Unauthorized);
    private static IResult Locked() => Results.Problem(title: Translator.T(TwoStepEndpoints.LockedOut), statusCode: StatusCodes.Status429TooManyRequests);

    // ---------------- The options' cookie ----------------

    private sealed record Challenge(Guid UserId, DateTimeOffset At);

    private static ITimeLimitedDataProtector ChallengeProtector(IDataProtectionProvider dp) => dp.CreateProtector(ChallengePurpose).ToTimeLimitedDataProtector();

    private static CookieOptions ChallengeCookieOptions(HttpContext http) =>
        new() { HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = http.Request.IsHttps, Path = ChallengePath, IsEssential = true };

    private static void WriteChallenge(HttpContext http, IDataProtectionProvider dp, Guid userId, DateTimeOffset at)
    {
        var value = ChallengeProtector(dp).Protect($"{userId:N}:{at.UtcTicks.ToString(CultureInfo.InvariantCulture)}", ChallengeLife);
        var options = ChallengeCookieOptions(http);
        options.MaxAge = ChallengeLife;
        http.Response.Cookies.Append(ChallengeCookie, value, options);
    }

    private static Challenge? ReadChallenge(HttpContext http, IDataProtectionProvider dp)
    {
        if (!http.Request.Cookies.TryGetValue(ChallengeCookie, out var raw) || string.IsNullOrEmpty(raw)) return null;
        try
        {
            var parts = ChallengeProtector(dp).Unprotect(raw).Split(':');
            if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var userId)
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks > DateTimeOffset.MaxValue.UtcTicks) return null;
            return new Challenge(userId, new DateTimeOffset(ticks, TimeSpan.Zero));
        }
        catch (CryptographicException) { return null; } // tampered, from another key ring, or run out
    }

    private static void EndChallenge(HttpContext http) => http.Response.Cookies.Delete(ChallengeCookie, ChallengeCookieOptions(http));
}
