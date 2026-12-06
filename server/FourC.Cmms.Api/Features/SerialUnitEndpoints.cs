using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace FourC.Cmms.Api.Features;

/// <summary>Serial-numbered parts (0.24.0): switching tracking on, registering, fitting, removing and moving units.</summary>
public static class SerialUnitEndpoints
{
    public sealed record StoreSerials(Guid StoreId, List<string>? Serials);
    public sealed record SerialTrackingInput(bool On, int? UnitLifeMonths, List<StoreSerials>? Stores);
    /// <param name="CountHours">The unit's running hours follow the asset's hours meter (<paramref name="HoursMeterId"/>, or its first one in hours).</param>
    public sealed record FitInput(Guid UnitId, Guid AssetId, bool CountHours = true, Guid? HoursMeterId = null);
    /// <param name="Outcome">Store, Repair or Scrap.</param>
    public sealed record RemoveInput(Guid? WorkOrderId, string? Outcome, Guid? StoreId, string? Note);

    public sealed record StoreMoveInput(Guid? StoreId, string? Note);
    public sealed record NoteInput(string? Note);
    public sealed record BackInput(Guid? StoreId, decimal? Cost, string? Note);
    public sealed record FoundInput(Guid? StoreId, string? Serial, string? Note, string? Condition = null);
    /// <param name="Condition">New, Refurbished or Used (0.34.0).</param>
    public sealed record ConditionInput(string? Condition);
    public sealed record FittedInput(Guid? AssetId, string? Serial, string? Note);
    public sealed record MakeUnitInput(Guid? PartId);

    /// <summary>A unit as the lists show it. <c>State</c>: InStore, Fitted, AtRepair or Scrapped.</summary>
    public sealed record UnitRow(Guid Id, string AssetNumber, string? SerialNumber, Guid? PartId, string? PartNumber, string? PartName, string State,
        Guid? StoreId, string? StoreName, Guid? FittedToId, string? FittedToNumber, string? FittedToName, Guid SiteId, string? SiteName, DateOnly? EndOfLifeOn,
        int RepairCount, decimal RepairCost, string Condition);

    private sealed record UnitBase(Guid Id, string AssetNumber, string? SerialNumber, Guid? PartId, string? PartNumber, string? PartName, string State,
        Guid? StoreId, Guid? FittedToId, Guid SiteId, DateOnly? EndOfLifeOn, int RepairCount, decimal RepairCost, UnitCondition? Condition);

