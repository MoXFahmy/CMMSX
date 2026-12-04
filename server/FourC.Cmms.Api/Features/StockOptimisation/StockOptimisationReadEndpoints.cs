using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.StockOptimisation;

/// <summary>
/// What the person asked the recommendation list to hold (0.38.0): the one filter behind the list, its totals, its Excel file, proposing a change and
/// the report. <see cref="Sort"/> is "excess" (excess value, highest first), "stockouts" (the biggest drop in stock-outs a year first) or "part".
/// <see cref="ChangesOnly"/> keeps the rows with numbers whose recommended four differ from the level's live four.
/// </summary>
public sealed record StockFilter(Guid? SiteId, Guid? StoreId, Criticality? Class, StockKind? Kind, bool? CriticalSpare, string? Search, bool ChangesOnly, string Sort = "excess");

/// <summary>A level's four numbers: minimum, re-order level, maximum and re-order quantity.</summary>
public sealed record StockFour(decimal Min, decimal Reorder, decimal Max, decimal ReorderQuantity);

/// <summary>
/// One line of the recommendation list: the stored recommendation (<see cref="Id"/>) of one store level (<see cref="StockLevelId"/>), the level's live
/// four and on hand, and the names a reader sees. <see cref="Recommended"/> is null when the kind gives no numbers. <see cref="MonthlyUse"/> is the
/// daily use × 30.4375, to 2 places.
/// </summary>
public record StockRow
{
    public Guid Id { get; init; }
    public Guid StockLevelId { get; init; }
    public Guid PartId { get; init; }
    public string PartNumber { get; init; } = "";
    public string PartName { get; init; } = "";
    public Guid StoreId { get; init; }
    public string StoreName { get; init; } = "";
    public Guid SiteId { get; init; }
    public string SiteName { get; init; } = "";
    public StockKind Kind { get; init; }
    public Criticality Class { get; init; }
    public decimal ServiceLevel { get; init; }
    public decimal MonthlyUse { get; init; }
    public decimal LeadTimeDays { get; init; }
    public LeadTimeSource LeadTimeSource { get; init; }
    public int LeadTimeSamples { get; init; }
    public StockFour Current { get; init; } = new(0m, 0m, 0m, 0m);
    public StockFour? Recommended { get; init; }
    public decimal ValueBefore { get; init; }
    public decimal ValueAfter { get; init; }
    public decimal? StockoutsBefore { get; init; }
    public decimal? StockoutsAfter { get; init; }
    public decimal ExcessValue { get; init; }
    public decimal OnHand { get; init; }
    public DateOnly? LastUseOn { get; init; }
    public bool IsCriticalSpare { get; init; }
    public bool IsCovered { get; init; }
}

/// <summary>One level's trace: its row, the counted months, the newest delivery times (at most 24, newest first) and the "why" lines, all from the stored facts.</summary>
public sealed record StockDetail : StockRow
{
    public StockDetail(StockRow row) : base(row) { }
    public IReadOnlyList<MonthUse> Months { get; init; } = [];
    public IReadOnlyList<int> LeadSamples { get; init; } = [];
    public IReadOnlyList<WhyLine> Why { get; init; } = [];
}

/// <summary>The whole filter's figures: values and stock-outs before and after, the excess value, how many rows would change, and the count of each kind (every kind, 0 included).</summary>
public sealed record StockTotals(decimal ValueBefore, decimal ValueAfter, decimal StockoutsBefore, decimal StockoutsAfter, decimal Excess, int ToChange, IReadOnlyDictionary<StockKind, int> ByKind);

/// <summary>One "why these levels" line: a key the web words in English or Arabic, and the values it fills in (numbers as invariant text).</summary>
public sealed record WhyLine(string Key, IReadOnlyDictionary<string, string> Values);

/// <summary>Another store where a slow line's part had use in the window: where it can be moved to.</summary>
public sealed record SlowUsedIn(Guid StoreId, string StoreName, string SiteName);

