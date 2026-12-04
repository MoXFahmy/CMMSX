using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Identity;

namespace FourC.Cmms.Api.Features;

/// <summary>Asset health administration (0.37.0): recalculating the whole organization on demand.</summary>
public static class HealthAdminEndpoints
{
    public static void MapHealthAdminEndpoints(this RouteGroupBuilder api)
    {
        // Recalculate now: every asset of the organization, in the request. Refused with 409 while another recalculation runs.
        api.MapPost("/asset-health/recalculate", async (CmmsDbContext db, ITenantContext ctx, IServiceProvider sp, CancellationToken ct) =>
            Results.Ok(await AssetHealthService.RecalculateOrgAsync(sp, db.CurrentTenantId!.Value, ctx.UserId, ctx.UserName, ct)))
            .RequirePermission(Permissions.SettingsManage).WithTags("Asset health");
    }
}
