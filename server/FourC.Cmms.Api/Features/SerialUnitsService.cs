using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Every move of a serial unit (0.24.0). A unit is an asset with a part; each move writes its <see cref="UnitMovement"/> and the
/// matching stock ledger entry (flagged <c>UnitMove</c>, the only way the ledger lets a serial part's stock move), so the part's
/// quantity in each store always equals its units there. The caller saves, inside its transaction.
/// </summary>
public static class SerialUnits
{
    private static void Move(CmmsDbContext db, ITenantContext ctx, Asset unit, UnitMovementKind kind, DateTimeOffset at, Guid? storeId = null, Guid? assetId = null,
        Guid? workOrderId = null, Guid? purchaseOrderId = null, Guid? lineId = null, UnitOutcome? outcome = null, string? note = null, decimal? cost = null) =>
        db.UnitMovements.Add(new UnitMovement
        {
            TenantId = unit.TenantId != Guid.Empty ? unit.TenantId : db.CurrentTenantId ?? Guid.Empty, UnitId = unit.Id, Kind = kind, At = at, StoreId = storeId,
            AssetId = assetId, WorkOrderId = workOrderId, PurchaseOrderId = purchaseOrderId, PurchaseOrderLineId = lineId, Outcome = outcome,
            Note = note.Clean() is { } n && n.Length > 500 ? n[..500] : note.Clean(), Cost = cost, ByUserId = ctx.UserId, ByName = ctx.UserName,
        });

    /// <summary>A manual change of condition: written in the caller's save, with no stock posted.</summary>
    public static void RecordConditionChange(CmmsDbContext db, ITenantContext ctx, Asset unit, UnitCondition from, UnitCondition to, DateTimeOffset at) =>
        Move(db, ctx, unit, UnitMovementKind.ConditionChanged, at, storeId: unit.StoreId, note: $"{from} → {to}");

    /// <summary>
    /// Checks serial numbers for new units of a part: <paramref name="expected"/> of them, all different (ignoring case, as the
    /// database compares them) and not used by a live unit of the part.
    /// </summary>
    public static async Task CheckNewSerialsAsync(CmmsDbContext db, Part part, IReadOnlyList<string> serials, int expected, CancellationToken ct)
    {
        if (serials.Count != expected)
            throw new DomainException(serials.Count == 0 || expected == 1 ? StockLedger.SerialRefusal(StockTransactionType.Receipt) : $"Enter {expected} serial numbers, one for each piece received.");
        if (serials.Distinct(StringComparer.OrdinalIgnoreCase).Count() != serials.Count) throw new DomainException("Serial numbers must be different.");
        if (serials.Any(s => s.Length > 200)) throw new DomainException("A serial number can be at most 200 characters.");
        // Units added earlier in the same request (another line of one receipt) aren't saved yet: check them too.
        var used = db.Assets.Local.Where(a => a.PartId == part.Id && a.SerialNumber is not null && !a.IsDeleted)
            .Select(a => a.SerialNumber).FirstOrDefault(n => serials.Contains(n!, StringComparer.OrdinalIgnoreCase))
            ?? await db.Assets.AllSites().Where(a => a.PartId == part.Id && a.SerialNumber != null && serials.Contains(a.SerialNumber)).Select(a => a.SerialNumber).FirstOrDefaultAsync(ct);
        if (used is not null) throw new DomainException($"Serial number {serials.First(s => string.Equals(s, used, StringComparison.OrdinalIgnoreCase))} is already used by a unit of this part.");
    }