/// <summary>One line of the slow list (design §5): value is on hand × the cost the calculation used, to 2 places.</summary>
public sealed record SlowRow(Guid Id, Guid StockLevelId, Guid PartId, string PartNumber, string PartName, Guid StoreId, string StoreName, Guid SiteId, string SiteName, StockKind Kind,
    decimal OnHand, decimal Value, DateOnly? LastUseOn, IReadOnlyList<SlowUsedIn> UsedIn);

/// <summary>One page of the slow list: the number of lines and their value at risk over the whole list (to 2 places), and this page's lines.</summary>
public sealed record SlowPage(int Total, decimal Value, IReadOnlyList<SlowRow> Rows);

/// <summary>A store on a critical spare's site and what it holds.</summary>
public sealed record SpareStore(Guid StoreId, string StoreName, decimal OnHand);

/// <summary>One critical spare on one of its covered sites, with the names a reader sees.</summary>
public sealed record CriticalSpareView(Guid PartId, string PartNumber, string PartName, Guid SiteId, string SiteName, IReadOnlyList<SpareStore> Stores, decimal OnHand,
    decimal RequiredMinimum, CriticalSpareStatus Status, string ClassRule, IReadOnlyList<string> ProtectedAssets, int ProtectedAssetCount, decimal LeadTimeDays, LeadTimeSource LeadTimeSource);

/// <summary>
/// Reading the stored stock-level recommendations (0.38.0): the list with its totals, one level's trace, the slow list, the critical-spares check and the
/// Excel file, plus Recalculate now. Everything reads through the person's own site limits (the recommendations are filtered by their store); the facts
/// that span the organization (lead-time samples, "used in" stores, protected assets) come from the stored facts or the service, never from the
/// reader's sites alone.
/// </summary>
public static class StockOptimisationReadEndpoints
{
    internal const string SortMessage = "Choose a sort from the list.";
    internal const int MaxPageSize = 100;
    internal const int MaxExport = 5000;
    private const int Chunk = 1000;
    private static readonly string[] Sorts = ["excess", "stockouts", "part"];
    private static readonly JsonSerializerOptions FactsJson = new(JsonSerializerDefaults.Web);

    // ---------------- The one filter and sort ----------------

    /// <summary>The recommendations that match <paramref name="f"/> (no order).</summary>
    internal static IQueryable<StockRecommendation> Filtered(CmmsDbContext db, StockFilter f)
    {
        // Only rows of parts the reader can still see (a part removed since the last run drops out until the next).
        var q = db.StockRecommendations.AsNoTracking().Where(r => db.Parts.Any(p => p.Id == r.PartId));
        if (f.SiteId is { } site) q = q.Where(r => db.Stores.Any(s => s.Id == r.StoreId && s.SiteId == site));
        if (f.StoreId is { } store) q = q.Where(r => r.StoreId == store);
        if (f.Class is { } cls) q = q.Where(r => r.Class == cls);
        if (f.Kind is { } kind) q = q.Where(r => r.Kind == kind);
        if (f.CriticalSpare is { } spare) q = q.Where(r => r.IsCriticalSpare == spare);
        if (f.Search.Clean() is { } term)
            q = q.Where(r => db.Parts.Any(p => p.Id == r.PartId && (p.PartNumber.Contains(term) || p.Name.Contains(term) || (p.NameAr != null && p.NameAr.Contains(term)))));
        if (f.ChangesOnly) q = q.Where(Differs(db));
        return q;
    }

    /// <summary>A row with numbers whose recommended four differ from its level's live four.</summary>
    internal static Expression<Func<StockRecommendation, bool>> Differs(CmmsDbContext db) => r => r.MinLevel != null
        && db.StockLevels.Any(l => l.Id == r.StockLevelId
            && (l.MinLevel != r.MinLevel || l.ReorderLevel != r.ReorderLevel || l.MaxLevel != r.MaxLevel || l.ReorderQuantity != r.ReorderQuantity));

