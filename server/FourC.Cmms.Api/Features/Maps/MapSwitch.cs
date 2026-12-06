using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Tenancy;

namespace FourC.Cmms.Api.Features.Maps;

/// <summary>
/// The one test for "maps are on" (0.42.0): the server has a style (<c>Maps:StyleUrl</c>) and the organization has switched maps on in
/// Settings. Every map answer, form section and menu item follows it. Positions, lines and chainage are still accepted by the API either way.
/// </summary>
public static class MapSwitch
{
    public const string Off = "Maps are off.";
    public const string NotSetUp = "Maps aren't set up on this server.";

    public static bool IsOn(MapOptions o, TenantSettings s) => o.Available && s.Maps.On;

    /// <summary>The same test for the signed-in organization; the settings are read only when the server has a style.</summary>
    public static async Task<bool> IsOnAsync(CmmsDbContext db, MapOptions o, CancellationToken ct) =>
        o.Available && IsOn(o, await SlaQueries.SettingsAsync(db, ct));

    public static IResult OffResult() => Results.Problem(title: Translator.T(Off), statusCode: StatusCodes.Status404NotFound);

    /// <summary>The answers worth compressing: <c>/api/map/*</c> and <c>/api/tech/map</c>, as whole path segments. Nothing else is.</summary>
    public static bool Compressed(HttpContext c) =>
        c.Request.Path.StartsWithSegments("/api/map", StringComparison.OrdinalIgnoreCase)
        || c.Request.Path.StartsWithSegments("/api/tech/map", StringComparison.OrdinalIgnoreCase);
}
