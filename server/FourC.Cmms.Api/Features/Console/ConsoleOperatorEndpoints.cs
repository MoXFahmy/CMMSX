using System.Security.Claims;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's sign-in and its operators (0.29.4), on the console group (<see cref="OperatorAuth.MapConsole"/>, <c>/api/operator</c>):
/// <c>/auth</c> (sign-in with password then code, the setup link, sign-out, who am I) and <c>/operators</c> (Owners only). The group needs a
/// session everywhere; only the steps before one exists, and sign-out, are open. Every refusal of a sign-in is the same 401, whatever the
/// reason; failures count toward the operator's lockout and the address guard. Log lines carry the operator's id only.
/// </summary>
public static class ConsoleOperatorEndpoints
{
    public const string InvalidSignIn = "Invalid email or password.";
    public const string WrongCode = "That code isn't right. Check your authenticator app and try again.";
    public const string SignInAgain = "Your sign-in timed out. Enter your e-mail and password again.";
    public const string BadLink = "This link has expired or was already used.";
    public const string NoEmail = "E-mail isn't set up on this server, so the setup link can't be sent.";
    public const string CodesLocked = "Too many wrong codes, so your console sign-in is locked. Try again in 15 minutes.";

    public sealed record SignInRequest(string? Email, string? Password);
    public sealed record CodeRequest(string? Code, string? RecoveryCode);
    public sealed record TokenRequest(string? Token);
    public sealed record SetupRequest(string? Token, string? Password);
    public sealed record NewCodesRequest(string? Code);
    public sealed record ConfirmRequest(string? Token, string? Code);
    public sealed record NewOperatorRequest(string? Email, string? FullName, OperatorRole? Role);
    public sealed record OperatorChangeRequest(OperatorRole? Role, bool? IsActive);

    private enum Outcome { Passed, Failed, LockedOut, Refused }

    /// <summary>How asking for new recovery codes went: done, a wrong code, the wrong code that locked the operator, already locked, or not possible.</summary>
    private enum Renewal { Done, Wrong, LockedByThis, Locked, Refused }

    /// <param name="console">The console group from <see cref="OperatorAuth.MapConsole"/>.</param>
    public static void MapConsoleOperatorEndpoints(this RouteGroupBuilder console)
    {
        var auth = console.MapGroup("/auth");
        auth.MapPost("/sign-in", SignInAsync).AllowAnonymous();
        auth.MapPost("/code", CodeAsync).AllowAnonymous();
        auth.MapPost("/setup/check", SetupCheckAsync).AllowAnonymous().RequireRateLimiting(AbuseLimits.Confirm);
        auth.MapPost("/setup", SetupAsync).AllowAnonymous().RequireRateLimiting(AbuseLimits.Confirm);
        auth.MapPost("/setup/confirm", SetupConfirmAsync).AllowAnonymous().RequireRateLimiting(AbuseLimits.Confirm);
        auth.MapPost("/sign-out", SignOutAsync).AllowAnonymous();
        auth.MapGet("/me", MeAsync); // the group's session policy
        auth.MapPost("/me/recovery-codes", NewRecoveryCodesAsync);

        var operators = console.MapGroup("/operators").RequireAuthorization(OperatorAuth.OwnerPolicy);
        operators.MapGet("", ListAsync);
        operators.MapPost("", AddAsync);
        operators.MapPut("/{id:guid}", ChangeAsync);
        operators.MapPost("/{id:guid}/resend-setup", ResendSetupAsync);
        operators.MapPost("/{id:guid}/reset-sign-in", ResetSignInAsync);
    }

    // ---------------- Sign-in ----------------