    /// <summary>
    /// Units as the lists show them. The names of their stores, sites and assets are looked up afterwards: an <c>AllSites()</c>
    /// inside the units' own query would lift the site limits from the whole query, units included (0.26.1).
    /// </summary>
    private static async Task<List<UnitRow>> RowsAsync(CmmsDbContext db, IQueryable<Asset> q, CancellationToken ct)
    {
        var rows = await q.Select(a => new UnitBase(
            a.Id, a.AssetNumber, a.SerialNumber, a.PartId,
            db.Parts.Where(p => p.Id == a.PartId).Select(p => p.PartNumber).FirstOrDefault(), db.Parts.Where(p => p.Id == a.PartId).Select(p => p.Name).FirstOrDefault(),
            a.Status == AssetStatus.Disposed ? "Scrapped" : a.Status == AssetStatus.UnderRepair ? "AtRepair" : a.ParentAssetId != null ? "Fitted" : "InStore",
            a.StoreId, a.ParentAssetId, a.SiteId, a.EndOfLifeOn,
            db.UnitMovements.Count(m => m.UnitId == a.Id && m.Kind == UnitMovementKind.BackFromRepair),
            db.UnitMovements.Where(m => m.UnitId == a.Id && m.Kind == UnitMovementKind.BackFromRepair).Sum(m => m.Cost) ?? 0, a.Condition)).ToListAsync(ct);
        var storeIds = rows.Where(r => r.StoreId != null).Select(r => r.StoreId!.Value).Distinct().ToList();
        var parentIds = rows.Where(r => r.FittedToId != null).Select(r => r.FittedToId!.Value).Distinct().ToList();
        var siteIds = rows.Select(r => r.SiteId).Distinct().ToList();
        var stores = await db.Stores.AllSites().AsNoTracking().Where(x => storeIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var parents = await db.Assets.AllSites().AsNoTracking().Where(x => parentIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => new { x.AssetNumber, Name = Bilingual.Pick(x.Name, x.NameAr) }, ct);
        var sites = await db.Sites.AllSites().AsNoTracking().Where(x => siteIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return rows.Select(r => new UnitRow(r.Id, r.AssetNumber, r.SerialNumber, r.PartId, r.PartNumber, r.PartName, r.State,
            r.StoreId, r.StoreId is { } st ? stores.GetValueOrDefault(st) : null,
            r.FittedToId, r.FittedToId is { } f ? parents.GetValueOrDefault(f)?.AssetNumber : null, r.FittedToId is { } f2 ? parents.GetValueOrDefault(f2)?.Name : null,
            r.SiteId, sites.GetValueOrDefault(r.SiteId), r.EndOfLifeOn, r.RepairCount, r.RepairCost, (r.Condition ?? UnitCondition.New).ToString())).ToList();
    }

    private static async Task<Store> StoreAsync(CmmsDbContext db, Guid? id, CancellationToken ct) =>
        id is { } sid ? await db.Stores.FirstOrDefaultAsync(s => s.Id == sid, ct) ?? throw new DomainException("Store not found.") : throw new DomainException("Choose a store.");

    /// <summary>Runs an action on a unit in one transaction and saves.</summary>
    private static async Task<IResult> OnUnitAsync(CmmsDbContext db, Guid id, Func<Asset, CancellationToken, Task> act, CancellationToken ct)
    {
        var unit = await db.Assets.FirstOrDefaultAsync(a => a.Id == id && a.PartId != null, ct);
        if (unit is null) return Results.NotFound();
        await db.InTransactionAsync(async tk =>
        {
            await act(unit, tk);
            await db.SaveChangesAsync(tk);
            return true;
        }, ct);
        return Results.Ok(new { unit.Id });
    }

    private static async Task<Part> SerialPartAsync(CmmsDbContext db, Guid id, CancellationToken ct) =>
        await db.Parts.FirstOrDefaultAsync(p => p.Id == id, ct) is { IsSerialTracked: true } part ? part : throw new DomainException("This part isn't serial-tracked.");

    private static string SerialOf(string? serial) =>
        serial.Clean() is { } s ? s : throw new DomainException("Enter the serial number.");

    /// <summary>The asset a work order is on, or a round's assets.</summary>
    internal static async Task<HashSet<Guid>> WorkOrderAssetsAsync(CmmsDbContext db, WorkOrder wo, CancellationToken ct)
    {
        var ids = await db.WorkOrderAssets.Where(x => x.WorkOrderId == wo.Id).Select(x => x.AssetId).ToListAsync(ct);
        if (wo.AssetId is { } a) ids.Add(a);
        return [.. ids];
    }

    internal static UnitOutcome? OutcomeOf(string? text) =>
        Enum.TryParse<UnitOutcome>(text?.Trim(), ignoreCase: true, out var o) && Enum.IsDefined(o) && !int.TryParse(text, out _) ? o : null;

    private const string ConditionChoice = "Choose the unit's condition.";

    /// <summary>The most units a list answers with.</summary>
    internal const int UnitListCap = 500;

    public static void MapSerialUnitEndpoints(this RouteGroupBuilder api)
    {
        // Serial tracking on an existing part: on, with a serial for each piece in stock; off only when no unit is left.
        api.MapPost("/parts/{id:guid}/serial-tracking", async (Guid id, SerialTrackingInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var part = await db.Parts.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (part is null) return Results.NotFound();
            UnitRules.CheckLife(i.UnitLifeMonths);
            if (!i.On)
            {
                if (await db.Assets.AllSites().AnyAsync(a => a.PartId == id && a.Status != AssetStatus.Disposed, ct))
                    throw new DomainException("This part still has units that aren't scrapped.");
                part.IsSerialTracked = false;
                part.IsTool = false; // a tool needs serial numbers (0.41.0)
                part.UnitLifeMonths = i.UnitLifeMonths;
                await db.SaveChangesAsync(ct);
                return Results.Ok(new { part.Id, part.IsSerialTracked });
            }
            if (part.IsSerialTracked && i.Stores is { Count: > 0 } && i.Stores.Any(st => st.Serials is { Count: > 0 }))
                throw new DomainException("Serial numbers were already switched on for this part by someone else.");
            if (!part.IsSerialTracked)
            {
                if (part.IsShelfItem) throw new DomainException(UnitRules.SerialShelf);
                await KitEndpoints.CheckSwitchAsync(db, part, serial: true, shelf: false, ct); // 0.34.0
                var stores = i.Stores ?? [];
                if (stores.GroupBy(s => s.StoreId).Any(g => g.Count() > 1)) throw new DomainException("Each store can be listed only once.");
                var given = stores.ToDictionary(s => s.StoreId, s => UnitRules.CleanSerials(s.Serials ?? []));
                var attempts = 0;
                var switched = await db.InTransactionAsync(async tk =>
                {
                    // May run again after a dropped connection: start from what is stored, not from what a failed try left in memory.
                    db.ChangeTracker.Clear();
                    // The stock lines first (0.29.1), then the part: a quantity move locks its line before it reads the part, so what is counted here is what stays
                    // (a move under way is waited for; a later one finds the part serial-tracked and is refused) and nobody holds the part while waiting for a line.
                    // (The quantity is read so the row itself is locked, not only an index entry: a move updates the row by its key. Only this organization's lines, by the
                    // (tenant, part, store) index: never a scan of everyone's stock under HOLDLOCK.)
                    var tenant = db.CurrentTenantId ?? throw new DomainException("Part not found.");
                    await db.Database.SqlQuery<decimal>($"SELECT QuantityOnHand AS Value FROM StockLevels WITH (UPDLOCK, HOLDLOCK, INDEX(IX_StockLevels_TenantId_PartId_StoreId)) WHERE TenantId = {tenant} AND PartId = {id}").ToListAsync(tk);
                    var current = await db.Parts.FirstOrDefaultAsync(p => p.Id == id, tk) ?? throw new DomainException("Part not found.");
                    if (current.IsSerialTracked)
                    {
                        // Another request switched it on first: say so rather than drop these serial numbers. (A re-run of this same request after a dropped connection that did commit is a success.)
                        if (attempts++ == 0) throw new DomainException("Serial numbers were already switched on for this part by someone else.");
                        return current;
                    }
                    attempts++;
                    current.UnitLifeMonths = i.UnitLifeMonths;
                    current.IsSerialTracked = true;
                    await db.SaveChangesAsync(tk);
                    await AbcService.ClearAsync(db, id, tk); // a serial part is not classed or counted by class (0.34.0)
                    // Every store holding the part, at every site: a store left without units would be stuck (its stock can't move any more).
                    var levels = await db.StockLevels.AllSites().Where(l => l.PartId == id && l.QuantityOnHand != 0).Select(l => new { l.StoreId, l.QuantityOnHand, l.Store!.Code }).ToListAsync(tk);
                    var visible = await db.Stores.Select(s => s.Id).ToListAsync(tk);
                    if (levels.Any(l => !visible.Contains(l.StoreId))) throw new DomainException("This part has stock at sites you can't see.");
                    foreach (var l in levels)
                        if (l.QuantityOnHand != Math.Floor(l.QuantityOnHand) || given.GetValueOrDefault(l.StoreId)?.Count != (int)l.QuantityOnHand)
                            throw new DomainException($"Enter one serial number for each piece in stock: {l.Code} has {l.QuantityOnHand:0.###}.");
                    var all = levels.SelectMany(l => given[l.StoreId]).ToList();
                    await SerialUnits.CheckNewSerialsAsync(db, current, all, all.Count, tk);
                    foreach (var l in levels)
                    {
                        var store = await db.Stores.AllSites().FirstAsync(s => s.Id == l.StoreId, tk);
                        await SerialUnits.RegisterInStoreAsync(db, ctx, current, store, given[l.StoreId], moveStock: false, "Serial tracking switched on", tk);
                    }
                    await db.SaveChangesAsync(tk);
                    return current;
                }, ct);
                return Results.Ok(new { switched.Id, switched.IsSerialTracked });
            }
            part.UnitLifeMonths = i.UnitLifeMonths;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { part.Id, part.IsSerialTracked });
        }).RequirePermission(Permissions.InventoryManage);

        // ---- Fitting and removing on a work order ----
        api.MapGet("/work-orders/{id:guid}/units", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var wo = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct);
            if (wo is null) return Results.NotFound();
            var assets = await WorkOrderAssetsAsync(db, wo, ct);
            var rows = await db.Assets.AllSites().AsNoTracking()
                .Where(a => a.PartId != null && a.ParentAssetId != null && assets.Contains(a.ParentAssetId.Value) && a.Status != AssetStatus.Disposed && a.Status != AssetStatus.UnderRepair)
                .OrderBy(a => a.AssetNumber).Select(a => new
                {
                    a.Id, a.AssetNumber, a.SerialNumber, a.PartId, PartNumber = db.Parts.Where(p => p.Id == a.PartId).Select(p => p.PartNumber).FirstOrDefault(),
                    PartName = db.Parts.Where(p => p.Id == a.PartId).Select(p => Bilingual.Arabic && p.NameAr != null ? p.NameAr : p.Name).FirstOrDefault(), FittedToId = a.ParentAssetId,
                    Since = db.UnitMovements.Where(m => m.UnitId == a.Id && m.Kind == UnitMovementKind.Fitted).Max(m => (DateTimeOffset?)m.At),
                }).ToListAsync(ct);
            return Results.Ok(rows);
        }).RequirePermission(Permissions.WorkOrdersView);

