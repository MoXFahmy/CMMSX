using System.Security.Claims;
using System.Security.Cryptography;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Who is signed in to the console: the operator's id, name and role, read from the database.</summary>
public sealed record ConsoleOperator(Guid Id, string FullName, OperatorRole Role);

/// <summary>
/// How CWorks' operators sign in to the client console (0.29.4). Operators are not users of any organization: they have their own cookie
/// scheme (<see cref="Scheme"/>, cookie <c>cmx.op</c> on <c>/api/operator</c> only), their own principal (<c>op_id</c>, <c>op_sid</c>,
/// <c>op_role</c>, never an organization's claims, so the read-only gate and client authorization never see an operator), and their own policies
/// (<see cref="Policy"/>, <see cref="OwnerPolicy"/>), which accept that scheme alone. A password opens only the pending step
/// (<see cref="PendingScheme"/>, 5 minutes); the authenticator code (or a recovery code) starts an <see cref="OperatorSession"/>, which every
/// request checks: 8 hours at most, 30 idle minutes, ended at once when revoked or when the operator is deactivated.
/// </summary>
public static class OperatorAuth
{
    public const string Scheme = "Operator";
    public const string PendingScheme = "OperatorPending";
    public const string Policy = "Operator";
    public const string OwnerPolicy = "OperatorOwner";

    public const string IdClaim = "op_id";
    public const string SessionClaim = "op_sid";
    public const string RoleClaim = "op_role";
    /// <summary>The pending step's only claim: the operator whose password was right.</summary>
    public const string PendingClaim = "op_pending";
    /// <summary>When the pending ticket was issued (UTC ticks), so a ticket from before the operator's last sign-in is refused.</summary>
    public const string PendingIssuedClaim = "op_pending_at";

    /// <summary>The data-protection purpose of the authenticator secret.</summary>
    public const string TotpPurpose = "Operator.Totp";