    /// <summary>The filter and its sort; ties by part number, store code and id. A sort outside the three is refused.</summary>
    internal static IQueryable<StockRecommendation> Query(CmmsDbContext db, StockFilter f)
    {
        var sort = (f.Sort.Clean() ?? "excess").ToLowerInvariant();
        if (!Sorts.Contains(sort)) throw new DomainException(SortMessage);
        var q = Filtered(db, f);
        Expression<Func<StockRecommendation, string?>> partNumber = r => db.Parts.Where(p => p.Id == r.PartId).Select(p => p.PartNumber).FirstOrDefault();
        Expression<Func<StockRecommendation, string?>> storeCode = r => db.Stores.Where(s => s.Id == r.StoreId).Select(s => s.Code).FirstOrDefault();
        var ordered = sort switch
        {
            "stockouts" => q.OrderByDescending(r => (r.StockoutsBefore ?? 0m) - (r.StockoutsAfter ?? 0m)).ThenBy(partNumber),
            "part" => q.OrderBy(partNumber),
            _ => q.OrderByDescending(r => r.ExcessValue).ThenBy(partNumber),
        };
        return ordered.ThenBy(storeCode).ThenBy(r => r.Id);
    }

    /// <summary>The whole filter's totals (not the page's).</summary>
    internal static async Task<(int Total, StockTotals Totals)> TotalsAsync(CmmsDbContext db, StockFilter f, CancellationToken ct)
    {
        var q = Filtered(db, f);
        var kinds = await q.GroupBy(r => r.Kind).Select(g => new
        {
            Kind = g.Key, Count = g.Count(), ValueBefore = g.Sum(r => r.ValueBefore), ValueAfter = g.Sum(r => r.ValueAfter),
            StockoutsBefore = g.Sum(r => r.StockoutsBefore ?? 0m), StockoutsAfter = g.Sum(r => r.StockoutsAfter ?? 0m), Excess = g.Sum(r => r.ExcessValue),
        }).ToListAsync(ct);
        var toChange = await q.Where(Differs(db)).CountAsync(ct);
        var byKind = Enum.GetValues<StockKind>().ToDictionary(k => k, k => kinds.Where(x => x.Kind == k).Sum(x => x.Count));
        return (kinds.Sum(x => x.Count), new StockTotals(Math.Round(kinds.Sum(x => x.ValueBefore), 2), Math.Round(kinds.Sum(x => x.ValueAfter), 2),
            Math.Round(kinds.Sum(x => x.StockoutsBefore), 1), Math.Round(kinds.Sum(x => x.StockoutsAfter), 1), Math.Round(kinds.Sum(x => x.Excess), 2), toChange, byKind));
    }