        api.MapPost("/work-orders/{id:guid}/units/fit", async (Guid id, FitInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            await WorkOrderEndpoints.RequireOpenAsync(db, id, ct);
            var wo = await db.WorkOrders.FirstAsync(w => w.Id == id, ct);
            if (!(await WorkOrderAssetsAsync(db, wo, ct)).Contains(i.AssetId)) throw new DomainException("Choose an asset of this work order.");
            var target = await db.Assets.FirstOrDefaultAsync(a => a.Id == i.AssetId, ct) ?? throw new DomainException("Choose an asset of this work order.");
            var unit = await db.Assets.AllSites().FirstOrDefaultAsync(a => a.Id == i.UnitId && a.PartId != null, ct) ?? throw new DomainException("Choose a unit.");
            await db.InTransactionAsync(async tk =>
            {
                await SerialUnits.FitAsync(db, ctx, unit, target, wo, i.CountHours, i.HoursMeterId, DateTimeOffset.UtcNow, tk);
                await db.SaveChangesAsync(tk);
                return true;
            }, ct);
            return Results.Ok(new { unit.Id });
        }).RequirePermission(Permissions.WorkOrdersExecute).RequirePermission(Permissions.InventoryTransact);

        api.MapPost("/serial-units/{id:guid}/remove", async (Guid id, RemoveInput i, CmmsDbContext db, ITenantContext ctx, HttpContext http, PermissionService perms,
            CancellationToken ct) =>
        {
            var outcome = OutcomeOf(i.Outcome) ?? throw new DomainException("Choose what happens to the unit.");
            // Without a work order, only units the person can see; on a work order, the job's rules decide (its asset may be another branch's).
            var unit = i.WorkOrderId is null
                ? await db.Assets.FirstOrDefaultAsync(a => a.Id == id && a.PartId != null, ct)
                : await db.Assets.AllSites().FirstOrDefaultAsync(a => a.Id == id && a.PartId != null, ct);
            if (unit is null) return Results.NotFound();
            WorkOrder? wo = null;
            if (i.WorkOrderId is { } woId)
            {
                // On a work order: the person works on it, it's open, and the unit is on one of its assets.
                if (!(await perms.GetAsync(Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!))).Contains(Permissions.WorkOrdersExecute)) return Results.Forbid();
                await WorkOrderEndpoints.RequireOpenAsync(db, woId, ct);
                wo = await db.WorkOrders.FirstAsync(w => w.Id == woId, ct);
                if (unit.ParentAssetId is not { } parent || !(await WorkOrderAssetsAsync(db, wo, ct)).Contains(parent))
                    throw new DomainException("This unit isn't fitted to this work order's asset.");
            }
            await db.InTransactionAsync(async tk =>
            {
                await SerialUnits.RemoveAsync(db, ctx, unit, wo, outcome, i.StoreId, i.Note, DateTimeOffset.UtcNow, tk);
                await db.SaveChangesAsync(tk);
                return true;
            }, ct);
            return Results.Ok(new { unit.Id });
        }).RequirePermission(Permissions.InventoryTransact);

        // ---- Unit actions (inventory.transact) ----
        api.MapPost("/serial-units/{id:guid}/transfer", async (Guid id, StoreMoveInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var store = await StoreAsync(db, i.StoreId, ct);
            return await OnUnitAsync(db, id, (u, tk) => SerialUnits.TransferAsync(db, ctx, u, store, i.Note, DateTimeOffset.UtcNow, tk), ct);
        }).RequirePermission(Permissions.InventoryTransact);
        api.MapPost("/serial-units/{id:guid}/send-for-repair", (Guid id, NoteInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
            OnUnitAsync(db, id, (u, tk) => SerialUnits.SendForRepairAsync(db, ctx, u, i.Note, DateTimeOffset.UtcNow, tk), ct)).RequirePermission(Permissions.InventoryTransact);
        api.MapPost("/serial-units/{id:guid}/back-from-repair", async (Guid id, BackInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var store = await StoreAsync(db, i.StoreId, ct);
            return await OnUnitAsync(db, id, (u, tk) => SerialUnits.BackFromRepairAsync(db, ctx, u, store, i.Cost, i.Note, DateTimeOffset.UtcNow, tk), ct);
        }).RequirePermission(Permissions.InventoryTransact);
        api.MapPost("/serial-units/{id:guid}/scrap", (Guid id, NoteInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
            OnUnitAsync(db, id, (u, tk) => SerialUnits.ScrapAsync(db, ctx, u, i.Note, DateTimeOffset.UtcNow, forLostTool: false, tk), ct)).RequirePermission(Permissions.InventoryTransact);

        // A unit's condition by hand (0.34.0): recorded on its history, no stock posted; the unit's value follows the new condition from now on.
        api.MapPut("/serial-units/{id:guid}/condition", async (Guid id, ConditionInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var unit = await db.Assets.FirstOrDefaultAsync(a => a.Id == id && a.PartId != null, ct);
            if (unit is null) return Results.NotFound();
            if (!(await SlaQueries.SettingsAsync(db, ct)).Inventory.TrackUnitCondition) throw new DomainException(UnitConditions.TurnOnFirst);
            var condition = UnitConditions.Parse(i.Condition) ?? throw new DomainException(ConditionChoice);
            if (UnitRules.StateOf(unit) == UnitState.Scrapped) throw new DomainException("This unit is already scrapped.");
            var was = unit.Condition ?? UnitCondition.New;
            if (was != condition)
            {
                unit.Condition = condition;
                SerialUnits.RecordConditionChange(db, ctx, unit, was, condition, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new { unit.Id });
        }).RequirePermission(Permissions.InventoryManage);

        api.MapPost("/parts/{id:guid}/units/found", async (Guid id, FoundInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var part = await SerialPartAsync(db, id, ct);
            var store = await StoreAsync(db, i.StoreId, ct);
            var serial = SerialOf(i.Serial);
            // The condition is read only while conditions are on: with them off the unit is New whatever the request says (0.34.0).
            UnitCondition? condition = null;
            if ((await SlaQueries.SettingsAsync(db, ct)).Inventory.TrackUnitCondition && i.Condition.Clean() is { } named)
                condition = UnitConditions.Parse(named) ?? throw new DomainException(ConditionChoice);
            await SerialUnits.CheckNewSerialsAsync(db, part, [serial], 1, ct);
            var units = await db.InTransactionAsync(async tk =>
            {
                var made = await SerialUnits.RegisterInStoreAsync(db, ctx, part, store, [serial], moveStock: true, i.Note.Clean() ?? "Unit found", tk, condition);
                await db.SaveChangesAsync(tk);
                return made;
            }, ct);
            return Results.Ok(new { units[0].Id });
        }).RequirePermission(Permissions.InventoryTransact);

        api.MapPost("/parts/{id:guid}/units/fitted", async (Guid id, FittedInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var part = await SerialPartAsync(db, id, ct);
            var target = i.AssetId is { } aid ? await db.Assets.FirstOrDefaultAsync(a => a.Id == aid, ct) : null;
            if (target is null) throw new DomainException("Choose the asset it is on.");
            var serial = SerialOf(i.Serial);
            var unit = await db.InTransactionAsync(async tk =>
            {
                var made = await SerialUnits.RegisterFittedAsync(db, ctx, part, target, serial, i.Note, DateTimeOffset.UtcNow, tk);
                await db.SaveChangesAsync(tk);
                return made;
            }, ct);
            return Results.Ok(new { unit.Id });
        }).RequirePermission(Permissions.InventoryTransact);

        api.MapPost("/assets/{id:guid}/make-unit", async (Guid id, MakeUnitInput i, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var asset = await db.Assets.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (asset is null) return Results.NotFound();
            var part = i.PartId is { } pid ? await db.Parts.FirstOrDefaultAsync(p => p.Id == pid, ct) : null;
            await SerialUnits.MakeUnitAsync(db, ctx, asset, part, DateTimeOffset.UtcNow, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { asset.Id });
        }).RequirePermission(Permissions.AssetsEdit);

        // ---- Lists and history ----
        api.MapGet("/serial-units", async (CmmsDbContext db, Guid? partId, string? state, Guid? storeId, Guid? siteId, int? endingWithinDays, string? search, string? condition, CancellationToken ct) =>
        {
            var q = db.Assets.AsNoTracking().Where(a => a.PartId != null);
            // A unit with no condition recorded is New.
            if (UnitConditions.Parse(condition) is { } only) q = only == UnitCondition.New ? q.Where(a => a.Condition == null || a.Condition == UnitCondition.New) : q.Where(a => a.Condition == only);
            if (partId is not null) q = q.Where(a => a.PartId == partId);
            if (storeId is not null) q = q.Where(a => a.StoreId == storeId);
            if (siteId is not null) q = q.Where(a => a.SiteId == siteId);
            q = state?.Trim().ToLowerInvariant() switch
            {
                "instore" => q.Where(a => a.Status != AssetStatus.Disposed && a.Status != AssetStatus.UnderRepair && a.ParentAssetId == null),
                "fitted" => q.Where(a => a.Status != AssetStatus.Disposed && a.Status != AssetStatus.UnderRepair && a.ParentAssetId != null),
                "atrepair" => q.Where(a => a.Status == AssetStatus.UnderRepair),
                "scrapped" => q.Where(a => a.Status == AssetStatus.Disposed),
                "active" => q.Where(a => a.Status != AssetStatus.Disposed),
                _ => q,
            };
            if (endingWithinDays is { } days)
            {
                var limit = (await ContractEndpoints.TodayAsync(db, ct)).AddDays(days);
                q = q.Where(a => a.EndOfLifeOn != null && a.EndOfLifeOn <= limit && a.Status != AssetStatus.Disposed);
            }
            if (search.Clean() is { } t)
                q = q.Where(a => a.SerialNumber!.Contains(t) || a.AssetNumber.Contains(t) || db.Parts.Any(p => p.Id == a.PartId && (p.PartNumber.Contains(t) || p.Name.Contains(t) || p.NameAr!.Contains(t))));
            // Filtered before the cap; the answer says when more matched than it shows (0.26.1).
            var rows = await RowsAsync(db, q.OrderBy(a => a.SerialNumber).Take(UnitListCap + 1), ct);
            return Results.Ok(new { Items = rows.Take(UnitListCap), Capped = rows.Count > UnitListCap });
        }).RequirePermission(Permissions.InventoryView);

        // Pickers open to whoever may do the action, without View inventory (0.26.1): in-store units to fit on a job...
        api.MapGet("/serial-units/to-fit", async (CmmsDbContext db, Guid? partId, Guid? siteId, CancellationToken ct) =>
        {
            // A tool's units are lent out, never fitted (0.41.0).
            var q = db.Assets.AsNoTracking().Where(a => a.PartId != null && a.Status != AssetStatus.Disposed && a.Status != AssetStatus.UnderRepair && a.ParentAssetId == null
                && !db.Parts.Any(p => p.Id == a.PartId && p.IsTool));
            if (partId is not null) q = q.Where(a => a.PartId == partId);
            if (siteId is not null) q = q.Where(a => a.SiteId == siteId);
            return await RowsAsync(db, q.OrderBy(a => a.SerialNumber).Take(UnitListCap), ct);
        }).RequirePermission(Permissions.WorkOrdersExecute).RequirePermission(Permissions.InventoryTransact);
        // ...and units away for repair, for a purchase order's repair line.
        api.MapGet("/serial-units/at-repair", async (CmmsDbContext db, CancellationToken ct) =>
            await RowsAsync(db, db.Assets.AsNoTracking().Where(a => a.PartId != null && a.Status == AssetStatus.UnderRepair).OrderBy(a => a.SerialNumber).Take(UnitListCap), ct))
            .RequirePermission(Permissions.PurchasingCreate);

        api.MapGet("/serial-units/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var r = (await RowsAsync(db, db.Assets.AsNoTracking().Where(a => a.Id == id && a.PartId != null), ct)).FirstOrDefault();
            if (r is null) return Results.NotFound();
            var isTool = await db.Parts.AsNoTracking().AnyAsync(p => p.Id == r.PartId && p.IsTool, ct); // 0.41.0
            var movements = await db.UnitMovements.AsNoTracking().Where(m => m.UnitId == id).OrderByDescending(m => m.At).Select(m => new
            {
                m.Kind, m.At, m.StoreId, StoreName = db.Stores.AllSites().Where(x => x.Id == m.StoreId).Select(x => x.Name).FirstOrDefault(),
                m.AssetId, AssetNumber = db.Assets.AllSites().Where(x => x.Id == m.AssetId).Select(x => x.AssetNumber).FirstOrDefault(),
                AssetName = db.Assets.AllSites().Where(x => x.Id == m.AssetId).Select(x => Bilingual.Arabic && x.NameAr != null ? x.NameAr : x.Name).FirstOrDefault(),
                m.WorkOrderId, WorkOrderNumber = db.WorkOrders.AllSites().Where(x => x.Id == m.WorkOrderId).Select(x => x.Number).FirstOrDefault(),
                m.PurchaseOrderId, PurchaseOrderNumber = db.PurchaseOrders.AllSites().Where(x => x.Id == m.PurchaseOrderId).Select(x => x.Number).FirstOrDefault(),
                m.Outcome, Note = StoredText.Show(m.Note), m.Cost, m.ByName, // CMX's own notes ("Lost while checked out to …", 0.41.0) in the reader's language
            }).ToListAsync(ct);
            return Results.Ok(new
            {
                r.Id, r.AssetNumber, r.SerialNumber, r.PartId, r.PartNumber, r.PartName, r.State, r.StoreId, r.StoreName, r.FittedToId, r.FittedToNumber, r.FittedToName,
                r.SiteId, r.SiteName, r.EndOfLifeOn, r.RepairCount, r.RepairCost, r.Condition, IsTool = isTool, Movements = movements,
            });
        }).RequirePermission(Permissions.InventoryView);

        // The units on an asset now, and those taken off it before.
        api.MapGet("/assets/{id:guid}/fitted-units", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!await db.Assets.AnyAsync(a => a.Id == id, ct)) return Results.NotFound(); // site limits (0.26.1)
            var now = await db.Assets.AllSites().AsNoTracking()
                .Where(a => a.ParentAssetId == id && a.PartId != null && a.Status != AssetStatus.Disposed && a.Status != AssetStatus.UnderRepair).OrderBy(a => a.AssetNumber)
                .Select(a => new
                {
                    UnitId = a.Id, a.AssetNumber, a.SerialNumber, PartName = db.Parts.Where(p => p.Id == a.PartId).Select(p => Bilingual.Arabic && p.NameAr != null ? p.NameAr : p.Name).FirstOrDefault(),
                    Since = db.UnitMovements.Where(m => m.UnitId == a.Id && m.AssetId == id && (m.Kind == UnitMovementKind.Fitted || m.Kind == UnitMovementKind.Registered))
                        .Max(m => (DateTimeOffset?)m.At),
                }).ToListAsync(ct);
            var removed = await db.UnitMovements.AsNoTracking().Where(m => m.AssetId == id && m.Kind == UnitMovementKind.Removed).OrderByDescending(m => m.At).Take(200).ToListAsync(ct);
            var unitIds = removed.Select(m => m.UnitId).Distinct().ToList();
            var units = await db.Assets.AllSites().AsNoTracking().Where(a => unitIds.Contains(a.Id))
                .Select(a => new { a.Id, a.AssetNumber, a.SerialNumber, PartName = db.Parts.Where(p => p.Id == a.PartId).Select(p => Bilingual.Arabic && p.NameAr != null ? p.NameAr : p.Name).FirstOrDefault() }).ToDictionaryAsync(a => a.Id, ct);
            var fits = await db.UnitMovements.AsNoTracking()
                .Where(m => m.AssetId == id && unitIds.Contains(m.UnitId) && (m.Kind == UnitMovementKind.Fitted || m.Kind == UnitMovementKind.Registered)).ToListAsync(ct);
            var before = removed.Where(m => units.ContainsKey(m.UnitId)).Select(m => new
            {
                m.UnitId, units[m.UnitId].AssetNumber, units[m.UnitId].SerialNumber, units[m.UnitId].PartName,
                From = fits.Where(f => f.UnitId == m.UnitId && f.At <= m.At).Max(f => (DateTimeOffset?)f.At), To = m.At, m.Outcome,
            }).ToList();
            return Results.Ok(new { Now = now, Before = before });
        }).RequirePermission(Permissions.AssetsView);
    }

    /// <summary>
    /// Serial numbers for a receipt of <paramref name="pieces"/> pieces of a serial part: whole pieces, one serial each, all new.
    /// <paramref name="prefix"/> names the order line on a multi-line receipt ("Line 2: ").
    /// </summary>
    internal static async Task<IReadOnlyList<string>> ReceiptSerialsAsync(CmmsDbContext db, Part part, decimal pieces, List<string>? serials, CancellationToken ct, string? prefix = null)
    {
        try
        {
            if (pieces != Math.Floor(pieces) || pieces <= 0) throw new DomainException("Serial parts are received in whole pieces.");
            var clean = UnitRules.CleanSerials(serials ?? []);
            await SerialUnits.CheckNewSerialsAsync(db, part, clean, (int)pieces, ct);
            return clean;
        }
        catch (DomainException e) when (prefix is not null) { throw new DomainException(prefix + e.Message); }
    }
}
