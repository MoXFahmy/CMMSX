using System.Security.Claims;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Refuses changes from an organization whose subscription has ended and is in its read-only days (0.29.4), that is being set up from 4CSQL (0.29.7), or that is
/// in shadow sync (0.45.0: its data is copied from 4CSQL every night, so only the people side may change): people can still view,
/// export, print labels, sign out and manage their own sign-ins, but nothing else is saved. A suspended organization's sessions end and
/// nobody signs in, but a request that still arrives with a sign-in (or an API key) is refused all the same (403, signing out excepted); a request without an organization (anonymous, the operator console) is not gated. Nor is anything
/// under <c>/api/operator</c>: the console is nobody's organization, even when the browser also sends a client's cookie (CWorks staff
/// looking at a client in the same browser), and it signs its operators in with a scheme of its own.
/// </summary>
public static class SubscriptionGate
{
    public const string ReadOnlyRefusal = "Your CMX subscription has ended, so nothing can be changed. You can still view and export your data.";
    public const string ReadOnlyCode = "subscription-read-only";
    public const string EndedRefusal = "This organization's CMX subscription has ended. Contact CWorks.";
    public const string EndedCode = "subscription-ended";
    /// <summary>What a person is told while CWorks moves their data from 4CSQL (0.29.7); the organization can look but not change anything until Go live.</summary>
    public const string SetupRefusal = "CWorks is moving your data from 4CSQL, so nothing can be changed yet.";
    public const string SetupCode = "organization-setup";
    /// <summary>What a person is told while their data is copied from 4CSQL every night (0.45.0, D19): look, but change nothing except the people side.</summary>
    public const string ShadowRefusal = "Changes open in CMX on switch day. Keep working in 4CSQL for now.";
    /// <summary>The same refusal in a CWorks support visit: support is told where work data is added.</summary>
    public const string ShadowSupportRefusal = "This client's data comes from 4CSQL until switch day, so work data can't be changed here. Add it in 4CSQL.";
    public const string ShadowCode = "organization-shadow";

    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    /// <summary>What the gate needs to know about an organization.</summary>
    private sealed record Standing(SubscriptionState State, DateOnly? EndsOn, bool InSetup, bool InShadow);

    private static string Key(Guid tenantId) => $"subscription:{tenantId}";

    /// <summary>Forgets what is cached about an organization's state, so a change takes effect at once.</summary>
    public static void Invalidate(IMemoryCache cache, Guid tenantId) => cache.Remove(Key(tenantId));

    /// <summary>Paths a read-only organization may still change: sign-in and password, its exports and its monthly-copy switch, label printing (it renders, it saves nothing), and phones and sign-ins (an administrator's force-out included).</summary>
    public static bool Allowed(PathString path)
    {
        if (path.StartsWithSegments("/api/auth") || path.StartsWithSegments("/api/organization-exports") || path.StartsWithSegments("/api/labels")
            || path.StartsWithSegments("/api/devices")) return true;
        // The monthly copy's switch (R64): an organization that can still export can still choose whether a copy is made each month. This one path only.
        if (path.Value is { } exact && exact.TrimEnd('/').Equals("/api/settings/data/monthly-export", StringComparison.OrdinalIgnoreCase)) return true;
        var parts = (path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || !parts[0].Equals("api", StringComparison.OrdinalIgnoreCase) || !parts[1].Equals("users", StringComparison.OrdinalIgnoreCase)) return false;
        // A person's devices, and an administrator's force-out (0.30.0: /api/users/{id}/sign-out-everywhere, that path only).
        return parts[3].Equals("devices", StringComparison.OrdinalIgnoreCase)
               || (parts.Length == 4 && parts[3].Equals("sign-out-everywhere", StringComparison.OrdinalIgnoreCase));
    }


    private static readonly System.Text.RegularExpressions.Regex EmployeeLogin =
        new(@"^/api/employees/[^/]+/login$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// What a shadow organization may change besides what <see cref="Allowed"/> lets through (D19): the people side. Users and everything under them (roles, invitations,
    /// sign-outs, passwords), roles and everything under them, and linking one login to one employee (<c>/api/employees/{id}/login</c>, that path only: the full
    /// employee edit stays closed). Whole path segments, in any letter case.
    /// </summary>
    public static bool ShadowAllowed(PathString path) =>
        path.StartsWithSegments("/api/users") || path.StartsWithSegments("/api/roles") || EmployeeLogin.IsMatch(path.Value ?? "");

    private static bool Changes(string method) => !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method);

