using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The store keeper's pick list (0.34.0): the parts planned on jobs that are due, what is set aside for each in the staging bin (no stock moves), what
/// goes back to the shelf, and telling a job's technicians that its parts are ready.
/// </summary>
public static class PickListEndpoints
{
    private static readonly WorkOrderStatus[] OpenStatuses = [WorkOrderStatus.Open, WorkOrderStatus.InProgress, WorkOrderStatus.OnHold];

    /// <summary>A technician's open request for more of the part, with the day it is needed by.</summary>
    public sealed record RequestMark(Guid RequestId, string RequestedBy, decimal Quantity, DateOnly NeededBy);

    /// <summary>One line to pick. <c>Available</c> is what the store can give this line (what it still needs less what is short); <c>Short</c> is the rest.</summary>
    public sealed record PickRow(Guid LineId, Guid WorkOrderId, string WorkOrderNumber, string Title, Guid PartId, string PartNumber, string PartName,
        string Unit, string? Bin, bool IsKit, decimal StillToIssue, decimal Staged, decimal Available, decimal Short, DateOnly? NeededOn, bool Late,
        IReadOnlyList<RequestMark> Requests, DateTimeOffset? StagedAt, DateTimeOffset? PartsReadyAt);

    /// <summary>Staged stock that no job needs any more (a closed job, or a plan cut below what was staged): it goes back to its bin.</summary>
    public sealed record PutBackRow(Guid LineId, Guid WorkOrderId, string WorkOrderNumber, Guid PartId, string PartNumber, string PartName, string UnitOfMeasure,
        string? Bin, string? StagingBin, decimal Quantity, string Reason);

    /// <summary>A line as read from the database, before the list's rules are applied.</summary>
    private sealed record Candidate(Guid LineId, Guid WorkOrderId, string Number, string Title, string? TitleAr, WorkOrderStatus Status, DateOnly? PlannedStart,
        DateOnly? DueDate, DateTimeOffset? PartsReadyAt, Guid PartId, string PartNumber, string Name, string? PartNameAr, string UnitOfMeasure, bool IsKit,
        decimal Quantity, decimal StagedQuantity, DateTimeOffset? StagedAt, decimal Net, string? Bin);

    public sealed record PickListView(Guid StoreId, string StoreCode, string StoreName, string? StagingBin, DateOnly Day, IReadOnlyList<PickRow> Rows, IReadOnlyList<PutBackRow> PutBack);

    public sealed record LineInput(Guid LineId, decimal? Quantity = null);
    public sealed record ReadyInput(Guid StoreId, IReadOnlyList<Guid>? WorkOrderIds);

    public static void MapPickListEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/inventory/pick-list").WithTags("Pick list");

        // One store's list for a day (or for one work order, whatever its dates), in shelf order, with what goes back to the shelf.
        g.MapGet("/", async (Guid storeId, DateOnly? day, Guid? workOrderId, CmmsDbContext db, CancellationToken ct) =>
            await BuildAsync(db, storeId, day, workOrderId, ct) is { } view ? Results.Ok(view) : Results.NotFound()).RequirePermission(Permissions.InventoryTransact);

        // Sets the staged quantity of a line (the whole line when none is given), never more than it still needs or than the store can give it
        // after what is staged for other jobs. Nothing moves in the stock ledger and nothing changes in the reservations.
        g.MapPost("/stage", async (LineInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var line = await db.WorkOrderParts.Include(p => p.Part).FirstOrDefaultAsync(p => p.Id == i.LineId, ct);
            if (line is null) return Results.NotFound();
            var job = await db.WorkOrders.AsNoTracking().Where(w => w.Id == line.WorkOrderId).Select(w => new { w.Id, w.Status }).FirstAsync(ct);
            if (line.StoreId is not { } store) throw new DomainException("Choose a store.");
            if (!WorkOrderWorkflow.IsActive(job.Status)) throw new DomainException("This work order is closed.");
            if (i.Quantity is <= 0) throw new DomainException("Quantity must be positive.");
            var net = (await Planning.NetIssuedAsync(db, job.Id, ct)).GetValueOrDefault(line.PartId);
            var left = Reservations.StillReserved(line.Quantity, net, job.Status);
            var shared = await Planning.OpenLinesAsync(db, line.PartId, store, ct, allSites: true);
            var give = left <= 0 ? 0m : Reservations.CanStage(await Planning.OnHandAsync(db, line.PartId, store, ct), shared, line.Id);
            var staged = Math.Min(i.Quantity ?? left, give);
            if (staged <= 0) Staging.Clear(line);
            else
            {
                line.StagedQuantity = staged;
                line.StagedAt = DateTimeOffset.UtcNow;
                line.StagedById = ctx.UserId;
            }
            await db.SaveChangesAsync(ct);
            var view = await BuildAsync(db, store, null, line.WorkOrderId, ct);
            return view?.Rows.FirstOrDefault(r => r.LineId == line.Id) is { } row ? Results.Ok(row) : Results.NotFound();
        }).RequirePermission(Permissions.InventoryTransact);

