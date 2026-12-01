using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>What changed about a person's two-step sign-in, for the plain notice they are e-mailed (0.30.0).</summary>
public enum TwoStepNotice { TurnedOn, TurnedOff, ResetByAdmin, CodesReplaced, PasskeyAdded }

/// <summary>
/// What every part of the server does with a client person's two-step data (0.30.0): checks a code, uses a recovery code, clears it all.
/// The authenticator secret is stored as base64 of what the data-protection provider returns for purpose <see cref="KeyRingProtection.UserTotpPurpose"/>
/// (the format the start-up re-protect step reads); recovery codes are keyed-only (no pre-0.30.0 format ever existed for clients).
/// </summary>
public static class TwoStepUser
{
    public const string WrongCode = "That code didn't work.";

    /// <summary>The notice's event key in the outbox.</summary>
    public static string EventKey(TwoStepNotice kind) => kind switch
    {
        TwoStepNotice.TurnedOn => "twostep.on",
        TwoStepNotice.TurnedOff => "twostep.off",
        TwoStepNotice.ResetByAdmin => "twostep.reset",
        TwoStepNotice.CodesReplaced => "twostep.codes",
        _ => "twostep.passkey",
    };

    public static string ProtectSecret(IDataProtectionProvider dp, byte[] secret) =>
        Convert.ToBase64String(dp.CreateProtector(KeyRingProtection.UserTotpPurpose).Protect(secret));

    /// <summary>
    /// Opens the person's authenticator secret. When the key ring has moved on (a new default key) the same secret is protected again with the
    /// current key on the tracked <paramref name="u"/>, for the caller's next save, as <c>OperatorAuth.UnprotectSecret</c> does for operators.
    /// </summary>
    public static byte[] Secret(IDataProtectionProvider dp, AppUser u)
    {
        var protector = dp.CreateProtector(KeyRingProtection.UserTotpPurpose);
        var stored = Convert.FromBase64String(u.ProtectedTotpSecret!);
        if (protector is not IPersistedDataProtector persisted) return protector.Unprotect(stored);
        var secret = persisted.DangerousUnprotect(stored, ignoreRevocationErrors: false, out var requiresMigration, out _);
        if (requiresMigration) u.ProtectedTotpSecret = ProtectSecret(dp, secret);
        return secret;
    }

    /// <summary>
    /// Whether <paramref name="code"/> is the person's current authenticator code (this step or one either side, never twice): remembers its step
    /// on <paramref name="u"/> (the caller saves). <paramref name="clockHint"/> is set when a wrong code is one from 2 to 10 steps away, which means
    /// the phone's clock is off.
    /// </summary>
    public static bool Verify(AppUser u, string? code, IDataProtectionProvider dp, DateTimeOffset now, out bool clockHint)
    {
        clockHint = false;
        if (u.ProtectedTotpSecret is null) return false;
        byte[] secret;
        try { secret = Secret(dp, u); }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { return false; }
        try
        {
            if (Totp.Verify(secret, code, now, u.LastTotpStep, out var step))
            {
                u.LastTotpStep = step;
                return true;
            }
            clockHint = LooksLikeAnotherTime(secret, code, now);
            return false;
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    private static bool LooksLikeAnotherTime(byte[] secret, string? code, DateTimeOffset now)
    {
        code = code?.Trim();
        if (code is not { Length: Totp.Digits } || !code.All(char.IsAsciiDigit)) return false;
        var given = Encoding.ASCII.GetBytes(code);
        var seconds = now.ToUnixTimeSeconds();
        var found = false;
        for (var k = 2; k <= 10; k++)
            foreach (var sign in new[] { -1, 1 })
                found |= CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Totp.Compute(secret, seconds + sign * k * Totp.PeriodSeconds)), given);
        return found;
    }

    /// <summary>Uses one of the person's recovery codes (it never works again; the caller saves). Keyed codes only.</summary>
    public static bool UseRecoveryCode(AppUser u, string? code, SecurityKeys keys) =>
        RecoveryCodes.TryUse(u.RecoveryCodeHashes, code, keys.RecoveryCodeKey);

    /// <summary>Wrong passwords or codes in a row before a person is locked out, and for how long (Identity's options are set from these).</summary>
    public const int MaxFailedAttempts = 8;
    public static readonly TimeSpan LockFor = TimeSpan.FromMinutes(10);

