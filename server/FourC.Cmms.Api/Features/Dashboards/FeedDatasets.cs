using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Work;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>A row of a feed dataset: its id, and the number its page ends on (the created time's ticks; 0 where the dataset pages by Id alone).</summary>
public interface IFeedRow
{
    Guid Id { get; }
    long Ticks();
}

/// <summary>Where a page ended: the last row's (ticks, Id), written as base64url of "{ticks}:{guid}". Opaque to callers.</summary>
public readonly record struct FeedCursor(long Ticks, Guid Id)
{
    public string Encode() => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{Ticks}:{Id:D}")));

    public static bool TryParse(string? text, out FeedCursor cursor)
    {
        cursor = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string decoded;
        try { decoded = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(text.Trim())); }
        catch (FormatException) { return false; }
        var colon = decoded.IndexOf(':');
        if (colon < 1 || !long.TryParse(decoded.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParseExact(decoded[(colon + 1)..], "D", out var id)) return false;
        cursor = new FeedCursor(ticks, id);
        return true;
    }
}

/// <summary>What a feed read asks for: rows changed since a time (only where the dataset has a change time), after a cursor, at most <paramref name="Limit"/>.</summary>
public sealed record FeedRequest(DateTimeOffset? Since, FeedCursor? After, int Limit);

public sealed record FeedPage(IReadOnlyList<IFeedRow> Rows, FeedCursor? Next);

/// <summary>What a dataset reads with: the caller's own database context (so their sites apply), their permissions and the KPI service.</summary>
public sealed record FeedContext(CmmsDbContext Db, KpiService Kpis, PermissionService Perms, Guid UserId);

/// <summary>One BI dataset. Its columns are the constructor parameters of its <see cref="Row"/> type, in order, in camelCase.</summary>
public sealed record FeedDataset(string Key, string Permission, bool Modifiable, Type Row, Func<FeedContext, FeedRequest, CancellationToken, Task<FeedPage>> Read)
{
    public IReadOnlyList<string> Columns => FeedDatasets.ShapeOf(Row).Names;
}

// ---- The rows. A row's constructor parameters ARE the dataset's columns: camelCase English, ids, readable names, ISO dates, plain numbers. From 0.36.0 on
// ---- columns may be added at the end but never renamed or removed (Power BI reports are built on them); FeedTests pins each list.

public sealed record WorkOrderRow(Guid Id, string Number, string Title, WorkType Type, WorkPriority Priority, WorkOrderStatus Status, Guid SiteId, string? Site, Guid? LocationId, string? Location,
    Guid? AssetId, string? AssetNumber, string? Asset, Guid? TradeId, string? Trade, Guid? TeamId, string? Team, Guid? PmScheduleId, string? FailureCode, string? RequestedBy, bool AssetWasDown,
    decimal? EstimatedHours, decimal? DowntimeHours, DateOnly? PlannedStart, DateTimeOffset? DueAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, DateTimeOffset? ClosedAt,
    DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt) : IFeedRow
{
    public long Ticks() => CreatedAt.UtcTicks;
}

public sealed record WorkOrderLabourRow(Guid Id, Guid WorkOrderId, string? WorkOrderNumber, Guid? SiteId, string? Site, Guid EmployeeId, string? Employee, DateOnly WorkDate, decimal Hours,
    decimal OvertimeHours, decimal Rate, decimal OvertimeRate, string? Notes, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt) : IFeedRow
{
    public long Ticks() => CreatedAt.UtcTicks;
}

public sealed record WorkOrderPartRow(Guid Id, Guid WorkOrderId, string? WorkOrderNumber, Guid? SiteId, string? Site, Guid PartId, string? PartNumber, string? Part, string? Unit, Guid? StoreId,
    string? Store, decimal Quantity, decimal StagedQuantity, string? Notes, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt) : IFeedRow
{
    public long Ticks() => CreatedAt.UtcTicks;
}

public sealed record AssetRow(Guid Id, string AssetNumber, string Name, AssetStatus Status, Criticality Criticality, Guid SiteId, string? Site, Guid? LocationId, string? Location, Guid? CategoryId,
    string? Category, Guid? ParentAssetId, string? Manufacturer, string? Model, string? SerialNumber, DateOnly? CommissionedOn, DateOnly? DisposedOn, decimal? PurchasePrice, decimal? CurrentValue,
    WarrantyType WarrantyType, DateOnly? WarrantyExpiresOn, Guid? CostCentreId, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt) : IFeedRow
{
    public long Ticks() => CreatedAt.UtcTicks;
}

public sealed record PmScheduleRow(Guid Id, string Code, string Name, bool Active, Guid SiteId, string? Site, Guid? AssetId, string? AssetNumber, string? Asset, Guid? TradeId, string? Trade,
    WorkPriority Priority, PmScheduleType Type, PmBasis Basis, int Frequency, FrequencyUnit Unit, int WorkPeriodDays, int LeadDays, DateOnly StartDate, DateOnly? NextDueDate, DateOnly? LastDueDate,
    DateTimeOffset? LastGeneratedAt, int GenerationCount, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt) : IFeedRow
{
    public long Ticks() => CreatedAt.UtcTicks;
}

/// <summary>A part's balance in a store. <c>Reserved</c> is what open work orders hold, <c>Available</c> is on hand less reserved, <c>Value</c> is the stock valuation report's figure for the line.</summary>
public sealed record StockLevelRow(Guid Id, Guid PartId, string? PartNumber, string? Part, string? Unit, Guid StoreId, string? Store, Guid SiteId, string? Site, string? Bin, decimal MinLevel,
    decimal ReorderLevel, decimal MaxLevel, decimal QuantityOnHand, decimal Reserved, decimal Available, decimal AverageCost, decimal Value) : IFeedRow
{
    public long Ticks() => 0;
}

public sealed record StockTransactionRow(Guid Id, StockTransactionType Type, Guid PartId, string? PartNumber, string? Part, Guid StoreId, string? Store, Guid SiteId, string? Site, decimal Quantity,
    decimal UnitCost, DateOnly Date, Guid? WorkOrderId, Guid? PurchaseOrderId, Guid? SupplierId, Guid? CostCentreId, string? Reference, string? BatchNumber, DateOnly? ExpiryDate, string? CreatedBy,
    DateTimeOffset CreatedAt) : IFeedRow
{
    public long Ticks() => CreatedAt.UtcTicks;
}

public sealed record PurchaseOrderRow(Guid Id, string Number, PurchaseOrderStatus Status, Guid SiteId, string? Site, Guid SupplierId, string? Supplier, DateOnly OrderDate, DateOnly? ExpectedDate,
    string Currency, decimal ExchangeRate, int LineCount, decimal Subtotal, decimal Tax, decimal ShippingCost, decimal Total, decimal TotalInBase, DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt) : IFeedRow
{
    public long Ticks() => CreatedAt.UtcTicks;
}

/// <summary>One KPI's figure for one month ("yyyy-MM"); the value is empty where its report shows no figure.</summary>
public sealed record KpiMonthlyRow(string Month, string Key, string Name, string Unit, decimal? Value) : IFeedRow
{
    Guid IFeedRow.Id => Guid.Empty;
    long IFeedRow.Ticks() => 0;
}

/// <summary>A row type's columns, in constructor order, and how to read each.</summary>
public sealed record RowShape(string[] Names, PropertyInfo[] Properties);

/// <summary>
/// The BI feed's datasets (0.36.0). Each reads through the caller's own database context, so its site and branch filters apply, and needs its own
/// view permission on top of reports.view. Paging is keyset on (created time, Id), or on Id alone where a row has no created time.
/// </summary>
public static class FeedDatasets
{
    public const int MostRows = 5000;
    public const string BadCursor = "The cursor isn't valid. Use the next value from the previous page.";
    public const string BadLimit = "Choose a limit from 1 to 5000.";
    public const string BadFormat = "Choose json or csv.";
    public const string BadSince = "modifiedSince must be a date and time in ISO 8601, such as 2026-12-01T00:00:00Z.";
    public const string NoChangeTime = "This dataset has no change time.";

    private static readonly ConcurrentDictionary<Type, RowShape> Shapes = new();

    /// <summary>The columns of a row type: its constructor's parameters, in order, in camelCase.</summary>
    public static RowShape ShapeOf(Type row) => Shapes.GetOrAdd(row, t =>
    {
        var parameters = t.GetConstructors().Single().GetParameters();
        return new RowShape(parameters.Select(p => char.ToLowerInvariant(p.Name![0]) + p.Name[1..]).ToArray(), parameters.Select(p => t.GetProperty(p.Name!)!).ToArray());
    });

    public static readonly IReadOnlyList<FeedDataset> All =
    [
        new("work-orders", Permissions.WorkOrdersView, true, typeof(WorkOrderRow), WorkOrdersAsync),
        new("work-order-labour", Permissions.WorkOrdersView, true, typeof(WorkOrderLabourRow), LabourAsync),
        new("work-order-parts", Permissions.WorkOrdersView, true, typeof(WorkOrderPartRow), PartsAsync),
        new("assets", Permissions.AssetsView, true, typeof(AssetRow), AssetsAsync),
        new("pm-schedules", Permissions.PmView, true, typeof(PmScheduleRow), PmSchedulesAsync),
        new("stock-levels", Permissions.InventoryView, false, typeof(StockLevelRow), StockLevelsAsync),
        new("stock-transactions", Permissions.InventoryView, true, typeof(StockTransactionRow), StockTransactionsAsync),
        new("purchase-orders", Permissions.PurchasingView, true, typeof(PurchaseOrderRow), PurchaseOrdersAsync),
        new("kpis-monthly", Permissions.ReportsView, false, typeof(KpiMonthlyRow), KpisAsync),
    ];

    /// <summary>Each dataset's ordered column list: the one source of the JSON keys, the CSV header and the docs.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Columns = All.ToDictionary(d => d.Key, d => (IReadOnlyList<string>)ShapeOf(d.Row).Names);

    // ---- paging helpers

    private static DateTimeOffset At(FeedCursor c) => new(c.Ticks, TimeSpan.Zero);

    /// <summary>Rows changed since a time (updated, else created), after a cursor, in (created, Id) order.</summary>
    private static IQueryable<E> Keyset<E>(IQueryable<E> q, FeedRequest r) where E : Entity, IAuditable
    {
        if (r.Since is { } since) q = q.Where(e => (e.UpdatedAt ?? e.CreatedAt) >= since);
        if (r.After is { } c)
        {
            var (at, id) = (At(c), c.Id);
            q = q.Where(e => e.CreatedAt > at || (e.CreatedAt == at && e.Id.CompareTo(id) > 0));
        }
        return q.OrderBy(e => e.CreatedAt).ThenBy(e => e.Id);
    }

    private static FeedPage Trim<R>(List<R> rows, int limit) where R : IFeedRow
    {
        if (rows.Count <= limit) return new(rows.Cast<IFeedRow>().ToList(), null);
        var kept = rows.Take(limit).Cast<IFeedRow>().ToList();
        return new(kept, new FeedCursor(kept[^1].Ticks(), kept[^1].Id));
    }

    private static async Task<FeedPage> PageAsync<E, R>(IQueryable<E> source, FeedRequest r, Expression<Func<E, R>> select, CancellationToken ct) where E : Entity, IAuditable where R : IFeedRow =>
        Trim(await Keyset(source.AsNoTracking(), r).Select(select).Take(r.Limit + 1).ToListAsync(ct), r.Limit);

    /// <summary>One page of entities (for datasets whose names come from lookups), and where it ended.</summary>
    private static async Task<(List<E> Items, FeedCursor? Next)> EntitiesAsync<E>(IQueryable<E> source, FeedRequest r, CancellationToken ct) where E : Entity, IAuditable
    {
        var items = await Keyset(source.AsNoTracking(), r).Take(r.Limit + 1).ToListAsync(ct);
        if (items.Count <= r.Limit) return (items, null);
        items.RemoveAt(items.Count - 1);
        return (items, new FeedCursor(items[^1].CreatedAt.UtcTicks, items[^1].Id));
    }

    // ---- datasets

    private static Task<FeedPage> WorkOrdersAsync(FeedContext c, FeedRequest r, CancellationToken ct) => PageAsync(c.Db.WorkOrders, r, w => new WorkOrderRow(w.Id, w.Number, w.Title, w.Type, w.Priority,
        w.Status, w.SiteId, w.Site!.Name, w.LocationId, w.Location!.Name, w.AssetId, w.Asset!.AssetNumber, w.Asset.Name, w.TradeId, w.Trade!.Name, w.TeamId, w.Team!.Name, w.PmScheduleId,
        w.FailureCode!.Name, w.RequestedBy, w.AssetWasDown, w.EstimatedHours, w.DowntimeHours, w.PlannedStart, w.DueAt, w.StartedAt, w.CompletedAt, w.ClosedAt, w.CreatedAt, w.UpdatedAt), ct);

    private sealed record WorkOrderName(Guid Id, string Number, Guid SiteId, string? Site);

    private static async Task<Dictionary<Guid, WorkOrderName>> WorkOrderNamesAsync(CmmsDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        return wanted.Count == 0 ? [] : await db.WorkOrders.AsNoTracking().Where(w => wanted.Contains(w.Id)).Select(w => new WorkOrderName(w.Id, w.Number, w.SiteId, w.Site!.Name)).ToDictionaryAsync(w => w.Id, ct);
    }

    private static async Task<FeedPage> LabourAsync(FeedContext c, FeedRequest r, CancellationToken ct)
    {
        var (items, next) = await EntitiesAsync(c.Db.WorkOrderLabor, r, ct);
        var orders = await WorkOrderNamesAsync(c.Db, items.Select(l => l.WorkOrderId), ct);
        var employeeIds = items.Select(l => l.EmployeeId).Distinct().ToList();
        var employees = employeeIds.Count == 0 ? [] : await c.Db.Employees.AsNoTracking().Where(e => employeeIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        return new(items.Select(l =>
        {
            orders.TryGetValue(l.WorkOrderId, out var w);
            return new WorkOrderLabourRow(l.Id, l.WorkOrderId, w?.Number, w?.SiteId, w?.Site, l.EmployeeId, employees.GetValueOrDefault(l.EmployeeId), l.WorkDate, l.Hours, l.OvertimeHours, l.Rate,
                l.OvertimeRate, l.Notes, l.CreatedAt, l.UpdatedAt);
        }).Cast<IFeedRow>().ToList(), next);
    }

    private static async Task<FeedPage> PartsAsync(FeedContext c, FeedRequest r, CancellationToken ct)
    {
        var (items, next) = await EntitiesAsync(c.Db.WorkOrderParts, r, ct);
        var orders = await WorkOrderNamesAsync(c.Db, items.Select(p => p.WorkOrderId), ct);
        var partIds = items.Select(p => p.PartId).Distinct().ToList();
        var storeIds = items.Where(p => p.StoreId != null).Select(p => p.StoreId!.Value).Distinct().ToList();
        var parts = partIds.Count == 0 ? [] : await c.Db.Parts.AsNoTracking().Where(p => partIds.Contains(p.Id)).Select(p => new { p.Id, p.PartNumber, p.Name, p.UnitOfMeasure }).ToDictionaryAsync(p => p.Id, ct);
        var stores = storeIds.Count == 0 ? [] : await c.Db.Stores.AsNoTracking().Where(s => storeIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return new(items.Select(p =>
        {
            orders.TryGetValue(p.WorkOrderId, out var w);
            parts.TryGetValue(p.PartId, out var part);
            return new WorkOrderPartRow(p.Id, p.WorkOrderId, w?.Number, w?.SiteId, w?.Site, p.PartId, part?.PartNumber, part?.Name, part?.UnitOfMeasure, p.StoreId,
                p.StoreId is { } s ? stores.GetValueOrDefault(s) : null, p.Quantity, p.StagedQuantity, p.Notes, p.CreatedAt, p.UpdatedAt);
        }).Cast<IFeedRow>().ToList(), next);
    }

    private static Task<FeedPage> AssetsAsync(FeedContext c, FeedRequest r, CancellationToken ct) => PageAsync(c.Db.Assets, r, a => new AssetRow(a.Id, a.AssetNumber, a.Name, a.Status, a.Criticality,
        a.SiteId, a.Site!.Name, a.LocationId, a.Location!.Name, a.CategoryId, a.Category!.Name, a.ParentAssetId, a.Manufacturer, a.Model, a.SerialNumber, a.CommissionedOn, a.DisposedOn,
        a.PurchasePrice, a.CurrentValue, a.WarrantyType, a.WarrantyExpiresOn, a.CostCentreId, a.CreatedAt, a.UpdatedAt), ct);

    private static Task<FeedPage> PmSchedulesAsync(FeedContext c, FeedRequest r, CancellationToken ct)
    {
        var db = c.Db;
        return PageAsync(db.PmSchedules, r, p => new PmScheduleRow(p.Id, p.Code, p.Name, p.IsActive, p.SiteId, p.Site!.Name, p.AssetId, p.Asset!.AssetNumber, p.Asset.Name, p.TradeId,
            db.Trades.Where(t => t.Id == p.TradeId).Select(t => t.Name).FirstOrDefault(), p.Priority, p.Type, p.Basis, p.Frequency, p.Unit, p.WorkPeriodDays, p.LeadDays, p.StartDate, p.NextDueDate,
            p.LastDueDate, p.LastGeneratedAt, p.GenerationCount, p.CreatedAt, p.UpdatedAt), ct);
    }

    private static async Task<FeedPage> StockLevelsAsync(FeedContext c, FeedRequest r, CancellationToken ct)
    {
        var db = c.Db;
        var q = db.StockLevels.AsNoTracking();
        if (r.After is { } cursor) { var id = cursor.Id; q = q.Where(l => l.Id.CompareTo(id) > 0); }
        var found = await q.OrderBy(l => l.Id).Take(r.Limit + 1).Select(l => new
        {
            l.Id, l.PartId, l.Part!.PartNumber, PartName = l.Part.Name, Unit = l.Part.UnitOfMeasure, l.StoreId, StoreName = l.Store!.Name, l.Store.SiteId, Site = l.Store.Site!.Name, l.Bin, l.MinLevel,
            l.ReorderLevel, l.MaxLevel, l.QuantityOnHand, l.Part.AverageCost, l.Part.IsSerialTracked,
            Reserved = db.StockReservations.Where(x => x.PartId == l.PartId && x.StoreId == l.StoreId).Sum(x => (decimal?)x.Reserved) ?? 0,
        }).ToListAsync(ct);
        var more = found.Count > r.Limit;
        var page = found.Take(r.Limit).ToList();
        // A serial part's stock is its units, each at its condition's share of the average cost when conditions are on: what the valuation report does.
        var unitValues = page.Any(l => l.IsSerialTracked) ? await SerialUnits.InStoreValuesAsync(db, ct) : [];
        var rows = page.Select(l => new StockLevelRow(l.Id, l.PartId, l.PartNumber, l.PartName, l.Unit, l.StoreId, l.StoreName, l.SiteId, l.Site, l.Bin, l.MinLevel, l.ReorderLevel, l.MaxLevel,
            l.QuantityOnHand, l.Reserved, l.QuantityOnHand - l.Reserved, l.AverageCost,
            SerialUnits.LineValue(unitValues, l.StoreId, l.PartId, l.IsSerialTracked, l.QuantityOnHand, l.AverageCost))).Cast<IFeedRow>().ToList();
        return new(rows, more ? new FeedCursor(0, rows[^1].Id) : null);
    }

    private static async Task<FeedPage> StockTransactionsAsync(FeedContext c, FeedRequest r, CancellationToken ct)
    {
        var q = c.Db.StockTransactions.AsNoTracking();
        // An append-only ledger: its change time is the time the move was made.
        if (r.Since is { } since) q = q.Where(t => t.CreatedAt >= since);
        if (r.After is { } cursor)
        {
            var (at, id) = (At(cursor), cursor.Id);
            q = q.Where(t => t.CreatedAt > at || (t.CreatedAt == at && t.Id.CompareTo(id) > 0));
        }
        return Trim(await q.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).Select(t => new StockTransactionRow(t.Id, t.Type, t.PartId, t.Part!.PartNumber, t.Part.Name, t.StoreId, t.Store!.Name,
            t.Store.SiteId, t.Store.Site!.Name, t.Quantity, t.UnitCost, t.Date, t.WorkOrderId, t.PurchaseOrderId, t.SupplierId, t.CostCentreId, t.Reference, t.BatchNumber, t.ExpiryDate,
            t.CreatedByName, t.CreatedAt)).Take(r.Limit + 1).ToListAsync(ct), r.Limit);
    }

    private static async Task<FeedPage> PurchaseOrdersAsync(FeedContext c, FeedRequest r, CancellationToken ct)
    {
        var (orders, next) = await EntitiesAsync(c.Db.PurchaseOrders, r, ct);
        var ids = orders.Select(o => o.Id).ToList();
        var lines = (ids.Count == 0 ? [] : await c.Db.PurchaseOrderLines.AsNoTracking().Where(l => ids.Contains(l.PurchaseOrderId)).ToListAsync(ct)).ToLookup(l => l.PurchaseOrderId);
        var supplierIds = orders.Select(o => o.SupplierId).Distinct().ToList();
        var siteIds = orders.Select(o => o.SiteId).Distinct().ToList();
        var suppliers = supplierIds.Count == 0 ? [] : await c.Db.Suppliers.AsNoTracking().Where(s => supplierIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var sites = siteIds.Count == 0 ? [] : await c.Db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return new(orders.Select(o =>
        {
            o.Lines = lines[o.Id].ToList(); // the order's own money rules, as its screen and the reports use them
            return new PurchaseOrderRow(o.Id, o.Number, o.Status, o.SiteId, sites.GetValueOrDefault(o.SiteId), o.SupplierId, suppliers.GetValueOrDefault(o.SupplierId), o.OrderDate, o.ExpectedDate,
                o.Currency, o.ExchangeRate, o.Lines.Count, PurchaseOrderMath.Subtotal(o), PurchaseOrderMath.Tax(o), o.ShippingCost, PurchaseOrderMath.Total(o), PurchaseOrderMath.TotalInBase(o),
                o.CreatedAt, o.UpdatedAt);
        }).Cast<IFeedRow>().ToList(), next);
    }

    /// <summary>
    /// Every KPI the caller may see for the last 24 months, one row per month (oldest first) and KPI, through the same cached
    /// <see cref="KpiService.TrendAsync"/> the trends use, so the feed's figure is the trend's. At most 240 rows; the cursor is a row offset.
    /// </summary>
    private static async Task<FeedPage> KpisAsync(FeedContext c, FeedRequest r, CancellationToken ct)
    {
        const int months = KpiCatalog.MostMonths;
        var today = await ReportPeriods.OrgTodayAsync(c.Db, ct);
        var mine = await c.Perms.GetAsync(c.UserId);
        var defs = KpiCatalog.All.Where(k => mine.Contains(k.Permission)).ToList();
        var values = new Dictionary<string, decimal?[]>();
        foreach (var batch in defs.Chunk(KpiCatalog.MostKeys))
            foreach (var series in (await c.Kpis.TrendAsync(batch.Select(k => k.Key).ToList(), months, null, today, ct)).Series) values[series.Key] = [.. series.Values];
        var names = KpiService.Months(today, months).Select(m => m.From.ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToList();
        // The KPIs' English names, whatever the caller's language: the feed is the same for everyone.
        var all = names.SelectMany((month, i) => defs.Select(d => new KpiMonthlyRow(month, d.Key, d.Name, d.Unit, values[d.Key][i]))).ToList();
        var skip = r.After is { } cursor ? (int)Math.Min(cursor.Ticks, all.Count) : 0;
        var page = all.Skip(skip).Take(r.Limit).Cast<IFeedRow>().ToList();
        return new(page, skip + page.Count < all.Count ? new FeedCursor(skip + page.Count, Guid.Empty) : null);
    }
}