    private static async Task<FourC.Cmms.Core.Tenancy.TenantSettings> SettingsAsync(CmmsDbContext db, CancellationToken ct) =>
        (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;

    /// <summary>
    /// What a unit's stock moves post at (0.34.0): the part's average cost at the unit's condition, or null (the average itself) while conditions are off.
    /// Only a receipt (or a kit's assembly) changes the average, so posting a unit at a lower value never moves it.
    /// </summary>
    private static async Task<decimal?> ValueAsync(CmmsDbContext db, Asset unit, CancellationToken ct)
    {
        var s = (await SettingsAsync(db, ct)).Inventory;
        if (!s.TrackUnitCondition) return null;
        var average = await db.Parts.AsNoTracking().Where(p => p.Id == unit.PartId).Select(p => p.AverageCost).FirstAsync(ct);
        return UnitConditions.Value(average, unit.Condition, s);
    }

    /// <summary>The condition a unit takes in a move that sets it, while conditions are on; with them off a unit stays as it is.</summary>
    private static async Task SetConditionAsync(CmmsDbContext db, Asset unit, UnitCondition condition, CancellationToken ct)
    {
        if ((await SettingsAsync(db, ct)).Inventory.TrackUnitCondition) unit.Condition = condition;
    }

    /// <summary>
    /// What the units in stores are worth at their conditions (0.34.0), by (store, part): the sum of the part's average cost at each unit's condition.
    /// Empty while conditions are off, when a serial part is valued like any other (quantity × average). Read across sites: callers look up only the stock
    /// lines they may see.
    /// </summary>
    public static async Task<Dictionary<(Guid StoreId, Guid PartId), decimal>> InStoreValuesAsync(CmmsDbContext db, CancellationToken ct, Guid? partId = null)
    {
        var s = (await SettingsAsync(db, ct)).Inventory;
        if (!s.TrackUnitCondition) return [];
        var counts = await db.Assets.AllSites().AsNoTracking()
            .Where(a => a.PartId != null && a.StoreId != null && a.Status != AssetStatus.Disposed && a.Status != AssetStatus.UnderRepair && (partId == null || a.PartId == partId))
            .GroupBy(a => new { StoreId = a.StoreId!.Value, PartId = a.PartId!.Value, a.Condition }).Select(g => new { g.Key.StoreId, g.Key.PartId, g.Key.Condition, N = g.Count() }).ToListAsync(ct);
        var parts = counts.Select(c => c.PartId).Distinct().ToList();
        var average = await db.Parts.AsNoTracking().Where(p => parts.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.AverageCost, ct);
        return counts.GroupBy(c => (c.StoreId, c.PartId)).ToDictionary(g => g.Key, g => g.Sum(c => c.N * UnitConditions.Value(average.GetValueOrDefault(c.PartId), c.Condition, s)));
    }

    /// <summary>
    /// The one valuation rule for a stock line (0.34.0): a serial part's line in a store is worth its in-store units at their conditions (from
    /// <see cref="InStoreValuesAsync"/>); any other line, a line with no units to value, or any line while conditions are off, is quantity × average cost.
    /// </summary>
    public static decimal LineValue(IReadOnlyDictionary<(Guid StoreId, Guid PartId), decimal> unitValues, Guid storeId, Guid partId, bool isSerial, decimal quantity, decimal averageCost) =>
        isSerial && unitValues.TryGetValue((storeId, partId), out var units) ? units : quantity * averageCost;

    /// <summary>A new unit record: an asset at the store's site, named after the part, in the store.</summary>
    private static async Task<Asset> NewUnitAsync(CmmsDbContext db, FourC.Cmms.Core.Tenancy.TenantSettings settings, Part part, Store store, string serial, decimal cost,
        DateOnly date, UnitCondition condition, CancellationToken ct)
    {
        var unit = new Asset
        {
            AssetNumber = await AssetEndpoints.NextAssetNumberAsync(db, settings, ct, store.SiteId), Name = part.Name, SiteId = store.SiteId,
            Status = AssetStatus.InStorage, PartId = part.Id, StoreId = store.Id, SerialNumber = serial, Manufacturer = part.Manufacturer,
            Model = part.ManufacturerPartNumber, PurchasePrice = cost, EndOfLifeOn = UnitRules.EndOfLife(date, part.UnitLifeMonths), Condition = condition,
        };
        db.Assets.Add(unit);
        return unit;
    }

    /// <summary>Received units: one receipt entry for all of them (with the template's supplier, order and reference) and one unit per serial.</summary>
    public static async Task<List<Asset>> ReceiveAsync(CmmsDbContext db, ITenantContext ctx, Part part, Store store, IReadOnlyList<string> serials, DateOnly date,
        decimal unitCost, StockPost template, CancellationToken ct)
    {
        await StockLedger.PostAsync(db, ctx, template with { Type = StockTransactionType.Receipt, PartId = part.Id, StoreId = store.Id, Quantity = serials.Count, Date = date, UnitCost = unitCost, UnitMove = true }, ct);
        var settings = await SettingsAsync(db, ct);
        var units = new List<Asset>();
        var at = DateTimeOffset.UtcNow;
        foreach (var serial in serials)
        {
            var unit = await NewUnitAsync(db, settings, part, store, serial, unitCost, date, UnitCondition.New, ct);
            Move(db, ctx, unit, UnitMovementKind.Received, at, storeId: store.Id, purchaseOrderId: template.PurchaseOrderId, lineId: template.PurchaseOrderLineId);
            units.Add(unit);
        }
        return units;
    }

    /// <summary>
    /// Units registered for pieces already in a store: when serial tracking is switched on (<paramref name="moveStock"/> false: the
    /// stock is already counted) or for a piece found in the store (true: stock +1 each).
    /// </summary>
    public static async Task<List<Asset>> RegisterInStoreAsync(CmmsDbContext db, ITenantContext ctx, Part part, Store store, IReadOnlyList<string> serials, bool moveStock,
        string? note, CancellationToken ct, UnitCondition? condition = null)
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var settings = await SettingsAsync(db, ct);
        // A unit is New unless conditions are on and the person named one (0.34.0); a piece found in the store is posted at that condition's value.
        var made = settings.Inventory.TrackUnitCondition ? condition ?? UnitCondition.New : UnitCondition.New;
        if (moveStock)
            await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Adjustment, part.Id, store.Id, serials.Count, date,
                settings.Inventory.TrackUnitCondition ? UnitConditions.Value(part.AverageCost, made, settings.Inventory) : null, Notes: note.Clean() ?? "Unit found", UnitMove: true), ct);
        var units = new List<Asset>();
        var at = DateTimeOffset.UtcNow;
        foreach (var serial in serials)
        {
            var unit = await NewUnitAsync(db, settings, part, store, serial, part.AverageCost, date, made, ct);
            Move(db, ctx, unit, UnitMovementKind.Registered, at, storeId: store.Id, note: note);
            units.Add(unit);
        }
        return units;
    }

    /// <summary>
    /// Fits a unit from its store onto <paramref name="target"/>: an issue of 1 (to the work order when there is one), the unit takes
    /// the target's site and location, and, when <paramref name="countHours"/>, its running-hours meter follows the target's hours meter.
    /// </summary>
    public static async Task FitAsync(CmmsDbContext db, ITenantContext ctx, Asset unit, Asset target, WorkOrder? wo, bool countHours, Guid? hoursMeterId,
        DateTimeOffset at, CancellationToken ct)
    {
        // A tool is lent out, never fitted (0.41.0), in the crib or out.
        if (unit.PartId is { } toolPart && await db.Parts.AsNoTracking().AnyAsync(p => p.Id == toolPart && p.IsTool, ct)) throw new DomainException(ToolRules.NoFit);
        if (unit.PartId is not { } partId || UnitRules.StateOf(unit) != UnitState.InStore || unit.StoreId is not { } storeId)
            throw new DomainException("This unit isn't in a store.");
        var store = await db.Stores.AllSites().AsNoTracking().FirstAsync(s => s.Id == storeId, ct);
        if (store.SiteId != target.SiteId) throw new DomainException("Move the unit to a store at that site first.");
        if (await IsUnitOrUnderAsync(db, target, unit.Id, ct)) throw new DomainException("A unit can't be fitted to itself or to one of its own units.");
        Meter? source = null;
        if (countHours)
            source = hoursMeterId is { } mid
                ? await db.Meters.AllSites().FirstOrDefaultAsync(m => m.Id == mid && m.AssetId == target.Id, ct) ?? throw new DomainException("Choose a meter of that asset.")
                : (await db.Meters.AllSites().Where(m => m.AssetId == target.Id && m.IsActive).OrderBy(m => m.Code).ToListAsync(ct)).FirstOrDefault(m => UnitRules.IsHoursUnit(m.Unit));

        await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Issue, partId, storeId, 1, DateOnly.FromDateTime(at.UtcDateTime), await ValueAsync(db, unit, ct), WorkOrderId: wo?.Id,
            LocationId: wo is null ? target.LocationId : null, Notes: $"Unit {unit.SerialNumber} fitted to {target.AssetNumber}", UnitMove: true), ct);
        unit.ParentAssetId = target.Id;
        unit.SiteId = target.SiteId;
        unit.LocationId = target.LocationId;
        unit.StoreId = null;
        unit.Status = AssetStatus.Active;
        Move(db, ctx, unit, UnitMovementKind.Fitted, at, storeId: storeId, assetId: target.Id, workOrderId: wo?.Id);

        if (source is not null)
        {
            var own = (await db.Meters.AllSites().Where(m => m.AssetId == unit.Id).ToListAsync(ct)).FirstOrDefault(m => UnitRules.IsHoursUnit(m.Unit));
            if (own is null)
            {
                // Meter codes are the organization's: the unit's asset number keeps each unit's own.
                var code = $"RH-{unit.AssetNumber}";
                own = new Meter { Code = code.Length > 50 ? code[..50] : code, Name = "Running hours", AssetId = unit.Id, Unit = "h" };
                db.Meters.Add(own);
            }
            own.SourceMeterId = source.Id;
            own.IsActive = true;
        }
    }

    /// <summary>The target is the unit itself or sits (at any depth) under it.</summary>
    private static async Task<bool> IsUnitOrUnderAsync(CmmsDbContext db, Asset target, Guid unitId, CancellationToken ct)
    {
        Guid? id = target.Id;
        for (var depth = 0; id is { } current && depth < 50; depth++)
        {
            if (current == unitId) return true;
            id = await db.Assets.AllSites().Where(a => a.Id == current).Select(a => a.ParentAssetId).FirstOrDefaultAsync(ct);
        }
        return false;
    }

    /// <summary>
    /// Takes a fitted unit off its asset: back to a store (a return of 1 that names no work order: the job that fitted it keeps its
    /// cost), out for repair, or scrapped. Its running hours stop following the asset.
    /// </summary>
    public static async Task RemoveAsync(CmmsDbContext db, ITenantContext ctx, Asset unit, WorkOrder? wo, UnitOutcome outcome, Guid? storeId, string? note,
        DateTimeOffset at, CancellationToken ct)
    {
        if (unit.PartId is not { } partId || UnitRules.StateOf(unit) != UnitState.Fitted || unit.ParentAssetId is not { } from)
            throw new DomainException("This unit isn't fitted.");
        Store? store = null;
        if (outcome == UnitOutcome.Store)
            store = storeId is { } sid
                ? await db.Stores.FirstOrDefaultAsync(s => s.Id == sid, ct) ?? throw new DomainException("Store not found.")
                : throw new DomainException("Choose the store it goes back to.");
        foreach (var m in await db.Meters.AllSites().Where(m => m.AssetId == unit.Id && m.SourceMeterId != null).ToListAsync(ct))
            if (UnitRules.IsHoursUnit(m.Unit)) m.SourceMeterId = null;

        unit.ParentAssetId = null;
        unit.LocationId = null;
        switch (outcome)
        {
            case UnitOutcome.Store:
                await SetConditionAsync(db, unit, UnitCondition.Used, ct); // taken off a machine: used
                await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Return, partId, store!.Id, 1, DateOnly.FromDateTime(at.UtcDateTime), await ValueAsync(db, unit, ct),
                    Notes: $"Unit {unit.SerialNumber} removed", UnitMove: true), ct);
                unit.StoreId = store.Id;
                unit.SiteId = store.SiteId;
                unit.Status = AssetStatus.InStorage;
                break;
            case UnitOutcome.Repair:
                unit.Status = AssetStatus.UnderRepair;
                break;
            default:
                unit.Status = AssetStatus.Disposed;
                unit.DisposedOn = await ContractEndpoints.TodayAsync(db, ct);
                break;
        }
        Move(db, ctx, unit, UnitMovementKind.Removed, at, storeId: store?.Id, assetId: from, workOrderId: wo?.Id, outcome: outcome, note: note);
    }

    private static DateOnly DateOf(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);

    private static readonly FourC.Cmms.Core.Purchasing.PurchaseOrderStatus[] OpenOrder =
        [FourC.Cmms.Core.Purchasing.PurchaseOrderStatus.Draft, FourC.Cmms.Core.Purchasing.PurchaseOrderStatus.Submitted,
         FourC.Cmms.Core.Purchasing.PurchaseOrderStatus.Approved, FourC.Cmms.Core.Purchasing.PurchaseOrderStatus.PartiallyReceived];

    /// <summary>
    /// A unit on an open repair line comes back through that order (its receipt records the repair cost); bringing it back or
    /// scrapping it any other way would leave the order unable to be received.
    /// </summary>
    private static async Task RefuseOnRepairOrderAsync(CmmsDbContext db, Asset unit, CancellationToken ct)
    {
        var number = await db.PurchaseOrderLines.Where(l => l.UnitId == unit.Id && l.QuantityReceived < l.Quantity)
            .Join(db.PurchaseOrders.AllSites().Where(o => OpenOrder.Contains(o.Status)), l => l.PurchaseOrderId, o => o.Id, (l, o) => o.Number).FirstOrDefaultAsync(ct);
        if (number is not null) throw new DomainException($"This unit is on repair order {number}: receive it or cancel the order there first.");
    }

    private static Guid StoreOf(Asset unit) =>
        UnitRules.StateOf(unit) == UnitState.InStore && unit.StoreId is { } store ? store : throw new DomainException("This unit isn't in a store.");

    private static async Task Adjust(CmmsDbContext db, ITenantContext ctx, Asset unit, Guid storeId, int quantity, string notes, DateTimeOffset at, CancellationToken ct) =>
        await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Adjustment, unit.PartId!.Value, storeId, quantity, DateOf(at), await ValueAsync(db, unit, ct), Notes: notes, UnitMove: true), ct);

    /// <summary>A unit in a store moves to another store: stock out of one, into the other; its site follows the store.</summary>
    public static async Task TransferAsync(CmmsDbContext db, ITenantContext ctx, Asset unit, Store to, string? note, DateTimeOffset at, CancellationToken ct)
    {
        await RefuseWhileOutAsync(db, unit, ct);
        var from = StoreOf(unit);
        await StockLedger.TransferAsync(db, ctx, unit.PartId!.Value, from, to.Id, 1, DateOf(at), null, note.Clean() ?? $"Unit {unit.SerialNumber}", ct, unitMove: true, unitCost: await ValueAsync(db, unit, ct));
        unit.StoreId = to.Id;
        unit.SiteId = to.SiteId;
        Move(db, ctx, unit, UnitMovementKind.Transferred, at, storeId: to.Id, note: note);
    }

    /// <summary>A unit in a store goes out for repair: out of stock, Under repair.</summary>
    public static async Task SendForRepairAsync(CmmsDbContext db, ITenantContext ctx, Asset unit, string? note, DateTimeOffset at, CancellationToken ct)
    {
        await RefuseWhileOutAsync(db, unit, ct);
        var from = StoreOf(unit);
        await Adjust(db, ctx, unit, from, -1, $"Unit {unit.SerialNumber} sent for repair", at, ct);
        unit.StoreId = null;
        unit.Status = AssetStatus.UnderRepair;
        Move(db, ctx, unit, UnitMovementKind.SentForRepair, at, storeId: from, note: note);
    }

    /// <summary>
    /// A unit under repair comes back into a store (stock +1), with what the repair cost: the cost goes on the unit, not on the
    /// stock's value. A repair order line's receipt passes its order and line.
    /// </summary>
    public static async Task BackFromRepairAsync(CmmsDbContext db, ITenantContext ctx, Asset unit, Store store, decimal? cost, string? note, DateTimeOffset at,
        CancellationToken ct, Guid? purchaseOrderId = null, Guid? lineId = null)
    {
        if (UnitRules.StateOf(unit) != UnitState.AtRepair) throw new DomainException("This unit isn't under repair.");
        if (cost < 0) throw new DomainException("Cost cannot be negative.");
        if (lineId is null) await RefuseOnRepairOrderAsync(db, unit, ct);
        await SetConditionAsync(db, unit, UnitCondition.Refurbished, ct); // repaired: refurbished
        await Adjust(db, ctx, unit, store.Id, 1, $"Unit {unit.SerialNumber} back from repair", at, ct);
        unit.StoreId = store.Id;
        unit.SiteId = store.SiteId;
        unit.Status = AssetStatus.InStorage;
        Move(db, ctx, unit, UnitMovementKind.BackFromRepair, at, storeId: store.Id, purchaseOrderId: purchaseOrderId, lineId: lineId, note: note,
            cost: cost is { } c ? Math.Round(c, 2) : null);
    }

    /// <summary>
    /// Scraps a unit in a store (stock −1) or under repair (no stock move); a fitted unit is removed first. A checked-out tool is refused, except when it is
    /// scrapped because it was lost while out (<paramref name="forLostTool"/>, 0.41.0): its checkout is closed in the same change.
    /// </summary>
    public static async Task ScrapAsync(CmmsDbContext db, ITenantContext ctx, Asset unit, string? note, DateTimeOffset at, CancellationToken ct, bool forLostTool = false)
    {
        if (!forLostTool) await RefuseWhileOutAsync(db, unit, ct);
        var state = UnitRules.StateOf(unit);
        if (state == UnitState.Scrapped) throw new DomainException("This unit is already scrapped.");
        if (state == UnitState.Fitted) throw new DomainException("Remove the unit first.");
        if (note.Clean() is null) throw new DomainException("Enter why the unit is scrapped.");
        await RefuseOnRepairOrderAsync(db, unit, ct);
        Guid? from = null;
        if (state == UnitState.InStore && unit.StoreId is { } store)
        {
            from = store;
            await Adjust(db, ctx, unit, store, -1, $"Unit {unit.SerialNumber} scrapped", at, ct);
        }
        unit.StoreId = null;
        unit.Status = AssetStatus.Disposed;
        unit.DisposedOn = await ContractEndpoints.TodayAsync(db, ct);
        Move(db, ctx, unit, UnitMovementKind.Scrapped, at, storeId: from, note: note);
    }

    /// <summary>A checked-out tool stays in its store and doesn't move until it is back (0.41.0).</summary>
    private static async Task RefuseWhileOutAsync(CmmsDbContext db, Asset unit, CancellationToken ct)
    {
        if (await FourC.Cmms.Api.Features.Tools.ToolDesk.OpenCheckoutProblemAsync(db, unit.Id, ct) is { } why) throw new DomainException(why);
    }

    /// <summary>A unit already on a machine (at go-live): created fitted to <paramref name="target"/>, with no stock move. Never a tool's (0.41.0).</summary>
    public static async Task<Asset> RegisterFittedAsync(CmmsDbContext db, ITenantContext ctx, Part part, Asset target, string serial, string? note, DateTimeOffset at,
        CancellationToken ct)
    {
        if (part.IsTool) throw new DomainException(ToolRules.NoFit);
        await CheckNewSerialsAsync(db, part, [serial], 1, ct);
        var settings = await SettingsAsync(db, ct);
        var unit = new Asset
        {
            AssetNumber = await AssetEndpoints.NextAssetNumberAsync(db, settings, ct, target.SiteId), Name = part.Name, SiteId = target.SiteId, LocationId = target.LocationId,
            ParentAssetId = target.Id, Status = AssetStatus.Active, PartId = part.Id, SerialNumber = serial, Manufacturer = part.Manufacturer, Model = part.ManufacturerPartNumber,
            PurchasePrice = part.AverageCost, EndOfLifeOn = UnitRules.EndOfLife(DateOf(at), part.UnitLifeMonths), Condition = UnitCondition.New,
        };
        db.Assets.Add(unit);
        Move(db, ctx, unit, UnitMovementKind.Registered, at, assetId: target.Id, note: note);
        return unit;
    }

    /// <summary>An existing asset fitted to another becomes a unit of <paramref name="part"/> (no stock move).</summary>
    public static async Task MakeUnitAsync(CmmsDbContext db, ITenantContext ctx, Asset asset, Part? part, DateTimeOffset at, CancellationToken ct)
    {
        if (asset.PartId is not null) throw new DomainException("This asset is already a unit.");
        if (asset.ParentAssetId is null || asset.Status is AssetStatus.Disposed or AssetStatus.UnderRepair)
            throw new DomainException("Only an asset fitted to another asset can be made a unit.");
        if (asset.SerialNumber.Clean() is not { } serial) throw new DomainException("Give the asset a serial number first.");
        if (part is not { IsSerialTracked: true }) throw new DomainException("Choose a serial-tracked part.");
        if (part.IsTool) throw new DomainException(ToolRules.NoFit); // a fitted asset can't be a tool (0.41.0)
        await CheckNewSerialsAsync(db, part, [serial], 1, ct);
        asset.PartId = part.Id;
        asset.SerialNumber = serial;
        asset.StoreId = null;
        asset.Condition ??= UnitCondition.New;
        Move(db, ctx, asset, UnitMovementKind.Registered, at, assetId: asset.ParentAssetId);
    }
}

