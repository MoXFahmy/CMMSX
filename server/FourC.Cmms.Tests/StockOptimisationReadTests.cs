using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.38.0 Task 4: reading the stored recommendations (the list with its totals, one level's trace, the slow list, the critical-spares check and the
/// Excel file), Recalculate now, and the stock settings. Calculations run at 00:30 in Cairo on 1 Dec 2026 (30 Nov in UTC): the window is Dec 2025 to Nov 2026.
/// </summary>
public class StockOptimisationReadTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 22, 30, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly JsonSerializerOptions FactsJson = new(JsonSerializerDefaults.Web);

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    /// <summary>The window's first days, Dec 2025 to Nov 2026.</summary>
    private static List<DateOnly> Window() => Enumerable.Range(0, 12).Select(i => D(2025, 12, 1).AddMonths(i)).ToList();

    private static readonly decimal[] Use = [5, 3, 4, 6, 2, 5, 4, 3, 5, 4, 6, 3];

    private sealed record W(Loop.Org O, Guid SiteB, Guid StoreA, Guid StoreB)
    {
        public HttpClient C => O.Admin;
        public Guid Tenant => O.Tenant;
        public Guid SiteA => O.Site;
    }

    private sealed record Lv(Guid Store, decimal Min = 0, decimal Reorder = 0, decimal Max = 0, decimal Rq = 0);

    /// <summary>An organization on Cairo time with two sites: store A on the first ("Site"), store B on the second ("Other site").</summary>
    private async Task<W> SetupAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(o.Admin, s => s["timeZone"] = "Africa/Cairo");
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var a = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SA", name = "Store A", siteId = o.Site })));
        var b = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SB", name = "Store B", siteId = siteB })));
        return new W(o, siteB, a, b);
    }

    private static async Task<Guid> PartAsync(W w, string no, Lv[] levels, bool critical = false, int? leadTimeDays = null, bool serial = false) =>
        Id(await Ok(await w.C.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10m, leadTimeDays, isCritical = critical, isShelfItem = false, allowNegativeStock = false,
            isSerialTracked = serial ? true : (bool?)null,
            levels = levels.Select(l => new { storeId = l.Store, bin = (string?)null, minLevel = l.Min, reorderLevel = l.Reorder, maxLevel = l.Max, reorderQuantity = l.Rq }),
        })));

    /// <summary>Posts through the ledger, in order, as the organization.</summary>
    private async Task PostAsync(W w, params StockPost[] posts)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(w.Tenant);
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
        foreach (var p in posts) await StockLedger.PostAsync(db, ctx, p);
    }

    private static StockPost Open(Guid part, Guid store, decimal qty, DateOnly date) => new(StockTransactionType.Adjustment, part, store, qty, date);
    private static StockPost Issue(Guid part, Guid store, decimal qty, DateOnly date) => new(StockTransactionType.Issue, part, store, qty, date);
    private static StockPost Deliver(Guid part, Guid store, decimal qty, DateOnly date, Guid supplier, Guid po, Guid line) =>
        new(StockTransactionType.Receipt, part, store, qty, date, UnitCost: 8m, SupplierId: supplier, PurchaseOrderId: po, PurchaseOrderLineId: line);

    /// <summary>Held since 15 Oct 2025, with an issue on the 10th of every window month: Regular.</summary>
    private Task RegularAsync(W w, Guid part, Guid store) =>
        PostAsync(w, [Open(part, store, 60, D(2025, 10, 15)), .. Window().Select((m, i) => Issue(part, store, Use[i], m.AddDays(9)))]);

    /// <summary>Held since 1 Jun 2024 and last used on 1 Mar 2025, 640 days before 1 Dec 2026: SlowMoving, 8 on hand.</summary>
    private Task SlowAsync(W w, Guid part, Guid store, decimal opened = 10) => PostAsync(w, Open(part, store, opened, D(2024, 6, 1)), Issue(part, store, 2, D(2025, 3, 1)));

    /// <summary>Held since 1 Jan 2024 and last used on 1 Nov 2024, 760 days before 1 Dec 2026: Obsolete, 8 on hand.</summary>
    private Task ObsoleteAsync(W w, Guid part, Guid store) => PostAsync(w, Open(part, store, 10, D(2024, 1, 1)), Issue(part, store, 2, D(2024, 11, 1)));

    /// <summary>Held since 15 Oct 2025 and used from Dec 2025 to Apr 2026 only (last on 10 Apr, 235 days before 1 Dec): Regular, 40 on hand.</summary>
    private Task UsedLongAgoAsync(W w, Guid part, Guid store) =>
        PostAsync(w, [Open(part, store, 50, D(2025, 10, 15)), .. Window().Take(5).Select(m => Issue(part, store, 2, m.AddDays(9)))]);

    private Task<T> InDbAsync<T>(Func<CmmsDbContext, Task<T>> work) => DbAsync(fx, work);

    private Task<Guid> SupplierAsync(W w) => InDbAsync(async db =>
    {
        var s = new Supplier { TenantId = w.Tenant, Code = "SUP", Name = "Acme" };
        db.Suppliers.Add(s);
        await db.SaveChangesAsync();
        return s.Id;
    });

    private Task<(Guid Po, Guid Line)> OrderAsync(W w, string number, Guid supplier, Guid part, Guid store, Guid site, DateOnly ordered) => InDbAsync(async db =>
    {
        var po = new PurchaseOrder
        {
            TenantId = w.Tenant, Number = number, SiteId = site, SupplierId = supplier, OrderDate = ordered,
            Lines = [new PurchaseOrderLine { LineNumber = 1, PartId = part, Description = "Part", Quantity = 100, UnitPrice = 8m, StoreId = store }],
        };
        db.PurchaseOrders.Add(po);
        await db.SaveChangesAsync();
        return (po.Id, po.Lines[0].Id);
    });

    /// <summary>An asset on <paramref name="site"/> that lists <paramref name="part"/> in its spare parts.</summary>
    private Task<Guid> AssetAsync(W w, string number, Guid site, Criticality level, Guid part) => InDbAsync(async db =>
    {
        var a = new Asset { TenantId = w.Tenant, AssetNumber = number, Name = number, SiteId = site, Criticality = level };
        db.Assets.Add(a);
        db.AssetParts.Add(new AssetPart { TenantId = w.Tenant, AssetId = a.Id, PartId = part, Quantity = 1 });
        await db.SaveChangesAsync();
        return a.Id;
    });

    /// <summary>Serial units of <paramref name="part"/> sitting in <paramref name="store"/>, one per status.</summary>
    private Task UnitsAsync(W w, Guid part, Guid store, Guid site, params AssetStatus[] statuses) => InDbAsync(async db =>
    {
        var i = 0;
        foreach (var status in statuses)
            db.Assets.Add(new Asset { TenantId = w.Tenant, AssetNumber = $"U-{part:N}-{++i}", Name = "Unit", SiteId = site, PartId = part, StoreId = store, Status = status, SerialNumber = $"SN{i}" });
        return await db.SaveChangesAsync();
    });

    private Task StockSettingsAsync(W w, Action<StockSettings> change) => InDbAsync(async db =>
    {
        var t = await db.Tenants.SingleAsync(x => x.Id == w.Tenant);
        var copy = JsonSerializer.Deserialize<TenantSettings>(JsonSerializer.Serialize(t.Settings, Json), Json)!;
        change(copy.Stock);
        t.Settings = copy;
        return await db.SaveChangesAsync();
    });

    private async Task<StockRun> RecalcAsync(W w)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        return await StockOptimisationService.RecalculateOrgAsync(scope.ServiceProvider, w.Tenant, Now, default);
    }

    private Task<StockRecommendation> RowAsync(Guid part, Guid store) =>
        InDbAsync(db => db.StockRecommendations.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.PartId == part && r.StoreId == store));

    private Task<List<StockRecommendation>> RowsAsync(W w) =>
        InDbAsync(db => db.StockRecommendations.IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == w.Tenant).ToListAsync());

    private static StockFacts FactsOf(StockRecommendation row) => JsonSerializer.Deserialize<StockFacts>(row.Facts, FactsJson)!;

    private static List<JsonElement> RowsOf(JsonElement page) => [.. page.GetProperty("rows").EnumerateArray()];
    private static List<JsonElement> Items(JsonElement array) => [.. array.EnumerateArray()];
    private static string? S(JsonElement e, string name) => e.GetProperty(name).GetString();
    private static decimal M(JsonElement e, string name) => e.GetProperty(name).GetDecimal();
    private static Guid G(JsonElement e, string name) => e.GetProperty(name).GetGuid();
    private static List<string?> Numbers(IEnumerable<JsonElement> rows) => rows.Select(r => S(r, "partNumber")).ToList();
    private static (decimal?, decimal?, decimal?, decimal?) Four(JsonElement e) => (M(e, "min"), M(e, "reorder"), M(e, "max"), M(e, "reorderQuantity"));
    private static (decimal?, decimal?, decimal?, decimal?) Four(StockRecommendation r) => (r.MinLevel, r.ReorderLevel, r.MaxLevel, r.ReorderQuantity);

    private static IReadOnlyList<IReadOnlyList<object?>> Sheet(byte[] bytes) => SpreadsheetReader.Read(new MemoryStream(bytes), "x.xlsx").Sheets[0].Rows;

    [SkippableFact]
    public async Task List_totals_cover_the_whole_filter_not_the_page()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var reg = await PartAsync(w, "P-REG", [new(w.StoreA, 2, 5, 25, 20)]);
        var young = await PartAsync(w, "P-NEW", [new(w.StoreA, 1, 2, 10, 8)]);
        var stop = await PartAsync(w, "P-STOP", [new(w.StoreA)]);
        var old = await PartAsync(w, "P-OLD", [new(w.StoreA, 1, 2, 5, 3)]);
        await RegularAsync(w, reg, w.StoreA);
        await SlowAsync(w, stop, w.StoreA);
        await ObsoleteAsync(w, old, w.StoreA);
        await RecalcAsync(w);

        var stored = await RowsAsync(w);
        var numbers = new Dictionary<Guid, string> { [reg] = "P-REG", [young] = "P-NEW", [stop] = "P-STOP", [old] = "P-OLD" };
        StockRecommendation Of(Guid part) => stored.Single(r => r.PartId == part);
        Assert.Equal([StockKind.Regular, StockKind.New, StockKind.SlowMoving, StockKind.Obsolete], new[] { reg, young, stop, old }.Select(p => Of(p).Kind));

        // One row on the page; the count and the totals are the whole filter's.
        var page = await Ok(await w.C.GetAsync("/api/stock-optimisation?sort=part&pageSize=1&page=2"));
        Assert.Equal(4, page.GetProperty("total").GetInt32());
        Assert.Equal("P-OLD", S(Assert.Single(RowsOf(page)), "partNumber"));
        var totals = page.GetProperty("totals");
        Assert.Equal(stored.Sum(r => r.ValueBefore), M(totals, "valueBefore"));
        Assert.Equal(stored.Sum(r => r.ValueAfter), M(totals, "valueAfter"));
        Assert.Equal(stored.Sum(r => r.StockoutsBefore ?? 0m), M(totals, "stockoutsBefore"));
        Assert.Equal(stored.Sum(r => r.StockoutsAfter ?? 0m), M(totals, "stockoutsAfter"));
        Assert.Equal(stored.Sum(r => r.ExcessValue), M(totals, "excess"));
        // P-REG's and P-OLD's recommendations differ from their levels; P-STOP's stop numbers equal its zeros; P-NEW has none.
        Assert.Equal(2, totals.GetProperty("toChange").GetInt32());
        var byKind = totals.GetProperty("byKind");
        Assert.Equal(Enum.GetNames<StockKind>().Order(), byKind.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal((1, 1, 1, 1, 0), (byKind.GetProperty("Regular").GetInt32(), byKind.GetProperty("New").GetInt32(), byKind.GetProperty("SlowMoving").GetInt32(),
            byKind.GetProperty("Obsolete").GetInt32(), byKind.GetProperty("Sporadic").GetInt32()));

        // Every row carries the recommendation's id and its level's id.
        var all = RowsOf(await Ok(await w.C.GetAsync("/api/stock-optimisation?sort=part")));
        Assert.Equal(["P-NEW", "P-OLD", "P-REG", "P-STOP"], Numbers(all));
        foreach (var r in all)
            Assert.Equal(stored.Single(x => x.Id == G(r, "id")).StockLevelId, G(r, "stockLevelId"));
        var regRow = all[2];
        var regStored = Of(reg);
        Assert.Equal((regStored.Id, regStored.StockLevelId, reg), (G(regRow, "id"), G(regRow, "stockLevelId"), G(regRow, "partId")));
        Assert.Equal(("Part P-REG", w.StoreA, "Store A", w.SiteA, "Site"), (S(regRow, "partName"), G(regRow, "storeId"), S(regRow, "storeName"), G(regRow, "siteId"), S(regRow, "siteName")));
        Assert.Equal(("Regular", "Medium", 95m, "Default"), (S(regRow, "kind"), S(regRow, "class"), M(regRow, "serviceLevel"), S(regRow, "leadTimeSource")));
        Assert.Equal(Math.Round(regStored.DailyUse * 30.4375m, 2), M(regRow, "monthlyUse"));
        Assert.Equal((regStored.LeadTimeDays, regStored.LeadTimeSamples), (M(regRow, "leadTimeDays"), regRow.GetProperty("leadTimeSamples").GetInt32()));
        Assert.Equal(((decimal?)2, (decimal?)5, (decimal?)25, (decimal?)20), Four(regRow.GetProperty("current")));
        Assert.Equal(Four(regStored), Four(regRow.GetProperty("recommended")));
        Assert.Equal((regStored.ValueBefore, regStored.ValueAfter, regStored.ExcessValue), (M(regRow, "valueBefore"), M(regRow, "valueAfter"), M(regRow, "excessValue")));
        Assert.Equal((regStored.StockoutsBefore, regStored.StockoutsAfter), (M(regRow, "stockoutsBefore"), (decimal?)M(regRow, "stockoutsAfter")));
        Assert.Equal(60m - Use.Sum(), M(regRow, "onHand"));
        Assert.Equal("2026-11-10", S(regRow, "lastUseOn"));
        Assert.Equal((false, false), (regRow.GetProperty("isCriticalSpare").GetBoolean(), regRow.GetProperty("isCovered").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, all[0].GetProperty("recommended").ValueKind); // P-NEW: too soon to recommend

        // The totals follow the filter.
        var slowOnly = await Ok(await w.C.GetAsync("/api/stock-optimisation?kind=SlowMoving"));
        Assert.Equal((1, 0), (slowOnly.GetProperty("total").GetInt32(), slowOnly.GetProperty("totals").GetProperty("toChange").GetInt32()));
        Assert.Equal(Of(stop).ValueBefore, M(slowOnly.GetProperty("totals"), "valueBefore"));
        var changes = await Ok(await w.C.GetAsync("/api/stock-optimisation?changesOnly=true&sort=part"));
        Assert.Equal(["P-OLD", "P-REG"], Numbers(RowsOf(changes)));
        Assert.Equal((2, 2), (changes.GetProperty("total").GetInt32(), changes.GetProperty("totals").GetProperty("toChange").GetInt32()));
        async Task<int> Count(string query) => (await Ok(await w.C.GetAsync($"/api/stock-optimisation{query}"))).GetProperty("total").GetInt32();
        Assert.Equal(1, await Count("?search=reg"));
        Assert.Equal(1, await Count("?search=Part%20P-OLD"));
        Assert.Equal((4, 0), (await Count("?class=Medium"), await Count("?class=Critical")));
        Assert.Equal((0, 4), (await Count("?criticalSpare=true"), await Count("?criticalSpare=false")));
        Assert.Equal((4, 0), (await Count($"?storeId={w.StoreA}"), await Count($"?storeId={w.StoreB}")));
        Assert.Equal((4, 0), (await Count($"?siteId={w.SiteA}"), await Count($"?siteId={w.SiteB}")));

        // The sorts: excess value (the default), stock-out reduction, part; ties by part number.
        var byExcess = stored.OrderByDescending(r => r.ExcessValue).ThenBy(r => numbers[r.PartId], StringComparer.Ordinal).Select(r => (string?)numbers[r.PartId]).ToList();
        Assert.Equal(byExcess, Numbers(RowsOf(await Ok(await w.C.GetAsync("/api/stock-optimisation?sort=excess")))));
        Assert.Equal(byExcess, Numbers(RowsOf(await Ok(await w.C.GetAsync("/api/stock-optimisation")))));
        var byStockouts = stored.OrderByDescending(r => (r.StockoutsBefore ?? 0m) - (r.StockoutsAfter ?? 0m)).ThenBy(r => numbers[r.PartId], StringComparer.Ordinal)
            .Select(r => (string?)numbers[r.PartId]).ToList();
        Assert.Equal(byStockouts, Numbers(RowsOf(await Ok(await w.C.GetAsync("/api/stock-optimisation?sort=stockouts")))));
        Assert.Contains("Choose a sort from the list.", await Bad(await w.C.GetAsync("/api/stock-optimisation?sort=cheapest")));
    }

    [SkippableFact]
    public async Task Site_limited_storekeeper_sees_only_their_stores()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var both = await PartAsync(w, "K-BOTH", [new(w.StoreA, 2, 5, 25, 20), new(w.StoreB, 2, 5, 25, 20)]);
        await RegularAsync(w, both, w.StoreA);
        await RegularAsync(w, both, w.StoreB);
        var slow = await PartAsync(w, "K-SLOW", [new(w.StoreA), new(w.StoreB)]);
        await SlowAsync(w, slow, w.StoreA);
        await SlowAsync(w, slow, w.StoreB);
        // Held on both sites but listed only on a Critical asset on site B: covered on B alone.
        var onlyB = await PartAsync(w, "K-BCRIT", [new(w.StoreA), new(w.StoreB)]);
        await AssetAsync(w, "B-CRIT", w.SiteB, Criticality.Critical, onlyB);
        // Marked critical: covered wherever it has a level.
        var flag = await PartAsync(w, "K-FLAG", [new(w.StoreA), new(w.StoreB)], critical: true);
        await RecalcAsync(w);
        var stored = await RowsAsync(w);
        var mine = stored.Where(r => r.StoreId == w.StoreA).ToList();
        Assert.Equal(8, stored.Count);
        var keeper = (await UserAsync(fx, w.C, "Maintenance Manager", [w.SiteA])).Client;

        // The list and its totals: store A only.
        var list = await Ok(await keeper.GetAsync("/api/stock-optimisation"));
        Assert.Equal(mine.Count, list.GetProperty("total").GetInt32());
        Assert.All(RowsOf(list), r => Assert.Equal(w.StoreA, G(r, "storeId")));
        var totals = list.GetProperty("totals");
        Assert.Equal((mine.Sum(r => r.ValueBefore), mine.Sum(r => r.ValueAfter), mine.Sum(r => r.ExcessValue)), (M(totals, "valueBefore"), M(totals, "valueAfter"), M(totals, "excess")));
        Assert.Equal(mine.Sum(r => r.StockoutsBefore ?? 0m), M(totals, "stockoutsBefore"));
        Assert.Equal(mine.Count, totals.GetProperty("byKind").EnumerateObject().Sum(k => k.Value.GetInt32()));
        Assert.Equal(0, (await Ok(await keeper.GetAsync($"/api/stock-optimisation?siteId={w.SiteB}"))).GetProperty("total").GetInt32());
        Assert.Equal(0, (await Ok(await keeper.GetAsync($"/api/stock-optimisation?storeId={w.StoreB}"))).GetProperty("total").GetInt32());
        Assert.Equal(stored.Count, (await Ok(await w.C.GetAsync("/api/stock-optimisation"))).GetProperty("total").GetInt32()); // the administrator sees both

        // One level's trace: theirs, not the other site's.
        Assert.Equal(HttpStatusCode.NotFound, (await keeper.GetAsync($"/api/stock-optimisation/{(await RowAsync(both, w.StoreB)).StockLevelId}")).StatusCode);
        await Ok(await keeper.GetAsync($"/api/stock-optimisation/{(await RowAsync(both, w.StoreA)).StockLevelId}"));

        // The slow list.
        var slowPage = await Ok(await keeper.GetAsync("/api/stock-optimisation/slow"));
        Assert.Equal([(slow, w.StoreA)], RowsOf(slowPage).Select(r => (G(r, "partId"), G(r, "storeId"))));
        Assert.Equal((1, M(RowsOf(slowPage)[0], "value")), (slowPage.GetProperty("total").GetInt32(), M(slowPage, "value"))); // the totals are theirs too
        var everySlow = await Ok(await w.C.GetAsync("/api/stock-optimisation/slow"));
        Assert.Equal((2, 2), (RowsOf(everySlow).Count, everySlow.GetProperty("total").GetInt32()));

        // Critical spares: no row for the part covered only on site B, and the flagged part on site A only.
        var spares = Items(await Ok(await keeper.GetAsync("/api/stock-optimisation/critical-spares")));
        Assert.Equal([(flag, w.SiteA)], spares.Select(r => (G(r, "partId"), G(r, "siteId"))));
        Assert.Empty(Items(await Ok(await keeper.GetAsync($"/api/stock-optimisation/critical-spares?siteId={w.SiteB}"))));
        var all = Items(await Ok(await w.C.GetAsync("/api/stock-optimisation/critical-spares")));
        Assert.Equal([(onlyB, w.SiteB), (flag, w.SiteA), (flag, w.SiteB)], all.Select(r => (G(r, "partId"), G(r, "siteId"))));

        // Excel.
        var sheet = Sheet(await (await keeper.GetAsync("/api/stock-optimisation.xlsx")).Content.ReadAsByteArrayAsync());
        var store = sheet[0].ToList().IndexOf("Store");
        Assert.Equal(mine.Count, sheet.Count - 1);
        Assert.All(sheet.Skip(1), r => Assert.Equal("Store A", r[store]));
        var kindColumn = sheet[0].ToList().IndexOf("Kind");
        Assert.Contains("Critical spare (insurance)", sheet.Skip(1).Select(r => (string?)r[kindColumn])); // the screen's word for the kind
    }

    [SkippableFact]
    public async Task Critical_spares_rows_per_covered_site_with_status()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        await StockSettingsAsync(w, s => s.CriticalSpareMinimum = 2);
        var ok = await PartAsync(w, "C-OK", [new(w.StoreA)], critical: true, leadTimeDays: 12);
        var low = await PartAsync(w, "C-LOW", [new(w.StoreA)], critical: true);
        var none = await PartAsync(w, "C-NONE", [new(w.StoreA)], critical: true);
        // Serial-tracked: its units in stock count (not the one under repair, not the disposed one).
        var serial = await PartAsync(w, "C-SER", [new(w.StoreA)], critical: true, serial: true);
        await UnitsAsync(w, serial, w.StoreA, w.SiteA, AssetStatus.InStorage, AssetStatus.InStorage, AssetStatus.UnderRepair, AssetStatus.Disposed);
        // Listed on a Critical asset on site A, held on both sites: covered on A only.
        var byAsset = await PartAsync(w, "C-ASSET", [new(w.StoreA), new(w.StoreB)]);
        await AssetAsync(w, "A-CRIT", w.SiteA, Criticality.Critical, byAsset);
        await PostAsync(w, Open(ok, w.StoreA, 3, D(2026, 1, 1)), Open(low, w.StoreA, 1, D(2026, 1, 1)), Open(byAsset, w.StoreA, 5, D(2026, 1, 1)), Open(byAsset, w.StoreB, 4, D(2026, 1, 1)));
        await RecalcAsync(w);

        var rows = Items(await Ok(await w.C.GetAsync("/api/stock-optimisation/critical-spares")));
        Assert.Equal(["C-ASSET", "C-LOW", "C-NONE", "C-OK", "C-SER"], Numbers(rows));
        Assert.All(rows, r => Assert.Equal((w.SiteA, "Site", 2m), (G(r, "siteId"), S(r, "siteName"), M(r, "requiredMinimum"))));
        JsonElement Row(string no) => rows.Single(r => S(r, "partNumber") == no);
        (Guid, string?, decimal) Store(JsonElement s) => (G(s, "storeId"), S(s, "storeName"), M(s, "onHand"));

        var held = Row("C-OK");
        Assert.Equal((ok, "Part C-OK", "Ok", 3m), (G(held, "partId"), S(held, "partName"), S(held, "status"), M(held, "onHand")));
        Assert.Equal([(w.StoreA, "Store A", 3m)], Items(held.GetProperty("stores")).Select(Store));
        Assert.Equal(("flag", 0), (S(held, "classRule"), held.GetProperty("protectedAssetCount").GetInt32())); // marked critical, on no asset
        Assert.Empty(Items(held.GetProperty("protectedAssets")));
        Assert.Equal((12m, "Part"), (M(held, "leadTimeDays"), S(held, "leadTimeSource")));

        Assert.Equal(("BelowMinimum", 1m), (S(Row("C-LOW"), "status"), M(Row("C-LOW"), "onHand")));
        Assert.Equal(("NoneHeld", 0m), (S(Row("C-NONE"), "status"), M(Row("C-NONE"), "onHand")));
        Assert.Equal(("Default", 30m), (S(Row("C-NONE"), "leadTimeSource"), M(Row("C-NONE"), "leadTimeDays")));

        var units = Row("C-SER");
        Assert.Equal(("Ok", 2m), (S(units, "status"), M(units, "onHand")));
        Assert.Equal([(w.StoreA, "Store A", 2m)], Items(units.GetProperty("stores")).Select(Store));

        var asset = Row("C-ASSET");
        Assert.Equal(("Ok", 5m, "asset", 1), (S(asset, "status"), M(asset, "onHand"), S(asset, "classRule"), asset.GetProperty("protectedAssetCount").GetInt32()));
        Assert.Equal(["A-CRIT"], Items(asset.GetProperty("protectedAssets")).Select(a => a.GetString()));
        Assert.Equal([(w.StoreA, "Store A", 5m)], Items(asset.GetProperty("stores")).Select(Store)); // store B is on a site it does not cover

        Assert.Empty(Items(await Ok(await w.C.GetAsync($"/api/stock-optimisation/critical-spares?siteId={w.SiteB}"))));
        Assert.Equal(5, Items(await Ok(await w.C.GetAsync($"/api/stock-optimisation/critical-spares?siteId={w.SiteA}"))).Count);
    }

    [SkippableFact]
    public async Task Slow_list_leaves_out_covered_levels_and_serial_parts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var slow = await PartAsync(w, "S-SLOW", [new(w.StoreA)]);
        await SlowAsync(w, slow, w.StoreA);
        var obsolete = await PartAsync(w, "S-OBS", [new(w.StoreA)]);
        await ObsoleteAsync(w, obsolete, w.StoreA);
        // Regular, but last used 235 days ago: on the list. It was used on site B in the window, so B is where it can move to.
        var usedLongAgo = await PartAsync(w, "S-AGO", [new(w.StoreA), new(w.StoreB)]);
        await UsedLongAgoAsync(w, usedLongAgo, w.StoreA);
        await PostAsync(w, Open(usedLongAgo, w.StoreB, 5, D(2026, 9, 1)), Issue(usedLongAgo, w.StoreB, 1, D(2026, 10, 3)));
        // The same two, marked critical: covered levels, kept as insurance, never on the list.
        var critical = await PartAsync(w, "S-CRIT", [new(w.StoreA)], critical: true);
        await UsedLongAgoAsync(w, critical, w.StoreA);
        var criticalSlow = await PartAsync(w, "S-CRITSLOW", [new(w.StoreA)], critical: true);
        await SlowAsync(w, criticalSlow, w.StoreA);
        // Used every month: not on the list.
        var regular = await PartAsync(w, "S-REG", [new(w.StoreA)]);
        await RegularAsync(w, regular, w.StoreA);
        // Serial-tracked, with a unit on the shelf: no recommendation at all.
        var serial = await PartAsync(w, "S-SER", [new(w.StoreA)], serial: true);
        await UnitsAsync(w, serial, w.StoreA, w.SiteA, AssetStatus.InStorage);
        await RecalcAsync(w);

        Assert.Equal((StockKind.Regular, true), ((await RowAsync(critical, w.StoreA)).Kind, (await RowAsync(critical, w.StoreA)).IsCovered));
        Assert.Equal(StockKind.CriticalInsurance, (await RowAsync(criticalSlow, w.StoreA)).Kind);
        Assert.DoesNotContain(await RowsAsync(w), r => r.PartId == serial);
        var ago = await RowAsync(usedLongAgo, w.StoreA);
        Assert.Equal((StockKind.Regular, D(2026, 4, 10)), (ago.Kind, ago.LastUseOn));

        var rows = RowsOf(await Ok(await w.C.GetAsync("/api/stock-optimisation/slow")));
        // By value at risk, highest first.
        var names = new Dictionary<Guid, string> { [slow] = "S-SLOW", [obsolete] = "S-OBS", [usedLongAgo] = "S-AGO" };
        var listed = new List<(Guid Part, decimal OnHand, decimal Value)>();
        foreach (var (part, onHand) in new[] { (slow, 8m), (obsolete, 8m), (usedLongAgo, 40m) })
            listed.Add((part, onHand, Math.Round(onHand * FactsOf(await RowAsync(part, w.StoreA)).UnitCost, 2)));
        var expected = listed.OrderByDescending(x => x.Value).ThenBy(x => names[x.Part], StringComparer.Ordinal).ToList();
        Assert.Equal(expected.Select(x => x.Part), rows.Select(r => G(r, "partId")));
        foreach (var (part, onHand, value) in expected)
        {
            var r = rows.Single(x => G(x, "partId") == part);
            Assert.Equal((w.StoreA, "Store A", w.SiteA, "Site", onHand, value), (G(r, "storeId"), S(r, "storeName"), G(r, "siteId"), S(r, "siteName"), M(r, "onHand"), M(r, "value")));
            var row = await RowAsync(part, w.StoreA);
            Assert.Equal((row.Id, row.StockLevelId), (G(r, "id"), G(r, "stockLevelId")));
        }
        var slowRow = rows.Single(x => G(x, "partId") == slow);
        Assert.Equal(("S-SLOW", "Part S-SLOW", "SlowMoving", "2025-03-01"), (S(slowRow, "partNumber"), S(slowRow, "partName"), S(slowRow, "kind"), S(slowRow, "lastUseOn")));
        Assert.Empty(Items(slowRow.GetProperty("usedIn")));
        Assert.Equal("Obsolete", S(rows.Single(x => G(x, "partId") == obsolete), "kind"));
        var agoRow = rows.Single(x => G(x, "partId") == usedLongAgo);
        Assert.Equal("Regular", S(agoRow, "kind"));
        var target = Assert.Single(Items(agoRow.GetProperty("usedIn")));
        Assert.Equal((w.StoreB, "Store B", "Other site"), (G(target, "storeId"), S(target, "storeName"), S(target, "siteName")));

        // A reader limited to site A still sees store B as a place it is used.
        var keeper = (await UserAsync(fx, w.C, "Maintenance Manager", [w.SiteA])).Client;
        var theirs = RowsOf(await Ok(await keeper.GetAsync("/api/stock-optimisation/slow"))).Single(x => G(x, "partId") == usedLongAgo);
        var theirTarget = Assert.Single(Items(theirs.GetProperty("usedIn")));
        Assert.Equal((w.StoreB, "Store B", "Other site"), (G(theirTarget, "storeId"), S(theirTarget, "storeName"), S(theirTarget, "siteName")));
    }

    [SkippableFact]
    public async Task Slow_list_pages_with_the_count_and_value_of_every_line()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        // Five slow lines with 10, 30, 20, 20 and 20 on hand: P-C's line and P-D's two tie, so the part number and then the store code order them.
        var a = await PartAsync(w, "P-A", [new(w.StoreA)]);
        await SlowAsync(w, a, w.StoreA, 12);
        var b = await PartAsync(w, "P-B", [new(w.StoreA)]);
        await SlowAsync(w, b, w.StoreA, 32);
        var c = await PartAsync(w, "P-C", [new(w.StoreA)]);
        await SlowAsync(w, c, w.StoreA, 22);
        var d = await PartAsync(w, "P-D", [new(w.StoreA), new(w.StoreB)]);
        await SlowAsync(w, d, w.StoreA, 22);
        await SlowAsync(w, d, w.StoreB, 22);
        await RecalcAsync(w);

        var lines = new List<(string Name, Guid Store, decimal Value)>();
        var names = new Dictionary<(Guid, Guid), string>();
        foreach (var (part, store, name, onHand) in new[] { (a, w.StoreA, "P-A/SA", 10m), (b, w.StoreA, "P-B/SA", 30m), (c, w.StoreA, "P-C/SA", 20m),
                     (d, w.StoreA, "P-D/SA", 20m), (d, w.StoreB, "P-D/SB", 20m) })
        {
            lines.Add((name, store, Math.Round(onHand * FactsOf(await RowAsync(part, store)).UnitCost, 2)));
            names[(part, store)] = name;
        }
        var order = lines.OrderByDescending(x => x.Value).ThenBy(x => x.Name, StringComparer.Ordinal).Select(x => x.Name).ToList();
        Assert.Equal(["P-B/SA", "P-C/SA", "P-D/SA", "P-D/SB", "P-A/SA"], order); // the fixture gives distinct values and ties
        var value = Math.Round(lines.Sum(x => x.Value), 2);
        string Names(IEnumerable<string> list) => string.Join(", ", list);

        async Task<(int Total, decimal Value, string Rows)> PageAsync(HttpClient client, string query)
        {
            var page = await Ok(await client.GetAsync("/api/stock-optimisation/slow" + query));
            return (page.GetProperty("total").GetInt32(), M(page, "value"), Names(RowsOf(page).Select(r => names[(G(r, "partId"), G(r, "storeId"))])));
        }

        // Every page counts and values every line; the rows are that page's, in the list's order.
        Assert.Equal((5, value, Names(order.Take(2))), await PageAsync(w.C, "?page=1&pageSize=2"));
        Assert.Equal((5, value, Names(order.Skip(2).Take(2))), await PageAsync(w.C, "?page=2&pageSize=2"));
        Assert.Equal((5, value, Names(order.Skip(4))), await PageAsync(w.C, "?page=3&pageSize=2"));
        Assert.Equal((5, value, ""), await PageAsync(w.C, "?page=4&pageSize=2"));
        // The default and the largest page are 100; a page below 1 is the first, a size below 1 is 1.
        Assert.Equal((5, value, Names(order)), await PageAsync(w.C, ""));
        Assert.Equal((5, value, Names(order)), await PageAsync(w.C, "?pageSize=500"));
        Assert.Equal((5, value, Names(order.Take(1))), await PageAsync(w.C, "?page=0&pageSize=0"));

        // A reader limited to site A: their four lines, and their count and value.
        var keeper = (await UserAsync(fx, w.C, "Maintenance Manager", [w.SiteA])).Client;
        var mine = lines.Where(x => x.Store == w.StoreA).ToList();
        Assert.Equal((4, Math.Round(mine.Sum(x => x.Value), 2), Names(order.Where(n => n.EndsWith("/SA")).Take(2))), await PageAsync(keeper, "?pageSize=2"));
    }

    [SkippableFact]
    public async Task Detail_trace_has_months_samples_and_why()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        // Used every month in store A, and delivered three times: twice into store A and once into store B, on the other site.
        var p = await PartAsync(w, "T-REG", [new(w.StoreA, 2, 5, 25, 20), new(w.StoreB)]);
        var sup = await SupplierAsync(w);
        var (po1, l1) = await OrderAsync(w, "PO-1", sup, p, w.StoreA, w.SiteA, D(2026, 1, 5));
        var (po2, l2) = await OrderAsync(w, "PO-2", sup, p, w.StoreB, w.SiteB, D(2026, 4, 1));
        var (po3, l3) = await OrderAsync(w, "PO-3", sup, p, w.StoreA, w.SiteA, D(2026, 7, 1));
        await RegularAsync(w, p, w.StoreA);
        await PostAsync(w, Deliver(p, w.StoreA, 20, D(2026, 1, 25), sup, po1, l1), Deliver(p, w.StoreB, 20, D(2026, 4, 15), sup, po2, l2), Deliver(p, w.StoreA, 20, D(2026, 7, 31), sup, po3, l3));
        var flag = await PartAsync(w, "T-FLAG", [new(w.StoreA)], critical: true);
        var young = await PartAsync(w, "T-NEW", [new(w.StoreA)]);
        await RecalcAsync(w);

        var row = await RowAsync(p, w.StoreA);
        var facts = FactsOf(row);
        Assert.Equal([30, 14, 20], facts.LeadSamples);
        var keeper = (await UserAsync(fx, w.C, "Maintenance Manager", [w.SiteA])).Client;
        var detail = await Ok(await keeper.GetAsync($"/api/stock-optimisation/{row.StockLevelId}"));

        // The row, as the list shows it.
        Assert.Equal((row.Id, row.StockLevelId, "T-REG", "Regular"), (G(detail, "id"), G(detail, "stockLevelId"), S(detail, "partNumber"), S(detail, "kind")));
        Assert.Equal(Four(row), Four(detail.GetProperty("recommended")));
        // The monthly series and the delivery times are the stored facts: the site-A reader sees the delivery into store B too.
        Assert.Equal(facts.Months.Select(m => (m.Month, m.Use)), Items(detail.GetProperty("months")).Select(m => (S(m, "month")!, M(m, "use"))));
        Assert.Equal(Window().Select(m => m.ToString("yyyy-MM")), Items(detail.GetProperty("months")).Select(m => S(m, "month")));
        Assert.Equal([30, 14, 20], Items(detail.GetProperty("leadSamples")).Select(s => s.GetInt32()));
        // The why lines are StockWhy's.
        var why = Items(detail.GetProperty("why"));
        var lines = StockWhy.Lines(row, facts);
        Assert.Equal(lines.Select(l => l.Key), why.Select(x => S(x, "key")));
        foreach (var (line, json) in lines.Zip(why))
            Assert.Equal(line.Values.OrderBy(v => v.Key), json.GetProperty("values").EnumerateObject().Select(v => new KeyValuePair<string, string>(v.Name, v.Value.GetString()!)).OrderBy(v => v.Key));
        Assert.Equal(["demand", "leadActual", "serviceLevel", "cover"], why.Select(x => S(x, "key")));
        var demand = why[0].GetProperty("values");
        Assert.Equal((Math.Round(row.DailyUse * 30.4375m, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), "12"), (S(demand, "perMonth"), S(demand, "months")));
        var lead = why[1].GetProperty("values");
        Assert.Equal((row.LeadTimeDays.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), "3"), (S(lead, "days"), S(lead, "samples")));
        var level = why[2].GetProperty("values");
        Assert.Equal(("95", "Medium", "unlinked"), (S(level, "percent"), S(level, "class"), S(level, "rule")));
        Assert.Equal("90", S(why[3].GetProperty("values"), "days"));

        // A covered level never moved gets the insurance levels; one never moved and not covered is too soon.
        var insured = await Ok(await keeper.GetAsync($"/api/stock-optimisation/{(await RowAsync(flag, w.StoreA)).StockLevelId}"));
        Assert.Equal(["serviceLevel", "insurance"], Items(insured.GetProperty("why")).Select(x => S(x, "key")));
        Assert.Equal(("99", "Critical", "flag"), (S(Items(insured.GetProperty("why"))[0].GetProperty("values"), "percent"), S(Items(insured.GetProperty("why"))[0].GetProperty("values"), "class"),
            S(Items(insured.GetProperty("why"))[0].GetProperty("values"), "rule")));
        Assert.Equal("1", S(Items(insured.GetProperty("why"))[1].GetProperty("values"), "n"));
        var tooSoon = await Ok(await keeper.GetAsync($"/api/stock-optimisation/{(await RowAsync(young, w.StoreA)).StockLevelId}"));
        var soon = Assert.Single(Items(tooSoon.GetProperty("why")));
        Assert.Equal(("tooSoon", "New"), (S(soon, "key"), S(soon.GetProperty("values"), "kind")));
        Assert.Empty(Items(tooSoon.GetProperty("months")));
        Assert.Equal(JsonValueKind.Null, tooSoon.GetProperty("recommended").ValueKind);

        // The level on the other site is not theirs; an unknown level is not found either.
        Assert.Equal(HttpStatusCode.NotFound, (await keeper.GetAsync($"/api/stock-optimisation/{(await RowAsync(p, w.StoreB)).StockLevelId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.C.GetAsync($"/api/stock-optimisation/{Guid.NewGuid()}")).StatusCode);
    }

    /// <summary>A stored row with only what the why lines read.</summary>
    private static StockRecommendation Rec(StockKind kind, Criticality cls, decimal serviceLevel, LeadTimeSource source, int samples, bool spare, bool covered, decimal? rq) => new()
    {
        Kind = kind, Class = cls, ServiceLevel = serviceLevel, DailyUse = 0.1m, LeadTimeDays = 14m, LeadTimeSource = source, LeadTimeSamples = samples,
        MinLevel = rq is null ? null : 2, ReorderLevel = rq is null ? null : 3, MaxLevel = rq is null ? null : 3 + rq, ReorderQuantity = rq, IsCriticalSpare = spare, IsCovered = covered,
    };

    [Fact]
    public void Why_lines_explain_floor_order_rule_and_pack()
    {
        // A covered Sporadic level bought in boxes of 10, with the economic order quantity on.
        var facts = new StockFacts([new MonthUse("2026-11", 3m)], 1, [], "flag", null, ["P-1", "P-2"], 7, [], 10m, 10m, 2, "eoq",
            OrderingCost: 150m, HoldingRatePercent: 25, OrderCoverDays: 90, CriticalSpareMinimum: 2);
        var lines = StockWhy.Lines(Rec(StockKind.Sporadic, Criticality.Critical, 99m, LeadTimeSource.Catalogue, 0, spare: true, covered: true, rq: 30), facts);
        Assert.Equal(["demand", "sporadic", "leadPlanned", "serviceLevel", "floor", "eoq", "pack"], lines.Select(l => l.Key));
        var values = lines.ToDictionary(l => l.Key, l => l.Values);
        Assert.Equal(("3.04", "1"), (values["demand"]["perMonth"], values["demand"]["months"]));
        Assert.Equal("1", values["sporadic"]["monthsWithUse"]);
        Assert.Equal(("14", "Catalogue"), (values["leadPlanned"]["days"], values["leadPlanned"]["source"]));
        Assert.Equal(("99", "Critical", "flag", "P-1, P-2", "5"), (values["serviceLevel"]["percent"], values["serviceLevel"]["class"], values["serviceLevel"]["rule"],
            values["serviceLevel"]["assets"], values["serviceLevel"]["more"]));
        Assert.Equal("2", values["floor"]["n"]);
        Assert.Equal(("150", "25"), (values["eoq"]["orderingCost"], values["eoq"]["holdingRate"]));
        Assert.Equal(("10", "3"), (values["pack"]["size"], values["pack"]["packs"]));

        // A class set by an ordinary asset names that asset; the stop kinds say only their kind.
        var byAsset = new StockFacts([], 0, [], "asset", "A-7", [], 0, [], 10m, null, null, "cover", OrderCoverDays: 60);
        var asset = StockWhy.Lines(Rec(StockKind.Regular, Criticality.High, 97.5m, LeadTimeSource.Actual, 4, spare: false, covered: false, rq: 30), byAsset);
        Assert.Equal(["demand", "leadActual", "serviceLevel", "cover"], asset.Select(l => l.Key));
        var why = asset.ToDictionary(l => l.Key, l => l.Values);
        Assert.Equal(("97.5", "High", "asset", "A-7", "0"), (why["serviceLevel"]["percent"], why["serviceLevel"]["class"], why["serviceLevel"]["rule"], why["serviceLevel"]["assets"], why["serviceLevel"]["more"]));
        Assert.Equal(("14", "4"), (why["leadActual"]["days"], why["leadActual"]["samples"]));
        Assert.Equal("60", why["cover"]["days"]);
        var stop = Assert.Single(StockWhy.Lines(Rec(StockKind.Obsolete, Criticality.Medium, 95m, LeadTimeSource.Default, 0, spare: false, covered: false, rq: 0), byAsset));
        Assert.Equal(("stop", "Obsolete"), (stop.Key, stop.Values["kind"]));
        var notYet = StockWhy.Lines(Rec(StockKind.NotEnoughHistory, Criticality.Medium, 95m, LeadTimeSource.Default, 0, spare: false, covered: false, rq: null), facts);
        Assert.Equal(["demand", "tooSoon"], notYet.Select(l => l.Key));
        Assert.Equal("NotEnoughHistory", notYet[1].Values["kind"]);
    }

    /// <summary>The stock settings as GET gives them, with <paramref name="change"/> applied, sent back.</summary>
    private static async Task<HttpResponseMessage> SaveAsync(HttpClient c, Action<Dictionary<string, object?>> change, string? language = null)
    {
        var current = await Ok(await c.GetAsync("/api/settings/stock"));
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(current.GetRawText())!;
        change(body);
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/settings/stock") { Content = JsonContent.Create(body) };
        if (language is not null) request.Headers.Add("Accept-Language", language);
        return await c.SendAsync(request);
    }

    private static Dictionary<string, decimal> Levels(decimal low, decimal medium, decimal high, decimal critical) =>
        new() { ["Low"] = low, ["Medium"] = medium, ["High"] = high, ["Critical"] = critical };

    [SkippableFact]
    public async Task Settings_validation()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var defaults = await Ok(await o.Admin.GetAsync("/api/settings/stock"));
        Assert.Equal((12, 30, 90, 20, 180, 730, 1, "Medium", true), (defaults.GetProperty("historyMonths").GetInt32(), defaults.GetProperty("defaultLeadTimeDays").GetInt32(),
            defaults.GetProperty("orderCoverDays").GetInt32(), defaults.GetProperty("holdingRatePercent").GetInt32(), defaults.GetProperty("slowMovingDays").GetInt32(),
            defaults.GetProperty("obsoleteDays").GetInt32(), defaults.GetProperty("criticalSpareMinimum").GetInt32(), S(defaults, "unlinkedClass"), defaults.GetProperty("needsApproval").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, defaults.GetProperty("orderingCost").ValueKind);
        Assert.Equal([("Low", 90m), ("Medium", 95m), ("High", 97.5m), ("Critical", 99m)],
            defaults.GetProperty("serviceLevels").EnumerateObject().Select(x => (x.Name, x.Value.GetDecimal())));

        Assert.Contains("Must be at most 360 days (the history length).", await Bad(await SaveAsync(o.Admin, b => b["slowMovingDays"] = 400)));
        Assert.Contains("يجب ألا يزيد على 360 يومًا (طول السجل).", await Bad(await SaveAsync(o.Admin, b => b["slowMovingDays"] = 400, "ar")));
        const string obsolete = "Must be more than the slow-moving days, up to 1825.";
        Assert.Contains(obsolete, await Bad(await SaveAsync(o.Admin, b => { b["slowMovingDays"] = 300; b["obsoleteDays"] = 300; })));
        Assert.Contains(obsolete, await Bad(await SaveAsync(o.Admin, b => b["obsoleteDays"] = 1826)));
        const string choices = "Give each class one of these service levels: 90, 95, 97.5, 98, 99, 99.5.";
        Assert.Contains(choices, await Bad(await SaveAsync(o.Admin, b => b["serviceLevels"] = Levels(90, 95, 96, 99))));
        Assert.Contains(choices, await Bad(await SaveAsync(o.Admin, b => b["serviceLevels"] = new Dictionary<string, decimal> { ["Low"] = 90, ["Medium"] = 95, ["High"] = 97.5m })));
        Assert.Contains(choices, await Bad(await SaveAsync(o.Admin, b => b["serviceLevels"] = null)));
        Assert.Contains("Enter between 6 and 36 months.", await Bad(await SaveAsync(o.Admin, b => b["historyMonths"] = 5)));
        Assert.Contains("Enter between 6 and 36 months.", await Bad(await SaveAsync(o.Admin, b => b["historyMonths"] = 37)));
        Assert.Contains("Enter between 1 and 365 days.", await Bad(await SaveAsync(o.Admin, b => b["defaultLeadTimeDays"] = 0)));
        Assert.Contains("Enter between 7 and 365 days.", await Bad(await SaveAsync(o.Admin, b => b["orderCoverDays"] = 6)));
        Assert.Contains("Enter a cost of 0 or more.", await Bad(await SaveAsync(o.Admin, b => b["orderingCost"] = -1)));
        Assert.Contains("Enter between 1 and 100 per cent.", await Bad(await SaveAsync(o.Admin, b => b["holdingRatePercent"] = 0)));
        Assert.Contains("Enter between 30 and 730 days.", await Bad(await SaveAsync(o.Admin, b => b["slowMovingDays"] = 29)));
        Assert.Contains("Enter between 1 and 100.", await Bad(await SaveAsync(o.Admin, b => b["criticalSpareMinimum"] = 101)));
        Assert.Contains("Choose a class.", await Bad(await SaveAsync(o.Admin, b => b["unlinkedClass"] = 9)));
        Assert.Contains("Choose whether changes need approval.", await Bad(await SaveAsync(o.Admin, b => b["needsApproval"] = null)));
        Assert.Equal(12, (await Ok(await o.Admin.GetAsync("/api/settings/stock"))).GetProperty("historyMonths").GetInt32()); // nothing refused was saved

        // 400 days is fine with 18 months of history; the economic order quantity goes on with an ordering cost.
        var saved = await Ok(await SaveAsync(o.Admin, b =>
        {
            b["historyMonths"] = 18; b["slowMovingDays"] = 400; b["obsoleteDays"] = 900; b["orderingCost"] = 150.5m; b["serviceLevels"] = Levels(95, 97.5m, 98, 99.5m);
            b["unlinkedClass"] = "High"; b["needsApproval"] = false;
        }));
        var stored = await DbAsync(fx, async db => (await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == o.Tenant)).Settings.Stock);
        Assert.Equal((18, 400, 900, 150.5m, Criticality.High, false), (stored.HistoryMonths, stored.SlowMovingDays, stored.ObsoleteDays, stored.OrderingCost, stored.UnlinkedClass, stored.NeedsApproval));
        Assert.Equal([(Criticality.Low, 95m), (Criticality.Medium, 97.5m), (Criticality.High, 98m), (Criticality.Critical, 99.5m)], stored.ServiceLevels.OrderBy(x => x.Key).Select(x => (x.Key, x.Value)));
        Assert.Equal(18, saved.GetProperty("historyMonths").GetInt32());
        Assert.Equal(98m, (await Ok(await o.Admin.GetAsync("/api/settings/stock"))).GetProperty("serviceLevels").GetProperty("High").GetDecimal());

        // Only someone who manages settings sees or changes them.
        var manager = (await UserAsync(fx, o.Admin, "Maintenance Manager")).Client;
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/settings/stock")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync("/api/settings/stock", new { historyMonths = 12 })).StatusCode);
    }

    [SkippableFact]
    public async Task Settings_save_does_not_recalculate()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        await PartAsync(w, "N-1", [new(w.StoreA)]);
        await Ok(await SaveAsync(w.C, b => b["serviceLevels"] = Levels(90, 99, 97.5m, 99)));
        Assert.Empty(await RowsAsync(w)); // saving worked nothing out

        // Recalculate now: the never-moved level is too soon, at the Medium class's new service level.
        var run = await Ok(await w.C.PostAsync("/api/stock-optimisation/recalculate", null));
        Assert.Equal((1, 0, 1), (run.GetProperty("levels").GetInt32(), run.GetProperty("withNumbers").GetInt32(), run.GetProperty("byKind").GetProperty("New").GetInt32()));
        var before = Assert.Single(await RowsAsync(w));
        Assert.Equal((StockKind.New, Criticality.Medium, 99m), (before.Kind, before.Class, before.ServiceLevel));

        // Saving again leaves the stored row as it is until the next calculation.
        await Ok(await SaveAsync(w.C, b => { b["serviceLevels"] = Levels(90, 95, 97.5m, 99); b["unlinkedClass"] = "Low"; }));
        var after = Assert.Single(await RowsAsync(w));
        Assert.Equal((before.Id, before.CalculatedOn, Criticality.Medium, 99m), (after.Id, after.CalculatedOn, after.Class, after.ServiceLevel));

        // Recalculate now needs inventory.manage: a technician, who can view stock, is refused.
        var tech = (await UserAsync(fx, w.C, "Technician")).Client;
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsync("/api/stock-optimisation/recalculate", null)).StatusCode);
        await Ok(await tech.GetAsync("/api/stock-optimisation"));
    }

    [SkippableFact]
    public async Task Excel_is_capped_at_5000_with_the_truncation_header()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        Assert.Equal(5000, StockOptimisationReadEndpoints.MaxExport);
        var w = await SetupAsync();
        foreach (var no in new[] { "X-2", "X-3", "X-1" }) await PartAsync(w, no, [new(w.StoreA)]);
        var used = await PartAsync(w, "X-4", [new(w.StoreA, 2, 5, 25, 20)]);
        await RegularAsync(w, used, w.StoreA);
        await RecalcAsync(w);

        // Uncut: every row of the filter, in the list's order, with no truncation header.
        var response = await w.C.GetAsync("/api/stock-optimisation.xlsx?sort=part");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ListExport.XlsxType, response.Content.Headers.ContentType?.MediaType);
        Assert.False(response.Headers.Contains(ListExport.TruncatedHeader));
        var sheet = Sheet(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(["Part no.", "Part", "Store", "Site", "Kind", "Class"], sheet[0].Take(6));
        Assert.Equal(["X-1", "X-2", "X-3", "X-4"], sheet.Skip(1).Select(r => (string?)r[0]));
        Assert.Equal(Numbers(RowsOf(await Ok(await w.C.GetAsync("/api/stock-optimisation?sort=part")))), sheet.Skip(1).Select(r => (string?)r[0]));
        var regular = sheet[4];
        Assert.Equal(("Part X-4", "Store A", "Site", "Regular", "Medium"), ((string?)regular[1], (string?)regular[2], (string?)regular[3], (string?)regular[4], (string?)regular[5]));
        var filtered = Sheet(await (await w.C.GetAsync("/api/stock-optimisation.xlsx?kind=New&sort=part")).Content.ReadAsByteArrayAsync());
        Assert.Equal(["X-1", "X-2", "X-3"], filtered.Skip(1).Select(r => (string?)r[0]));

        // Cut at the limit (2 stands in for 5,000): the first rows, and the header says so. Exactly at the limit: nothing cut, no header.
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(w.Tenant));
        var filter = new StockFilter(null, null, null, null, null, null, false, "part");
        var cut = new DefaultHttpContext();
        var file = Assert.IsType<FileContentHttpResult>(await StockOptimisationReadEndpoints.ExcelAsync(cut, db, filter, default, most: 2));
        Assert.Equal("true", cut.Response.Headers[ListExport.TruncatedHeader].ToString());
        Assert.Equal(["X-1", "X-2"], Sheet(file.FileContents.ToArray()).Skip(1).Select(r => (string?)r[0]));
        var whole = new DefaultHttpContext();
        var all = Assert.IsType<FileContentHttpResult>(await StockOptimisationReadEndpoints.ExcelAsync(whole, db, filter, default, most: 4));
        Assert.False(whole.Response.Headers.ContainsKey(ListExport.TruncatedHeader));
        Assert.Equal(5, Sheet(all.FileContents.ToArray()).Count);
    }
}
