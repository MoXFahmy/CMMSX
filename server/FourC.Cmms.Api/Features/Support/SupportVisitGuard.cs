using System.Security.Claims;
using FourC.Cmms.Api.Infrastructure;

namespace FourC.Cmms.Api.Features.Support;

/// <summary>
/// A tab that belongs to another sign-in is refused before anything runs (0.30.1, spec §10, ruling R22; the person too, 0.30.2). The browser
/// holds one client sign-in, so after Open another client (or an ordinary sign-in in another tab) an old tab's cookie belongs to someone else.
/// Once its <c>/auth/me</c> has answered, the client app sends <see cref="ExpectedHeader"/> on every request: the support visit it loaded, or
/// <see cref="NoVisit"/>; and <see cref="ExpectedUserHeader"/>: the person it loaded. When the visit isn't this request's visit
/// (<see cref="SupportVisits.Of"/>, set while the cookie was checked), or the person isn't the cookie's person, the request is answered 409
/// <see cref="ChangedCode"/> and goes no further: no endpoint runs, so nothing is saved, and the tab reloads. The person, not the session:
/// the same person signing in again in another tab changes nothing. The response header <see cref="SupportVisits.VisitHeader"/> names the
/// visit for diagnosis and tests only; the web doesn't read it.
/// </summary>
public static class SupportVisitGuard
{
    /// <summary>The request header the client app sends once <c>/auth/me</c> has answered: the visit it loaded, or <see cref="NoVisit"/>.</summary>
    public const string ExpectedHeader = "X-Expected-Visit";
    /// <summary>What <see cref="ExpectedHeader"/> says when the tab loaded without a support visit (an ordinary sign-in).</summary>
    public const string NoVisit = "none";
    /// <summary>The request header naming the person the tab loaded (the id <c>/auth/me</c> answered). Empty counts as absent.</summary>
    public const string ExpectedUserHeader = "X-Expected-User";
    public const string ChangedCode = "visit-changed";
    public const string Changed = "This tab belongs to another sign-in. It will reload.";

    /// <summary>
    /// Right after sign-in (before the networks, the subscription gate and permissions): refuses a signed-in client request under <c>/api</c>
    /// whose <see cref="ExpectedHeader"/> doesn't name its visit (a value that is neither <see cref="NoVisit"/> nor a visit id never does), or
    /// whose non-empty <see cref="ExpectedUserHeader"/> isn't the cookie's person id (compared as text, any case). No header, anyone not signed
    /// in and the console (<c>/api/operator</c>, which the client cookie also reaches) pass untouched.
    /// </summary>
    public static IApplicationBuilder UseSupportVisitGuard(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (Refuses(http))
        {
            http.Response.StatusCode = StatusCodes.Status409Conflict;
            await http.Response.WriteAsJsonAsync(new { title = Translator.T(Changed), status = 409, code = ChangedCode }, options: null, contentType: "application/problem+json");
            return;
        }
        await next();
    });

    private static bool Refuses(HttpContext http)
    {
        var path = http.Request.Path;
        if (!path.StartsWithSegments("/api") || path.StartsWithSegments("/api/operator") || http.User.Identity?.IsAuthenticated != true
            || !Guid.TryParse(http.User.FindFirstValue(ClaimNames.TenantId), out _))
            return false;
        if (http.Request.Headers.TryGetValue(ExpectedHeader, out var expected))
        {
            var visit = SupportVisits.Of(http)?.VisitId;
            var value = expected.ToString();
            var matches = value == NoVisit ? visit is null : Guid.TryParse(value, out var id) && visit == id;
            if (!matches) return true;
        }
        var person = http.Request.Headers[ExpectedUserHeader].ToString();
        return person.Length > 0 && !string.Equals(person, http.User.FindFirstValue(ClaimTypes.NameIdentifier), StringComparison.OrdinalIgnoreCase);
    }
}