    /// <summary>One wrong attempt counted: whether the person is locked out now, and whether this attempt is the one that locked them.</summary>
    public readonly record struct FailedAttempt(bool Locked, bool LockedByThis);

    /// <summary>
    /// Counts one wrong password or code for a person (R25), in one SQL statement: SQL Server reads every column's old value on the right of
    /// <c>SET</c>, so attempts sent together each add one and exactly one of them reaches the limit. Identity's <c>AccessFailedAsync</c> reads,
    /// adds and saves with the concurrency stamp, and drops the attempts that lose the race. Like Identity, the eighth locks the person for
    /// 10 minutes and starts the count again. The concurrency stamp is renewed, so a save of an older copy of the person fails instead of
    /// writing an old count back. Nothing about the attempt itself (the code, the password) is kept anywhere.
    /// </summary>
    public static async Task<FailedAttempt> CountFailureAsync(CmmsDbContext db, Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var until = now + LockFor;
        var stamp = Guid.NewGuid().ToString();
        var rows = await db.Database.SqlQuery<int>($"""
            UPDATE AspNetUsers SET
                LockoutEnd = CASE WHEN AccessFailedCount + 1 >= {MaxFailedAttempts} THEN {until} ELSE LockoutEnd END,
                AccessFailedCount = CASE WHEN AccessFailedCount + 1 >= {MaxFailedAttempts} THEN 0 ELSE AccessFailedCount + 1 END,
                ConcurrencyStamp = {stamp}
            OUTPUT CASE WHEN inserted.LockoutEnabled = 1 AND inserted.LockoutEnd > {now} THEN 1 ELSE 0 END
                 + CASE WHEN inserted.LockoutEnabled = 1 AND deleted.AccessFailedCount + 1 >= {MaxFailedAttempts} THEN 2 ELSE 0 END AS Value
            WHERE Id = {userId}
            """).ToListAsync(ct);
        var flags = rows.Count == 0 ? 0 : rows[0];
        return new FailedAttempt(Locked: (flags & 1) != 0, LockedByThis: (flags & 2) != 0);
    }

    /// <summary>Takes two-step away: secret, recovery codes, when it was switched on, and the last code step. Passkeys are removed separately
    /// (<see cref="SignInGate.ClearPasskeysAsync"/>).</summary>
    public static void Clear(AppUser u)
    {
        u.ProtectedTotpSecret = null;
        u.RecoveryCodeHashes = [];
        u.TwoStepEnabledAt = null;
        u.LastTotpStep = null;
    }
}

/// <summary>My account › Two-step sign-in (0.30.0): set up the authenticator app, make new recovery codes, turn it off. Personal, so exempt from the read-only gate like <c>/api/auth</c>.</summary>
public static class TwoStepEndpoints
{
    public const string SetupPurpose = "TwoStep.Setup";
    public static readonly TimeSpan SetupLife = TimeSpan.FromMinutes(10);
    public const string Required = "Your organization requires two-step sign-in.";
    public const string NotOn = "Two-step sign-in isn't on.";
    public const string SetupExpired = "This setup has expired. Start again.";
    public const string WrongPassword = "That password isn't right.";
    public const string NoServiceAccounts = "Service accounts can't use two-step sign-in.";

    public sealed record ConfirmRequest(string? SetupToken, string? Code);
    public sealed record StartRequest(string? Code, string? RecoveryCode);
    public sealed record CodeRequest(string? Code);
    public sealed record OffRequest(string? Password, string? Code);

    private static IResult Refuse(string text) => Results.Problem(title: Translator.T(text), statusCode: StatusCodes.Status400BadRequest);

    public const string LockedOut = "Too many failed attempts. Try again in a few minutes.";
    public const string Changed = "Something changed while this was happening. Try again.";

    private static IResult Locked() => Results.Problem(title: Translator.T(LockedOut), statusCode: StatusCodes.Status429TooManyRequests);

