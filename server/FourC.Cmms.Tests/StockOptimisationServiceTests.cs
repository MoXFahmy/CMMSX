using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.38.0 Task 3: the facts each recommendation rests on, read from the stock ledger, and the service that writes one row per store level.
/// Every test runs at 00:30 in Cairo on 1 Dec 2026, which is still 30 Nov in UTC: the window is Dec 2025 to Nov 2026.
/// </summary>
public class StockOptimisationServiceTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 22, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly LocalToday = new(2026, 12, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly JsonSerializerOptions FactsJson = new(JsonSerializerDefaults.Web);

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    /// <summary>The window's months, Dec 2025 to Nov 2026, with their lengths.</summary>
    private static List<(DateOnly Start, int Days)> Window() =>
        Enumerable.Range(0, 12).Select(i => D(2025, 12, 1).AddMonths(i)).Select(m => (m, DateTime.DaysInMonth(m.Year, m.Month))).ToList();

    private sealed record W(Loop.Org O, Guid SiteB, Guid StoreA, Guid StoreB)
    {
        public HttpClient C => O.Admin;
        public Guid Tenant => O.Tenant;
        public Guid SiteA => O.Site;
    }

    private sealed record Lv(Guid Store, decimal Min = 0, decimal Reorder = 0, decimal Max = 0, decimal Rq = 0);

    /// <summary>An organization on Cairo time with two sites: store A on the first, store B on the second.</summary>
    private async Task<W> SetupAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(o.Admin, s => s["timeZone"] = "Africa/Cairo");
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var a = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SA", name = "Store A", siteId = o.Site })));
        var b = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SB", name = "Store B", siteId = siteB })));
        return new W(o, siteB, a, b);
    }

    private static object PartBody(string no, IEnumerable<Lv> levels, bool critical, int? leadTimeDays, bool? serial) => new
    {
        partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10m, leadTimeDays, isCritical = critical, isShelfItem = false, allowNegativeStock = false, isSerialTracked = serial,
        levels = levels.Select(l => new { storeId = l.Store, bin = (string?)null, minLevel = l.Min, reorderLevel = l.Reorder, maxLevel = l.Max, reorderQuantity = l.Rq }),
    };

    private static async Task<Guid> PartAsync(W w, string no, Lv[] levels, bool critical = false, int? leadTimeDays = null, bool serial = false) =>
        Id(await Ok(await w.C.PostAsJsonAsync("/api/parts", PartBody(no, levels, critical, leadTimeDays, serial ? true : null))));

    /// <summary>Posts through the ledger, in order, as the organization.</summary>
    private async Task LedgerAsync(W w, Func<CmmsDbContext, ITenantContext, Task> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(w.Tenant);
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
        await work(db, ctx);
    }

    private Task PostAsync(W w, params StockPost[] posts) => LedgerAsync(w, async (db, ctx) =>
    {
        foreach (var p in posts) await StockLedger.PostAsync(db, ctx, p);
    });

    private static StockPost Open(Guid part, Guid store, decimal qty, DateOnly date) => new(StockTransactionType.Adjustment, part, store, qty, date);
    private static StockPost Issue(Guid part, Guid store, decimal qty, DateOnly date) => new(StockTransactionType.Issue, part, store, qty, date);
    private static StockPost Deliver(Guid part, Guid store, decimal qty, DateOnly date, Guid supplier, Guid po, Guid line) =>
        new(StockTransactionType.Receipt, part, store, qty, date, UnitCost: 8m, SupplierId: supplier, PurchaseOrderId: po, PurchaseOrderLineId: line);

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

    /// <summary>One order of <paramref name="part"/> with <paramref name="count"/> lines (each line is its own lead-time sample).</summary>
    private Task<(Guid Po, List<Guid> Lines)> OrderLinesAsync(W w, string number, Guid supplier, Guid part, Guid store, Guid site, DateOnly ordered, int count) => InDbAsync(async db =>
    {
        var po = new PurchaseOrder
        {
            TenantId = w.Tenant, Number = number, SiteId = site, SupplierId = supplier, OrderDate = ordered,
            Lines = [.. Enumerable.Range(1, count).Select(i => new PurchaseOrderLine { LineNumber = i, PartId = part, Description = "Part", Quantity = 1, UnitPrice = 8m, StoreId = store })],
        };
        db.PurchaseOrders.Add(po);
        await db.SaveChangesAsync();
        return (po.Id, po.Lines.Select(l => l.Id).ToList());
    });

    /// <summary>An asset on <paramref name="site"/> that lists <paramref name="part"/> in its spare parts.</summary>
    private Task<Guid> AssetAsync(W w, string number, Guid site, Criticality level, Guid part, byte? risk = null) => InDbAsync(async db =>
    {
        var a = new Asset { TenantId = w.Tenant, AssetNumber = number, Name = number, SiteId = site, Criticality = level };
        db.Assets.Add(a);
        db.AssetParts.Add(new AssetPart { TenantId = w.Tenant, AssetId = a.Id, PartId = part, Quantity = 1 });
        if (risk is { } r)
            db.AssetHealth.Add(new AssetHealth { TenantId = w.Tenant, AssetId = a.Id, Day = LocalToday, CalculatedAt = Now, Health = 10, Likelihood = 4, Consequence = 4, Risk = r, Criticality = level });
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

    private Task<Part> PartRowAsync(Guid part) => InDbAsync(db => db.Parts.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == part));

    private Task<decimal> OnHandAsync(Guid part, Guid store) =>
        InDbAsync(db => db.StockLevels.IgnoreQueryFilters().Where(l => l.PartId == part && l.StoreId == store).Select(l => l.QuantityOnHand).SingleAsync());

    private static StockFacts FactsOf(StockRecommendation row) => JsonSerializer.Deserialize<StockFacts>(row.Facts, FactsJson)!;

    private static (decimal?, decimal?, decimal?, decimal?) Four(Levels l) => (l.Min, l.Reorder, l.Max, l.ReorderQuantity);
    private static (decimal?, decimal?, decimal?, decimal?) Four(StockRecommendation r) => (r.MinLevel, r.ReorderLevel, r.MaxLevel, r.ReorderQuantity);
    private static readonly (decimal?, decimal?, decimal?, decimal?) NoNumbers = (null, null, null, null);

    private static readonly decimal[] TracedUse = [5, 3, 4, 6, 2, 5, 4, 3, 5, 4, 6, 3];

    /// <summary>
    /// A part held in store A since 15 Oct 2025 with an issue on the 10th of each window month, and three orders: delivered after 20 days (store A),
    /// 14 days (store B, on the other site) and 30 days (store A, with a second delivery on the same line that is not a sample).
    /// </summary>
    private async Task<(Guid Part, Guid Supplier)> SeedTracedAsync(W w)
    {
        var p = await PartAsync(w, "REG", [new(w.StoreA, 2, 5, 25, 20), new(w.StoreB)]);
        var sup = await SupplierAsync(w);
        var (po1, l1) = await OrderAsync(w, "PO-1", sup, p, w.StoreA, w.SiteA, D(2026, 1, 5));
        var (po2, l2) = await OrderAsync(w, "PO-2", sup, p, w.StoreB, w.SiteB, D(2026, 4, 1));
        var (po3, l3) = await OrderAsync(w, "PO-3", sup, p, w.StoreA, w.SiteA, D(2026, 7, 1));
        var posts = new List<StockPost>
        {
            Open(p, w.StoreA, 60, D(2025, 10, 15)),
            Deliver(p, w.StoreA, 20, D(2026, 1, 25), sup, po1, l1),
            Deliver(p, w.StoreB, 20, D(2026, 4, 15), sup, po2, l2),
            Deliver(p, w.StoreA, 20, D(2026, 7, 31), sup, po3, l3),
            Deliver(p, w.StoreA, 10, D(2026, 8, 20), sup, po3, l3),
        };
        posts.AddRange(Window().Select((m, i) => Issue(p, w.StoreA, TracedUse[i], m.Start.AddDays(9))));
        await PostAsync(w, [.. posts]);
        return (p, sup);
    }

    [SkippableFact]
    public async Task Regular_level_traces_to_its_ledger()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (p, _) = await SeedTracedAsync(w);
        await AssetAsync(w, "A-HIGH", w.SiteA, Criticality.High, p);

        await RecalcAsync(w);

        var row = await RowAsync(p, w.StoreA);
        var s = new StockSettings();
        var demand = StockMath.Rates(Window().Select((m, i) => (m.Days, TracedUse[i])).ToList());
        var lt = StockMath.Lead([30, 14, 20], null, null, s.DefaultLeadTimeDays);
        var part = await PartRowAsync(p);
        var c = part.AverageCost;
        Assert.True(c > 0);
        var onHand = await OnHandAsync(p, w.StoreA);
        var expected = StockMath.Regular(demand.Daily, demand.DailySpread, lt, StockMath.Z(97.5m), c, s, null, null);
        var before = StockMath.Outlook(new Levels(2, 5, 25, 20), demand.Daily, lt, demand.DailySpread, onHand, c);
        var after = StockMath.Outlook(expected, demand.Daily, lt, demand.DailySpread, onHand, c);

        Assert.Equal(StockKind.Regular, row.Kind);
        Assert.Equal(Four(expected), Four(row));
        Assert.Equal((Criticality.High, 97.5m), (row.Class, row.ServiceLevel));
        Assert.Equal(("asset", "A-HIGH"), (FactsOf(row).ClassRule, FactsOf(row).ClassAsset)); // named though it is not protected
        Assert.Empty(FactsOf(row).ProtectedAssets);
        Assert.Equal((LeadTimeSource.Actual, 3), (row.LeadTimeSource, row.LeadTimeSamples));
        Assert.Equal((Math.Round(lt.Days, 2), Math.Round(lt.Spread, 2)), (row.LeadTimeDays, row.LeadTimeSpread));
        Assert.Equal((Math.Round(demand.Daily, 6), Math.Round(demand.DailySpread, 6)), (row.DailyUse, row.DailySpread));
        Assert.Equal((before.AverageValue, before.StockoutsPerYear), (row.ValueBefore, row.StockoutsBefore));
        Assert.Equal((after.AverageValue, after.StockoutsPerYear), (row.ValueAfter, row.StockoutsAfter));
        Assert.Equal(Math.Round(Math.Max(onHand - expected.Max, 0) * c, 2), row.ExcessValue);
        Assert.Equal((D(2025, 10, 15), D(2026, 11, 10), LocalToday), (row.HistoryStart, row.LastUseOn, row.CalculatedOn));
        Assert.False(row.IsCriticalSpare);
        Assert.False(row.IsCovered);
        Assert.Equal((w.Tenant, p, w.StoreA), (row.TenantId, row.PartId, row.StoreId));
    }

    [SkippableFact]
    public async Task Facts_keep_the_trace()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var (p, sup) = await SeedTracedAsync(w);
        // Six Critical assets on site A list it: the facts name five, in order, and count six.
        foreach (var n in new[] { "C-6", "C-3", "C-1", "C-5", "C-2", "C-4" }) await AssetAsync(w, n, w.SiteA, Criticality.Critical, p);
        // A lower-level asset that sorts first does not set the class.
        await AssetAsync(w, "A-0", w.SiteA, Criticality.High, p);
        // Used on the other site too, and bought from its preferred supplier in boxes of 10, at least 2 boxes.
        await PostAsync(w, Issue(p, w.StoreB, 4, D(2026, 8, 5)));
        await InDbAsync(async db =>
        {
            await db.Parts.IgnoreQueryFilters().Where(x => x.Id == p).ExecuteUpdateAsync(x => x.SetProperty(y => y.PreferredSupplierId, sup));
            db.SupplierParts.Add(new SupplierPart { TenantId = w.Tenant, PartId = p, SupplierId = sup, PackName = "Box of 10", PackSize = 10, MinPacks = 2, Currency = "EGP", LeadTimeDays = 9 });
            return await db.SaveChangesAsync();
        });

        await RecalcAsync(w);

        var row = await RowAsync(p, w.StoreA);
        var facts = FactsOf(row);
        Assert.Equal(Window().Select(m => m.Start.ToString("yyyy-MM")), facts.Months.Select(m => m.Month));
        Assert.Equal(TracedUse, facts.Months.Select(m => m.Use));
        Assert.Equal(12, facts.MonthsWithUse);
        Assert.Equal([30, 14, 20], facts.LeadSamples); // newest first; the 14 days is the delivery into store B on the other site
        Assert.Equal(("asset", "C-1"), (facts.ClassRule, facts.ClassAsset)); // the highest level; of the six Critical ones, the lowest number
        Assert.Equal(["C-1", "C-2", "C-3", "C-4", "C-5"], facts.ProtectedAssets);
        Assert.Equal(6, facts.ProtectedAssetCount);
        var usedIn = Assert.Single(facts.UsedIn);
        Assert.Equal((w.StoreB, "Store B", "Other site"), (usedIn.StoreId, usedIn.StoreName, usedIn.SiteName));
        Assert.Equal((await PartRowAsync(p)).AverageCost, facts.UnitCost);
        Assert.Equal((10m, 2), (facts.PackSize, facts.MinPacks));
        Assert.Equal("cover", facts.OrderRule);
        // The JSON is camelCase, as every reader expects.
        Assert.Contains("\"leadSamples\":", row.Facts);
        Assert.Contains("\"protectedAssetCount\":6", row.Facts);

        // A covered level with use: Regular, the Critical service level, and the measured lead time even with a catalogue lead time.
        Assert.Equal(StockKind.Regular, row.Kind);
        Assert.Equal((Criticality.Critical, 99m, true, true), (row.Class, row.ServiceLevel, row.IsCriticalSpare, row.IsCovered));
        Assert.Equal(LeadTimeSource.Actual, row.LeadTimeSource);
        Assert.True(row.ReorderQuantity >= 20 && row.ReorderQuantity % 10 == 0, $"Re-order quantity {row.ReorderQuantity} is not whole boxes of 10, at least 2.");
    }

    [SkippableFact]
    public async Task Lead_time_uses_every_delivery_and_the_facts_show_the_newest_24()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "LT30", [new(w.StoreA)]);
        var sup = await SupplierAsync(w);
        // One order on 1 Nov 2025 with 30 lines, each first delivered a week after the one before: 7, 14, ..., 210 days.
        var ordered = D(2025, 11, 1);
        var (po, lines) = await OrderLinesAsync(w, "PO-30", sup, p, w.StoreA, w.SiteA, ordered, 30);
        await PostAsync(w, [.. lines.Select((line, i) => Deliver(p, w.StoreA, 1, ordered.AddDays(7 * (i + 1)), sup, po, line))]);

        await RecalcAsync(w);

        var all = Enumerable.Range(1, 30).Select(k => 7 * k).Reverse().ToList(); // newest first
        var lt = StockMath.Lead(all, null, null, new StockSettings().DefaultLeadTimeDays);
        Assert.Equal(108.5m, lt.Days); // the mean of all 30; the newest 24 alone would give 129.5
        var row = await RowAsync(p, w.StoreA);
        Assert.Equal((LeadTimeSource.Actual, 30), (row.LeadTimeSource, row.LeadTimeSamples));
        Assert.Equal((Math.Round(lt.Days, 2), Math.Round(lt.Spread, 2)), (row.LeadTimeDays, row.LeadTimeSpread));
        var shown = FactsOf(row).LeadSamples;
        Assert.Equal(24, shown.Count);
        Assert.Equal(all.Take(24), shown);
    }

    [SkippableFact]
    public async Task Returns_reduce_use_and_receipts_adjustments_and_transfers_in_do_not_count()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "RET", [new(w.StoreA), new(w.StoreB)]);
        var posts = new List<StockPost> { Open(p, w.StoreA, 200, D(2025, 10, 1)), Open(p, w.StoreB, 50, D(2025, 10, 1)) };
        posts.AddRange(Window().Select(m => Issue(p, w.StoreA, 10, m.Start.AddDays(4))));
        posts.Add(new StockPost(StockTransactionType.Return, p, w.StoreA, 4, D(2026, 3, 20)));
        posts.Add(new StockPost(StockTransactionType.Receipt, p, w.StoreA, 30, D(2026, 5, 10), UnitCost: 8m));
        posts.Add(new StockPost(StockTransactionType.Adjustment, p, w.StoreA, -3, D(2026, 6, 10)));
        await PostAsync(w, [.. posts]);
        await LedgerAsync(w, (db, ctx) => StockLedger.TransferAsync(db, ctx, p, w.StoreB, w.StoreA, 5, D(2026, 7, 10), null, null));

        await RecalcAsync(w);

        var a = await RowAsync(p, w.StoreA);
        decimal[] use = [10, 10, 10, 10 - 4, 10, 10, 10, 10, 10, 10, 10, 10];
        Assert.Equal(use, FactsOf(a).Months.Select(m => m.Use));
        Assert.Equal(Math.Round(StockMath.Rates(Window().Select((m, i) => (m.Days, use[i])).ToList()).Daily, 6), a.DailyUse);
        Assert.Equal(StockKind.Regular, a.Kind);
        // The transfer out is store B's use, in July.
        var b = await RowAsync(p, w.StoreB);
        Assert.Equal(Window().Select(m => m.Start == D(2026, 7, 1) ? 5m : 0m), FactsOf(b).Months.Select(m => m.Use));
        Assert.Equal(D(2026, 7, 10), b.LastUseOn);
        Assert.Equal(w.StoreB, Assert.Single(FactsOf(a).UsedIn).StoreId);
    }

    [SkippableFact]
    public async Task Feeder_store_with_only_transfers_out_is_regular()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "FEED", [new(w.StoreA), new(w.StoreB)]);
        await PostAsync(w, Open(p, w.StoreA, 300, D(2025, 10, 1)));
        await LedgerAsync(w, async (db, ctx) =>
        {
            foreach (var m in Window()) await StockLedger.TransferAsync(db, ctx, p, w.StoreA, w.StoreB, 8, m.Start.AddDays(2), null, null);
        });

        await RecalcAsync(w);

        var feeder = await RowAsync(p, w.StoreA);
        Assert.Equal(StockKind.Regular, feeder.Kind);
        Assert.Equal(Math.Round(96m / 365m, 6), feeder.DailyUse);
        Assert.Equal(12, FactsOf(feeder).MonthsWithUse);
        Assert.NotNull(feeder.ReorderQuantity);
        Assert.Equal(D(2026, 11, 3), feeder.LastUseOn);
    }

    [SkippableFact]
    public async Task Kit_component_used_only_by_kit_assembly_is_regular()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var component = await PartAsync(w, "COMP", [new(w.StoreA)]);
        var kit = await PartAsync(w, "KIT", [new(w.StoreA)]);
        await InDbAsync(db => db.Parts.IgnoreQueryFilters().Where(x => x.Id == kit).ExecuteUpdateAsync(x => x.SetProperty(y => y.IsKit, true)));
        var posts = new List<StockPost> { Open(component, w.StoreA, 100, D(2025, 10, 1)) };
        posts.AddRange(Window().Select(m => new StockPost(StockTransactionType.KitOut, component, w.StoreA, 3, m.Start.AddDays(5), KitPartId: kit)));
        await PostAsync(w, [.. posts]);

        await RecalcAsync(w);

        var row = await RowAsync(component, w.StoreA);
        Assert.Equal(StockKind.Regular, row.Kind);
        Assert.Equal(Math.Round(36m / 365m, 6), row.DailyUse);
        Assert.Equal(D(2026, 11, 6), row.LastUseOn);
        Assert.DoesNotContain(await RowsAsync(w), r => r.PartId == kit);
    }

    [SkippableFact]
    public async Task Window_is_whole_months_before_the_current_month()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "WIN", [new(w.StoreA)]);
        await PostAsync(w, Open(p, w.StoreA, 200, D(2025, 6, 1)),
            Issue(p, w.StoreA, 50, D(2025, 11, 30)),   // before the window
            Issue(p, w.StoreA, 7, D(2026, 11, 30)),    // the window's last day
            Issue(p, w.StoreA, 100, LocalToday));       // today, in the current month: never counted

        await RecalcAsync(w);

        var row = await RowAsync(p, w.StoreA);
        var facts = FactsOf(row);
        // With the UTC date (30 Nov) the window would be Nov 2025 to Oct 2026.
        Assert.Equal(Window().Select(m => m.Start.ToString("yyyy-MM")), facts.Months.Select(m => m.Month));
        Assert.Equal(Window().Select(m => m.Start == D(2026, 11, 1) ? 7m : 0m), facts.Months.Select(m => m.Use));
        Assert.Equal(Math.Round(7m / 365m, 6), row.DailyUse);
        Assert.Equal(StockKind.Sporadic, row.Kind);
        Assert.Equal((LocalToday, LocalToday), (row.LastUseOn, row.CalculatedOn));
    }

    [SkippableFact]
    public async Task Use_only_in_the_current_month_is_new_not_slow()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "CUR", [new(w.StoreA, 1, 2, 10, 8)]);
        await PostAsync(w, Open(p, w.StoreA, 6, D(2025, 10, 1)), Issue(p, w.StoreA, 1, LocalToday));

        await RecalcAsync(w);

        var row = await RowAsync(p, w.StoreA);
        Assert.Equal(5m, await OnHandAsync(p, w.StoreA));
        Assert.Equal(StockKind.New, row.Kind);
        Assert.Equal(NoNumbers, Four(row));
        Assert.Equal(0m, row.DailyUse);
        Assert.Equal((row.ValueBefore, row.StockoutsBefore), (row.ValueAfter, row.StockoutsAfter));
        Assert.Equal((D(2025, 10, 1), LocalToday), (row.HistoryStart, row.LastUseOn));
        Assert.All(FactsOf(row).Months, m => Assert.Equal(0m, m.Use));
    }

    [SkippableFact]
    public async Task Critical_flag_alone_covers_every_site_with_a_level_and_gets_insurance()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        await StockSettingsAsync(w, s => s.CriticalSpareMinimum = 2);
        var p = await PartAsync(w, "FLAG", [new(w.StoreA), new(w.StoreB)], critical: true, leadTimeDays: 10);
        var posts = new List<StockPost> { Open(p, w.StoreA, 50, D(2025, 10, 1)) };
        posts.AddRange(Window().Select(m => Issue(p, w.StoreA, 1, m.Start.AddDays(6))));
        await PostAsync(w, [.. posts]);

        await RecalcAsync(w);

        // Store A has use: the normal levels at the Critical service level, held at least at the insurance floor.
        var a = await RowAsync(p, w.StoreA);
        var s = new StockSettings();
        var demand = StockMath.Rates(Window().Select(m => (m.Days, 1m)).ToList());
        var lt = StockMath.Lead([], null, 10, s.DefaultLeadTimeDays);
        var c = (await PartRowAsync(p)).StandardPrice;
        var regular = StockMath.Regular(demand.Daily, demand.DailySpread, lt, StockMath.Z(99m), c, s, null, null);
        Assert.Equal(StockKind.Regular, a.Kind);
        Assert.Equal(Four(StockMath.WithInsuranceFloor(regular, 2)), Four(a));
        Assert.Equal(2m, a.MinLevel);
        Assert.Equal((Criticality.Critical, 99m, true, true), (a.Class, a.ServiceLevel, a.IsCriticalSpare, a.IsCovered));
        Assert.Equal((LeadTimeSource.Part, 10m), (a.LeadTimeSource, a.LeadTimeDays));
        Assert.Equal(("flag", (string?)null), (FactsOf(a).ClassRule, FactsOf(a).ClassAsset));
        Assert.Empty(FactsOf(a).ProtectedAssets);
        Assert.Equal(c, FactsOf(a).UnitCost); // no average or purchase price yet: the standard price

        // Store B, on the other site, has never moved: still covered, so it gets the insurance levels.
        var b = await RowAsync(p, w.StoreB);
        Assert.Equal(StockKind.CriticalInsurance, b.Kind);
        Assert.Equal(Four(StockMath.Insurance(2)), Four(b));
        Assert.True(b.IsCovered);
        Assert.Null(b.HistoryStart);
    }

    [SkippableFact]
    public async Task Critical_by_asset_covers_only_that_assets_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "BYASSET", [new(w.StoreA, 1, 2, 10, 8), new(w.StoreB)]);
        await AssetAsync(w, "B-CRIT", w.SiteB, Criticality.Critical, p);
        // Another part is listed only on a High asset whose risk is very high: a critical spare, so its class is Critical on every site.
        var risky = await PartAsync(w, "BYRISK", [new(w.StoreA), new(w.StoreB)]);
        await AssetAsync(w, "B-RISK", w.SiteB, Criticality.High, risky, risk: 16);
        await PostAsync(w, Open(p, w.StoreA, 10, D(2025, 10, 1)));

        await RecalcAsync(w);

        // Site A is not covered: no use since 1 Oct 2025 (426 days) makes it slow-moving, and it stops being re-ordered.
        var a = await RowAsync(p, w.StoreA);
        Assert.Equal(StockKind.SlowMoving, a.Kind);
        Assert.Equal(Four(StockMath.Stop), Four(a));
        Assert.Equal((Criticality.Critical, 99m, true, false), (a.Class, a.ServiceLevel, a.IsCriticalSpare, a.IsCovered));
        var c = (await PartRowAsync(p)).StandardPrice;
        Assert.Equal(10m * c, a.ExcessValue);
        Assert.Equal(("asset", "B-CRIT"), (FactsOf(a).ClassRule, FactsOf(a).ClassAsset));
        Assert.Equal(["B-CRIT"], FactsOf(a).ProtectedAssets);

        // Site B, where the Critical asset is, holds the insurance.
        var b = await RowAsync(p, w.StoreB);
        Assert.Equal(StockKind.CriticalInsurance, b.Kind);
        Assert.Equal(Four(StockMath.Insurance(1)), Four(b));
        Assert.True(b.IsCovered);

        // On site B, where the risky asset is, it holds the insurance; on site A it follows the normal rules at the Critical service level.
        var r = await RowAsync(risky, w.StoreB);
        Assert.Equal(StockKind.CriticalInsurance, r.Kind);
        Assert.Equal(Four(StockMath.Insurance(1)), Four(r));
        Assert.Equal((Criticality.Critical, 99m, true, true), (r.Class, r.ServiceLevel, r.IsCriticalSpare, r.IsCovered));
        Assert.Equal(("asset", "B-RISK"), (FactsOf(r).ClassRule, FactsOf(r).ClassAsset));
        Assert.Equal(["B-RISK"], FactsOf(r).ProtectedAssets);
        var ra = await RowAsync(risky, w.StoreA);
        Assert.Equal(StockKind.New, ra.Kind);
        Assert.Equal((Criticality.Critical, 99m, true, false), (ra.Class, ra.ServiceLevel, ra.IsCriticalSpare, ra.IsCovered));
    }

    [SkippableFact]
    public async Task New_and_never_moved_levels_get_no_numbers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "YOUNG", [new(w.StoreA, 1, 2, 10, 8), new(w.StoreB, 1, 2, 10, 8)]);
        // Store B started on 1 Oct 2026: two counted months with use is not enough history.
        await PostAsync(w, Open(p, w.StoreB, 20, D(2026, 10, 1)), Issue(p, w.StoreB, 2, D(2026, 10, 5)), Issue(p, w.StoreB, 3, D(2026, 11, 5)));

        var run = await RecalcAsync(w);

        var never = await RowAsync(p, w.StoreA);
        Assert.Equal(StockKind.New, never.Kind);
        Assert.Null(never.HistoryStart);
        Assert.Empty(FactsOf(never).Months);
        var young = await RowAsync(p, w.StoreB);
        Assert.Equal(StockKind.NotEnoughHistory, young.Kind);
        Assert.Equal(2, FactsOf(young).Months.Count);
        Assert.NotNull(young.StockoutsBefore);
        foreach (var row in new[] { never, young })
        {
            Assert.Equal(NoNumbers, Four(row));
            Assert.Equal(row.ValueBefore, row.ValueAfter);
            Assert.Equal(row.StockoutsBefore, row.StockoutsAfter);
            Assert.Equal(0m, row.ExcessValue);
        }
        Assert.Equal((2, 0), (run.Levels, run.WithNumbers));
        Assert.Equal((1, 1, 0), (run.ByKind[StockKind.New], run.ByKind[StockKind.NotEnoughHistory], run.ByKind[StockKind.Regular]));
    }

    [SkippableFact]
    public async Task Critical_spares_check_uses_organization_wide_cover_and_filters_to_the_callers_sites()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        await StockSettingsAsync(w, s => s.CriticalSpareMinimum = 2);
        // Flagged and listed on a Critical asset on site B: covered on B only, though it has a level on A too.
        var x = await PartAsync(w, "X", [new(w.StoreA), new(w.StoreB)], critical: true, leadTimeDays: 12);
        await AssetAsync(w, "B-CRIT", w.SiteB, Criticality.Critical, x);
        // On a Critical asset on site B, held only on A: B is covered and holds none.
        var z = await PartAsync(w, "Z", [new(w.StoreA)]);
        await AssetAsync(w, "B-CRIT2", w.SiteB, Criticality.Critical, z);
        // Serial-tracked and flagged: its on hand is its units in stock (not under repair, not disposed).
        var y = await PartAsync(w, "Y", [new(w.StoreA)], critical: true, serial: true);
        await UnitsAsync(w, y, w.StoreA, w.SiteA, AssetStatus.InStorage, AssetStatus.InStorage, AssetStatus.UnderRepair, AssetStatus.Disposed);
        await PostAsync(w, Open(x, w.StoreA, 5, D(2026, 1, 1)), Open(x, w.StoreB, 1, D(2026, 1, 1)));

        using var scope = fx.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider;
        Task<List<CriticalSpareRow>> Check(IReadOnlyList<Guid>? sites, Guid? site = null) => StockOptimisationService.CriticalSparesAsync(sp, w.Tenant, sites, site, default);

        var onA = await Check([w.SiteA]);
        var serial = Assert.Single(onA); // X and Z are not covered on site A
        Assert.Equal((y, w.SiteA), (serial.PartId, serial.SiteId));
        Assert.Equal([new StoreHolding(w.StoreA, 2)], serial.Stores);
        Assert.Equal((2m, 2m, CriticalSpareStatus.Ok), (serial.OnHand, serial.RequiredMinimum, serial.Status));
        Assert.Equal(("flag", 0), (serial.ClassRule, serial.ProtectedAssetCount));
        Assert.Equal((30m, LeadTimeSource.Default), (serial.LeadTimeDays, serial.LeadTimeSource));

        var onB = await Check([w.SiteB]);
        Assert.Equal([x, z], onB.Select(r => r.PartId)); // by part number
        var held = onB[0];
        Assert.Equal(w.SiteB, held.SiteId);
        Assert.Equal([new StoreHolding(w.StoreB, 1)], held.Stores);
        Assert.Equal((1m, 2m, CriticalSpareStatus.BelowMinimum), (held.OnHand, held.RequiredMinimum, held.Status));
        Assert.Equal(("flag", 1), (held.ClassRule, held.ProtectedAssetCount));
        Assert.Equal(["B-CRIT"], held.ProtectedAssets);
        Assert.Equal((12m, LeadTimeSource.Part), (held.LeadTimeDays, held.LeadTimeSource));
        var none = onB[1];
        Assert.Empty(none.Stores);
        Assert.Equal((0m, CriticalSpareStatus.NoneHeld, "asset"), (none.OnHand, none.Status, none.ClassRule));

        // All sites, narrowed to one; and a site outside the caller's gives nothing.
        Assert.Equal([x, z], (await Check(null, w.SiteB)).Select(r => r.PartId));
        Assert.Empty(await Check([w.SiteA], w.SiteB));
        Assert.Equal(3, (await Check(null)).Count);
    }

    [SkippableFact]
    public async Task Serial_kits_and_inactive_parts_get_no_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var closed = Id(await Ok(await w.C.PostAsJsonAsync("/api/stores", new { code = "SC", name = "Closed", siteId = w.SiteA })));
        var normal = await PartAsync(w, "N1", [new(w.StoreA)]);
        var serial = await PartAsync(w, "SER", [new(w.StoreA)], serial: true);
        var kit = await PartAsync(w, "KIT", [new(w.StoreA)]);
        var inactive = await PartAsync(w, "OFF", [new(w.StoreA)]);
        var inClosed = await PartAsync(w, "N2", [new(closed)]);
        await InDbAsync(async db =>
        {
            await db.Parts.IgnoreQueryFilters().Where(x => x.Id == kit).ExecuteUpdateAsync(x => x.SetProperty(y => y.IsKit, true));
            await db.Parts.IgnoreQueryFilters().Where(x => x.Id == inactive).ExecuteUpdateAsync(x => x.SetProperty(y => y.IsActive, false));
            return await db.Stores.IgnoreQueryFilters().Where(x => x.Id == closed).ExecuteUpdateAsync(x => x.SetProperty(y => y.IsActive, false));
        });

        var run = await RecalcAsync(w);

        Assert.Equal([normal], (await RowsAsync(w)).Select(r => r.PartId));
        Assert.Equal(1, run.Levels);
        Assert.DoesNotContain(await RowsAsync(w), r => r.PartId == serial || r.PartId == inClosed);
    }

    [SkippableFact]
    public async Task Recalculate_removes_rows_of_deleted_levels_and_clears_ai_text_when_numbers_change()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "P", [new(w.StoreA), new(w.StoreB)]);
        var q = await PartAsync(w, "Q", [new(w.StoreA)]);
        var posts = new List<StockPost> { Open(p, w.StoreA, 100, D(2025, 10, 1)), Open(q, w.StoreA, 100, D(2025, 10, 1)) };
        posts.AddRange(Window().SelectMany(m => new[] { Issue(p, w.StoreA, 2, m.Start.AddDays(3)), Issue(q, w.StoreA, 3, m.Start.AddDays(3)) }));
        await PostAsync(w, [.. posts]);
        await RecalcAsync(w);
        var (pa, qa) = (await RowAsync(p, w.StoreA), await RowAsync(q, w.StoreA));
        await InDbAsync(db => db.StockRecommendations.IgnoreQueryFilters().Where(r => r.TenantId == w.Tenant)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.AiText, "Why these levels").SetProperty(r => r.AiLanguage, "en").SetProperty(r => r.AiAt, Now)));

        // Store B is taken off the part (it holds nothing): its level and its recommendation go.
        await Ok(await w.C.PutAsJsonAsync($"/api/parts/{p}", PartBody("P", [new(w.StoreA)], false, null, null)));
        Assert.DoesNotContain(await RowsAsync(w), r => r.PartId == p && r.StoreId == w.StoreB);
        // More use moves P's numbers; Q's stay the same.
        await PostAsync(w, Issue(p, w.StoreA, 40, D(2026, 11, 20)));

        var run = await RecalcAsync(w);

        Assert.Equal(2, run.Levels);
        var (pa2, qa2) = (await RowAsync(p, w.StoreA), await RowAsync(q, w.StoreA));
        Assert.NotEqual(Four(pa), Four(pa2));
        Assert.Equal((pa.Id, (string?)null, (string?)null, (DateTimeOffset?)null), (pa2.Id, pa2.AiText, pa2.AiLanguage, pa2.AiAt));
        Assert.Equal(Four(qa), Four(qa2));
        Assert.Equal((qa.Id, "Why these levels", "en"), (qa2.Id, qa2.AiText, qa2.AiLanguage));
        Assert.NotNull(qa2.AiAt);
        Assert.Equal(2, (await RowsAsync(w)).Count);
    }

    [SkippableFact]
    public async Task Daily_run_skips_an_org_already_calculated_today_and_uses_the_local_day()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "DAY", [new(w.StoreA)]);
        await PostAsync(w, Open(p, w.StoreA, 10, D(2025, 10, 1)));
        using var scope = fx.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider;

        var first = await StockOptimisationService.RunDayAsync(sp, w.Tenant, "Africa/Cairo", Now, default);
        Assert.Equal(1, first?.Levels);
        Assert.Equal(LocalToday, (await RowAsync(p, w.StoreA)).CalculatedOn); // Cairo's 1 Dec, though UTC is still 30 Nov

        // Later the same local day: already done.
        Assert.Null(await StockOptimisationService.RunDayAsync(sp, w.Tenant, "Africa/Cairo", new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), default));
        // 22:30 UTC on 1 Dec is 2 Dec in Cairo: a new day.
        Assert.NotNull(await StockOptimisationService.RunDayAsync(sp, w.Tenant, "Africa/Cairo", new DateTimeOffset(2026, 12, 1, 22, 30, 0, TimeSpan.Zero), default));
        Assert.Equal(D(2026, 12, 2), (await RowAsync(p, w.StoreA)).CalculatedOn);
    }

    [SkippableFact]
    public async Task Busy_recalculate_answers_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        await PartAsync(w, "BUSY", [new(w.StoreA)]);
        using var scope = fx.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var wait = StockOptimisationService.LockWait;
        StockOptimisationService.HoldForTests = async (tenant, _) => { if (tenant != w.Tenant) return; holding.TrySetResult(); await release.Task; };
        try
        {
            var first = StockOptimisationService.RecalculateOrgAsync(sp, w.Tenant, Now, default);
            await holding.Task.WaitAsync(TimeSpan.FromSeconds(30));

            var refused = await Assert.ThrowsAsync<DomainException>(() => StockOptimisationService.RecalculateOrgAsync(sp, w.Tenant, Now, default));
            Assert.Equal(("Stock levels are being calculated. Try again in a minute.", 409), (refused.Message, refused.Status));
            // After a save the same refusal is logged and swallowed; the daily run gives up after its wait.
            Assert.Null(await StockOptimisationService.TryRecalculateOrgAsync(sp, w.Tenant, Now, default));
            StockOptimisationService.LockWait = TimeSpan.FromMilliseconds(200);
            Assert.Null(await StockOptimisationService.RunDayAsync(sp, w.Tenant, "Africa/Cairo", Now, default));

            release.SetResult();
            Assert.Equal(1, (await first).Levels);
        }
        finally { StockOptimisationService.HoldForTests = null; StockOptimisationService.LockWait = wait; release.TrySetResult(); }
        Assert.Equal(1, (await StockOptimisationService.RecalculateOrgAsync(sp, w.Tenant, Now, default)).Levels); // the lock is free again
    }

    /// <summary>The daily job reads writable organizations only: one being set up (its data still coming in) is left alone; a normal one is calculated.</summary>
    [SkippableFact]
    public async Task Daily_run_leaves_an_organization_being_set_up_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var live = await SetupAsync();
        var setup = await SetupAsync();
        var livePart = await PartAsync(live, "LIVE", [new(live.StoreA)]);
        var setupPart = await PartAsync(setup, "SETUP", [new(setup.StoreA)]);
        await PostAsync(live, Open(livePart, live.StoreA, 10, D(2025, 10, 1)));
        await PostAsync(setup, Open(setupPart, setup.StoreA, 10, D(2025, 10, 1)));
        // Start clean: a save may already have calculated either organization.
        await InDbAsync(db => db.StockRecommendations.IgnoreQueryFilters().Where(r => r.TenantId == live.Tenant || r.TenantId == setup.Tenant).ExecuteDeleteAsync());
        await InDbAsync(db => db.Tenants.IgnoreQueryFilters().Where(t => t.Id == setup.Tenant).ExecuteUpdateAsync(x => x.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow)));
        try
        {
            using var scope = fx.Factory!.Services.CreateScope();
            await StockOptimisationService.RunDailyAsync(scope.ServiceProvider, Now, default);
        }
        finally
        {
            await InDbAsync(db => db.Tenants.IgnoreQueryFilters().Where(t => t.Id == setup.Tenant).ExecuteUpdateAsync(x => x.SetProperty(t => t.SetupSince, (DateTimeOffset?)null)));
        }
        Assert.Equal(LocalToday, (await RowAsync(livePart, live.StoreA)).CalculatedOn);
        Assert.Empty(await RowsAsync(setup));
    }

    /// <summary>
    /// Replacing an organization's recommendations removes them a few thousand rows per statement (DELETE TOP), so a large organization's delete does not
    /// escalate to a table lock that would hold up every other organization's reads.
    /// </summary>
    [SkippableFact]
    public async Task Recommendations_are_deleted_in_chunks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        foreach (var no in new[] { "C1", "C2", "C3", "C4", "C5" }) await PartAsync(w, no, [new(w.StoreA)]);
        await RecalcAsync(w);
        Assert.Equal(5, (await RowsAsync(w)).Count);
        var deletes = new DeleteRecorder();
        using var scope = fx.Factory!.Services.CreateScope();
        var options = new DbContextOptionsBuilder<CmmsDbContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>()).AddInterceptors(deletes).Options;
        await using (var db = new CmmsDbContext(options, new FixedTenantContext(w.Tenant)))
            Assert.Equal(5, await StockOptimisationService.DeleteAllAsync(db, default, chunk: 2));
        Assert.Equal(3, deletes.Seen.Count); // 2 + 2 + 1
        Assert.All(deletes.Seen, sql => Assert.Contains("DELETE TOP(", sql));
        Assert.Empty(await RowsAsync(w));
        Assert.Equal(4000, StockOptimisationService.DeleteChunk); // under SQL Server's 5,000-lock escalation point
    }

    /// <summary>Keeps the text of every DELETE the context sends.</summary>
    private sealed class DeleteRecorder : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Seen { get; } = new();

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("DELETE", StringComparison.OrdinalIgnoreCase)) Seen.Enqueue(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, ct);
        }
    }

    [Fact]
    public void The_daily_run_waits_60_seconds_for_the_lock() => Assert.Equal(60, StockOptimisationService.LockWait.TotalSeconds);

    [SkippableFact]
    public async Task Loading_sample_data_calculates_stock_levels()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        Assert.True(await InDbAsync(db => db.StockRecommendations.IgnoreQueryFilters().AnyAsync(r => r.TenantId == o.Tenant)));
    }
}
