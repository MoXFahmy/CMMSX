namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// The country a visitor is in (0.30.0), from the header the operator names in <c>Abuse:ViewerCountryHeader</c> (behind CloudFront,
/// <c>CloudFront-Viewer-Country</c>, "EG"). Only the two letters are ever kept, never an address. With no header named, or one that isn't two
/// letters, the country is unknown (null). "XX" and "ZZ" are what edges write for "no idea", so they count as unknown too. Unlike
/// <see cref="VisitorAddress"/>, a missing header never falls back to the connection: a proxy's own address says nothing about the visitor.
/// </summary>
public static class VisitorCountry
{
    public static string? Of(HttpContext http, IConfiguration config)
    {
        var name = config["Abuse:ViewerCountryHeader"];
        if (string.IsNullOrWhiteSpace(name) || !http.Request.Headers.TryGetValue(name, out var values)) return null;
        var code = values.ToString().Trim();
        if (code.Length != 2 || !code.All(char.IsAsciiLetter)) return null;
        code = code.ToUpperInvariant();
        return code is "XX" or "ZZ" ? null : code;
    }
}
