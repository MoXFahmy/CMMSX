using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// What anyone may check without signing in (0.30.0): <c>GET /api/trust/verify?code=</c> says whether a verification code printed on a signed access
/// review is real, and shows the little that confirms it: the organization, who signed it and when, how many people it covered and its
/// fingerprint. Nothing else is shown (not one name from the review). It works whether or not the organization's trust page is published, is limited
/// per visitor address (<see cref="AbuseLimits.Verify"/>), and a code is never logged. The answer carries the client's time zone, so the page shows the same days as the printed certificate. It also confirms the certificate of a finished client deletion (a record that has no organization row any more).
/// </summary>
public static class TrustEndpoints
{
    public static void MapTrustEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/trust/verify", VerifyAsync).AllowAnonymous().RequireRateLimiting(AbuseLimits.Verify);
        api.MapGet("/trust/info", Info).AllowAnonymous();
    }

    /// <summary>
    /// <c>/.well-known/security.txt</c> (RFC 9116), outside <c>/api</c>. It answers only while a security contact is set (<c>Trust:SecurityContact</c>, which the owner
    /// supplies); without one it is not there (404, D10). Anonymous, so the sign-in, subscription and network gates (which look at signed-in people) pass it.
    /// </summary>
    public static void MapSecurityTxt(this IEndpointRouteBuilder app) =>
        app.MapGet("/.well-known/security.txt", SecurityTxt).AllowAnonymous();

    /// <summary>What the web needs to draw the trust page: whether it is published (<c>Trust:Published</c>, off until the owner approves the text, D9) and the contact, if any.</summary>
    private static IResult Info(HttpContext http, IConfiguration config)
    {
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new { published = config.GetValue<bool>("Trust:Published"), securityContact = Contact(config) });
    }

    private static IResult SecurityTxt(HttpContext http, IConfiguration config)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Contact(config) is not { } contact) return Results.NotFound();
        var origin = config["App:PublicUrl"] is { Length: > 0 } url ? url.TrimEnd('/') : $"{http.Request.Scheme}://{http.Request.Host}";
        var uri = contact.Contains("://", StringComparison.Ordinal) || contact.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || contact.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)
            ? contact : $"mailto:{contact}";
        var expires = DateTimeOffset.UtcNow.AddDays(365).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var text = $"Contact: {uri}\nExpires: {expires}\nPreferred-Languages: en, ar\nCanonical: {origin}/.well-known/security.txt\nPolicy: {origin}/trust\n";
        return Results.Text(text, "text/plain", System.Text.Encoding.UTF8);
    }

    /// <summary>The configured contact, or null when none is set (or it holds a line break, which would let a setting add lines to the file).</summary>
    private static string? Contact(IConfiguration config) =>
        config["Trust:SecurityContact"]?.Trim() is { Length: > 0 } c && !c.Any(char.IsControl) ? c : null;

    private static async Task<IResult> VerifyAsync(string? code, HttpContext http, CmmsDbContext db, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (VerificationCodes.Normalise(code) is not { } normal) return Unknown();
        // No organization is signed in here: the lookup is by the code alone, across organizations, and returns only the fields below.
        var found = await (from r in db.AccessReviews.IgnoreQueryFilters().AsNoTracking()
                           where r.VerificationCode == normal && r.SignedOffAt != null && r.Fingerprint != null
                           join t in db.Tenants.IgnoreQueryFilters().AsNoTracking() on r.TenantId equals t.Id
                           select new { t.Name, r.SignedOffByName, r.SignedOffAt, r.PeopleCount, r.Fingerprint, t.Settings }).FirstOrDefaultAsync(ct);
        if (found is not null)
            return Results.Ok(new { kind = "access-review", organization = found.Name, signedOffBy = found.SignedOffByName, signedOffAt = found.SignedOffAt, people = found.PeopleCount, fingerprint = found.Fingerprint, timeZone = found.Settings.TimeZone });
        // A finished deletion's certificate. The organization's row is gone, so nothing is joined: the record kept its own name and dates. One still being
        // deleted never verifies. The deletion record has no tenant, so there is no filter to pass.
        var deletion = await db.ClientDeletions.AsNoTracking().Where(d => d.CertificateCode == normal && d.CompletedAt != null)
            .Select(d => new { d.ClientName, d.CompletedAt, d.IrelandPurgedAt, d.DatabaseCopiesGoneBy, d.FilesNotDeleted, d.TimeZone }).FirstOrDefaultAsync(ct);
        return deletion is null ? Unknown()
            : Results.Ok(new { kind = "deletion", clientName = deletion.ClientName, deletedAt = deletion.CompletedAt, final = DeletionCertificates.IsFinal(deletion.IrelandPurgedAt, deletion.FilesNotDeleted), irelandPurgedAt = deletion.IrelandPurgedAt, databaseCopiesGoneBy = deletion.DatabaseCopiesGoneBy, timeZone = deletion.TimeZone ?? "UTC" });
    }

    private static IResult Unknown() => Results.Problem(title: Translator.T("Not found."), statusCode: StatusCodes.Status404NotFound);
}
