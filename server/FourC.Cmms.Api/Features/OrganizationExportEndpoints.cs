using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Settings › Your data (0.29.4): an organization's administrators start a full export (<see cref="OrganizationExports"/>), follow it and
/// download it for 7 days. People who may manage settings only, and who see every site (an export holds them all); never with an API key
/// (<see cref="ApiKeyRules"/>). It works while the organization is read-only (the subscription gate lets <c>/api/organization-exports</c> through).
/// </summary>
public static class OrganizationExportEndpoints
{
    public sealed record MonthlyInput(bool On);

    public const string OnlyEverySite = "Only people who see every site can export the organization's data.";

    public static void MapOrganizationExportEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/organization-exports").WithTags("Organization exports").RequirePermission(Permissions.SettingsManage);

        g.MapPost("", async (HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            if (Limited(http)) return Refused();
            var asked = await OrganizationExports.RequestAsync(db, ctx.UserName ?? "", ct);
            if (asked.WaitUntil is not null)
                return Results.Problem(title: asked.Words(await OrganizationTime.ZoneOfAsync(db, ct)), statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["code"] = OrganizationExports.CooldownCode });
            // No export only when the organization was deleted while this request waited for it.
            return asked.Export is { } e
                ? Results.Ok(OrganizationExports.Shape(e))
                : Results.Problem(title: Translator.T("Not found."), statusCode: StatusCodes.Status404NotFound);
        });

        g.MapGet("", async (CmmsDbContext db, CancellationToken ct) =>
            (await db.OrganizationExports.AsNoTracking().OrderByDescending(e => e.RequestedAt).Take(20).ToListAsync(ct)).Select(OrganizationExports.Shape));

        g.MapGet("/{id:guid}/download", async (Guid id, HttpContext http, CmmsDbContext db, IFileStorage storage, CancellationToken ct) =>
        {
            if (Limited(http)) return Refused();
            var download = await OrganizationExports.OpenAsync(db, storage, id, DateTimeOffset.UtcNow, ct);
            if (download.Content is not { } content) return Results.Problem(title: Translator.T(download.Refusal), statusCode: download.Status);
            http.Response.Headers.CacheControl = "no-store"; // a full copy of the data: never kept by a browser or proxy
            return Results.File(content, "application/zip", download.FileName);
        });

        // The monthly copy (0.30.0): the same people as the export itself, and the same refusals (every site, no API keys).
        var monthly = api.MapGroup("/settings/data/monthly-export").WithTags("Organization exports").RequirePermission(Permissions.SettingsManage);
        monthly.MapGet("", async (HttpContext http, CmmsDbContext db, CancellationToken ct) =>
            Limited(http) ? Refused() : Results.Ok(new { on = (await TenantSettingsAsync(db, ct)).MonthlyExport }));
        monthly.MapPut("", async (MonthlyInput i, HttpContext http, CmmsDbContext db, CancellationToken ct) =>
        {
            if (Limited(http)) return Refused();
            var tenant = await db.Tenants.FirstAsync(t => t.Id == db.CurrentTenantId, ct);
            var settings = tenant.Settings;
            var from = settings.MonthlyExport;
            if (from != i.On)
            {
                settings.MonthlyExport = i.On;
                // Switching it on makes no copy at once: this month counts as done, so the first comes on the next 1st (R62). Switching off leaves the marker.
                if (i.On) tenant.LastMonthlyExportFor = MonthlyExports.MonthOf(DateTimeOffset.UtcNow, settings.TimeZone);
                tenant.Settings = settings;
                db.Entry(tenant).Property(t => t.Settings).IsModified = true;
                AuditLog.Event(db, "Tenant", tenant.Id, "SettingsChanged", new Dictionary<string, object?> { ["data.monthlyExport"] = new { from, to = i.On } });
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new { on = i.On });
        });
    }

    private static async Task<Core.Tenancy.TenantSettings> TenantSettingsAsync(CmmsDbContext db, CancellationToken ct) =>
        await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct);

    /// <summary>The person's own access (before the header's site switch) is limited to some sites (or branches of them).</summary>
    private static bool Limited(HttpContext http) => Access.Of(http) is { Limited: true };

    private static IResult Refused() => Results.Problem(title: Translator.T(OnlyEverySite), statusCode: StatusCodes.Status403Forbidden);
}
