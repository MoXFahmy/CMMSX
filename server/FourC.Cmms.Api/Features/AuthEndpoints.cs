using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

public static class AuthEndpoints
{
    public sealed record RegisterRequest(string OrganizationName, string FullName, string Email, string Password);
    /// <param name="Technician">Signing in from the technician view: with RememberMe it lasts 30 days, like the Android app.</param>
    /// <param name="EndOtherSessions">With one session per person on (0.25.0): sign in here and end the person's other sessions.</param>
    public sealed record LoginRequest(string Email, string Password, bool RememberMe, bool Technician = false, bool EndOtherSessions = false);

    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
    /// <summary>Signing in with a new password after the old one expired or no longer meets the rules (0.25.0).</summary>
    public sealed record RenewPasswordRequest(string Email, string Password, string NewPassword, bool RememberMe, bool Technician = false, bool EndOtherSessions = false);
    public sealed record LanguageInput(string? Language);
    public sealed record ConfirmEmailRequest(string? Token);
    public sealed record ResendConfirmationRequest(string? Email);
    public sealed record ForgotPasswordRequest(string? Email);
    public sealed record PasswordLinkRequest(string? Token);
    public sealed record SetPasswordRequest(string? Token, string? Password);

    private const string BadLink = "This link has expired or was already used.";

