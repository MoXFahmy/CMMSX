using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// What anyone may check without signing in (0.30.0): <c>GET /api/trust/verify?code=</c> says whether a verification code printed on a signed access
/// review is real, and shows the little that confirms it: the organization, who signed it and when, how many people it covered and its
/// fingerprint. Nothing else is shown (not one name from the review). It works whether or not the organization's trust page is published, is limited
/// per visitor address (<see cref="AbuseLimits.Verify"/>), and a code is never logged. Task 18 adds the codes of finished deletions here.
/// </summary>
public static class TrustEndpoints
{
    public static void MapTrustEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/trust/verify", VerifyAsync).AllowAnonymous().RequireRateLimiting(AbuseLimits.Verify);

    private static async Task<IResult> VerifyAsync(string? code, HttpContext http, CmmsDbContext db, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (VerificationCodes.Normalise(code) is not { } normal) return Unknown();
        // No organization is signed in here: the lookup is by the code alone, across organizations, and returns only the fields below.
        var found = await (from r in db.AccessReviews.IgnoreQueryFilters().AsNoTracking()
                           where r.VerificationCode == normal && r.SignedOffAt != null && r.Fingerprint != null
                           join t in db.Tenants.IgnoreQueryFilters().AsNoTracking() on r.TenantId equals t.Id
                           select new { t.Name, r.SignedOffByName, r.SignedOffAt, r.PeopleCount, r.Fingerprint }).FirstOrDefaultAsync(ct);
        return found is null ? Unknown()
            : Results.Ok(new { kind = "access-review", organization = found.Name, signedOffBy = found.SignedOffByName, signedOffAt = found.SignedOffAt, people = found.PeopleCount, fingerprint = found.Fingerprint });
    }

    private static IResult Unknown() => Results.Problem(title: Translator.T("Not found."), statusCode: StatusCodes.Status404NotFound);
}