    /// <summary>
    /// The password step. Right password, active operator who has finished setting up, not locked: the pending cookie (5 minutes) and
    /// <c>{ next: "code" }</c>. Anything else: the same 401. A right password doesn't forgive earlier wrong codes (only a full sign-in does),
    /// so the password can't be used to keep guessing codes.
    /// </summary>
    private static async Task<IResult> SignInAsync(SignInRequest req, HttpContext http, SignInGuard guard, IConfiguration config, ILoggerFactory logs, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config); // in memory only (0.29.0)
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        var email = req.Email?.Trim();
        var password = req.Password ?? "";
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var operatorId = string.IsNullOrEmpty(email) || email.Length > 256 || password.Length > OperatorAuth.MaxPasswordLength ? null
            : await db.Operators.AsNoTracking().Where(o => o.NormalizedEmail == email.ToUpperInvariant()).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct);
        if (operatorId is not { } id)
        {
            OperatorAuth.SpendPasswordTime(password[..Math.Min(password.Length, OperatorAuth.MaxPasswordLength)]);
            guard.Failed(address); // an unknown address counts like a wrong password
            return OperatorAuth.Problem(InvalidSignIn, StatusCodes.Status401Unauthorized);
        }
        var now = DateTimeOffset.UtcNow;
        var outcome = await db.InTransactionAsync(async tk =>
        {
            var op = await OperatorAuth.LockAsync(db, id, tk);
            if (op is not { IsActive: true, PasswordHash: not null, TotpConfirmedAt: not null } || op.LockedUntil > now)
            {
                OperatorAuth.SpendPasswordTime(password);
                return Outcome.Refused;
            }
            var result = OperatorAuth.VerifyPassword(op, password);
            if (result == PasswordVerificationResult.Failed)
            {
                var locked = OperatorAuth.CountFailure(op, now);
                await db.SaveChangesAsync(tk);
                return locked ? Outcome.LockedOut : Outcome.Failed;
            }
            if (result == PasswordVerificationResult.SuccessRehashNeeded) op.PasswordHash = OperatorAuth.HashPassword(op, password);
            op.LockedUntil = null; // a lock that has run out
            await db.SaveChangesAsync(tk);
            return Outcome.Passed;
        }, ct);
        if (outcome != Outcome.Passed) return Failure(guard, address, logs, id, outcome, InvalidSignIn);
        await http.SignInAsync(OperatorAuth.PendingScheme, OperatorAuth.PendingPrincipal(id, now),
            new AuthenticationProperties { IsPersistent = false, ExpiresUtc = now + OperatorAuth.PendingLife });
        return Results.Ok(new { next = "code" });
    }

    /// <summary>
    /// The code step, behind the pending cookie: the authenticator's code (a step after the last one used) or an unused recovery code, which
    /// is then gone. Starts the session, sets the console cookie and ends the pending one. Wrong codes count toward the same lockout. A pending
    /// ticket is good for one sign-in: one issued before the operator's last sign-in (a copy kept and replayed) is refused like a wrong code.
    /// </summary>
    private static async Task<IResult> CodeAsync(CodeRequest req, HttpContext http, SignInGuard guard, IConfiguration config, IDataProtectionProvider protection,
        SecurityKeys keys, ILoggerFactory logs, CancellationToken ct)
    {
        var address = VisitorAddress.Of(http, config);
        if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
        var pending = await http.AuthenticateAsync(OperatorAuth.PendingScheme);
        if (!pending.Succeeded || !Guid.TryParse(pending.Principal?.FindFirstValue(OperatorAuth.PendingClaim), out var id)
            || OperatorAuth.PendingIssued(pending.Principal!) is not { } issued)
            return OperatorAuth.Problem(SignInAgain, StatusCodes.Status401Unauthorized);
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var (outcome, session) = await db.InTransactionAsync<(Outcome, Started?)>(async tk =>
        {
            var op = await OperatorAuth.LockAsync(db, id, tk);
            if (op is not { IsActive: true, TotpConfirmedAt: not null, ProtectedTotpSecret: not null } || op.LockedUntil > now || op.LastSignInAt > issued)
                return (Outcome.Refused, (Started?)null);
            bool right;
            if (!string.IsNullOrWhiteSpace(req.Code))
            {
                right = Totp.Verify(OperatorAuth.UnprotectSecret(protection, op), req.Code, now, op.LastTotpStep, out var step);
                if (right) op.LastTotpStep = step; // this code, and every earlier one, never works again
            }
            else right = RecoveryCodes.TryUse(op.RecoveryCodeHashes, req.RecoveryCode, keys.RecoveryCodeKey, allowLegacy: true);
            if (!right)
            {
                var locked = OperatorAuth.CountFailure(op, now);
                await db.SaveChangesAsync(tk);
                return (locked ? Outcome.LockedOut : Outcome.Failed, null);
            }
            op.FailedAttempts = 0;
            op.LockedUntil = null;
            op.LastSignInAt = now;
            var s = new OperatorSession { OperatorId = op.Id, CreatedAt = now, LastSeenAt = now, ExpiresAt = now + OperatorAuth.SessionLife };
            db.OperatorSessions.Add(s);
            await db.SaveChangesAsync(tk);
            return (Outcome.Passed, new Started(s.Id, s.ExpiresAt, op.Role, op.RecoveryCodeHashes.Count));
        }, ct);
        if (outcome != Outcome.Passed || session is null)
        {
            if (outcome != Outcome.Failed) await http.SignOutAsync(OperatorAuth.PendingScheme); // locked or refused: back to the password
            return Failure(guard, address, logs, id, outcome, WrongCode);
        }
        await http.SignInAsync(OperatorAuth.Scheme, OperatorAuth.Principal(id, session.Id, session.Role),
            new AuthenticationProperties { IsPersistent = false, ExpiresUtc = session.ExpiresAt });
        await http.SignOutAsync(OperatorAuth.PendingScheme);
        logs.CreateLogger(nameof(ConsoleOperatorEndpoints)).LogInformation("OperatorSignedIn {OperatorId}", id);
        return Results.Ok(new { ok = true, recoveryCodesLeft = session.RecoveryCodesLeft });
    }

    private sealed record Started(Guid Id, DateTimeOffset ExpiresAt, OperatorRole Role, int RecoveryCodesLeft);

    /// <summary>A refused step: counted by the address guard, logged by the operator's id, answered with one message whatever the reason.</summary>
    private static IResult Failure(SignInGuard guard, string address, ILoggerFactory logs, Guid operatorId, Outcome outcome, string message)
    {
        guard.Failed(address);
        var log = logs.CreateLogger(nameof(ConsoleOperatorEndpoints));
        log.LogWarning("OperatorSignInFailed {OperatorId}", operatorId);
        if (outcome == Outcome.LockedOut) log.LogWarning("OperatorLockedOut {OperatorId}", operatorId);
        return OperatorAuth.Problem(message, StatusCodes.Status401Unauthorized);
    }

    /// <summary>Ends this console session, and with it every client visit opened from it (0.30.1: <see cref="SupportVisitEnds.ConsoleSignedOut"/>).</summary>
    private static async Task<IResult> SignOutAsync(HttpContext http, IMemoryCache cache, CancellationToken ct)
    {
        var signedIn = await http.AuthenticateAsync(OperatorAuth.Scheme);
        if (signedIn.Succeeded && Guid.TryParse(signedIn.Principal?.FindFirstValue(OperatorAuth.SessionClaim), out var sessionId))
        {
            var now = DateTimeOffset.UtcNow;
            await using var db = OperatorAuth.PlatformDb(http.RequestServices);
            await db.OperatorSessions.Where(s => s.Id == sessionId && s.RevokedAt == null).ExecuteUpdateAsync(x => x.SetProperty(s => s.RevokedAt, now), ct);
            await SupportVisits.EndAsync(db, cache, db.SupportVisits.IgnoreQueryFilters().Where(v => v.OperatorSessionId == sessionId), SupportVisitEnds.ConsoleSignedOut, ct);
        }
        await http.SignOutAsync(OperatorAuth.Scheme);
        await http.SignOutAsync(OperatorAuth.PendingScheme);
        return Results.Ok(new { ok = true });
    }

    private static async Task<IResult> MeAsync(HttpContext http, CancellationToken ct)
    {
        var id = OperatorAuth.Id(http.User);
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var me = await db.Operators.AsNoTracking().Where(o => o.Id == id).Select(o => new { o.Id, o.FullName, o.Email, o.Role, o.RecoveryCodeHashes }).FirstOrDefaultAsync(ct);
        return me is null ? Results.Unauthorized()
            : Results.Ok(new { me.Id, me.FullName, me.Email, me.Role, recoveryCodesOutdated = RecoveryCodes.HasLegacy(me.RecoveryCodeHashes) });
    }

    /// <summary>
    /// New recovery codes for the signed-in operator (the old ones, including any in the pre-0.30.0 format, stop working), asked for with a
    /// current authenticator code. A wrong code is a 400 and changes nothing; it counts toward the operator's lockout like a wrong sign-in code.
    /// Every refusal is logged by the operator's id (<c>OperatorRecoveryCodesRenewalFailed</c>, and <c>OperatorLockedOut</c> for the code that
    /// locks), and a locked operator is told so (429), not "wrong code".
    /// </summary>
    private static async Task<IResult> NewRecoveryCodesAsync(NewCodesRequest req, HttpContext http, IDataProtectionProvider protection, SecurityKeys keys,
        ILoggerFactory logs, CancellationToken ct)
    {
        var id = OperatorAuth.Id(http.User);
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var (codes, result) = await db.InTransactionAsync<(string[]?, Renewal)>(async tk =>
        {
            var op = await OperatorAuth.LockAsync(db, id, tk);
            if (op is not { IsActive: true, TotpConfirmedAt: not null, ProtectedTotpSecret: not null }) return (null, Renewal.Refused);
            if (op.LockedUntil > now) return (null, Renewal.Locked);
            if (!Totp.Verify(OperatorAuth.UnprotectSecret(protection, op), req.Code, now, op.LastTotpStep, out var step))
            {
                var locked = OperatorAuth.CountFailure(op, now);
                await db.SaveChangesAsync(tk);
                return (null, locked ? Renewal.LockedByThis : Renewal.Wrong);
            }
            var (fresh, hashes) = RecoveryCodes.New(keys.RecoveryCodeKey);
            op.LastTotpStep = step;
            op.RecoveryCodeHashes = hashes;
            op.FailedAttempts = 0;
            OperatorLog.Add(db, op.FullName, op.Id, "OperatorRecoveryCodesRenewed", null, null);
            await db.SaveChangesAsync(tk);
            return (fresh, Renewal.Done);
        }, ct);
        var log = logs.CreateLogger(nameof(ConsoleOperatorEndpoints));
        if (codes is null)
        {
            log.LogWarning("OperatorRecoveryCodesRenewalFailed {OperatorId}", id);
            if (result == Renewal.LockedByThis) log.LogWarning("OperatorLockedOut {OperatorId}", id);
            return result is Renewal.LockedByThis or Renewal.Locked ? OperatorAuth.Problem(CodesLocked, StatusCodes.Status429TooManyRequests) : OperatorAuth.Problem(WrongCode);
        }
        log.LogInformation("OperatorRecoveryCodesRenewed {OperatorId}", id);
        return Results.Ok(new { codes });
    }

    // ---------------- The setup link ----------------

    /// <summary>The unfinished, active operator whose link this is, while it works; only the link's hash is stored, and it is what is looked up.</summary>
    private static async Task<Guid?> SetupOperatorAsync(CmmsDbContext db, string? token, DateTimeOffset now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200) return null;
        var hash = SignUpConfirmation.Hash(token.Trim());
        return await db.Operators.AsNoTracking()
            .Where(o => o.SetupTokenHash == hash && o.SetupTokenExpires > now && o.IsActive && o.TotpConfirmedAt == null)
            .Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>The operator behind <paramref name="token"/>, held for this transaction and checked again now that it is held.</summary>
    private static async Task<Operator?> HoldSetupOperatorAsync(CmmsDbContext db, Guid id, string token, DateTimeOffset now, CancellationToken ct)
    {
        var op = await OperatorAuth.LockAsync(db, id, ct);
        return op is { IsActive: true, TotpConfirmedAt: null } && op.SetupTokenHash == SignUpConfirmation.Hash(token.Trim()) && op.SetupTokenExpires > now ? op : null;
    }

    private static async Task<IResult> SetupCheckAsync(TokenRequest req, HttpContext http, CancellationToken ct)
    {
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        if (await SetupOperatorAsync(db, req.Token, DateTimeOffset.UtcNow, ct) is not { } id) return OperatorAuth.Problem(BadLink);
        return Results.Ok(await db.Operators.AsNoTracking().Where(o => o.Id == id).Select(o => new { o.Email, o.FullName }).FirstAsync(ct));
    }

    /// <summary>
    /// Sets the password and makes a new authenticator secret (each call a new one, so a lost QR code can be shown again), returned once as
    /// base32 and as the <c>otpauth://</c> address for the QR code. The link keeps working until the first code is confirmed; until then the
    /// operator can't sign in.
    /// </summary>
    private static async Task<IResult> SetupAsync(SetupRequest req, HttpContext http, IDataProtectionProvider protection, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        if (await SetupOperatorAsync(db, req.Token, now, ct) is not { } id) return OperatorAuth.Problem(BadLink);
        if (OperatorAuth.PasswordProblem(req.Password) is { } problem) return OperatorAuth.Problem(problem);
        var secret = Totp.NewSecret();
        var email = await db.InTransactionAsync<string?>(async tk =>
        {
            if (await HoldSetupOperatorAsync(db, id, req.Token!, now, tk) is not { } op) return null;
            op.PasswordHash = OperatorAuth.HashPassword(op, req.Password!);
            op.ProtectedTotpSecret = OperatorAuth.ProtectSecret(protection, secret);
            op.LastTotpStep = null;
            await db.SaveChangesAsync(tk);
            return op.Email;
        }, ct);
        if (email is null) return OperatorAuth.Problem(BadLink);
        return Results.Ok(new { secret = Base32.Encode(secret), uri = Totp.Uri("CMX Console", email, secret) });
    }

    /// <summary>The first code from the authenticator: finishes the setup, ends the link and gives the ten recovery codes (shown this once).</summary>
    private static async Task<IResult> SetupConfirmAsync(ConfirmRequest req, HttpContext http, IDataProtectionProvider protection, SecurityKeys keys, ILoggerFactory logs, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        if (await SetupOperatorAsync(db, req.Token, now, ct) is not { } id) return OperatorAuth.Problem(BadLink);
        var (problem, codes) = await db.InTransactionAsync<(string?, string[]?)>(async tk =>
        {
            if (await HoldSetupOperatorAsync(db, id, req.Token!, now, tk) is not { } op) return (BadLink, (string[]?)null);
            if (op.PasswordHash is null || op.ProtectedTotpSecret is null) return ("Choose a password first.", null);
            if (!Totp.Verify(OperatorAuth.UnprotectSecret(protection, op), req.Code, now, op.LastTotpStep, out var step)) return (WrongCode, null);
            var (recovery, hashes) = RecoveryCodes.New(keys.RecoveryCodeKey);
            op.LastTotpStep = step;
            op.TotpConfirmedAt = now;
            op.RecoveryCodeHashes = hashes;
            op.SetupTokenHash = null;
            op.SetupTokenExpires = null;
            op.FailedAttempts = 0;
            op.LockedUntil = null;
            OperatorLog.Add(db, op.FullName, op.Id, "OperatorSetUp", null, null);
            await db.SaveChangesAsync(tk);
            return ((string?)null, recovery);
        }, ct);
        if (problem is not null) return OperatorAuth.Problem(problem);
        logs.CreateLogger(nameof(ConsoleOperatorEndpoints)).LogInformation("OperatorSetUp {OperatorId}", id);
        return Results.Ok(new { recoveryCodes = codes });
    }

    // ---------------- Operators (Owners) ----------------

    private static async Task<IResult> ListAsync(HttpContext http, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        return Results.Ok(await db.Operators.AsNoTracking().OrderBy(o => o.FullName).Select(o => new
        {
            o.Id, o.Email, o.FullName, o.Role, o.IsActive,
            SetUp = o.TotpConfirmedAt != null,
            SetupLinkExpires = o.TotpConfirmedAt == null ? o.SetupTokenExpires : null,
            Locked = o.LockedUntil != null && o.LockedUntil > now,
            o.LastSignInAt, o.CreatedAt,
        }).ToListAsync(ct));
    }

    /// <summary>A new operator, e-mailed a 24-hour setup link. Refused when e-mail can't be sent (the link would reach nobody).</summary>
    private static async Task<IResult> AddAsync(NewOperatorRequest req, HttpContext http, EmailOutbox outbox, CancellationToken ct)
    {
        var email = req.Email?.Trim();
        var name = req.FullName?.Trim();
        if (!EmailText.IsAddress(email)) return OperatorAuth.Problem("Enter a valid e-mail address.");
        if (string.IsNullOrEmpty(name) || name.Length > 200) return OperatorAuth.Problem("Enter the operator's name (up to 200 characters).");
        if (req.Role is not { } role || !Enum.IsDefined(role)) return OperatorAuth.Problem("Choose Owner or Support.");
        if (!outbox.Available) return OperatorAuth.Problem(NoEmail);
        const string taken = "An operator with this e-mail address already exists.";
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var normalized = email!.ToUpperInvariant();
        if (await db.Operators.AnyAsync(o => o.NormalizedEmail == normalized, ct)) return OperatorAuth.Problem(taken);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var op = new Operator { Email = email, NormalizedEmail = normalized, FullName = name, Role = role, CreatedAt = now };
        db.Operators.Add(op);
        await OperatorAuth.SendSetupLinkAsync(db, op, now, http.RequestServices, ct);
        OperatorLog.Add(db, me.FullName, me.Id, "OperatorAdded", null, null, new { operatorId = op.Id, fullName = name, role = role.ToString() });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await db.Operators.AsNoTracking().AnyAsync(o => o.NormalizedEmail == normalized, ct)) return OperatorAuth.Problem(taken); // added by someone else a moment ago
            throw;
        }
        return Results.Ok(new { id = op.Id });
    }

    /// <summary>
    /// A new role or active state. Never your own demotion or deactivation, and never the last active Owner: the active owners' rows are held
    /// for the change, so two owners demoting each other at once can't leave none. Deactivating ends the operator's sessions at once, and
    /// then their client visits (0.30.1: <see cref="SupportVisitEnds.OperatorChanged"/>); a new role applies to their next request.
    /// </summary>
    private static async Task<IResult> ChangeAsync(Guid id, OperatorChangeRequest req, HttpContext http, IMemoryCache cache, ILoggerFactory logs, CancellationToken ct)
    {
        if (req.Role is not { } role || !Enum.IsDefined(role) || req.IsActive is not { } active) return OperatorAuth.Problem("Choose a role and whether the operator is active.");
        var meId = OperatorAuth.Id(http.User);
        if (id == meId && (role != OperatorRole.Owner || !active)) return OperatorAuth.Problem("You can't change your own role or deactivate yourself.");
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var deactivated = false;
        var result = await db.InTransactionAsync<IResult>(async tk =>
        {
            deactivated = false; // a retry starts again
            await LockOwnersAsync(db, tk);
            var op = await OperatorAuth.LockAsync(db, id, tk);
            if (op is null) return OperatorAuth.Problem("Operator not found.", StatusCodes.Status404NotFound);
            var me = await db.Operators.AsNoTracking().FirstOrDefaultAsync(o => o.Id == meId, tk);
            if (me is not { IsActive: true, Role: OperatorRole.Owner }) return Results.StatusCode(StatusCodes.Status403Forbidden); // no longer an owner since this request was let in
            if (op.Role == role && op.IsActive == active) return Results.Ok(new { ok = true });
            var losesOwner = op is { IsActive: true, Role: OperatorRole.Owner } && !(active && role == OperatorRole.Owner);
            if (losesOwner && !await db.Operators.AnyAsync(o => o.Id != id && o.IsActive && o.Role == OperatorRole.Owner, tk))
                return OperatorAuth.Problem("Keep at least one active owner.");
            var before = new { role = op.Role.ToString(), isActive = op.IsActive };
            op.Role = role;
            op.IsActive = active;
            if (!active) await db.OperatorSessions.Where(s => s.OperatorId == id && s.RevokedAt == null).ExecuteUpdateAsync(x => x.SetProperty(s => s.RevokedAt, now), tk);
            OperatorLog.Add(db, me.FullName, me.Id, "OperatorChanged", null, null,
                new { operatorId = id, fullName = op.FullName, before, after = new { role = role.ToString(), isActive = active } });
            await db.SaveChangesAsync(tk);
            deactivated = !active;
            return Results.Ok(new { ok = true });
        }, ct);
        // After the commit, so the change stands whatever happens here: a visit left open is refused at its next request, or closed within the hour.
        if (deactivated) await EndVisitsAsync(db, cache, id, logs, ct);
        return result;
    }

    /// <summary>
    /// Ends every open client visit of an operator who was deactivated or whose sign-in was reset (0.30.1, spec §6.3). It runs after the
    /// change committed, so a failure (0.30.2) is logged (the operator's id and the exception type) and the committed answer still goes out:
    /// a visit left open is refused at its next request, or closed within the hour.
    /// </summary>
    private static async Task EndVisitsAsync(CmmsDbContext db, IMemoryCache cache, Guid operatorId, ILoggerFactory logs, CancellationToken ct)
    {
        try { await SupportVisits.EndAsync(db, cache, db.SupportVisits.IgnoreQueryFilters().Where(v => v.OperatorId == operatorId), SupportVisitEnds.OperatorChanged, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logs.CreateLogger(nameof(ConsoleOperatorEndpoints)).LogError("SupportVisitEndFailed {OperatorId} ({Error})", operatorId, ex.GetType().Name);
        }
    }

    /// <summary>Holds the rows of the active owners until the transaction ends, so two owners changing or resetting each other at once take turns.</summary>
    private static Task LockOwnersAsync(CmmsDbContext db, CancellationToken ct)
    {
        var owner = nameof(OperatorRole.Owner);
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM Operators WITH (UPDLOCK, HOLDLOCK) WHERE Role = {owner} AND IsActive = 1", ct);
    }

    /// <summary>Whether the caller, read again under the owners' lock, may still reset another operator: an active Owner who has finished setting up.</summary>
    public static bool IsSetUpOwner(Operator? me) => me is { IsActive: true, Role: OperatorRole.Owner, TotpConfirmedAt: not null };

    /// <summary>A fresh setup link for an operator who hasn't finished setting up (the earlier link stops working).</summary>
    private static async Task<IResult> ResendSetupAsync(Guid id, HttpContext http, EmailOutbox outbox, CancellationToken ct)
    {
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var op = await db.Operators.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (op is null) return OperatorAuth.Problem("Operator not found.", StatusCodes.Status404NotFound);
        if (op.TotpConfirmedAt is not null) return OperatorAuth.Problem("This operator has already finished setting up.");
        if (!op.IsActive) return OperatorAuth.Problem("This operator is inactive.");
        if (!outbox.Available) return OperatorAuth.Problem(NoEmail);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        await OperatorAuth.SendSetupLinkAsync(db, op, DateTimeOffset.UtcNow, http.RequestServices, ct);
        OperatorLog.Add(db, me.FullName, me.Id, "OperatorSetupResent", null, null, new { operatorId = op.Id, fullName = op.FullName });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { ok = true });
    }

    /// <summary>
    /// Starts another operator's sign-in again (a lost phone): password, authenticator, recovery codes and any lockout are cleared under the
    /// operator's row lock, every session ends, and a fresh 24-hour setup link goes to their own address; then their client visits end (0.30.1:
    /// <see cref="SupportVisitEnds.OperatorChanged"/>). Never your own; only an active operator.
    /// </summary>
    private static async Task<IResult> ResetSignInAsync(Guid id, HttpContext http, EmailOutbox outbox, IMemoryCache cache, ILoggerFactory logs, CancellationToken ct)
    {
        var meId = OperatorAuth.Id(http.User);
        if (id == meId) return OperatorAuth.Problem("You can't reset your own sign-in. Ask another owner.");
        if (!outbox.Available) return OperatorAuth.Problem(NoEmail);
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var reset = false;
        var result = await db.InTransactionAsync<IResult>(async tk =>
        {
            reset = false; // a retry starts again
            // The owners' rows are held, as when changing a role: two owners resetting each other at once can't leave nobody set up.
            await LockOwnersAsync(db, tk);
            var me = await db.Operators.AsNoTracking().FirstOrDefaultAsync(o => o.Id == meId, tk);
            if (!IsSetUpOwner(me)) return Results.StatusCode(StatusCodes.Status403Forbidden); // no longer an owner, or no longer set up, since this request was let in
            var op = await OperatorAuth.LockAsync(db, id, tk);
            if (op is null) return OperatorAuth.Problem("Operator not found.", StatusCodes.Status404NotFound);
            if (!op.IsActive) return OperatorAuth.Problem("This operator is inactive.");
            op.PasswordHash = null;
            op.ProtectedTotpSecret = null;
            op.TotpConfirmedAt = null;
            op.LastTotpStep = null;
            op.RecoveryCodeHashes = [];
            op.FailedAttempts = 0;
            op.LockedUntil = null;
            await db.OperatorSessions.Where(s => s.OperatorId == id && s.RevokedAt == null).ExecuteUpdateAsync(x => x.SetProperty(s => s.RevokedAt, now), tk);
            await OperatorAuth.SendSetupLinkAsync(db, op, now, http.RequestServices, tk);
            OperatorLog.Add(db, me!.FullName, me.Id, "OperatorSignInReset", null, null, new { operatorId = op.Id, fullName = op.FullName });
            await db.SaveChangesAsync(tk);
            reset = true;
            return Results.Ok(new { ok = true });
        }, ct);
        // After the commit, as for a deactivation.
        if (reset) await EndVisitsAsync(db, cache, id, logs, ct);
        return result;
    }
}
