using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// What anyone may check without signing in (0.30.0): <c>GET /api/trust/verify?code=</c> says whether a verification code printed on a signed access
/// review is real, and shows the little that confirms it: the organization, who signed it and when, how many people it covered and its
/// fingerprint. Nothing else is shown (not one name from the review). It works whether or not the organization's trust page is published, is limited
/// per visitor address (<see cref="AbuseLimits.Verify"/>), and a code is never logged. It also confirms the certificate of a finished client deletion (a record that has no organization row any more).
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
        if (found is not null)
            return Results.Ok(new { kind = "access-review", organization = found.Name, signedOffBy = found.SignedOffByName, signedOffAt = found.SignedOffAt, people = found.PeopleCount, fingerprint = found.Fingerprint });
        // A finished deletion's certificate. The organization's row is gone, so nothing is joined: the record kept its own name and dates. One still being
        // deleted never verifies. The deletion record has no tenant, so there is no filter to pass.
        var deletion = await db.ClientDeletions.AsNoTracking().Where(d => d.CertificateCode == normal && d.CompletedAt != null)
            .Select(d => new { d.ClientName, d.CompletedAt, d.IrelandPurgedAt, d.DatabaseCopiesGoneBy, d.FilesNotDeleted }).FirstOrDefaultAsync(ct);
        return deletion is null ? Unknown()
            : Results.Ok(new { kind = "deletion", clientName = deletion.ClientName, deletedAt = deletion.CompletedAt, final = DeletionCertificates.IsFinal(deletion.IrelandPurgedAt, deletion.FilesNotDeleted), irelandPurgedAt = deletion.IrelandPurgedAt, databaseCopiesGoneBy = deletion.DatabaseCopiesGoneBy });
    }

    private static IResult Unknown() => Results.Problem(title: Translator.T("Not found."), statusCode: StatusCodes.Status404NotFound);
}
