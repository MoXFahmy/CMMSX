using System.Security.Claims;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// KPI trends (0.36.0): the KPIs a person may see, and up to ten of them month by month. A KPI follows its report: the same permission, the
/// same sites (the request's own scope, narrowed by a chosen site) and the same figure for each month.
/// </summary>
public static class KpiEndpoints
{
    public static void MapKpiEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/kpis").WithTags("KPIs").RequirePermission(Permissions.ReportsView);

        g.MapGet("/", async (HttpContext http, PermissionService perms) =>
        {
            var mine = await perms.GetAsync(Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
            return KpiCatalog.All.Where(k => mine.Contains(k.Permission)).Select(k => new { k.Key, Name = Translator.T(k.Name), k.Unit });
        });

        // keys: comma-separated, 1 to 10 (counted as sent); months: 3 to 24, 12 when not given; siteId: one of the person's sites, or every one.
        g.MapGet("/trend", async (HttpContext http, PermissionService perms, KpiService kpis, CmmsDbContext db, string? keys, int? months, Guid? siteId, CancellationToken ct) =>
        {
            var asked = (keys ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (asked.Length is < 1 or > KpiCatalog.MostKeys) throw new DomainException(KpiCatalog.ChooseKpis);
            var n = months ?? 12;
            if (n is < KpiCatalog.FewestMonths or > KpiCatalog.MostMonths) throw new DomainException(KpiCatalog.ChooseMonths);
            var defs = asked.Distinct().Select(KpiCatalog.Find).ToList();
            if (defs.Any(d => d is null)) throw new DomainException(KpiCatalog.UnknownKpi);
            var mine = await perms.GetAsync(Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
            if (defs.Any(d => !mine.Contains(d!.Permission))) return Results.Forbid();
            // The months end with the organization's own today, as the reports' periods do.
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
            var today = Downtime.LocalDay(DateTimeOffset.UtcNow, Downtime.Zone(settings.TimeZone));
            return Results.Ok(await kpis.TrendAsync(defs.Select(d => d!.Key).ToList(), n, siteId, today, ct));
        });
    }
}