    /// <summary>
    /// A short fingerprint of the person's second steps: the stored authenticator secret, when two-step was turned on, and (R26) their passkeys.
    /// A setup token only works while it is unchanged, so one taken before a passkey was added (or removed), or before two-step was turned on
    /// any other way, no longer does: it never proved the factor the person has now. Read before the stored secret is opened (opening it may
    /// protect it again with a newer key).
    /// </summary>
    private static async Task<string> StateAsync(CmmsDbContext db, AppUser u, CancellationToken ct)
    {
        var secret = u.ProtectedTotpSecret ?? "";
        var on = u.TwoStepEnabledAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "";
        var passkeys = await db.Set<IdentityUserPasskey<Guid>>().AsNoTracking().Where(p => p.UserId == u.Id).Select(p => p.CredentialId).ToListAsync(ct);
        var text = string.Join("|", [secret, on, .. passkeys.Select(Convert.ToBase64String).Order(StringComparer.Ordinal)]);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static ITimeLimitedDataProtector SetupProtector(IDataProtectionProvider dp) => dp.CreateProtector(SetupPurpose).ToTimeLimitedDataProtector();

    /// <summary>The name an authenticator app shows: the e-mail address, or the full name for a shared account without a real address.</summary>
    internal static string AccountName(AppUser u) =>
        !string.IsNullOrWhiteSpace(u.Email) && u.Email.Contains('@') && !EmailOutbox.Undeliverable(u.Email) ? u.Email.Trim() : u.FullName;

    /// <summary>
    /// The person's own current code (or a recovery code), counted toward their lockout when wrong, like a wrong password. Counted with
    /// <see cref="TwoStepUser.CountFailureAsync"/> (R25), so wrong codes sent together all count.
    /// </summary>
    private static async Task<bool> CodeRightAsync(CmmsDbContext db, AppUser user, string? code, UserManager<AppUser> users, IDataProtectionProvider dp, SecurityKeys keys, CancellationToken ct)
    {
        if (await users.IsLockedOutAsync(user)) return false;
        if (TwoStepUser.Verify(user, code, dp, DateTimeOffset.UtcNow, out _) || TwoStepUser.UseRecoveryCode(user, code, keys)) return true;
        await TwoStepUser.CountFailureAsync(db, user.Id, ct);
        return false;
    }

    /// <summary>
    /// A new authenticator secret for <paramref name="user"/> and the setup token that carries it (10 minutes, bound to the person and to the
    /// second steps they have now, <see cref="StateAsync"/>). Nothing is saved until <see cref="ConfirmSetupAsync"/>. Used from My account and
    /// at sign-in (0.30.0).
    /// </summary>
    internal static async Task<object> NewSetupAsync(CmmsDbContext db, AppUser user, IDataProtectionProvider dp, CancellationToken ct)
    {
        var state = await StateAsync(db, user, ct);
        var secret = Totp.NewSecret();
        var token = SetupProtector(dp).Protect($"{user.Id:N}:{Convert.ToBase64String(secret)}:{state}", SetupLife);
        return new { setupToken = token, secret = Base32.Encode(secret), uri = Totp.Uri("CMX", AccountName(user), secret) };
    }

    /// <summary>The secret and authenticator fingerprint a setup token carries, when it is this person's and hasn't run out; else null.</summary>
    private static (byte[] Secret, string State)? ReadSetupToken(AppUser user, string? token, IDataProtectionProvider dp)
    {
        try
        {
            var parts = SetupProtector(dp).Unprotect(token ?? "").Split(':');
            if (parts.Length != 3 || parts[0] != user.Id.ToString("N")) return null;
            return (Convert.FromBase64String(parts[1]), parts[2]);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { return null; }
    }

    /// <summary>Whether this setup token's secret is already the person's: its setup was confirmed (a double tap, a second tab).</summary>
    internal static async Task<bool> SetupAlreadyConfirmedAsync(AppUser user, string? token, IDataProtectionProvider dp) =>
        ReadSetupToken(user, token, dp) is { } read && await HasSecretAsync(user, read.Secret, dp);

    /// <summary>
    /// Saves the secret of a setup token once its first code is right: two-step on, recovery codes when the person had none, the activity
    /// entry and the notice. <paramref name="user"/> is the tracked person. Returns the answer and whether the secret is now the person's (also
    /// when it already was: a double tap or a second tab answers "done" without codes, logging or e-mailing again).
    /// </summary>
    internal static async Task<(IResult Answer, bool Done)> ConfirmSetupAsync(CmmsDbContext db, AppUser user, ConfirmRequest req, IDataProtectionProvider dp,
        SecurityKeys keys, EmailOutbox mail, CancellationToken ct)
    {
        if (ReadSetupToken(user, req.SetupToken, dp) is not { } read) return (Refuse(SetupExpired), false);
        var (secret, state) = read;
        // Taken before the stored secret is opened: opening it may protect it again with a newer key, which changes the fingerprint, not the factor.
        var current = await StateAsync(db, user, ct);
        // Already done with this very secret (a double tap, a second tab): answer "done" without logging or e-mailing again.
        if (await HasSecretAsync(user, secret, dp)) return (Results.Ok(new { recoveryCodes = (string[]?)null }), true);
        // A token from before the person's two-step changed (turned on elsewhere meanwhile, a passkey added or removed) no longer works: it never
        // proved the current factor.
        if (state != current) return (Refuse(SetupExpired), false);
        var now = DateTimeOffset.UtcNow;
        // The new secret has never been used, so no earlier step can be a replay of it.
        if (!Totp.Verify(secret, req.Code, now, null, out var step)) return (Refuse(TwoStepUser.WrongCode), false);

        var hadCodes = user.RecoveryCodeHashes.Count > 0;
        string[]? codes = null;
        user.ProtectedTotpSecret = TwoStepUser.ProtectSecret(dp, secret);
        user.TwoStepEnabledAt ??= now;
        user.LastTotpStep = step;
        if (!hadCodes)
        {
            var (fresh, hashes) = RecoveryCodes.New(keys.RecoveryCodeKey);
            user.RecoveryCodeHashes = hashes;
            codes = fresh;
        }
        user.ConcurrencyStamp = Guid.NewGuid().ToString(); // two confirms at once: the second save fails instead of overwriting the first's codes
        // The person is named: at sign-in (0.30.0) nobody is signed in yet for the entry to take them from.
        AuditLog.Event(db, "AppUser", user.Id, "TwoStepEnabled", tenantId: user.TenantId, userId: user.Id, userName: user.FullName);
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, ct);
        await mail.TwoStepNoticeAsync(db, tenant, user, TwoStepNotice.TurnedOn, null, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            // Another confirm got there first: if it set this same secret up, this one is "already done"; otherwise the person tries again.
            var now2 = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user.Id, ct);
            return now2 is not null && await HasSecretAsync(now2, secret, dp) ? (Results.Ok(new { recoveryCodes = (string[]?)null }), true) : (Refuse(Changed), false);
        }
        return (Results.Ok(new { recoveryCodes = codes }), true);
    }

