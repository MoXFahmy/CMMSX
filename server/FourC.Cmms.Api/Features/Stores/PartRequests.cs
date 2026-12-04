using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// A technician's request for more of a part on a job (0.34.0): it raises the job's planned quantity and tells the store keeper, on the pick list, how much
/// is needed and by which day. It is done when the parts are issued (<see cref="Staging.AfterIssueAsync"/>); until then only the person who asked can cancel it.
/// </summary>
public static class PartRequests
{
    public const string NotYoursMessage = "Only the person who asked can cancel this request.";
    public const string NotOpenMessage = "This request is no longer open.";
    public const string IssuedMessage = "Parts were already issued against this request.";
    public const string GoneMessage = "This request no longer exists.";

    /// <summary>
    /// Asks for <paramref name="quantity"/> more of the part on the job: the job's line for it (whatever its store; one is made when there is none) goes up by
    /// that much. The store is the line's, else <paramref name="storeId"/>, else the job's site's default store. Needed by <paramref name="neededBy"/>, else the
    /// job's planned start, else the organization's day. A retried <paramref name="clientId"/> returns the request it already made. The caller saves.
    /// </summary>
    public static async Task<PartRequest> RequestAsync(CmmsDbContext db, ITenantContext ctx, WorkOrder w, Guid partId, Guid? storeId, decimal quantity,
        DateOnly? neededBy, string? clientId, CancellationToken ct)
    {
        if (await PriorAsync(db, w.Id, clientId, ct) is { } prior) return prior;
        var line = await db.WorkOrderParts.FirstOrDefaultAsync(p => p.WorkOrderId == w.Id && p.PartId == partId, ct);
        var store = line?.StoreId ?? storeId
            ?? await db.Sites.AllSites().Where(s => s.Id == w.SiteId).Select(s => s.Settings.DefaultStoreId).FirstOrDefaultAsync(ct)
            ?? throw new DomainException("Choose the store.");
        await PhoneStock.CheckAsync(db, partId, store, quantity, ct, allowShelf: true);
        // More than what is planned or already issued, whichever is more: parts used from stock with no line, or beyond it, are not asked for again.
        var baseline = Math.Max(line?.Quantity ?? 0, Math.Max(await PhoneStock.NetIssuedAsync(db, w.Id, partId, ct), 0));
        if (line is null)
        {
            line = new WorkOrderPart { WorkOrderId = w.Id, PartId = partId, StoreId = store, Quantity = baseline + quantity, Notes = "From the phone" };
            db.WorkOrderParts.Add(line);
        }
        else
        {
            line.StoreId ??= store;
            line.Quantity = baseline + quantity;
        }
        return await RecordAsync(db, ctx, w, line, quantity, neededBy, clientId, ct);
    }

    /// <summary>The request row for <paramref name="quantity"/> that the job's <paramref name="line"/> already went up by (also used when a plan is asked for).</summary>
    internal static async Task<PartRequest> RecordAsync(CmmsDbContext db, ITenantContext ctx, WorkOrder w, WorkOrderPart line, decimal quantity, DateOnly? neededBy,
        string? clientId, CancellationToken ct)
    {
        var request = new PartRequest
        {
            WorkOrderId = w.Id, PartId = line.PartId, StoreId = line.StoreId!.Value, Quantity = quantity, PlannedAfter = line.Quantity,
            RequestedById = ctx.UserId!.Value, RequestedByName = ctx.UserName ?? "-", RequestedAt = DateTimeOffset.UtcNow,
            NeededBy = neededBy ?? w.PlannedStart ?? await PhoneStock.DayAsync(db, DateTimeOffset.UtcNow, ct), ClientId = clientId,
        };
        db.PartRequests.Add(request);
        return request;
    }

    /// <summary>
    /// Takes the request back: only by who asked, only while it is open and nothing was issued on top of what was planned before it. The job's line goes down by
    /// the request's quantity, never below what was issued. The caller saves.
    /// </summary>
    public static async Task CancelAsync(CmmsDbContext db, ITenantContext ctx, Guid requestId, CancellationToken ct)
    {
        var request = await db.PartRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct) ?? throw new DomainException(GoneMessage);
        if (request.RequestedById != ctx.UserId) throw new DomainException(NotYoursMessage);
        if (request.Status != PartRequestStatus.Open) throw new DomainException(NotOpenMessage);
        var issued = -(await db.StockTransactions.Where(t => t.WorkOrderId == request.WorkOrderId && t.PartId == request.PartId
            && (t.Type == StockTransactionType.Issue || t.Type == StockTransactionType.Return)).SumAsync(t => (decimal?)t.Quantity, ct) ?? 0);
        if (issued > request.PlannedAfter - request.Quantity) throw new DomainException(IssuedMessage);
        var line = await db.WorkOrderParts.FirstOrDefaultAsync(p => p.WorkOrderId == request.WorkOrderId && p.PartId == request.PartId, ct);
        if (line is not null) line.Quantity = Math.Max(line.Quantity - request.Quantity, Math.Max(issued, 0));
        // Later requests for the part counted this one's quantity in their plan: it comes off, so they settle when the lowered plan is issued.
        foreach (var later in await db.PartRequests.Where(r => r.WorkOrderId == request.WorkOrderId && r.PartId == request.PartId && r.Id != request.Id
                     && r.Status == PartRequestStatus.Open && r.PlannedAfter > request.PlannedAfter).ToListAsync(ct))
            later.PlannedAfter -= request.Quantity;
        request.Status = PartRequestStatus.Cancelled;
        request.ClosedAt = DateTimeOffset.UtcNow;
    }

    private static async Task<PartRequest?> PriorAsync(CmmsDbContext db, Guid workOrderId, string? clientId, CancellationToken ct) =>
        clientId is null ? null : await db.PartRequests.FirstOrDefaultAsync(r => r.WorkOrderId == workOrderId && r.ClientId == clientId, ct);
}