    /// <summary>The rows of <paramref name="q"/>, in its order, with the level's live figures and the names (the part's in the reader's language).</summary>
    internal static async Task<List<StockRow>> RowsAsync(CmmsDbContext db, IQueryable<StockRecommendation> q, CancellationToken ct)
    {
        var data = await q.Select(r => new
        {
            r.Id, r.StockLevelId, r.PartId, r.StoreId, r.Kind, r.Class, r.ServiceLevel, r.DailyUse, r.LeadTimeDays, r.LeadTimeSource, r.LeadTimeSamples,
            r.MinLevel, r.ReorderLevel, r.MaxLevel, r.ReorderQuantity, r.ValueBefore, r.ValueAfter, r.StockoutsBefore, r.StockoutsAfter, r.ExcessValue,
            r.LastUseOn, r.IsCriticalSpare, r.IsCovered,
            PartNumber = db.Parts.Where(p => p.Id == r.PartId).Select(p => p.PartNumber).FirstOrDefault(),
            PartName = db.Parts.Where(p => p.Id == r.PartId).Select(p => p.Name).FirstOrDefault(),
            PartNameAr = db.Parts.Where(p => p.Id == r.PartId).Select(p => p.NameAr).FirstOrDefault(),
            StoreName = db.Stores.Where(s => s.Id == r.StoreId).Select(s => s.Name).FirstOrDefault(),
            SiteId = db.Stores.Where(s => s.Id == r.StoreId).Select(s => s.SiteId).FirstOrDefault(),
            SiteName = db.Stores.Where(s => s.Id == r.StoreId).Select(s => s.Site!.Name).FirstOrDefault(),
            LevelMin = db.StockLevels.Where(l => l.Id == r.StockLevelId).Select(l => l.MinLevel).FirstOrDefault(),
            LevelReorder = db.StockLevels.Where(l => l.Id == r.StockLevelId).Select(l => l.ReorderLevel).FirstOrDefault(),
            LevelMax = db.StockLevels.Where(l => l.Id == r.StockLevelId).Select(l => l.MaxLevel).FirstOrDefault(),
            LevelReorderQuantity = db.StockLevels.Where(l => l.Id == r.StockLevelId).Select(l => l.ReorderQuantity).FirstOrDefault(),
            OnHand = db.StockLevels.Where(l => l.Id == r.StockLevelId).Select(l => l.QuantityOnHand).FirstOrDefault(),
        }).ToListAsync(ct);
        return data.Select(r => new StockRow
        {
            Id = r.Id, StockLevelId = r.StockLevelId, PartId = r.PartId, PartNumber = r.PartNumber ?? "", PartName = Bilingual.Pick(r.PartName ?? "", r.PartNameAr),
            StoreId = r.StoreId, StoreName = r.StoreName ?? "", SiteId = r.SiteId, SiteName = r.SiteName ?? "", Kind = r.Kind, Class = r.Class, ServiceLevel = r.ServiceLevel,
            MonthlyUse = MonthlyUse(r.DailyUse), LeadTimeDays = r.LeadTimeDays, LeadTimeSource = r.LeadTimeSource, LeadTimeSamples = r.LeadTimeSamples,
            Current = new StockFour(r.LevelMin, r.LevelReorder, r.LevelMax, r.LevelReorderQuantity),
            Recommended = r.MinLevel is { } min ? new StockFour(min, r.ReorderLevel ?? 0m, r.MaxLevel ?? 0m, r.ReorderQuantity ?? 0m) : null,
            ValueBefore = r.ValueBefore, ValueAfter = r.ValueAfter, StockoutsBefore = r.StockoutsBefore, StockoutsAfter = r.StockoutsAfter, ExcessValue = r.ExcessValue,
            OnHand = r.OnHand, LastUseOn = r.LastUseOn, IsCriticalSpare = r.IsCriticalSpare, IsCovered = r.IsCovered,
        }).ToList();
    }

    internal static decimal MonthlyUse(decimal dailyUse) => Math.Round(dailyUse * 30.4375m, 2);

    /// <summary>A stored row's facts (written by the service, camelCase).</summary>
    internal static StockFacts FactsOf(string json) => JsonSerializer.Deserialize<StockFacts>(json, FactsJson)
        ?? throw new InvalidOperationException("A stock recommendation has no facts.");

    // ---------------- Excel ----------------

    private sealed record ExportRow(string PartNumber, string Part, string Store, string Site, string Kind, Criticality Class, decimal ServiceLevel, decimal MonthlyUse,
        decimal LeadTimeDays, LeadTimeSource LeadTimeFrom, decimal MinNow, decimal ReorderNow, decimal MaxNow, decimal ReorderQuantityNow, decimal? MinRecommended,
        decimal? ReorderRecommended, decimal? MaxRecommended, decimal? ReorderQuantityRecommended, decimal OnHand, decimal ValueNow, decimal ValueAfter, decimal? StockoutsNow,
        decimal? StockoutsAfter, decimal Excess, DateOnly? LastUse, bool CriticalSpare);