    /// <summary>Whether the person's stored authenticator is this very secret.</summary>
    private static Task<bool> HasSecretAsync(AppUser user, byte[] secret, IDataProtectionProvider dp)
    {
        if (user.ProtectedTotpSecret is null) return Task.FromResult(false);
        try
        {
            var stored = TwoStepUser.Secret(dp, user);
            try { return Task.FromResult(CryptographicOperations.FixedTimeEquals(stored, secret)); }
            finally { CryptographicOperations.ZeroMemory(stored); }
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { return Task.FromResult(false); }
    }

    public static void MapTwoStepEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth/me/two-step").WithTags("Auth").RequireAuthorization();

        g.MapGet("/", async (ITenantContext ctx, CmmsDbContext db, PermissionService perms, UserManager<AppUser> users, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == ctx.UserId, ct);
            if (user is null) return Results.Unauthorized();
            var passkeys = users.SupportsUserPasskey ? await users.GetPasskeysAsync(user) : new List<UserPasskeyInfo>();
            return Results.Ok(new
            {
                enabled = user.TwoStepEnabledAt != null,
                required = await TwoStepRules.RequiredAsync(db, perms, user, ct),
                authenticator = user.ProtectedTotpSecret != null,
                recoveryCodesLeft = user.RecoveryCodeHashes.Count,
                // Their names and when they were added (PasskeyEndpoints adds, renames and removes them); never a key.
                passkeys = passkeys.OrderBy(p => p.CreatedAt).Select(PasskeyEndpoints.View).ToArray(),
            });
        });

