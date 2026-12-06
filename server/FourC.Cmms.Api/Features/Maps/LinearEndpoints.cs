using System.Security.Claims;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Maps;

/// <summary>0.42.0: the defects strip of a linear asset (D10): its work and new requests placed along its chainage.</summary>
public static class LinearEndpoints
{
    /// <summary>Finished work stays on the strip (in grey) for this long after it was completed or closed.</summary>
    private const int FinishedMonths = 12;

    private static readonly WorkOrderStatus[] Live = [WorkOrderStatus.Open, WorkOrderStatus.InProgress, WorkOrderStatus.OnHold];
    private static readonly WorkOrderStatus[] Finished = [WorkOrderStatus.Completed, WorkOrderStatus.Closed];

    public static void MapLinearEndpoints(this RouteGroupBuilder api)
    {
        // { startKm, endKm, items: [[kind, id, number, title, fromKm, toKm, status, closed]] } by fromKm. Everything goes through the person's own filters:
        // an asset they can't see is 404; work only with workorders.view; requests only as the requests list shows them (their own, or all with
        // requests.view or requests.manage), and only while New (an approved one shows as its work order).
        api.MapGet("/assets/{id:guid}/defects", async (Guid id, CmmsDbContext db, HttpContext http, PermissionService perms, ITenantContext ctx, CancellationToken ct) =>
        {
            var asset = await db.Assets.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.StartChainageKm, a.EndChainageKm }).FirstOrDefaultAsync(ct);
            if (asset is null) return Results.NotFound();
            if (asset.StartChainageKm is not { } startKm || asset.EndChainageKm is not { } endKm)
                return Results.Ok(new { startKm = (decimal?)null, endKm = (decimal?)null, items = Array.Empty<object?[]>() });

            var items = new List<(decimal From, string Number, object?[] Item)>();
            if ((await perms.GetAsync(Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!))).Contains(Permissions.WorkOrdersView))
            {
                var since = DateTimeOffset.UtcNow.AddMonths(-FinishedMonths);
                var ar = Bilingual.Arabic;
                var work = await db.WorkOrders.AsNoTracking()
                    .Where(w => w.AssetId == id && w.ChainageFromKm != null
                                && (Live.Contains(w.Status) || (Finished.Contains(w.Status) && (w.CompletedAt >= since || w.ClosedAt >= since))))
                    .Select(w => new { w.Id, w.Number, Title = ar && w.TitleAr != null ? w.TitleAr : w.Title, From = w.ChainageFromKm!.Value, w.ChainageToKm, w.Status })
                    .ToListAsync(ct);
                items.AddRange(work.Select(w => (w.From, w.Number,
                    new object?[] { "workOrder", w.Id, w.Number, w.Title, w.From, w.ChainageToKm, w.Status.ToString(), Finished.Contains(w.Status) })));
            }
            var requests = await (await WorkRequestEndpoints.VisibleAsync(db, http, perms, ctx))
                .Where(r => r.AssetId == id && r.Status == WorkRequestStatus.New && r.ChainageFromKm != null)
                .Select(r => new { r.Id, r.Number, r.Title, From = r.ChainageFromKm!.Value, r.ChainageToKm, r.Status })
                .ToListAsync(ct);
            items.AddRange(requests.Select(r => (r.From, r.Number,
                new object?[] { "request", r.Id, r.Number, r.Title, r.From, r.ChainageToKm, r.Status.ToString(), false })));

            return Results.Ok(new
            {
                startKm,
                endKm,
                items = items.OrderBy(i => i.From).ThenBy(i => i.Number, StringComparer.Ordinal).Select(i => i.Item).ToList(),
            });
        }).RequirePermission(Permissions.AssetsView).WithTags("Assets");
    }
}
