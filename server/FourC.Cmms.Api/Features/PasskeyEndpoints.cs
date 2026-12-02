using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FourC.Cmms.Api.Features.Support;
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
    /// The cookie that says whom a sign-in's options were made for (nobody, for an address that can't sign in), when, and (R36) a hash of the
    /// challenge those very options carried: 5 minutes, like the challenge Identity keeps in its own cookie, on <see cref="ChallengePath"/>
    /// only. The answer must answer that challenge; a failed one is counted against that person; the options are good for one sign-in, in
    /// order (<see cref="AppUser.LastPasskeyOptionsAt"/>).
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
    /// <summary>R37: needed only when the removal would turn two-step off (the last passkey, no authenticator, no recovery codes).</summary>
    public sealed record RemoveRequest(string? Password, string? Code, string? RecoveryCode);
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
        me.MapDelete("/{id}", DeleteAsync);
        me.MapPost("/{id}/remove", RemoveWithProofAsync);
        me.NotForSupport(); // 0.30.1: the support account has no passkeys of its own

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

    /// <summary><c>DELETE /api/auth/me/passkeys/{id}</c>: removes a passkey when that leaves two-step as it is (see <see cref="RemoveAsync"/>).</summary>
    private static Task<IResult> DeleteAsync(string id, HttpContext http, ITenantContext ctx, CmmsDbContext db, UserManager<AppUser> users, PermissionService perms,
        IDataProtectionProvider dp, SecurityKeys keys, EmailOutbox mail, CancellationToken ct) =>
        RemoveAsync(id, null, http, ctx, db, users, perms, dp, keys, mail, ct);

    /// <summary><c>POST /api/auth/me/passkeys/{id}/remove</c> <c>{ password?, code?, recoveryCode? }</c>: the same, with what turning two-step off needs.</summary>
    private static Task<IResult> RemoveWithProofAsync(string id, [Microsoft.AspNetCore.Mvc.FromBody] RemoveRequest? req, HttpContext http, ITenantContext ctx, CmmsDbContext db,
        UserManager<AppUser> users, PermissionService perms, IDataProtectionProvider dp, SecurityKeys keys, EmailOutbox mail, CancellationToken ct) =>
        RemoveAsync(id, req, http, ctx, db, users, perms, dp, keys, mail, ct);

    /// <summary>
    /// Removes one of the person's own passkeys (<c>PasskeyRemoved</c>), holding the person's row, so two removals at once can't both miss that
    /// the last one went. When no passkey would be left and neither an authenticator nor recovery codes, the removal turns two-step off (R30:
    /// <c>TwoStepDisabled</c> and the "turned off" notice, never "on" with nothing to use), so it needs what turning it off needs (R37): refused
    /// while the organization requires two-step of the person (the text <c>/off</c> gives), then the current password and proof of the second
    /// factor (a fresh second step counts: a person with passkeys only has no code). Blank ones aren't counted; wrong ones are. DELETE carries
    /// no body, so it removes only passkeys that leave two-step on, and asks for the password otherwise; <c>POST …/remove</c> carries them.
    /// </summary>
    private static async Task<IResult> RemoveAsync(string id, RemoveRequest? req, HttpContext http, ITenantContext ctx, CmmsDbContext db, UserManager<AppUser> users,
        PermissionService perms, IDataProtectionProvider dp, SecurityKeys keys, EmailOutbox mail, CancellationToken ct)
    {
        return await db.InTransactionAsync(async tk =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM AspNetUsers WITH (UPDLOCK, ROWLOCK) WHERE Id = {ctx.UserId}", tk);
            db.ChangeTracker.Clear();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, tk);
            if (user is null) return Results.Unauthorized();
            if (await FindAsync(users, user, id) is not { } passkey) return Missing();
            var others = (await users.GetPasskeysAsync(user)).Count(p => !p.CredentialId.AsSpan().SequenceEqual(passkey.CredentialId));
            var turnsOff = others == 0 && user.ProtectedTotpSecret is null && user.RecoveryCodeHashes.Count == 0 && user.TwoStepEnabledAt is not null;
            if (turnsOff)
            {
                if (await TwoStepRules.RequiredAsync(db, perms, user, tk)) return Refuse(TwoStepEndpoints.Required);
                if (await TwoStepEndpoints.PasswordAsync(db, user, req?.Password, users, tk) is { } wrongPassword) return wrongPassword;
                if (await TwoStepEndpoints.ProofAsync(http, db, user, req?.Code, req?.RecoveryCode, users, dp, keys, tk) is { } refused) return refused;
            }
            AuditLog.Event(db, "AppUser", user.Id, "PasskeyRemoved", Named(passkey.Name));
            if (turnsOff)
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
        using (var parsed = JsonDocument.Parse(options))
            WriteChallenge(http, dp, user?.Id ?? Guid.Empty, DateTimeOffset.UtcNow, ChallengeHash(parsed.RootElement.GetProperty("challenge").GetString())
                ?? throw new InvalidOperationException("Identity's request options carry no challenge."));
        return Results.Content(options, "application/json");
    }

    /// <summary>Whether the person may try to sign in at all (as <c>/auth/login</c> decides before the password).</summary>
    private static async Task<bool> CanTryAsync(CmmsDbContext db, AppUser user, CancellationToken ct) =>
        user is { IsActive: true, IsServiceAccount: false, IsSupportAccount: false, AnonymisedAt: null } && (await AuthEndpoints.StandingAsync(db, user, ct)).CanTry;

    /// <summary>
    /// <c>POST /api/auth/passkey</c> <c>{ credentialJson, rememberMe }</c>. In order: the address guard; the options' cookie (none, or run out:
    /// "timed out", not counted); the person the options were for, refused while locked out (429, as a right code would be); R36: the answer
    /// must answer the challenge those options carried (else "timed out", not counted: it is an answer to other options, a captured one paired
    /// with options fetched later, or another tab's); the answer, checked by Identity against its own challenge cookie, the site's origin, the
    /// relying party, the person verified, the stored key and its sign count. A failed
    /// answer counts toward that person's lockout and the address guard (<c>SignInFailed</c>, or <c>LockedOut</c> for the one that locks). Then,
    /// as at the password: the person can still sign in (else like an unknown address), a suspended organization (only now does the visitor
    /// learn why), a sign-up still waiting for its e-mail, (allowed networks, Task 10). The options are good for one sign-in, in order (R36): a
    /// repeat of the same answer, or options made before the last ones the person answered, is "timed out" and isn't counted. Nothing here
    /// moves the person's last sign-in time: only a session does, in the gate. The passkey's sign count is kept,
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

        var json = req?.CredentialJson is { Length: > 0 and <= MaxCredentialJson } given ? given : null;
        var (reading, answered) = json is null ? (AnswerReading.NotAnAnswer, null) : AnsweredChallenge(json);
        if (reading == AnswerReading.NotAnAnswer)
        {
            await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            return await FailedAsync(http, db, expected, guard, address, ct); // not an answer at all: like a wrong passkey
        }
        // R36: the answer is to these options' own challenge, or it is no answer to them (also when it names something twice, so that what
        // CMX read and what Identity would read could differ). Compared in constant time.
        if (reading == AnswerReading.Ambiguous || !CryptographicOperations.FixedTimeEquals(answered, challenge.Hash))
        {
            await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            return Expired();
        }
        PasskeyAssertionResult<AppUser> result;
        try { result = await signIn.PerformPasskeyAssertionAsync(json!); }
        catch (InvalidOperationException) { return Expired(); } // Identity has no challenge under way (its cookie ran out)
        // No sign-in without the person's own e-mail (R32): Identity found the passkey's owner from the answer's user handle; anyone but the
        // typed address's person (or any answer for an address that can't sign in) fails like a wrong passkey, counted against that person.
        if (!result.Succeeded || expected is null || result.User.Id != expected.Id)
            return await FailedAsync(http, db, expected, guard, address, ct);

        var user = result.User;
        var standing = await AuthEndpoints.StandingAsync(db, user, ct);
        if (!await CanTryAsync(db, user, ct)) return await FailedAsync(http, db, null, guard, address, ct);
        if (standing.Suspended) return AuthEndpoints.SubscriptionEnded(); // only a right passkey learns why, as with the password
        if (await AuthEndpoints.PendingGateAsync(db, user, config, mail, logs, ct) is { } waiting) return waiting;
        // Allowed networks (0.30.0): after the assertion, before the options are spent and before anything else is said.
        if (await OrgNetworks.CheckSignInAsync(http, db, user, ct) is { } outside) return outside;

        // R36: good for one sign-in, in order. Claimed in one statement: these options' time is taken only when it is later than that of the
        // last options the person answered, so a captured answer sent again with its cookies (from a passkey whose sign count stays at 0, as
        // many do), or an older one held back, is turned away. The options' time comes from CMX's own cookie, which names the challenge the
        // answer was just matched with, so it can't be swapped for a later one. The last sign-in time isn't touched (only a session moves it).
        if (await db.Users.IgnoreQueryFilters().Where(u => u.Id == user.Id && (u.LastPasskeyOptionsAt == null || u.LastPasskeyOptionsAt < challenge.At))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastPasskeyOptionsAt, challenge.At), ct) != 1)
            return Expired();
        user.LastPasskeyOptionsAt = challenge.At; // the copy Identity saves below
        var now = DateTimeOffset.UtcNow;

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

    /// <summary>What CMX's options cookie says: whom the options were for, when they were made, and the SHA-256 of their challenge (R36).</summary>
    private sealed record Challenge(Guid UserId, DateTimeOffset At, byte[] Hash);

    /// <summary>The SHA-256 of a challenge's bytes, from its base64url text; null when it isn't one.</summary>
    private static byte[]? ChallengeHash(string? base64Url)
    {
        if (string.IsNullOrEmpty(base64Url) || base64Url.Length > 1024) return null;
        try { return SHA256.HashData(Base64Url.DecodeFromChars(base64Url)); }
        catch (FormatException) { return null; }
    }

    /// <summary>How an answer's own challenge reads: not an answer at all, ambiguous (a name given twice), or read.</summary>
    private enum AnswerReading { NotAnAnswer, Ambiguous, Read }

    /// <summary>
    /// The hash of the challenge an answer says it answers (<c>response.clientDataJSON</c>'s <c>challenge</c>). Read only to match it with
    /// CMX's cookie; Identity checks the rest, the signature over this very client data included. Names are read without regard to case, as
    /// Identity reads them. R36: the credential JSON around the client data isn't signed, and a reader that takes the first of two same-named
    /// properties and one that takes the last would read different challenges; so an object that gives a name twice (compared without regard
    /// to case: the answer itself, its <c>response</c>, the decoded client data) is <see cref="AnswerReading.Ambiguous"/> and refused, whatever
    /// Identity would make of it. A browser never sends one.
    /// </summary>
    private static (AnswerReading Reading, byte[]? Hash) AnsweredChallenge(string credentialJson)
    {
        static bool NamesRepeat(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return false;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in e.EnumerateObject())
                if (!seen.Add(p.Name)) return true;
            return false;
        }
        static JsonElement? Prop(JsonElement e, string name, JsonValueKind kind)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in e.EnumerateObject())
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return p.Value.ValueKind == kind ? p.Value : null;
            return null;
        }
        try
        {
            using var credential = JsonDocument.Parse(credentialJson);
            if (NamesRepeat(credential.RootElement)) return (AnswerReading.Ambiguous, null);
            if (Prop(credential.RootElement, "response", JsonValueKind.Object) is not { } response) return (AnswerReading.NotAnAnswer, null);
            if (NamesRepeat(response)) return (AnswerReading.Ambiguous, null);
            if (Prop(response, "clientDataJSON", JsonValueKind.String) is not { } clientData) return (AnswerReading.NotAnAnswer, null);
            using var client = JsonDocument.Parse(Base64Url.DecodeFromChars(clientData.GetString()));
            if (NamesRepeat(client.RootElement)) return (AnswerReading.Ambiguous, null);
            return Prop(client.RootElement, "challenge", JsonValueKind.String) is { } challenge && ChallengeHash(challenge.GetString()) is { } hash
                ? (AnswerReading.Read, hash) : (AnswerReading.NotAnAnswer, null);
        }
        // InvalidOperationException: a name or text with a lone surrogate (\ud800) parses, but can't be read as a string. Not an answer, not a 500.
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) { return (AnswerReading.NotAnAnswer, null); }
    }

    private static ITimeLimitedDataProtector ChallengeProtector(IDataProtectionProvider dp) => dp.CreateProtector(ChallengePurpose).ToTimeLimitedDataProtector();

    private static CookieOptions ChallengeCookieOptions(HttpContext http) =>
        new() { HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = http.Request.IsHttps, Path = ChallengePath, IsEssential = true };

    private static void WriteChallenge(HttpContext http, IDataProtectionProvider dp, Guid userId, DateTimeOffset at, byte[] hash)
    {
        var value = ChallengeProtector(dp).Protect($"{userId:N}:{at.UtcTicks.ToString(CultureInfo.InvariantCulture)}:{Convert.ToHexString(hash)}", ChallengeLife);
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
            if (parts.Length != 3 || !Guid.TryParseExact(parts[0], "N", out var userId)
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks > DateTimeOffset.MaxValue.UtcTicks
                || parts[2].Length != 2 * SHA256.HashSizeInBytes) return null;
            return new Challenge(userId, new DateTimeOffset(ticks, TimeSpan.Zero), Convert.FromHexString(parts[2]));
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; } // tampered, from another key ring, or run out
    }

    private static void EndChallenge(HttpContext http) => http.Response.Cookies.Delete(ChallengeCookie, ChallengeCookieOptions(http));
}