        // A new secret for the authenticator app; nothing is saved until the first code is confirmed.
        // R22: replacing the authenticator of a person who already has two-step needs a current code or an unused recovery code (spent here).
        g.MapPost("/authenticator/start", async ([Microsoft.AspNetCore.Mvc.FromBody] StartRequest? req, ITenantContext ctx, CmmsDbContext db, UserManager<AppUser> users,
            IDataProtectionProvider dp, SecurityKeys keys, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, ct);
            if (user is null) return Results.Unauthorized();
            if (user.IsServiceAccount) return Refuse(NoServiceAccounts);
            if (user.TwoStepEnabledAt is not null)
            {
                if (await users.IsLockedOutAsync(user)) return Locked();
                var proof = !string.IsNullOrWhiteSpace(req?.RecoveryCode) ? req!.RecoveryCode : req?.Code;
                if (string.IsNullOrWhiteSpace(proof)) return Refuse(TwoStepUser.WrongCode);
                if (!await CodeRightAsync(db, user, proof, users, dp, keys, ct)) return Refuse(TwoStepUser.WrongCode);
                await db.SaveChangesAsync(ct); // the code's step, or the spent recovery code
                await users.ResetAccessFailedCountAsync(user);
            }
            return Results.Ok(await NewSetupAsync(db, user, dp, ct));
        });

        g.MapPost("/authenticator/confirm", async (ConfirmRequest req, ITenantContext ctx, CmmsDbContext db, IDataProtectionProvider dp, SecurityKeys keys, EmailOutbox mail, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, ct);
            if (user is null) return Results.Unauthorized();
            if (user.IsServiceAccount) return Refuse(NoServiceAccounts);
            return (await ConfirmSetupAsync(db, user, req, dp, keys, mail, ct)).Answer;
        });

        // New recovery codes: the old ones stop working. Needs a current code (or a recovery code).
        g.MapPost("/recovery-codes", async (CodeRequest req, ITenantContext ctx, CmmsDbContext db, UserManager<AppUser> users, IDataProtectionProvider dp, SecurityKeys keys, EmailOutbox mail, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, ct);
            if (user is null) return Results.Unauthorized();
            if (user.TwoStepEnabledAt is null || user.ProtectedTotpSecret is null) return Refuse(NotOn);
            if (await users.IsLockedOutAsync(user)) return Locked();
            if (!await CodeRightAsync(db, user, req.Code, users, dp, keys, ct)) return Refuse(TwoStepUser.WrongCode);
            await users.ResetAccessFailedCountAsync(user);
            var (fresh, hashes) = RecoveryCodes.New(keys.RecoveryCodeKey);
            user.RecoveryCodeHashes = hashes;
            AuditLog.Event(db, "AppUser", user.Id, "RecoveryCodesReplaced");
            var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, ct);
            await mail.TwoStepNoticeAsync(db, tenant, user, TwoStepNotice.CodesReplaced, null, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { recoveryCodes = fresh });
        });

        // Turn two-step off: refused while a group of the organization covers the person; needs the password and a code. Passkeys go too
        // (they are two-step on their own).
        g.MapPost("/off", async (OffRequest req, ITenantContext ctx, CmmsDbContext db, PermissionService perms, UserManager<AppUser> users,
            IDataProtectionProvider dp, SecurityKeys keys, EmailOutbox mail, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ctx.UserId, ct);
            if (user is null) return Results.Unauthorized();
            if (user.TwoStepEnabledAt is null) return Refuse(NotOn);
            if (await TwoStepRules.RequiredAsync(db, perms, user, ct)) return Refuse(Required);
            if (await users.IsLockedOutAsync(user)) return Locked();
            // Not CheckPasswordSignInAsync: a right password would reset the failed-attempt count (Identity's own two-factor flag is never set),
            // and codes could then be guessed without limit. The count is reset only once the password and the code are both right.
            if (!await users.CheckPasswordAsync(user, req.Password ?? ""))
            {
                await TwoStepUser.CountFailureAsync(db, user.Id, ct); // R25: counted in one statement, like wrong codes
                return Refuse(WrongPassword);
            }
            if (!await CodeRightAsync(db, user, req.Code, users, dp, keys, ct)) return Refuse(TwoStepUser.WrongCode);
            await users.ResetAccessFailedCountAsync(user);
            TwoStepUser.Clear(user);
            AuditLog.Event(db, "AppUser", user.Id, "TwoStepDisabled");
            var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, ct);
            await mail.TwoStepNoticeAsync(db, tenant, user, TwoStepNotice.TurnedOff, null, ct);
            await SignInGate.ClearPasskeysAsync(users, user); // Identity saves the person (and the above) with each passkey it removes
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ok = true });
        });
    }
}