    public static readonly TimeSpan SessionLife = TimeSpan.FromHours(8);
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);
    /// <summary>A session's last use is written at most this often.</summary>
    public static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan PendingLife = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan SetupLinkLife = TimeSpan.FromHours(24);
    /// <summary>Wrong passwords or codes in a row before the operator is locked out, and for how long.</summary>
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockFor = TimeSpan.FromMinutes(15);
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 128;

    public const string SetupEventKey = "operator.setup";

    // ---------------- Set-up of the schemes ----------------

    /// <summary>The two cookie schemes and the network allow-list (parsed here, so a bad <c>Operator:AllowedNetworks</c> stops the start).</summary>
    public static IServiceCollection AddOperatorAuth(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(NetworkAllowList.FromConfig(config));
        services.AddAuthentication()
            .AddCookie(Scheme, o =>
            {
                Cookie(o, "cmx.op", "/api/operator", SessionLife);
                o.Events.OnValidatePrincipal = ValidateAsync;
            })
            .AddCookie(PendingScheme, o => Cookie(o, "cmx.op.pending", "/api/operator/auth", PendingLife));
        return services;
    }

    private static void Cookie(CookieAuthenticationOptions o, string name, string path, TimeSpan life)
    {
        o.Cookie.Name = name;
        o.Cookie.Path = path;
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // as the app's own cookie: Secure behind HTTPS
        o.ExpireTimeSpan = life;
        o.SlidingExpiration = false;
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    }

    /// <summary><see cref="Policy"/>: a console session; <see cref="OwnerPolicy"/>: an Owner's. Both read the operator scheme only.</summary>
    public static void AddPolicies(AuthorizationOptions o)
    {
        o.AddPolicy(Policy, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser().RequireClaim(IdClaim).RequireClaim(SessionClaim));
        o.AddPolicy(OwnerPolicy, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser().RequireClaim(IdClaim).RequireClaim(SessionClaim)
            .RequireClaim(RoleClaim, nameof(OperatorRole.Owner)));
    }

    // ---------------- The console's routes ----------------

    public const string NotFromConsole = "This change didn't come from the CMX console's own page, so it wasn't made.";

    /// <summary>
    /// The one group every console endpoint hangs off: <c>/api/operator</c>. It fails closed: every endpoint in it needs a console session
    /// (<see cref="Policy"/>) unless it says <c>AllowAnonymous</c> itself, and every change in it must come from the console's own page
    /// (<see cref="SameSiteChange"/>). Kept out of the API description: the console isn't part of the API clients use. Created once, in
    /// Program.cs; each set of console endpoints maps onto the group it returns.
    /// </summary>
    public static RouteGroupBuilder MapConsole(this RouteGroupBuilder api)
    {
        var console = api.MapGroup("/operator").RequireAuthorization(Policy).WithTags("Console").ExcludeFromDescription();
        console.AddEndpointFilter(async (context, next) =>
            SameSiteChange(context.HttpContext.Request, context.HttpContext.RequestServices.GetRequiredService<IConfiguration>())
                ? await next(context)
                : Problem(NotFromConsole, StatusCodes.Status403Forbidden));
        return console;
    }

    /// <summary>
    /// Whether a request may change something: reading always may; a change (POST, PUT, PATCH, DELETE) only when the browser says it comes from
    /// this same origin (<c>Sec-Fetch-Site: same-origin</c>, or no such header, as from older browsers and scripts) and any <c>Origin</c> it
    /// carries is this site's: the request's own scheme and host, or <c>App:PublicUrl</c>'s. The cookies are SameSite=Strict already; this
    /// also covers changes with no body, which need no special content type to be sent from another page.
    /// </summary>
    public static bool SameSiteChange(HttpRequest request, IConfiguration config)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method) || HttpMethods.IsTrace(request.Method)) return true;
        var fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite.Length > 0 && !fetchSite.Equals("same-origin", StringComparison.OrdinalIgnoreCase)) return false;
        var origin = request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;
        if (!System.Uri.TryCreate(origin, UriKind.Absolute, out var from)) return false; // "null" (a sandboxed or privacy-hiding page) included
        if (SameOrigin(from, request.Scheme, request.Host.Host, request.Host.Port ?? (request.IsHttps ? 443 : 80))) return true;
        return config["App:PublicUrl"] is { Length: > 0 } url && System.Uri.TryCreate(url, UriKind.Absolute, out var publicSite)
               && SameOrigin(from, publicSite.Scheme, publicSite.Host, publicSite.Port);
    }

    private static bool SameOrigin(System.Uri origin, string scheme, string host, int port) =>
        origin.Scheme.Equals(scheme, StringComparison.OrdinalIgnoreCase) && origin.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && origin.Port == port;

    // ---------------- Principals and sessions ----------------

    public static ClaimsPrincipal Principal(Guid operatorId, Guid sessionId, OperatorRole role) =>
        new(new ClaimsIdentity([new Claim(IdClaim, operatorId.ToString()), new Claim(SessionClaim, sessionId.ToString()), new Claim(RoleClaim, role.ToString())], Scheme));

    /// <summary>The pending step's ticket: the operator, and exactly when the password was right (the ticket's own issue time is kept only to the second).</summary>
    public static ClaimsPrincipal PendingPrincipal(Guid operatorId, DateTimeOffset issued) => new(new ClaimsIdentity(
        [new Claim(PendingClaim, operatorId.ToString()), new Claim(PendingIssuedClaim, issued.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture))], PendingScheme));

    /// <summary>When a pending ticket was issued, to the tick; null when it doesn't say.</summary>
    public static DateTimeOffset? PendingIssued(ClaimsPrincipal pending) =>
        long.TryParse(pending.FindFirstValue(PendingIssuedClaim), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks)
            ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    /// <summary>The signed-in operator's id (the console's endpoints run only behind <see cref="Policy"/>).</summary>
    public static Guid Id(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(IdClaim), out var id) ? id : throw new InvalidOperationException("No operator is signed in.");

    /// <summary>The signed-in operator as the database has them now (for the operator log).</summary>
    public static Task<ConsoleOperator> CurrentAsync(CmmsDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        var id = Id(user);
        return db.Operators.AsNoTracking().Where(o => o.Id == id).Select(o => new ConsoleOperator(o.Id, o.FullName, o.Role)).FirstAsync(ct);
    }

    /// <summary>Whether a session may still be used at <paramref name="now"/>: not signed out, inside its 8 hours, used in the last 30 minutes.</summary>
    public static bool Usable(DateTimeOffset? revokedAt, DateTimeOffset expiresAt, DateTimeOffset lastSeenAt, DateTimeOffset now) =>
        revokedAt is null && now < expiresAt && now - lastSeenAt <= IdleLimit;

    /// <summary>
    /// Runs on every request carrying the console cookie. The session and its operator are read each time (no cache), so signing out,
    /// deactivating or an idle half hour ends access at once; the role is read too, so an owner's change applies to the next request.
    /// The last use is written at most once a minute.
    /// </summary>
    public static async Task ValidateAsync(CookieValidatePrincipalContext ctx)
    {
        var http = ctx.HttpContext;
        if (!Guid.TryParse(ctx.Principal?.FindFirstValue(IdClaim), out var operatorId) || !Guid.TryParse(ctx.Principal?.FindFirstValue(SessionClaim), out var sessionId))
        {
            await RejectAsync(ctx);
            return;
        }
        var now = DateTimeOffset.UtcNow;
        await using var db = PlatformDb(http.RequestServices);
        var state = await (from s in db.OperatorSessions.AsNoTracking()
                           join o in db.Operators.AsNoTracking() on s.OperatorId equals o.Id
                           where s.Id == sessionId && s.OperatorId == operatorId
                           select new { s.RevokedAt, s.ExpiresAt, s.LastSeenAt, o.IsActive, o.Role }).FirstOrDefaultAsync(http.RequestAborted);
        if (state is null || !state.IsActive || !Usable(state.RevokedAt, state.ExpiresAt, state.LastSeenAt, now))
        {
            await RejectAsync(ctx);
            return;
        }
        if (now - state.LastSeenAt >= TouchEvery)
            await db.OperatorSessions.Where(s => s.Id == sessionId).ExecuteUpdateAsync(x => x.SetProperty(s => s.LastSeenAt, now), http.RequestAborted);
        if (ctx.Principal!.FindFirstValue(RoleClaim) != state.Role.ToString())
        {
            ctx.ReplacePrincipal(Principal(operatorId, sessionId, state.Role));
            ctx.ShouldRenew = true;
        }
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext ctx)
    {
        ctx.RejectPrincipal();
        await ctx.HttpContext.SignOutAsync(Scheme);
    }

    /// <summary>
    /// A database context bound to no organization, for the console's own records. The console never uses the request's context: that one
    /// takes its organization from whatever client cookie the browser also sends.
    /// </summary>
    public static CmmsDbContext PlatformDb(IServiceProvider services) =>
        new(services.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null, source: "Console"));

    /// <summary>Takes the operator's row for this transaction (other sign-ins and code checks for the same operator wait), then reads it fresh.</summary>
    public static async Task<Operator?> LockAsync(CmmsDbContext db, Guid operatorId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM Operators WITH (UPDLOCK, ROWLOCK) WHERE Id = {operatorId}", ct);
        db.ChangeTracker.Clear();
        return await db.Operators.FirstOrDefaultAsync(o => o.Id == operatorId, ct);
    }

    /// <summary>One more wrong password or code. The fifth in a row locks the operator out for 15 minutes (and starts the count again); true when this one locked.</summary>
    public static bool CountFailure(Operator op, DateTimeOffset now)
    {
        op.FailedAttempts++;
        if (op.FailedAttempts < MaxFailures) return false;
        op.FailedAttempts = 0;
        op.LockedUntil = now + LockFor;
        return true;
    }

    // ---------------- Secrets ----------------

    private static readonly PasswordHasher<Operator> Hasher = new();

    /// <summary>A hash no password matches: checked for unknown or locked operators, so their answer takes as long as anyone's.</summary>
    private static readonly Lazy<string> NobodysHash = new(() => Hasher.HashPassword(null!, RandomNumberGenerator.GetHexString(32)));

    public static string HashPassword(Operator op, string password) => Hasher.HashPassword(op, password);

    public static PasswordVerificationResult VerifyPassword(Operator op, string password) =>
        op.PasswordHash is null ? PasswordVerificationResult.Failed : Hasher.VerifyHashedPassword(op, op.PasswordHash, password);

    /// <summary>Spends the time of one password check on nothing.</summary>
    public static void SpendPasswordTime(string password) => Hasher.VerifyHashedPassword(null!, NobodysHash.Value, password);

    /// <summary>What is wrong with a new operator password, or null.</summary>
    public static string? PasswordProblem(string? password) =>
        string.IsNullOrEmpty(password) || password.Length < MinPasswordLength ? $"Use at least {MinPasswordLength} characters."
        : password.Length > MaxPasswordLength ? $"Use at most {MaxPasswordLength} characters."
        : null;

    public static string ProtectSecret(IDataProtectionProvider protection, byte[] secret) =>
        Convert.ToBase64String(protection.CreateProtector(TotpPurpose).Protect(secret));

    public static byte[] UnprotectSecret(IDataProtectionProvider protection, string protectedSecret) =>
        protection.CreateProtector(TotpPurpose).Unprotect(Convert.FromBase64String(protectedSecret));

    /// <summary>
    /// Opens <paramref name="op"/>'s authenticator secret. When the key ring has moved on (a new default key, as when 0.30.0 starts encrypting
    /// the ring) the same secret is protected again with the current key on the tracked operator, to be kept by the caller's next save; the
    /// secret itself never changes.
    /// </summary>
    public static byte[] UnprotectSecret(IDataProtectionProvider protection, Operator op)
    {
        var protector = protection.CreateProtector(TotpPurpose);
        var stored = Convert.FromBase64String(op.ProtectedTotpSecret!);
        if (protector is not IPersistedDataProtector persisted) return protector.Unprotect(stored);
        var secret = persisted.DangerousUnprotect(stored, ignoreRevocationErrors: false, out var requiresMigration, out _);
        if (requiresMigration) op.ProtectedTotpSecret = ProtectSecret(protection, secret);
        return secret;
    }

    // ---------------- Setup links ----------------

    /// <summary>
    /// Gives <paramref name="op"/> a new 24-hour setup link (any earlier one stops working) and queues the platform e-mail with it, on
    /// <paramref name="db"/>: the caller saves both together. Only the link's hash is kept.
    /// </summary>
    public static async Task SendSetupLinkAsync(CmmsDbContext db, Operator op, DateTimeOffset now, IServiceProvider services, CancellationToken ct)
    {
        var token = SignUpConfirmation.NewToken();
        op.SetupTokenHash = SignUpConfirmation.Hash(token);
        op.SetupTokenExpires = now + SetupLinkLife;
        var path = $"/operator/setup?token={LinkMail.TokenSlot}";
        var link = services.GetRequiredService<IConfiguration>()["App:PublicUrl"] is { Length: > 0 } url ? url.TrimEnd('/') + path : path;
        EmailContent content;
        using (Translator.Use(Languages.English)) content = EmailTemplates.OperatorSetup(op.FullName, link); // the console is English only
        await services.GetRequiredService<EmailOutbox>().QueuePlatformAsync(db, SetupEventKey, op.Email, op.FullName, content, ct, linkToken: token);
    }

    // ---------------- Answers ----------------

    /// <summary>The console's refusals. The console is English only (spec), so its messages go out as written, never through the translator.</summary>
    public static IResult Problem(string text, int status = StatusCodes.Status400BadRequest) => Results.Problem(title: text, statusCode: status);
}