        g.MapPost("/unstage", async (LineInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var line = await db.WorkOrderParts.FirstOrDefaultAsync(p => p.Id == i.LineId, ct);
            if (line is null) return Results.NotFound();
            Staging.Clear(line);
            await ClearReadyAsync(db, line, ct);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.InventoryTransact);

        // The staged stock is back on its shelf: what the line still needs stays staged; the rest (all of it on a closed job) is cleared. Nothing moves in stock.
        g.MapPost("/put-back", async (LineInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var line = await db.WorkOrderParts.FirstOrDefaultAsync(p => p.Id == i.LineId, ct);
            if (line is null) return Results.NotFound();
            var status = await db.WorkOrders.AsNoTracking().Where(w => w.Id == line.WorkOrderId).Select(w => w.Status).FirstAsync(ct);
            var net = (await Planning.NetIssuedAsync(db, line.WorkOrderId, ct)).GetValueOrDefault(line.PartId);
            var keep = Math.Min(line.StagedQuantity, Reservations.StillReserved(line.Quantity, net, status));
            if (keep <= 0) Staging.Clear(line);
            else line.StagedQuantity = keep;
            await ClearReadyAsync(db, line, ct);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.InventoryTransact);

        // Parts ready: marks each job and tells its technicians once (assigned or through the team; never the person who marked it). The keeper
        // decides when to say it, so marking again tells again.
        g.MapPost("/ready", async (ReadyInput i, CmmsDbContext db, ITenantContext ctx, PushOutbox push, CancellationToken ct) =>
        {
            var store = await db.Stores.AsNoTracking().Where(s => s.Id == i.StoreId).Select(s => new { s.Id, s.Name, s.StagingBin }).FirstOrDefaultAsync(ct);
            if (store is null) return Results.NotFound();
            var ids = (i.WorkOrderIds ?? []).Distinct().ToList();
            if (ids.Count == 0) return Results.Ok(Array.Empty<object>());
            var jobs = await db.WorkOrders.Include(w => w.Assignees).Where(w => ids.Contains(w.Id) && OpenStatuses.Contains(w.Status)).ToListAsync(ct);
            var planned = (await db.WorkOrderParts.AsNoTracking().Where(p => p.StoreId == store.Id && ids.Contains(p.WorkOrderId))
                .Select(p => new { p.WorkOrderId, p.PartId, p.Quantity, p.StagedQuantity }).ToListAsync(ct)).ToLookup(p => p.WorkOrderId);
            var net = (await db.StockTransactions.AsNoTracking().Where(t => t.WorkOrderId != null && ids.Contains(t.WorkOrderId.Value)
                    && (t.Type == StockTransactionType.Issue || t.Type == StockTransactionType.Return))
                .GroupBy(t => new { WorkOrderId = t.WorkOrderId!.Value, t.PartId }).Select(x => new { x.Key.WorkOrderId, x.Key.PartId, Net = -x.Sum(t => t.Quantity) }).ToListAsync(ct))
                .ToDictionary(x => (x.WorkOrderId, x.PartId), x => x.Net);
            var now = DateTimeOffset.UtcNow;
            var done = new List<object>();
            foreach (var job in jobs.OrderBy(j => j.Number, StringComparer.Ordinal))
            {
                var open = planned[job.Id].Select(p => (Left: p.Quantity - net.GetValueOrDefault((job.Id, p.PartId)), p.StagedQuantity)).Where(p => p.Left > 0).ToList();
                if (open.Count == 0) continue; // nothing left to bring for it in this store
                if (!open.Any(p => Math.Min(p.StagedQuantity, p.Left) > 0))
                {
                    // Nothing set aside yet: one job asked for by name is refused; in a list it is left out, as "Mark all staged jobs ready" expects.
                    if (jobs.Count == 1) throw new DomainException("Nothing is staged for this job yet.");
                    continue;
                }
                var some = open.Any(p => Math.Min(p.StagedQuantity, p.Left) < p.Left);
                job.PartsReadyAt = now;
                await push.PartsReadyAsync(db, ctx, job, store.Name, store.StagingBin, some, ct);
                done.Add(new { WorkOrderId = job.Id, job.Number, Some = some });
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(done);
        }).RequirePermission(Permissions.InventoryTransact);
    }

    /// <summary>The job is no longer "parts ready" once no line of it (any store) has anything staged. Call after changing <paramref name="line"/>, before saving.</summary>
    private static async Task ClearReadyAsync(CmmsDbContext db, WorkOrderPart line, CancellationToken ct)
    {
        if (line.StagedQuantity > 0 || await db.WorkOrderParts.AnyAsync(l => l.WorkOrderId == line.WorkOrderId && l.Id != line.Id && l.StagedQuantity > 0, ct)) return;
        var job = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == line.WorkOrderId, ct);
        if (job is not null) job.PartsReadyAt = null;
    }

    /// <summary>The list for a store (see the GET route); null when the store is not found.</summary>
    private static async Task<PickListView?> BuildAsync(CmmsDbContext db, Guid storeId, DateOnly? day, Guid? workOrderId, CancellationToken ct)
    {
        var store = await db.Stores.AsNoTracking().Where(s => s.Id == storeId).Select(s => new { s.Id, s.Code, s.Name, s.StagingBin }).FirstOrDefaultAsync(ct);
        if (store is null) return null;
        var settings = await SlaQueries.SettingsAsync(db, ct);
        var forDay = day ?? OrganizationTime.Today(DateTimeOffset.UtcNow, settings.TimeZone);
        var ar = Bilingual.Arabic;

        // The store's lines of jobs the keeper can see: still to issue on open jobs (those due by the day, or asked for by it), or holding staged stock.
        var lines = db.WorkOrderParts.AsNoTracking().Where(p => p.StoreId == storeId)
            .Join(db.WorkOrders.AsNoTracking(), p => p.WorkOrderId, w => w.Id, (p, w) => new { p, w });
        if (workOrderId is { } only) lines = lines.Where(x => x.w.Id == only);
        var candidates = await lines.Select(x => new
        {
            LineId = x.p.Id, x.p.WorkOrderId, x.w.Number, x.w.Title, x.w.TitleAr, x.w.Status, x.w.PlannedStart, x.w.DueDate, x.w.PartsReadyAt,
            x.p.PartId, x.p.Part!.PartNumber, x.p.Part.Name, PartNameAr = x.p.Part.NameAr, x.p.Part.UnitOfMeasure, x.p.Part.IsKit,
            x.p.Quantity, x.p.StagedQuantity, x.p.StagedAt,
            Net = -(db.StockTransactions.Where(t => t.WorkOrderId == x.w.Id && t.PartId == x.p.PartId && (t.Type == StockTransactionType.Issue || t.Type == StockTransactionType.Return))
                .Sum(t => (decimal?)t.Quantity) ?? 0),
            Bin = db.StockLevels.Where(l => l.PartId == x.p.PartId && l.StoreId == storeId).Select(l => l.Bin).FirstOrDefault(),
            FirstRequest = db.PartRequests.Where(r => r.WorkOrderId == x.w.Id && r.PartId == x.p.PartId && r.StoreId == storeId && r.Status == PartRequestStatus.Open)
                .Min(r => (DateOnly?)r.NeededBy),
        }).Where(x => x.StagedQuantity > 0
            || (OpenStatuses.Contains(x.Status) && x.Quantity - x.Net > 0
                && (workOrderId != null || (x.PlannedStart ?? x.DueDate) <= forDay || x.FirstRequest <= forDay)))
            .ToListAsync(ct);
        var found = candidates.Select(x => new Candidate(x.LineId, x.WorkOrderId, x.Number, x.Title, x.TitleAr, x.Status, x.PlannedStart, x.DueDate, x.PartsReadyAt,
            x.PartId, x.PartNumber, x.Name, x.PartNameAr, x.UnitOfMeasure, x.IsKit, x.Quantity, x.StagedQuantity, x.StagedAt, x.Net, x.Bin)).ToList();

        var jobIds = found.Select(c => c.WorkOrderId).Distinct().ToList();
        var requests = (await db.PartRequests.AsNoTracking().Where(r => r.StoreId == storeId && r.Status == PartRequestStatus.Open && jobIds.Contains(r.WorkOrderId))
            .OrderBy(r => r.NeededBy).ThenBy(r => r.RequestedAt).Select(r => new { r.WorkOrderId, r.PartId, r.Id, r.RequestedByName, r.Quantity, r.NeededBy }).ToListAsync(ct))
            .ToLookup(r => (r.WorkOrderId, r.PartId), r => new RequestMark(r.Id, r.RequestedByName, r.Quantity, r.NeededBy));

        var open = found.Select(c => (C: c, Left: Reservations.StillReserved(c.Quantity, c.Net, c.Status))).ToList();
        var onList = new List<(Candidate C, decimal Left, bool Late, DateOnly? NeededOn)>();
        foreach (var (c, left) in open.Where(o => o.Left > 0))
        {
            var firstRequest = requests[(c.WorkOrderId, c.PartId)].Select(r => (DateOnly?)r.NeededBy).Min();
            var (include, late) = PickLists.ForDay(forDay, c.PlannedStart, c.DueDate, firstRequest);
            if (workOrderId is null && !include) continue;
            var dates = new[] { c.PlannedStart ?? c.DueDate, firstRequest }.Where(d => d != null).ToList();
            onList.Add((c, left, late, dates.Count == 0 ? null : dates.Min()));
        }

        // Every open job's lines share the store's stock, also those at sites the keeper cannot see (quantities only, nothing of them is shown).
        var partIds = onList.Select(r => r.C.PartId).Distinct().ToList();
        var shared = partIds.Count == 0 ? null : await Planning.OpenLinesAsync(db, partIds, [storeId], ct, allSites: true);
        var onHand = partIds.Count == 0 ? [] : (await db.StockLevels.AsNoTracking().Where(l => l.StoreId == storeId && partIds.Contains(l.PartId))
            .Select(l => new { l.PartId, l.QuantityOnHand }).ToListAsync(ct)).ToDictionary(x => x.PartId, x => x.QuantityOnHand);
        var shortages = partIds.ToDictionary(p => p, p => Reservations.Shortages(onHand.GetValueOrDefault(p), shared![(p, storeId)]));

        string NameOf(Candidate c) => ar && c.PartNameAr != null ? c.PartNameAr : c.Name;
        var rows = onList.Select(r =>
        {
            var c = r.C;
            var shortQty = shortages[c.PartId].GetValueOrDefault(c.LineId);
            return new PickRow(c.LineId, c.WorkOrderId, c.Number, Bilingual.Pick(c.Title, c.TitleAr), c.PartId, c.PartNumber, NameOf(c), c.UnitOfMeasure, c.Bin, c.IsKit,
                r.Left, Math.Min(c.StagedQuantity, r.Left), r.Left - shortQty, shortQty, r.NeededOn, r.Late, requests[(c.WorkOrderId, c.PartId)].ToList(), c.StagedAt, c.PartsReadyAt);
        }).OrderBy(r => r.Bin, Comparer<string?>.Create(PickLists.CompareBins)).ThenBy(r => r.PartNumber, StringComparer.Ordinal)
            .ThenBy(r => r.WorkOrderNumber, StringComparer.Ordinal).ToList();

        var putBack = open.Where(o => o.C.StagedQuantity > 0 && PickLists.PutBack(o.C.StagedQuantity, o.Left) > 0)
            .Select(o => new PutBackRow(o.C.LineId, o.C.WorkOrderId, o.C.Number, o.C.PartId, o.C.PartNumber, NameOf(o.C), o.C.UnitOfMeasure, o.C.Bin, store.StagingBin,
                PickLists.PutBack(o.C.StagedQuantity, o.Left), OpenStatuses.Contains(o.C.Status) ? "cut" : "closed"))
            .OrderBy(r => r.Bin, Comparer<string?>.Create(PickLists.CompareBins)).ThenBy(r => r.PartNumber, StringComparer.Ordinal).ThenBy(r => r.WorkOrderNumber, StringComparer.Ordinal)
            .ToList();

        return new PickListView(store.Id, store.Code, store.Name, store.StagingBin, forDay, rows, putBack);
    }
}
