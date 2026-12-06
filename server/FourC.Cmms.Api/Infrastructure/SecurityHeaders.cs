using System.Security.Cryptography;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// Browser security headers on every response (0.29.0), on every host. A header an endpoint already set stays: file downloads
/// keep their own stricter policy (no script, sandboxed) so an upload can never run as a page, and the API reference page
/// (/api/docs) sets <see cref="ContentSecurityPolicyWithScriptNonce"/> for its own inline start-up script. Strict-Transport-Security
/// is added only when the request arrived over HTTPS (behind CloudFront, after the forwarded-protocol header is read).
/// </summary>
public static class SecurityHeaders
{
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self'; media-src 'self' blob:; worker-src 'self'; frame-ancestors 'none'; object-src 'none'; base-uri 'self'; form-action 'self'";

    /// <summary>
    /// The global policy; when the server has a map style (<c>Maps:StyleUrl</c>, 0.42.0) the map hosts join <c>img-src</c> (tiles, sprites) and
    /// <c>connect-src</c> (style, tiles, glyphs); and when the imports bucket is set (<c>Import:Bucket</c>, 0.29.7) that bucket's address follows
    /// them in <c>connect-src</c>, so the console can send a backup straight to it in parts. On every page, not only <c>/operator</c>: the console
    /// is reached by client-side navigation in the same app, which keeps the first page's policy, and the bucket only accepts signed requests.
    /// With neither set the policy is the constant, exactly.
    /// </summary>
    public static string PolicyFor(IConfiguration config)
    {
        var policy = ContentSecurityPolicy;
        var maps = MapOptions.From(config);
        var hosts = maps.Available ? string.Join(' ', maps.HostList) : "";
        if (hosts.Length > 0) policy = policy.Replace("img-src 'self' data: blob:;", $"img-src 'self' data: blob: {hosts};");
        var connect = hosts;
        if (config["Import:Bucket"] is { Length: > 0 } bucket)
        {
            var host = config["Storage:Region"] is { Length: > 0 } region ? $"{bucket}.s3.{region}.amazonaws.com" : $"{bucket}.s3.amazonaws.com";
            connect = connect.Length > 0 ? $"{connect} https://{host}" : $"https://{host}";
        }
        return connect.Length > 0 ? policy.Replace("connect-src 'self';", $"connect-src 'self' {connect};") : policy;
    }

    /// <summary>
    /// The global policy plus one nonce in <c>script-src</c>, for a server-rendered page whose inline scripts carry that nonce
    /// (the API reference starts Scalar with an inline module script). A new nonce for every response; nothing else is widened.
    /// </summary>
    public static string ContentSecurityPolicyWithScriptNonce(string nonce) =>
        ContentSecurityPolicy.Replace("script-src 'self';", $"script-src 'self' 'nonce-{nonce}';");

    /// <summary>32 random bytes, URL-safe base64 without padding (valid in a CSP nonce and in an HTML attribute as it is).</summary>
    public static string NewNonce() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static WebApplication UseSecurityHeaders(this WebApplication app)
    {
        var policy = PolicyFor(app.Configuration);
        app.Use((http, next) =>
        {
            http.Response.OnStarting(() =>
            {
                var h = http.Response.Headers;
                Set(h, "Content-Security-Policy", policy);
                Set(h, "X-Content-Type-Options", "nosniff");
                Set(h, "X-Frame-Options", "DENY");
                Set(h, "Referrer-Policy", "strict-origin-when-cross-origin");
                Set(h, "Cross-Origin-Opener-Policy", "same-origin");
                Set(h, "Permissions-Policy", "camera=(self), microphone=(self), geolocation=(self)");
                if (http.Request.IsHttps) Set(h, "Strict-Transport-Security", "max-age=31536000");
                return Task.CompletedTask;
            });
            return next();
        });
        return app;
    }

    private static void Set(IHeaderDictionary headers, string name, string value)
    {
        if (!headers.ContainsKey(name)) headers[name] = value;
    }
}