    /// <summary>
    /// The list as Excel, in the list's order, at most <paramref name="most"/> rows (5,000; tests pass less). A cut file carries the truncation header, as
    /// every list's export does.
    /// </summary>
    internal static async Task<IResult> ExcelAsync(HttpContext http, CmmsDbContext db, StockFilter f, CancellationToken ct, int most = MaxExport)
    {
        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(settings.TimeZone ?? "UTC", out var found) ? found : TimeZoneInfo.Utc;
        var rows = await RowsAsync(db, Query(db, f).Take(most + 1), ct);
        if (rows.Count > most)
        {
            http.Response.Headers[ListExport.TruncatedHeader] = "true";
            rows = rows.Take(most).ToList();
        }
        // The kind in the screen's words, as the report says it.
        var export = rows.Select(r => (object)new ExportRow(r.PartNumber, r.PartName, r.StoreName, r.SiteName, Translator.T(StockOptimisationReports.KindWord(r.Kind)), r.Class,
            r.ServiceLevel, r.MonthlyUse, r.LeadTimeDays, r.LeadTimeSource, r.Current.Min, r.Current.Reorder, r.Current.Max, r.Current.ReorderQuantity, r.Recommended?.Min,
            r.Recommended?.Reorder, r.Recommended?.Max, r.Recommended?.ReorderQuantity, r.OnHand, r.ValueBefore, r.ValueAfter, r.StockoutsBefore, r.StockoutsAfter,
            r.ExcessValue, r.LastUseOn, r.IsCriticalSpare)).ToList();
        IReadOnlyList<ExportColumn> columns =
        [
            new("partNumber", Translator.T("Part no.")), new("part", Translator.T("Part")), new("store", Translator.T("Store")), new("site", Translator.T("Site")),
            new("kind", Translator.T("Kind")), new("class", Translator.T("Class")), new("serviceLevel", Translator.T("Service level (%)")),
            new("monthlyUse", Translator.T("Use a month")), new("leadTimeDays", Translator.T("Lead time (days)")), new("leadTimeFrom", Translator.T("Lead time from")),
            new("minNow", Translator.T("Minimum now")), new("reorderNow", Translator.T("Re-order level now")), new("maxNow", Translator.T("Maximum now")),
            new("reorderQuantityNow", Translator.T("Re-order quantity now")), new("minRecommended", Translator.T("Recommended minimum")),
            new("reorderRecommended", Translator.T("Recommended re-order level")), new("maxRecommended", Translator.T("Recommended maximum")),
            new("reorderQuantityRecommended", Translator.T("Recommended re-order quantity")), new("onHand", Translator.T("On hand")),
            new("valueNow", Translator.T("Stock value now")), new("valueAfter", Translator.T("Stock value after")),
            new("stockoutsNow", Translator.T("Stock-outs a year now")), new("stockoutsAfter", Translator.T("Stock-outs a year after")),
            new("excess", Translator.T("Excess value")), new("lastUse", Translator.T("Last use")), new("criticalSpare", Translator.T("Critical spare")),
        ];
        var bytes = TableExport.Xlsx(Translator.T("Stock levels"), columns, TableExport.Rows(export, columns, tz, settings));
        return Results.File(bytes, ListExport.XlsxType, $"stock-levels-{DateTime.UtcNow:yyyyMMdd-HHmm}.xlsx");
    }

    // ---------------- The slow list ----------------

    /// <summary>The cost a stored row's money figures use (the one fact the slow list's order and totals need).</summary>
    private sealed record FactCost(decimal UnitCost);

    private static decimal CostOf(string facts) => (JsonSerializer.Deserialize<FactCost>(facts, FactsJson)
        ?? throw new InvalidOperationException("A stock recommendation has no facts.")).UnitCost;

