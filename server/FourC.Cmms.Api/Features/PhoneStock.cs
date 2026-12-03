using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Parts used on a job from the phone (0.11.0). The part is already in the technician's hand when the change arrives, so it
/// is issued even when that takes stock reserved for other work (the answer says which), and what the store's stock can't
/// cover becomes a planned line on the job: short, so it shows on the store keeper's list. Stock never goes negative unless
/// the part allows it, exactly as on the web.
/// </summary>
public static class PhoneStock
{
    public const string ShortMessage = "Only {0} in the store; the rest is on the store keeper's list.";
    public const string ReservedMessage = "This took parts reserved for {0}.";
    public const string AskedMessage = "Added to the job's parts; the store keeper issues them.";
    /// <summary>How many times a phone that lost the race for the last parts reads the stock again before giving up on issuing any.</summary>
    private const int MaxRaces = 3;
    public const string ShelfMessage = "{0} is a shelf-life part: added to the job's parts; the store keeper issues it with its batch.";

    /// <summary>Issues <paramref name="quantity"/> to the job. Returns the note for the technician, or null. The caller saves.</summary>
    public static async Task<string?> UseAsync(CmmsDbContext db, ITenantContext ctx, WorkOrder w, Guid partId, Guid storeId, decimal quantity, DateTimeOffset at,
        CancellationToken ct)
    {
        var (part, _) = await CheckAsync(db, partId, storeId, quantity, ct, allowShelf: true);
        if (part.IsShelfItem)
        {
            // Issued by batch, which the office chooses: the part taken is recorded on the job for the store keeper.
            await PlanAsync(db, w.Id, partId, storeId, quantity, ct);
            return string.Format(ShelfMessage, part.PartNumber);
        }
        var notes = new List<string>();
        var day = await DayAsync(db, at, ct);
        decimal onHand, toIssue;
        // Two phones can take the last of the stock at the same moment (0.29.1): the ledger moves it atomically, so the one that loses
        // the race reads the stock again and takes what is left, even nothing. Its remainder is short, as when it read the stock late.
        for (var attempt = 0; ; attempt++)
        {
            onHand = await Planning.OnHandAsync(db, partId, storeId, ct);
            toIssue = part.AllowNegativeStock ? quantity : Math.Min(quantity, Math.Max(onHand, 0));
            if (toIssue <= 0) break;
            var lines = await Planning.OpenLinesAsync(db, partId, storeId, ct);
            var others = Reservations.WouldShort(onHand, lines, toIssue, w.Id);
            try
            {
                await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Issue, partId, storeId, toIssue, day, WorkOrderId: w.Id, Notes: "From the phone"), ct);
            }
            catch (NotEnoughStockException) when (attempt < MaxRaces)
            {
                continue;
            }
            catch (NotEnoughStockException)
            {
                // Still losing after several tries: nothing is issued, the whole quantity is short.
                onHand = 0; toIssue = 0;
                break;
            }
            if (others.Count > 0) notes.Add(string.Format(ReservedMessage, string.Join(", ", others.Select(o => o.WorkOrderNumber).Distinct())));
            break;
        }
        var rest = quantity - toIssue;
        if (rest > 0)
        {
            // Still needed: plan it on the job, where it is short until the store has it.
            await PlanAsync(db, w.Id, partId, storeId, rest, ct);
            notes.Insert(0, string.Format(ShortMessage, Math.Max(onHand, 0).ToString("0.###")));
        }
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    /// <summary>
    /// Someone who can't take parts from the store asks for them: the quantity is added to the job's planned parts, and what the plan went up by is
    /// recorded as a request (0.34.0) the store keeper sees on the pick list. Asking for less than the plan already covers raises nothing and records nothing.
    /// </summary>
    public static async Task<string> AskAsync(CmmsDbContext db, ITenantContext ctx, WorkOrder w, Guid partId, Guid storeId, decimal quantity, string? clientId, CancellationToken ct)
    {
        await CheckAsync(db, partId, storeId, quantity, ct, allowShelf: true);
        var (line, raised) = await PlanAsync(db, w.Id, partId, storeId, quantity, ct);
        if (raised > 0) await PartRequests.RecordAsync(db, ctx, w, line, raised, null, clientId, ct);
        return AskedMessage;
    }

    /// <summary>Returns <paramref name="quantity"/> from the job to the store, never more than was issued to it. The caller saves.</summary>
    public static async Task ReturnAsync(CmmsDbContext db, ITenantContext ctx, WorkOrder w, Guid partId, Guid storeId, decimal quantity, DateTimeOffset at,
        CancellationToken ct)
    {
        await StockLedger.RefuseSerialAsync(db, partId, StockTransactionType.Return, ct);
        await CheckAsync(db, partId, storeId, quantity, ct);
        var net = -(await db.StockTransactions.Where(x => x.WorkOrderId == w.Id && x.PartId == partId && (x.Type == StockTransactionType.Issue || x.Type == StockTransactionType.Return))
            .SumAsync(x => (decimal?)x.Quantity, ct) ?? 0);
        if (quantity > net) throw new DomainException($"Only {net:0.###} were issued to this work order and not yet returned.");
        var lastIssue = await db.StockTransactions.Where(x => x.WorkOrderId == w.Id && x.PartId == partId && x.Type == StockTransactionType.Issue)
            .OrderByDescending(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Return, partId, storeId, quantity, await DayAsync(db, at, ct),
            WorkOrderId: w.Id, Notes: "From the phone", RelatedTransactionId: lastIssue), ct);
    }

    /// <summary>The part and store (only a store of the person's sites), and a quantity that makes sense.</summary>
    internal static async Task<(Part Part, Store Store)> CheckAsync(CmmsDbContext db, Guid partId, Guid storeId, decimal quantity, CancellationToken ct,
        bool allowShelf = false)
    {
        if (quantity <= 0) throw new DomainException("Quantity must be positive.");
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct) ?? throw new DomainException("Store not found.");
        if (!store.IsActive) throw new DomainException($"Store {store.Code} is inactive.");
        var part = await db.Parts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == partId, ct) ?? throw new DomainException("Part not found.");
        // Shelf-life parts are issued by batch, which the office chooses.
        if (part.IsShelfItem && !allowShelf) throw new DomainException($"{part.PartNumber} is a shelf-life item: issue it with its batch in the office.");
        return (part, store);
    }

    /// <summary>
    /// Makes the job's planned quantity of the part cover what was issued plus <paramref name="atLeastMore"/>. A job has one line per part (a unique index), so the
    /// line is found whatever its store: a part planned in another store raises that line. Returns the line (new when there was none) and how much the plan went up.
    /// </summary>
    internal static async Task<(WorkOrderPart Line, decimal Raised)> PlanAsync(CmmsDbContext db, Guid workOrderId, Guid partId, Guid storeId, decimal atLeastMore,
        CancellationToken ct)
    {
        var issued = Math.Max(await NetIssuedAsync(db, workOrderId, partId, ct), 0);
        var needed = issued + atLeastMore;
        var line = await db.WorkOrderParts.FirstOrDefaultAsync(p => p.WorkOrderId == workOrderId && p.PartId == partId, ct);
        if (line is null)
        {
            line = new WorkOrderPart { WorkOrderId = workOrderId, PartId = partId, StoreId = storeId, Quantity = needed, Notes = "From the phone" };
            db.WorkOrderParts.Add(line);
            return (line, atLeastMore);
        }
        line.StoreId ??= storeId; // a line with no store yet reserves nothing: the first store used on it becomes its store
        // What was already planned or issued, whichever is more, is not asked for again.
        var raised = Math.Max(needed - Math.Max(line.Quantity, issued), 0);
        line.Quantity = Math.Max(line.Quantity, needed);
        return (line, raised);
    }

    /// <summary>What the job has taken of the part net of returns, across stores, counting issues the caller has not saved yet.</summary>
    internal static async Task<decimal> NetIssuedAsync(CmmsDbContext db, Guid workOrderId, Guid partId, CancellationToken ct) =>
        -(await db.StockTransactions.Where(x => x.WorkOrderId == workOrderId && x.PartId == partId
                && (x.Type == StockTransactionType.Issue || x.Type == StockTransactionType.Return)).SumAsync(x => (decimal?)x.Quantity, ct) ?? 0)
        + db.ChangeTracker.Entries<StockTransaction>().Where(e => e.State == EntityState.Added && e.Entity.WorkOrderId == workOrderId && e.Entity.PartId == partId)
            .Sum(e => -e.Entity.Quantity);

    /// <summary>The organization's local day of <paramref name="at"/> (stock moves are dated by day); the one "today" for stock, also for ABC classes.</summary>
    internal static async Task<DateOnly> DayAsync(CmmsDbContext db, DateTimeOffset at, CancellationToken ct) =>
        OrganizationTime.Today(at, (await SlaQueries.SettingsAsync(db, ct)).TimeZone);
}
