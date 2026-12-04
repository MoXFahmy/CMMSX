using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Inventory;

/// <summary>
/// What an issue to a job does to the pick list's marks (0.34.0). The stock ledger calls it after every issue to a work order, so a web issue, the phone's
/// "Used" and a serial unit fitted all clear the marks the same way.
/// </summary>
public static class Staging
{
    /// <summary>
    /// After <paramref name="issued"/> of a part went to a job: the job's line for the part has that much less staged (never below nothing), and nothing at all
    /// staged once it is issued in full; the job is no longer "parts ready" once every one of its lines is issued in full; and each open request for the part
    /// is done once the net issued reaches the quantity planned after it. The caller's context saves.
    /// </summary>
    public static async Task AfterIssueAsync(CmmsDbContext db, Guid workOrderId, Guid partId, decimal issued, CancellationToken ct)
    {
        var net = (await db.StockTransactions.Where(t => t.WorkOrderId == workOrderId && (t.Type == StockTransactionType.Issue || t.Type == StockTransactionType.Return))
            .GroupBy(t => t.PartId).Select(g => new { PartId = g.Key, Net = -g.Sum(t => t.Quantity) }).ToListAsync(ct)).ToDictionary(x => x.PartId, x => x.Net);
        decimal Left(WorkOrderPart l) => l.Quantity - net.GetValueOrDefault(l.PartId);

        var lines = await db.WorkOrderParts.AllSites().Where(l => l.WorkOrderId == workOrderId).ToListAsync(ct);
        foreach (var line in lines.Where(l => l.PartId == partId && l.StagedQuantity > 0))
        {
            line.StagedQuantity = Math.Max(line.StagedQuantity - issued, 0m);
            if (Left(line) <= 0 || line.StagedQuantity == 0) Clear(line);
        }

        var job = await db.WorkOrders.AllSites().FirstOrDefaultAsync(w => w.Id == workOrderId, ct);
        if (job?.PartsReadyAt is not null && lines.All(l => Left(l) <= 0)) job.PartsReadyAt = null;

        var requests = await db.PartRequests.AllSites().Where(r => r.WorkOrderId == workOrderId && r.PartId == partId && r.Status == PartRequestStatus.Open).ToListAsync(ct);
        var done = net.GetValueOrDefault(partId);
        foreach (var r in requests.Where(r => done >= r.PlannedAfter))
        {
            r.Status = PartRequestStatus.Done;
            r.ClosedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Nothing staged on the line any more (it was issued in full, unstaged or put back).</summary>
    public static void Clear(WorkOrderPart line)
    {
        line.StagedQuantity = 0m;
        line.StagedAt = null;
        line.StagedById = null;
    }
}