    /// <summary>
    /// Design §5: levels whose kind is SlowMoving or Obsolete, plus any other level whose last use is at least SlowMovingDays before its calculation,
    /// with stock on hand. Covered levels of critical spares (insurance) and serial-tracked parts are never on it. By value at risk, highest first
    /// (then part number, store code, id). Every line's value is read for the order and the totals; names and "used in" only for the page's lines.
    /// </summary>
    internal static async Task<SlowPage> SlowAsync(CmmsDbContext db, int page, int pageSize, CancellationToken ct)
    {
        var settings = await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct);
        var slowDays = (settings.Stock ?? new()).SlowMovingDays;
        var all = (await db.StockRecommendations.AsNoTracking()
            .Where(r => !r.IsCovered && db.Parts.Any(p => p.Id == r.PartId && !p.IsSerialTracked))
            .Where(r => r.Kind == StockKind.SlowMoving || r.Kind == StockKind.Obsolete || (r.LastUseOn != null && r.LastUseOn <= r.CalculatedOn.AddDays(-slowDays)))
            .Where(r => db.StockLevels.Any(l => l.Id == r.StockLevelId && l.QuantityOnHand > 0m))
            .Select(r => new
            {
                r.Id, r.Facts,
                PartNumber = db.Parts.Where(p => p.Id == r.PartId).Select(p => p.PartNumber).FirstOrDefault(),
                StoreCode = db.Stores.Where(s => s.Id == r.StoreId).Select(s => s.Code).FirstOrDefault(),
                OnHand = db.StockLevels.Where(l => l.Id == r.StockLevelId).Select(l => l.QuantityOnHand).FirstOrDefault(),
            }).ToListAsync(ct))
            .Select(r => (r.Id, r.OnHand, Value: Math.Round(r.OnHand * CostOf(r.Facts), 2), PartNumber: r.PartNumber ?? "", StoreCode: r.StoreCode ?? ""))
            .OrderByDescending(x => x.Value).ThenBy(x => x.PartNumber, StringComparer.Ordinal).ThenBy(x => x.StoreCode, StringComparer.Ordinal).ThenBy(x => x.Id)
            .ToList();
        var value = Math.Round(all.Sum(x => x.Value), 2);
        var lines = all.Skip((int)Math.Min((long)(page - 1) * pageSize, int.MaxValue)).Take(pageSize).ToList();
        if (lines.Count == 0) return new SlowPage(all.Count, value, []);