    /// <summary>
    /// After sign-in and the key rules, before permissions: a read-only organization's change is refused with 423, and a suspended one's
    /// (or one due for deletion) with 403 and the code <see cref="EndedCode"/>.
    /// </summary>
    public static IApplicationBuilder UseSubscriptionGate(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (Changes(http.Request.Method) && !http.Request.Path.StartsWithSegments("/api/operator")
            && http.User.Identity?.IsAuthenticated == true
            && Guid.TryParse(http.User.FindFirstValue(ClaimNames.TenantId), out var tenantId)
            && await StandingAsync(http, tenantId) is { } standing)
        {
            if (standing.State == SubscriptionState.ReadOnly && !Allowed(http.Request.Path))
            {
                http.Response.StatusCode = StatusCodes.Status423Locked;
                http.Response.Headers["X-Subscription"] = "read-only";
                await http.Response.WriteAsJsonAsync(new { title = Translator.T(ReadOnlyRefusal), status = 423, code = ReadOnlyCode }, options: null, contentType: "application/problem+json");
                return;
            }
            if (standing.State >= SubscriptionState.Suspended && !http.Request.Path.StartsWithSegments("/api/auth"))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new { title = Translator.T(EndedRefusal), status = 403, code = EndedCode }, options: null, contentType: "application/problem+json");
                return;
            }
            // In shadow sync (0.45.0, D19): the same paths as read-only plus the people side. Read-only and suspended, checked first, win; this comes before the setup
            // branch, so a shadow organization never answers "setup" (older phones pause and replay a change only for "setup"). A support visit is told where work data goes.
            if (standing.InShadow && !Allowed(http.Request.Path) && !ShadowAllowed(http.Request.Path))
            {
                http.Response.StatusCode = StatusCodes.Status423Locked;
                http.Response.Headers["X-Subscription"] = "shadow";
                await http.Response.WriteAsJsonAsync(new { title = Translator.T(SupportVisits.Of(http) is not null ? ShadowSupportRefusal : ShadowRefusal), status = 423, code = ShadowCode }, options: null, contentType: "application/problem+json");
                return;
            }
            // CWorks support (0.30.1): the setup stage doesn't stop it, but a running 4CSQL import does (it can look, not change).
            if (SupportVisits.Of(http) is not null)
            {
                if (!Allowed(http.Request.Path) && await SupportVisits.ImportRunningAsync(http.RequestServices.GetRequiredService<CmmsDbContext>(), tenantId, http.RequestAborted))
                {
                    http.Response.StatusCode = StatusCodes.Status423Locked;
                    await http.Response.WriteAsJsonAsync(new { title = Translator.T(SupportVisits.ImportRunning), status = 423, code = SupportVisits.ImportRunningCode }, options: null, contentType: "application/problem+json");
                    return;
                }
            }
            // Being set up from 4CSQL (0.29.7): the same paths as read-only. Read-only and suspended, checked first, win.
            else if (standing.InSetup && !standing.InShadow && !Allowed(http.Request.Path))
            {
                http.Response.StatusCode = StatusCodes.Status423Locked;
                http.Response.Headers["X-Subscription"] = "setup";
                await http.Response.WriteAsJsonAsync(new { title = Translator.T(SetupRefusal), status = 423, code = SetupCode }, options: null, contentType: "application/problem+json");
                return;
            }
        }
        await next();
    });

    /// <summary>When the newest import or sync that finished well ended: the last copy of an organization's data from 4CSQL; null when there is none. Read in the organization's own context.</summary>
    public static Task<DateTimeOffset?> LastCopyAtAsync(CmmsDbContext db, CancellationToken ct) =>
        db.LegacyImportJobs.AsNoTracking().Where(j => (j.Kind == LegacyJobKind.Import || j.Kind == LegacyJobKind.Sync) && j.Status == LegacyJobStatus.Done)
            .MaxAsync(j => j.FinishedAt, ct);

    /// <summary>The organization's state, Ends on, setup and shadow stage, kept for 30 seconds (a state change forgets it at once).</summary>
    private static async Task<Standing?> StandingAsync(HttpContext http, Guid tenantId)
    {
        var cache = http.RequestServices.GetRequiredService<IMemoryCache>();
        if (cache.TryGetValue(Key(tenantId), out Standing? known)) return known;
        var db = http.RequestServices.GetRequiredService<CmmsDbContext>();
        var found = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => new Standing(t.State, t.EndsOn, t.SetupSince != null, t.ShadowSince != null)).FirstOrDefaultAsync(http.RequestAborted);
        if (found is not null) cache.Set(Key(tenantId), found, CacheFor);
        return found;
    }
}