    /// <summary>
    /// Sign-up e-mail check (0.29.0): the owner of a self-signed-up organization can't sign in until the e-mailed link is used. Only
    /// the organization created by sign-up waits (its tenant row says so): existing, admin-added and imported people are never asked.
    /// Called once the password is right. While this server doesn't ask for the link (turned off, or no e-mail), signing in releases a
    /// pending organization instead: it is in use, so it is never removed as an unconfirmed sign-up, nor asked for a link if the setting
    /// comes back on. The log line carries its id only (no name, no address).
    /// </summary>
    internal static async Task<IResult?> PendingGateAsync(CmmsDbContext db, AppUser user, IConfiguration config, EmailOutbox mail, ILoggerFactory logs, CancellationToken ct)
    {
        if (!await db.Tenants.AnyAsync(t => t.Id == user.TenantId && t.SignUpPendingSince != null, ct)) return null;
        if (SignUpConfirmation.Required(config, mail))
            return Results.Problem(title: Translator.T("Confirm your e-mail address to start using CMX."), statusCode: 403, extensions: new Dictionary<string, object?> { ["code"] = "email-unconfirmed" });
        var released = await db.Tenants.Where(t => t.Id == user.TenantId && t.SignUpPendingSince != null).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.SignUpPendingSince, (DateTimeOffset?)null)
            .SetProperty(t => t.SignUpTokenHash, (string?)null)
            .SetProperty(t => t.SignUpTokenExpires, (DateTimeOffset?)null), ct);
        if (released > 0) logs.CreateLogger(typeof(AuthEndpoints)).LogInformation("PendingSignUpReleased {TenantId}", user.TenantId);
        return null;
    }

    /// <summary>A fresh link (the old one stops working) for a still-pending organization's owner; false when the address isn't one.</summary>
    private static async Task<bool> SendNewLinkAsync(AppUser? owner, DbContextOptions<CmmsDbContext> options, EmailOutbox mail, IConfiguration config, ILoggerFactory logs, CancellationToken ct)
    {
        if (owner is null) return false;
        await using var db = new CmmsDbContext(options, new FixedTenantContext(owner.TenantId, source: "Web"));
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == owner.TenantId && t.SignUpPendingSince != null, ct);
        if (tenant is null) return false;
        // Over the organization's daily cap (0.30.0): nothing is queued and the answer is the same as for a link that was sent.
        if (!await LinkMail.AllowedAsync(db, tenant.Id, DateTimeOffset.UtcNow, config, logs.CreateLogger(typeof(LinkMail)), ct)) return true;
        var token = SignUpConfirmation.NewToken();
        tenant.SignUpTokenHash = SignUpConfirmation.Hash(token);
        tenant.SignUpTokenExpires = DateTimeOffset.UtcNow + SignUpConfirmation.LinkLife;
        await mail.SignUpConfirmationAsync(db, tenant, owner, token, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Self-service sign-up of new organizations: closed unless Auth:AllowRegistration=true (0.29.4; CWorks creates every organization).</summary>
    private static bool AllowRegistration(IConfiguration config) => config.GetValue("Auth:AllowRegistration", false);

    private enum PasswordCheck { Right, Wrong, Locked }

    /// <summary>
    /// Checks a known person's password. Failures reach the activity log (0.25.0), with the device and never the password. A
    /// locked account's further tries aren't written: only the try that locked it, so no one can flood the log with an address.
    /// <para>0.30.0: a right password no longer resets the failed-attempt count (R24). Identity's <c>CheckPasswordSignInAsync</c> did, because
    /// its own two-factor flag is never set; with a second step to come, alternating fresh password sign-ins with code guesses would then have
    /// had no limit. The count starts again when the gate completes the sign-in (<c>SignInGate.CompleteAsync</c>), once every step this sign-in needs has passed. A wrong
    /// password is counted in one statement (<see cref="TwoStepUser.CountFailureAsync"/>, R25), so guesses sent together all count.</para>
    /// </summary>
    private static async Task<PasswordCheck> CheckPasswordAsync(HttpContext http, UserManager<AppUser> users, CmmsDbContext db, AppUser user, string? password,
        SignInGuard guard, string address, CancellationToken ct)
    {
        if (await users.IsLockedOutAsync(user))
        {
            guard.Failed(address); // a locked account counts too
            return PasswordCheck.Locked;
        }
        if (await users.CheckPasswordAsync(user, password ?? "")) return PasswordCheck.Right;
        guard.Failed(address);
        var failed = await TwoStepUser.CountFailureAsync(db, user.Id, ct);
        AuditLog.Event(db, "AppUser", user.Id, failed.LockedByThis ? "LockedOut" : "SignInFailed", Device(http), user.TenantId, user.Id, user.FullName);
        await db.SaveChangesAsync(ct);
        return failed.Locked ? PasswordCheck.Locked : PasswordCheck.Wrong;
    }

    private const string TooManyAttempts = "Too many failed attempts. Try again in a few minutes.";
    private const string InvalidSignIn = "Invalid email or password.";

    public static void MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth").WithTags("Auth");

        // publicHost (R39): the site's own host (App:PublicUrl), which the pages need to offer passkeys only there; null when unset or not an address.
        g.MapGet("/options", (IConfiguration config) => Results.Ok(new
        {
            allowRegistration = AllowRegistration(config),
            publicHost = config["App:PublicUrl"] is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var site) ? site.Host : null,
        })).AllowAnonymous();

        g.MapPost("/register", async (RegisterRequest req, HttpContext http, UserManager<AppUser> users,
            DbContextOptions<CmmsDbContext> options, IPasswordHasher<AppUser> hasher, IConfiguration config, EmailOutbox mail, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (!AllowRegistration(config))
                return Results.Problem(title: Translator.T("New organizations can't be created here. Ask your administrator for an invitation."), statusCode: 403);
            var v = new Validator()
                .Required("organizationName", req.OrganizationName, "Organization name", 200)
                .Required("fullName", req.FullName, "Your name", 200)
                .Required("email", req.Email, "Email", 256);
            if (!string.IsNullOrWhiteSpace(req.Email) && !req.Email.Contains('@')) v.Add("email", "Enter a valid email address.");
            var confirm = SignUpConfirmation.Required(config, mail);
            var existing = string.IsNullOrWhiteSpace(req.Email) ? null : await users.FindByEmailAsync(req.Email.Trim());
            // Signing up again with an address still waiting for its link sends a new link (and changes nothing else).
            if (existing is not null && confirm && v.IsValid && await SendNewLinkAsync(existing, options, mail, config, logs, ct)) return Results.Ok(new { ok = true, confirm = true });
            if (existing is not null) v.Add("email", "An account with this email already exists.");
            foreach (var validator in users.PasswordValidators)
            {
                var r = await validator.ValidateAsync(users, null!, req.Password ?? "");
                foreach (var e in r.Errors) v.Add("password", e.Description);
            }
            if (!v.IsValid) return v.Problem();

            var tenantId = Guid.CreateVersion7();
            await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId, source: "Web"));
            if (confirm)
            {
                // The owner waits for the e-mailed link (0.29.0): the organization is saved as pending in the same commit that creates it,
                // so it is never usable before the link, even if queueing the e-mail fails (the owner can then ask for a new link).
                var token = SignUpConfirmation.NewToken();
                var (pending, owner) = await TenantProvisioning.CreateAsync(db, hasher, tenantId, req.OrganizationName, req.FullName, req.Email, req.Password!, language: Translator.CurrentLanguage, ct: ct,
                    signUpPendingSince: DateTimeOffset.UtcNow, signUpTokenHash: SignUpConfirmation.Hash(token), signUpTokenExpires: DateTimeOffset.UtcNow + SignUpConfirmation.LinkLife, mapsOn: true);
                await mail.SignUpConfirmationAsync(db, pending, owner, token, ct);
                await db.SaveChangesAsync(ct);
                return Results.Ok(new { ok = true, confirm = true });
            }
            var (_, admin) = await TenantProvisioning.CreateAsync(db, hasher, tenantId, req.OrganizationName, req.FullName, req.Email, req.Password!, language: Translator.CurrentLanguage, ct: ct, mapsOn: true);
            var user = await users.FindByIdAsync(admin.Id.ToString());
            // Through the gate like every sign-in (0.30.0): a brand-new organization requires nothing, so this is a session at once.
            return await SignInGate.AfterFirstStepAsync(http, user!, new SignInOptions(RememberMe: true, Technician: false, EndOtherSessions: false), FirstStep.Password, ct);
        }).AllowAnonymous().SignsIn().RequireRateLimiting(AbuseLimits.SignUp); // per visitor address (0.29.0)

        // The order (0.30.0): guard, person, standing, password, suspended, sign-up pending, allowed networks, renew first, then the
        // gate, which asks for the second step or signs in.
        g.MapPost("/login", async (LoginRequest req, HttpContext http, UserManager<AppUser> users, CmmsDbContext db,
            SignInGuard guard, IConfiguration config, EmailOutbox mail, ILoggerFactory logs, CancellationToken ct) =>
        {
            var address = VisitorAddress.Of(http, config); // kept in memory only (0.29.0)
            if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
            var user = string.IsNullOrWhiteSpace(req.Email) ? null : await users.FindByEmailAsync(req.Email.Trim());
            var standing = await StandingAsync(db, user, ct);
            if (user is null || !user.IsActive || user.IsServiceAccount || user.IsSupportAccount || !standing.CanTry)
            {
                guard.Failed(address); // an unknown address counts like a wrong password
                return Results.Problem(title: Translator.T(InvalidSignIn), statusCode: 401);
            }
            var check = await CheckPasswordAsync(http, users, db, user, req.Password, guard, address, ct);
            if (check == PasswordCheck.Locked) return Results.Problem(title: Translator.T(TooManyAttempts), statusCode: 429);
            if (check == PasswordCheck.Wrong) return Results.Problem(title: Translator.T(InvalidSignIn), statusCode: 401);
            if (standing.Suspended) return SubscriptionEnded(); // only the right password learns why (0.29.4)
            if (await PendingGateAsync(db, user, config, mail, logs, ct) is { } waiting) return waiting; // right password, address not yet confirmed (not a failure)
            if (await OrgNetworks.CheckSignInAsync(http, db, user, ct) is { } outside) return outside; // office users only from the allowed networks (D8)
            // The organization's password rules (0.25.0): an administrator's reset (0.30.0), an expired password, or one shorter than today's
            // minimum, is renewed first.
            var rules = await PasswordRules.SettingsAsync(db, user.TenantId, ct);
            var opts = new SignInOptions(req.RememberMe, req.Technician, req.EndOtherSessions);
            var renew = PasswordRules.RenewalNeeded(user, rules, req.Password, DateTimeOffset.UtcNow);
            // R27: with two-step, the second step comes first and the new password after it (POST /auth/two-step/new-password).
            if (renew is not null && await SignInGate.HasTwoStepAsync(users, user)) return await SignInGate.AfterFirstStepAsync(http, user, opts, FirstStep.Password, newPassword: true, ct);
            if (renew is { } r) return RenewFirst(r.Code, r.Message);
            return await SignInGate.AfterFirstStepAsync(http, user, opts, FirstStep.Password, ct);
        }).AllowAnonymous().SignsIn();

        // The e-mailed link (0.29.0): confirms the owner's address once, then signs them in as sign-up did before.
        g.MapPost("/confirm-email", async (ConfirmEmailRequest req, HttpContext http, UserManager<AppUser> users, CmmsDbContext lookup,
            DbContextOptions<CmmsDbContext> options, CancellationToken ct) =>
        {
            var bad = () => Results.Problem(title: Translator.T(BadLink), statusCode: 400);
            if (string.IsNullOrWhiteSpace(req.Token) || req.Token.Length > 200) return bad();
            var hash = SignUpConfirmation.Hash(req.Token.Trim());
            var now = DateTimeOffset.UtcNow;
            var tenantId = await lookup.Tenants.AsNoTracking().Where(t => t.SignUpTokenHash == hash && t.SignUpPendingSince != null && t.SignUpTokenExpires > now)
                .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
            if (tenantId is not { } id) return bad();
            await using var db = new CmmsDbContext(options, new FixedTenantContext(id, source: "Web"));
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id && t.SignUpTokenHash == hash && t.SignUpPendingSince != null, ct);
            if (tenant is null) return bad();
            tenant.SignUpPendingSince = null; tenant.SignUpTokenHash = null; tenant.SignUpTokenExpires = null;
            await db.SaveChangesAsync(ct);
            // 0.43.0: people are not filtered by organization (AppUser is not tenant-owned), so the owner is looked for in this one only;
            // unscoped, the first person on the whole server was signed in, usually of another organization.
            var ownerId = await db.Users.People().Where(u => u.TenantId == id).OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefaultAsync(ct);
            var owner = await users.FindByIdAsync(ownerId.ToString());
            if (owner is null) return bad();
            // Through the gate (0.30.0): no requirement can exist yet for a brand-new organization, but the gate still decides.
            return await SignInGate.AfterFirstStepAsync(http, owner, new SignInOptions(RememberMe: true, Technician: false, EndOtherSessions: false), FirstStep.EmailLink, ct);
        }).AllowAnonymous().SignsIn().RequireRateLimiting(AbuseLimits.Confirm);

        // Always "ok": it never says whether an address has an account. Only a still-pending owner gets a (fresh) link.
        g.MapPost("/resend-confirmation", async (ResendConfirmationRequest req, UserManager<AppUser> users, DbContextOptions<CmmsDbContext> options,
            IConfiguration config, EmailOutbox mail, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (SignUpConfirmation.Required(config, mail) && !string.IsNullOrWhiteSpace(req.Email) && req.Email.Length <= 256)
                await SendNewLinkAsync(await users.FindByEmailAsync(req.Email.Trim()), options, mail, config, logs, ct);
            return Results.Ok(new { ok = true });
        }).AllowAnonymous().RequireRateLimiting(AbuseLimits.Resend);

        // Forgot password (0.29.4). Always "ok", with the same status and no sign of whether the address has an account: only an active
        // person of an organization in good standing is e-mailed (a reset link, or an invitation if they never chose a password).
        g.MapPost("/forgot-password", async (ForgotPasswordRequest req, HttpContext http, UserManager<AppUser> users, DbContextOptions<CmmsDbContext> options,
            EmailOutbox mail, IConfiguration config, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Email) || req.Email.Length > 256 || await users.FindByEmailAsync(req.Email.Trim()) is not { } user) return Results.Ok(new { ok = true });
            await using var db = new CmmsDbContext(options, new FixedTenantContext(user.TenantId, source: "Web"));
            if (!await PasswordLinks.UsableAsync(db, user, ct)) return Results.Ok(new { ok = true });
            // Quiet refusals (0.30.0), answered like a sent link: a link was made for this person minutes ago, or the organization is at its daily cap.
            var now = DateTimeOffset.UtcNow;
            if (await PasswordLinks.CoolingDownAsync(db, user.Id, now, ct)) return Results.Ok(new { ok = true });
            if (!await LinkMail.AllowedAsync(db, user.TenantId, now, config, logs.CreateLogger(typeof(LinkMail)), ct)) return Results.Ok(new { ok = true });
            var tenant = await db.Tenants.FirstAsync(t => t.Id == user.TenantId, ct);
            var purpose = user.PasswordHash is null ? PasswordLinkPurpose.Invite : PasswordLinkPurpose.Reset;
            var token = await PasswordLinks.IssueAsync(db, user, purpose, now, ct);
            await (purpose == PasswordLinkPurpose.Invite ? mail.InvitationAsync(db, tenant, user, token, ct, eventKey: "user.invite.self") : mail.PasswordResetAsync(db, tenant, user, token, ct));
            AuditLog.Event(db, "AppUser", user.Id, "PasswordResetRequested", Device(http), user.TenantId, user.Id, user.FullName);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ok = true });
        }).AllowAnonymous().RequireRateLimiting(AbuseLimits.Reset);

        // What the page behind an e-mailed link shows before the person chooses a password.
        g.MapPost("/password-link", async (PasswordLinkRequest req, CmmsDbContext lookup, DbContextOptions<CmmsDbContext> options, CancellationToken ct) =>
        {
            if (await UsableLinkAsync(req.Token, lookup, options, ct) is not { } usable) return Results.Problem(title: Translator.T(BadLink), statusCode: 400);
            var (link, user, db) = usable;
            await using (db)
            {
                var org = await db.Tenants.AsNoTracking().Where(t => t.Id == user.TenantId).Select(t => t.Name).FirstAsync(ct);
                return Results.Ok(new
                {
                    purpose = link.Purpose.ToString(), fullName = user.FullName, email = user.Email, organization = org,
                    minLength = (await PasswordRules.SettingsAsync(db, user.TenantId, ct)).PasswordMinLength,
                });
            }
        }).AllowAnonymous().RequireRateLimiting(AbuseLimits.Confirm);

        // Choosing the password: the organization's rules apply, the link works once, and every device the person was signed in on is signed out.
        g.MapPost("/set-password", async (SetPasswordRequest req, UserManager<AppUser> users, CmmsDbContext lookup, DbContextOptions<CmmsDbContext> options,
            Microsoft.Extensions.Caching.Memory.IMemoryCache cache, CancellationToken ct) =>
        {
            if (await UsableLinkAsync(req.Token, lookup, options, ct) is not { } usable) return Results.Problem(title: Translator.T(BadLink), statusCode: 400);
            var (link, found, db) = usable;
            await using (db)
            {
                var user = await db.Users.FirstAsync(u => u.Id == found.Id, ct); // the copy this context saves
                var v = new Validator();
                foreach (var pv in users.PasswordValidators)
                    foreach (var e in (await pv.ValidateAsync(users, user, req.Password ?? "")).Errors) v.Add("password", e.Description);
                if (v.IsValid) foreach (var p in await PasswordRules.ProblemsAsync(db, users.PasswordHasher, user, req.Password!, ct)) v.Add("password", p);
                if (!v.IsValid) return v.Problem();
                var now = DateTimeOffset.UtcNow;
                var used = await db.InTransactionAsync(async token =>
                {
                    // One person at a time wins the link: the update only counts while it is still unused.
                    if (await db.PasswordLinks.IgnoreQueryFilters().Where(l => l.Id == link.Id && l.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, (DateTimeOffset?)now), token) == 0)
                        return false;
                    await PasswordLinks.EndAllAsync(db, user.Id, now, token);
                    user.PasswordHash = users.PasswordHasher.HashPassword(user, req.Password!);
                    user.SecurityStamp = Guid.NewGuid().ToString("N");
                    user.LockoutEnd = null; user.AccessFailedCount = 0;
                    await PasswordRules.RecordAsync(db, user, token);
                    AuditLog.Event(db, "AppUser", user.Id, link.Purpose == PasswordLinkPurpose.Invite ? "PasswordSet" : "PasswordReset", tenantId: user.TenantId, userId: user.Id, userName: user.FullName);
                    await db.SaveChangesAsync(token);
                    return true;
                }, ct);
                if (!used) return Results.Problem(title: Translator.T(BadLink), statusCode: 400);
                await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == user.Id), ct);
                return Results.Ok(new { email = user.Email });
            }
        }).AllowAnonymous().RequireRateLimiting(AbuseLimits.Confirm);

        // A new password in place of an expired one, or one that no longer meets the rules; then signed in as usual (0.25.0).
        // 0.30.0: an administrator's reset is renewed here too. A person with two-step renews through the second step instead (R27).
        g.MapPost("/renew-password", async (RenewPasswordRequest req, HttpContext http, UserManager<AppUser> users, CmmsDbContext db,
            Microsoft.Extensions.Caching.Memory.IMemoryCache cache, SignInGuard guard, IConfiguration config, EmailOutbox mail, ILoggerFactory logs, CancellationToken ct) =>
        {
            var address = VisitorAddress.Of(http, config); // kept in memory only (0.29.0)
            if (guard.IsBlocked(address, out var retryAfter)) return AbuseLimits.Refuse(http, retryAfter);
            var user = string.IsNullOrWhiteSpace(req.Email) ? null : await users.FindByEmailAsync(req.Email.Trim());
            var standing = await StandingAsync(db, user, ct);
            if (user is null || !user.IsActive || user.IsServiceAccount || user.IsSupportAccount || !standing.CanTry)
            {
                guard.Failed(address); // an unknown address counts like a wrong password
                return Results.Problem(title: Translator.T(InvalidSignIn), statusCode: 401);
            }
            var check = await CheckPasswordAsync(http, users, db, user, req.Password, guard, address, ct); // logged like signing in (0.26.1)
            if (check == PasswordCheck.Locked) return Results.Problem(title: Translator.T(TooManyAttempts), statusCode: 429);
            if (check == PasswordCheck.Wrong) return Results.Problem(title: Translator.T(InvalidSignIn), statusCode: 401);
            if (standing.Suspended) return SubscriptionEnded(); // only the right password learns why (0.29.4)
            if (await PendingGateAsync(db, user, config, mail, logs, ct) is { } waiting) return waiting;
            if (await OrgNetworks.CheckSignInAsync(http, db, user, ct) is { } outside) return outside; // before anything is changed
            // 0.30.0 (0.25.0-2): only for a password that has to be renewed (reset, expired, below today's rules). With the password alone, anyone
            // else would be signing the owner out of every device and changing their password; that's Change password, which asks for it again.
            var needed = PasswordRules.RenewalNeeded(user, await PasswordRules.SettingsAsync(db, user.TenantId, ct), req.Password, DateTimeOffset.UtcNow) is not null;
            // R27: a person with two-step gets no new password from the password alone. The one sent here is dropped; the ticket leads to the
            // second step, then, only when a renewal is really needed (R72), to POST /auth/two-step/new-password; otherwise the code signs them in.
            // Either way nothing changes here, and the answer tells a holder of the password alone nothing about expiry.
            if (await SignInGate.HasTwoStepAsync(users, user))
                return await SignInGate.AfterFirstStepAsync(http, user, new SignInOptions(req.RememberMe, req.Technician, req.EndOtherSessions), FirstStep.Password, newPassword: needed, ct);
            if (!needed) return RenewFirst(PasswordRules.NotExpiredCode, PasswordRules.NotExpired);
            var v = new Validator();
            foreach (var pv in users.PasswordValidators)
                foreach (var e in (await pv.ValidateAsync(users, user, req.NewPassword ?? "")).Errors) v.Add("newPassword", e.Description);
            if (v.IsValid) foreach (var p in await PasswordRules.ProblemsAsync(db, users.PasswordHasher, user, req.NewPassword ?? "", ct)) v.Add("newPassword", p);
            if (!v.IsValid) return v.Problem();
            user.PasswordHash = users.PasswordHasher.HashPassword(user, req.NewPassword!);
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MustChangePassword = false; // an administrator's reset is answered (0.30.0)
            await PasswordRules.RecordAsync(db, user, ct);
            await PasswordLinks.EndAllAsync(db, user.Id, DateTimeOffset.UtcNow, ct); // a link e-mailed earlier can't undo this password
            AuditLog.Event(db, "AppUser", user.Id, "PasswordRenewed", tenantId: user.TenantId, userId: user.Id, userName: user.FullName);
            await db.SaveChangesAsync(ct);
            // A new password signs every other device out (their sign-ins ended with the old one); one session per person then
            // doesn't ask about this very browser's expired session.
            await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == user.Id), ct);
            return await SignInGate.AfterFirstStepAsync(http, user, new SignInOptions(req.RememberMe, req.Technician, req.EndOtherSessions), FirstStep.Password, ct);
        }).AllowAnonymous().SignsIn();

        g.MapPost("/logout", async (HttpContext http, SignInManager<AppUser> signIn, CmmsDbContext db, Microsoft.Extensions.Caching.Memory.IMemoryCache cache, ITenantContext ctx,
            CancellationToken ct) =>
        {
            // Signing out of a CWorks support visit (0.30.1) ends the visit as Leave does, with its own end lines in both logs.
            if (SupportVisits.Of(http) is { } visit)
                await SupportVisits.EndAsync(db, cache, db.SupportVisits.Where(v => v.Id == visit.VisitId), SupportVisitEnds.Left, ct);
            else if (ctx.UserId is { } who && ctx.TenantId is { } tid)
            {
                AuditLog.Event(db, "AppUser", who, "SignedOut", Device(http), tid);
                await db.SaveChangesAsync(ct);
            }
            if (await Sessions.CurrentAsync(http) is { } sid) await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == sid), ct);
            await signIn.SignOutAsync();
            return Results.Ok(new { ok = true });
        }).AllowAnonymous();

        g.MapGet("/me", async (ITenantContext ctx, CmmsDbContext db, PermissionService perms, HttpContext http, Microsoft.Extensions.Options.IOptions<MapOptions> mapOptions) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == ctx.UserId);
            var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ctx.TenantId);
            if (user is null || tenant is null) return Results.Unauthorized();
            var permissions = await perms.GetAsync(user.Id);
            // The home page and menu of all the person's roles (0.22.0).
            var roles = await db.UserRoles.AsNoTracking().Where(r => r.UserId == user.Id).Select(r => r.Role!).ToListAsync();
            // 0.36.0: a dashboard card shows only if its dashboard still exists, the person may open it and may see dashboards at all.
            var visibleDashboards = permissions.Contains(Permissions.DashboardView) ? await Dashboards.DashboardAccess.VisibleAsync(db, user.Id, RoleHomes.DashboardIds(roles), default) : new HashSet<Guid>();
            // 0.30.1: this request's CWorks support visit, for the operator's strip; null for everyone else.
            var visit = SupportVisits.Of(http) is { } request
                ? await db.SupportVisits.AsNoTracking().Where(v => v.Id == request.VisitId).Select(v => new { visitId = v.Id, clientId = v.TenantId, clientName = tenant.Name, operatorName = v.OperatorName, language = v.Language }).FirstOrDefaultAsync()
                : null;
            // 0.30.2: in a visit the language belongs to the visit, never to the organization's shared support account.
            var choice = visit is not null ? visit.language : user.Language;
            return Results.Ok(new
            {
                user = new
                {
                    user.Id, user.FullName, user.Email, user.JobTitle,
                    Language = Languages.Effective(choice, tenant.Settings.DefaultLanguage), LanguageChoice = choice,
                },
                // The technician view is for people linked to an employee record.
                employeeId = await db.Employees.AsNoTracking().Where(e => e.UserId == user.Id && e.IsActive).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(),
                tenant = new { tenant.Id, tenant.Name, tenant.Slug, tenant.Settings },
                // 0.45.0: shadow (the data is copied from 4CSQL every night), when the last copy ended (read only for a shadow organization) and whether it is a practice copy.
                subscription = new
                {
                    state = tenant.State.ToString(), endsOn = tenant.EndsOn, readOnlyUntil = SubscriptionRules.ReadOnlyUntil(tenant.EndsOn), setup = tenant.SetupSince != null,
                    shadow = tenant.ShadowSince != null, lastCopyAt = tenant.ShadowSince != null ? await SubscriptionGate.LastCopyAtAsync(db, default) : null, practice = tenant.Practice,
                },
                permissions = permissions.Order(),
                access = await AccessViewAsync(db, http),
                home = new { cards = RoleHomes.Merge(roles, visibleDashboards), hiddenModules = RoleHomes.Hidden(roles) },
                twoStep = await TwoStepStateAsync(db, perms, user, tenant, permissions, DateTimeOffset.UtcNow, default),
                support = visit is null ? null : new { visit.visitId, visit.clientId, visit.clientName, visit.operatorName },
                supportVisits = await SupportVisits.ActiveNamesAsync(db, tenant.Id, DateTimeOffset.UtcNow, default),
                // 0.41.0: the organization has a tool part, so the web shows Inventory's Tools page (one query; an older web ignores it).
                toolParts = await Tools.ToolPlan.AnyToolPartsAsync(db, default),
                // 0.42.0: the map background this server uses, whatever the organization's switch; null when maps are not set up here. The web and
                // the phone show maps when this has a style and tenant.settings.maps.on is true.
                maps = mapOptions.Value.Available ? new { styleUrl = mapOptions.Value.StyleUrl!.Trim() } : null,
            });
        }).RequireAuthorization();

        // 0.30.1: Leave, in a CWorks support visit: the visit ends, this browser's client sign-in goes, and the web returns to the client's page
        // in the console. Not found for anyone else.
        g.MapPost("/support/leave", async (HttpContext http, CmmsDbContext db, Microsoft.Extensions.Caching.Memory.IMemoryCache cache, CancellationToken ct) =>
        {
            if (SupportVisits.Of(http) is not { } visit || db.CurrentTenantId is not { } clientId) return Results.NotFound();
            await SupportVisits.EndAsync(db, cache, db.SupportVisits.Where(v => v.Id == visit.VisitId), SupportVisitEnds.Left, ct);
            await http.SignOutAsync(IdentityConstants.ApplicationScheme);
            return Results.Ok(new { clientId });
        }).RequireAuthorization();

        // The administrator's weekly reminder was shown (0.30.0): quiet for 7 days.
        g.MapPost("/me/two-step/nudge-seen", async (ITenantContext ctx, CmmsDbContext db, CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            await db.Users.Where(u => u.Id == ctx.UserId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TwoStepNudgedAt, now), ct);
            return Results.Ok(new { ok = true });
        }).RequireAuthorization();

        // A person's language; null goes back to the organization's default.
        g.MapPut("/me/language", async (LanguageInput input, HttpContext http, ITenantContext ctx, CmmsDbContext db, CancellationToken ct) =>
        {
            if (input.Language is not null && !Languages.IsSupported(input.Language))
                return new Validator().When(true, "language", "Choose a language CMX has.").Problem();
            // 0.30.2: in a support visit the choice goes on the visit; everyone else's goes on their own account.
            if (SupportVisits.Of(http) is { } request)
                await db.SupportVisits.Where(v => v.Id == request.VisitId).ExecuteUpdateAsync(s => s.SetProperty(v => v.Language, input.Language), ct);
            else
                await db.Users.Where(u => u.Id == ctx.UserId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, input.Language), ct);
            return Results.Ok(new { ok = true });
        }).RequireAuthorization();

        g.MapPost("/change-password", async (ChangePasswordRequest req, ITenantContext ctx, UserManager<AppUser> users, SignInManager<AppUser> signIn, CmmsDbContext db, CancellationToken ct) =>
        {
            var user = await users.FindByIdAsync(ctx.UserId.ToString()!);
            if (user is null) return Results.Unauthorized();
            // The organization's password rules (0.25.0), once the current password is right.
            if (await users.CheckPasswordAsync(user, req.CurrentPassword ?? "")
                && await PasswordRules.ProblemsAsync(db, users.PasswordHasher, user, req.NewPassword ?? "", ct) is { Count: > 0 } problems)
            {
                var rv = new Validator();
                foreach (var p in problems) rv.Add("newPassword", p);
                return rv.Problem();
            }
            var r = await users.ChangePasswordAsync(user, req.CurrentPassword ?? "", req.NewPassword ?? "");
            if (!r.Succeeded)
            {
                var v = new Validator();
                foreach (var e in r.Errors) v.Add(e.Code == "PasswordMismatch" ? "currentPassword" : "newPassword", e.Description);
                return v.Problem();
            }
            await PasswordRules.RecordAsync(db, user, ct);
            await PasswordLinks.EndAllAsync(db, user.Id, DateTimeOffset.UtcNow, ct); // a link e-mailed earlier can't undo this password
            AuditLog.Event(db, "AppUser", user.Id, "PasswordChanged");
            await db.SaveChangesAsync(ct);
            await signIn.RefreshSignInAsync(user);
            return Results.Ok(new { ok = true });
        }).RequireAuthorization().NotForSupport();
    }

    /// <summary>
    /// The unused, unexpired link a token belongs to, with its person and a context bound to the person's organization (the caller disposes it);
    /// null when the token is wrong, used, expired, or its person can no longer use it (deactivated, anonymised, a suspended organization).
    /// </summary>
    private static async Task<(PasswordLink Link, AppUser User, CmmsDbContext Db)?> UsableLinkAsync(string? token, CmmsDbContext lookup,
        DbContextOptions<CmmsDbContext> options, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200) return null;
        if (await PasswordLinks.FindAsync(lookup, token.Trim(), DateTimeOffset.UtcNow) is not { } link) return null;
        var db = new CmmsDbContext(options, new FixedTenantContext(link.TenantId, source: "Web"));
        try
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == link.UserId, ct);
            if (await PasswordLinks.UsableAsync(db, user, ct)) return (link, user!, db); // the caller disposes it
        }
        catch { await db.DisposeAsync(); throw; }
        await db.DisposeAsync();
        return null;
    }

    /// <summary>Whether a person's organization lets them try a password, and whether it is suspended (0.29.4).</summary>
    internal readonly record struct OrgStanding(bool CanTry, bool Suspended);

    /// <summary>
    /// A switched-on organization lets people sign in. A suspended one (its subscription ended) still has their password checked, so only
    /// the right password hears why it can't sign in; any other organization that is off answers like an unknown address.
    /// </summary>
    internal static async Task<OrgStanding> StandingAsync(CmmsDbContext db, AppUser? user, CancellationToken ct)
    {
        if (user is null) return new(false, false);
        var t = await db.Tenants.AsNoTracking().Where(x => x.Id == user.TenantId).Select(x => new { x.IsActive, x.State }).FirstOrDefaultAsync(ct);
        if (t is null) return new(false, false);
        var suspended = t.State >= SubscriptionState.Suspended;
        return new(t.IsActive || suspended, suspended);
    }

    internal static IResult SubscriptionEnded() =>
        Results.Problem(title: Translator.T(SubscriptionGate.EndedRefusal), statusCode: 403, extensions: new Dictionary<string, object?> { ["code"] = SubscriptionGate.EndedCode });

    /// <summary>The device a sign-in event came from, as the device list names it (no address is kept).</summary>
    internal static Dictionary<string, object?> Device(HttpContext http) =>
        new() { ["Device"] = new { to = Sessions.DeviceName(http.Request.Headers.UserAgent.ToString()) } };

    /// <summary>"Choose a new password first" (0.25.0): no sign-in; the sign-in page shows new-password fields.</summary>
    private static IResult RenewFirst(string code, string message) =>
        Results.Problem(title: Translator.T(message), statusCode: 403, extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>0.30.0: whether the person uses two-step, must, and should see the weekly reminder (administrators only, while the organization requires nobody).</summary>
    private static async Task<object> TwoStepStateAsync(CmmsDbContext db, PermissionService perms, AppUser user, Tenant tenant, HashSet<string> permissions, DateTimeOffset now, CancellationToken ct)
    {
        var enabled = user.TwoStepEnabledAt != null;
        var groups = tenant.Settings.Security.RequireTwoStepFor;
        var required = await TwoStepRules.RequiredAsync(db, perms, user, ct);
        var nudge = !user.IsServiceAccount && !user.IsSupportAccount && groups == TwoStepGroups.None && permissions.Contains(Permissions.SettingsManage)
            && (user.TwoStepNudgedAt is null || user.TwoStepNudgedAt < now.AddDays(-7));
        return new { enabled, required, nudge };
    }

    /// <summary>For the site switch: every site the person may see (ignoring the switch), and the site this request was narrowed to.</summary>
    private static async Task<object> AccessViewAsync(CmmsDbContext db, HttpContext http)
    {
        var access = Access.Of(http) ?? UserAccess.Everything;
        var ids = access.SiteIds;
        var sites = await db.Sites.AllSites().AsNoTracking().Where(s => ids == null || ids.Contains(s.Id)).OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Code, s.Name, s.IsActive }).ToListAsync();
        return new { limited = access.Limited, branches = access.Branches is not null, sites, siteId = (http.Items[Access.ScopeKey] as AccessScope)?.NarrowedTo };
    }
}