        var ids = lines.Select(x => x.Id).ToList();
        var named = await db.StockRecommendations.AsNoTracking().Where(r => ids.Contains(r.Id))
            .Select(r => new
            {
                r.Id, r.StockLevelId, r.PartId, r.StoreId, r.Kind, r.LastUseOn, r.Facts,
                PartName = db.Parts.Where(p => p.Id == r.PartId).Select(p => p.Name).FirstOrDefault(),
                PartNameAr = db.Parts.Where(p => p.Id == r.PartId).Select(p => p.NameAr).FirstOrDefault(),
                StoreName = db.Stores.Where(s => s.Id == r.StoreId).Select(s => s.Name).FirstOrDefault(),
                SiteId = db.Stores.Where(s => s.Id == r.StoreId).Select(s => s.SiteId).FirstOrDefault(),
                SiteName = db.Stores.Where(s => s.Id == r.StoreId).Select(s => s.Site!.Name).FirstOrDefault(),
            }).ToDictionaryAsync(r => r.Id, ct);
        // A line replaced by a calculation between the two reads is left out of this page rather than shown half named.
        var rows = lines.Where(x => named.ContainsKey(x.Id)).Select(x =>
        {
            var r = named[x.Id];
            var facts = FactsOf(r.Facts);
            return new SlowRow(r.Id, r.StockLevelId, r.PartId, x.PartNumber, Bilingual.Pick(r.PartName ?? "", r.PartNameAr), r.StoreId, r.StoreName ?? "", r.SiteId,
                r.SiteName ?? "", r.Kind, x.OnHand, x.Value, r.LastUseOn, facts.UsedIn.Select(u => new SlowUsedIn(u.StoreId, u.StoreName, u.SiteName)).ToList());
        }).ToList();
        return new SlowPage(all.Count, value, rows);
    }

    // ---------------- The critical-spares check ----------------

    /// <summary>The service's rows for the reader's sites, with the part, store and site names the reader sees.</summary>
    internal static async Task<List<CriticalSpareView>> CriticalSparesAsync(CmmsDbContext db, IReadOnlyList<Guid>? siteIds, IServiceProvider sp, Guid? siteId, CancellationToken ct)
    {
        var rows = await StockOptimisationService.CriticalSparesAsync(sp, db.CurrentTenantId!.Value, siteIds, siteId, ct);
        if (rows.Count == 0) return [];
        var parts = new Dictionary<Guid, (string Number, string Name)>();
        foreach (var chunk in rows.Select(r => r.PartId).Distinct().Chunk(Chunk))
            foreach (var p in await db.Parts.AsNoTracking().Where(p => chunk.Contains(p.Id)).Select(p => new { p.Id, p.PartNumber, p.Name, p.NameAr }).ToListAsync(ct))
                parts[p.Id] = (p.PartNumber, Bilingual.Pick(p.Name, p.NameAr));
        var stores = await db.Stores.AsNoTracking().Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var sites = await db.Sites.AsNoTracking().Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return rows.Select(r =>
        {
            var (number, name) = parts.TryGetValue(r.PartId, out var part) ? part : ("", "");
            var held = r.Stores.Select(s => new SpareStore(s.StoreId, stores.GetValueOrDefault(s.StoreId, ""), s.OnHand)).ToList();
            return new CriticalSpareView(r.PartId, number, name, r.SiteId, sites.GetValueOrDefault(r.SiteId, ""), held, r.OnHand, r.RequiredMinimum, r.Status, r.ClassRule,
                r.ProtectedAssets, r.ProtectedAssetCount, r.LeadTimeDays, r.LeadTimeSource);
        }).ToList();
    }

    // ---------------- Routes ----------------

    private static StockFilter Filter(Guid? siteId, Guid? storeId, Criticality? cls, StockKind? kind, bool? criticalSpare, string? search, bool? changesOnly, string? sort) =>
        new(siteId, storeId, cls, kind, criticalSpare, search, changesOnly ?? false, sort.Clean() ?? "excess");

    public static void MapStockOptimisationReadEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/stock-optimisation").WithTags("Stock optimisation");

        g.MapGet("/", async (Guid? siteId, Guid? storeId, [FromQuery(Name = "class")] Criticality? cls, StockKind? kind, bool? criticalSpare, string? search, bool? changesOnly,
            string? sort, int? page, int? pageSize, CmmsDbContext db, CancellationToken ct) =>
        {
            var f = Filter(siteId, storeId, cls, kind, criticalSpare, search, changesOnly, sort);
            var size = Math.Clamp(pageSize ?? MaxPageSize, 1, MaxPageSize);
            var number = Math.Max(1, page ?? 1);
            var sorted = Query(db, f);
            var (total, totals) = await TotalsAsync(db, f, ct);
            var rows = await RowsAsync(db, sorted.Skip((number - 1) * size).Take(size), ct);
            return Results.Ok(new { total, totals, rows });
        }).RequirePermission(Permissions.InventoryView);

        g.MapGet("/slow", async (int? page, int? pageSize, CmmsDbContext db, CancellationToken ct) =>
            Results.Ok(await SlowAsync(db, Math.Max(1, page ?? 1), Math.Clamp(pageSize ?? MaxPageSize, 1, MaxPageSize), ct))).RequirePermission(Permissions.InventoryView);

        g.MapGet("/critical-spares", async (Guid? siteId, CmmsDbContext db, ITenantContext ctx, IServiceProvider sp, CancellationToken ct) =>
            Results.Ok(await CriticalSparesAsync(db, ctx.SiteIds, sp, siteId, ct))).RequirePermission(Permissions.InventoryView);

        g.MapGet("/{stockLevelId:guid}", async (Guid stockLevelId, CmmsDbContext db, CancellationToken ct) =>
        {
            var rec = await db.StockRecommendations.AsNoTracking().FirstOrDefaultAsync(r => r.StockLevelId == stockLevelId, ct);
            if (rec is null) return Results.NotFound();
            var row = (await RowsAsync(db, db.StockRecommendations.AsNoTracking().Where(r => r.Id == rec.Id), ct)).FirstOrDefault();
            if (row is null) return Results.NotFound();
            var facts = FactsOf(rec.Facts);
            return Results.Ok(new StockDetail(row)
            {
                Months = facts.Months, LeadSamples = facts.LeadSamples.Take(StockOptimisationService.LeadSamplesShown).ToList(), Why = StockWhy.Lines(rec, facts),
            });
        }).RequirePermission(Permissions.InventoryView);

        // Recalculate now: the whole organization, in the request; refused with 409 while another calculation runs (no wait).
        g.MapPost("/recalculate", async (CmmsDbContext db, IServiceProvider sp, CancellationToken ct) =>
            Results.Ok(await StockOptimisationService.RecalculateOrgAsync(sp, db.CurrentTenantId!.Value, DateTimeOffset.UtcNow, ct, TimeSpan.Zero)))
            .RequirePermission(Permissions.InventoryManage);

        api.MapGet("/stock-optimisation.xlsx", (Guid? siteId, Guid? storeId, [FromQuery(Name = "class")] Criticality? cls, StockKind? kind, bool? criticalSpare, string? search,
            bool? changesOnly, string? sort, HttpContext http, CmmsDbContext db, CancellationToken ct) =>
            ExcelAsync(http, db, Filter(siteId, storeId, cls, kind, criticalSpare, search, changesOnly, sort), ct))
            .RequirePermission(Permissions.InventoryView).WithTags("Stock optimisation");
    }
}

/// <summary>
/// The "why these levels" lines of one recommendation (0.38.0), as keys and values the web words in English or Arabic (and the AI prompt reads).
/// Everything comes from the stored row and its facts, so the lines explain the numbers as they were worked out.
/// </summary>
internal static class StockWhy
{
    internal static IReadOnlyList<WhyLine> Lines(StockRecommendation r, StockFacts f)
    {
        switch (r.Kind)
        {
            case StockKind.New:
                return [Line("tooSoon", ("kind", r.Kind.ToString()))];
            case StockKind.NotEnoughHistory:
                return [Demand(r, f), Line("tooSoon", ("kind", r.Kind.ToString()))];
            case StockKind.SlowMoving or StockKind.Obsolete or StockKind.NoUse:
                return [Line("stop", ("kind", r.Kind.ToString()))];
            case StockKind.CriticalInsurance:
                return [ServiceLevel(r, f), Line("insurance", ("n", Num(r.MinLevel ?? f.CriticalSpareMinimum)))];
        }

        // Regular and Sporadic: demand, lead time, service level, the insurance floor of a covered level, the order rule and the pack.
        var lines = new List<WhyLine> { Demand(r, f) };
        if (r.Kind == StockKind.Sporadic) lines.Add(Line("sporadic", ("monthsWithUse", Num(f.MonthsWithUse))));
        lines.Add(r.LeadTimeSource == LeadTimeSource.Actual
            ? Line("leadActual", ("days", Num(r.LeadTimeDays)), ("samples", Num(r.LeadTimeSamples)))
            : Line("leadPlanned", ("days", Num(r.LeadTimeDays)), ("source", r.LeadTimeSource.ToString())));
        lines.Add(ServiceLevel(r, f));
        if (r.IsCovered) lines.Add(Line("floor", ("n", Num(f.CriticalSpareMinimum))));
        lines.Add(f.OrderRule == "eoq"
            ? Line("eoq", ("orderingCost", Num(f.OrderingCost ?? 0m)), ("holdingRate", Num(f.HoldingRatePercent)))
            : Line("cover", ("days", Num(f.OrderCoverDays))));
        if (f.PackSize is { } size && size > 0m && r.ReorderQuantity is { } quantity)
            lines.Add(Line("pack", ("size", Num(size)), ("packs", Num(quantity / size))));
        return lines;
    }

    private static WhyLine Demand(StockRecommendation r, StockFacts f) =>
        Line("demand", ("perMonth", Num(StockOptimisationReadEndpoints.MonthlyUse(r.DailyUse))), ("months", Num(f.Months.Count)));

    /// <summary>
    /// The service level and where the class came from. For a critical spare, the protected assets (up to 5) and how many more; for a part whose
    /// class an ordinary asset set, that asset; otherwise none.
    /// </summary>
    private static WhyLine ServiceLevel(StockRecommendation r, StockFacts f)
    {
        var (assets, more) = r.IsCriticalSpare
            ? (string.Join(", ", f.ProtectedAssets), Math.Max(0, f.ProtectedAssetCount - f.ProtectedAssets.Count))
            : f.ClassRule == "asset" ? (f.ClassAsset ?? "", 0) : ("", 0);
        return Line("serviceLevel", ("percent", Num(r.ServiceLevel)), ("class", r.Class.ToString()), ("rule", f.ClassRule), ("assets", assets), ("more", Num(more)));
    }

    private static WhyLine Line(string key, params (string Name, string Value)[] values) =>
        new(key, values.ToDictionary(v => v.Name, v => v.Value));

    private static string Num(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);
}
