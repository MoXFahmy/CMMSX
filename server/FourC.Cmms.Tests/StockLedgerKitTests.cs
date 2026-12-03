using System.Net.Http.Json;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: the kit ledger types, the kit link, the in-transit cost basis and the explicit TransferIn cost.</summary>
public class StockLedgerKitTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private sealed record Setup(Loop.Org Org, Guid Store, Guid Part, Guid Kit);

    private async Task<Setup> SetupAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        var store = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main", siteId = org.Site })));
        var part = await PartAsync(org.Admin, store, "P-1");
        var kit = await PartAsync(org.Admin, store, "K-1");
        return new Setup(org, store, part, kit);
    }

    private static async Task<Guid> PartAsync(HttpClient c, Guid store, string no) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false,
            levels = new[] { new { storeId = store, bin = "A1", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } },
        })));

    /// <summary>Runs ledger work as the organization's people: every site, or only <paramref name="sites"/>.</summary>
    private async Task<T> AsAsync<T>(Setup s, Func<CmmsDbContext, ITenantContext, Task<T>> work, params Guid[] sites)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var ctx = new FixedTenantContext(s.Org.Tenant, s.Org.AdminId, "Tester", siteIds: sites.Length == 0 ? null : sites);
        await using var db = new CmmsDbContext(options, ctx);
        return await work(db, ctx);
    }

    private Task<StockTransaction> PostAsync(Setup s, StockPost p) => AsAsync(s, (db, ctx) => StockLedger.PostAsync(db, ctx, p));
    private Task<Part> PartRowAsync(Setup s, Guid id) => AsAsync(s, (db, _) => db.Parts.AsNoTracking().SingleAsync(x => x.Id == id));
    private Task<decimal> OnHandAsync(Setup s, Guid part) => AsAsync(s, async (db, _) => await db.StockLevels.Where(l => l.PartId == part).SumAsync(l => l.QuantityOnHand));

    [SkippableFact]
    public async Task KitOut_takes_stock_out_and_KitIn_puts_it_in()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PostAsync(s, new StockPost(StockTransactionType.Receipt, s.Part, s.Store, 10, Today, UnitCost: 5));

        var o = await PostAsync(s, new StockPost(StockTransactionType.KitOut, s.Part, s.Store, 4, Today, KitPartId: s.Kit));
        Assert.Equal(-4m, o.Quantity);
        Assert.Equal(6m, await OnHandAsync(s, s.Part));

        var i = await PostAsync(s, new StockPost(StockTransactionType.KitIn, s.Part, s.Store, 3, Today, UnitCost: 5, KitPartId: s.Kit));
        Assert.Equal(3m, i.Quantity);
        Assert.Equal(9m, await OnHandAsync(s, s.Part));
    }

    [SkippableFact]
    public async Task KitIn_recalculates_average_cost_like_a_receipt()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PostAsync(s, new StockPost(StockTransactionType.Receipt, s.Part, s.Store, 10, Today, UnitCost: 5));
        await PostAsync(s, new StockPost(StockTransactionType.KitIn, s.Part, s.Store, 10, Today, UnitCost: 8, KitPartId: s.Kit));
        Assert.Equal(6.5m, (await PartRowAsync(s, s.Part)).AverageCost);
    }

    [SkippableFact]
    public async Task KitIn_needs_a_unit_cost()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var e = await Assert.ThrowsAsync<DomainException>(() => PostAsync(s, new StockPost(StockTransactionType.KitIn, s.Part, s.Store, 1, Today, KitPartId: s.Kit)));
        Assert.Equal("Enter the unit cost.", e.Message);
        e = await Assert.ThrowsAsync<DomainException>(() => PostAsync(s, new StockPost(StockTransactionType.KitIn, s.Part, s.Store, 1, Today, UnitCost: -1, KitPartId: s.Kit)));
        Assert.Equal("Enter the unit cost.", e.Message);
    }

    [SkippableFact]
    public async Task KitIn_leaves_last_purchase_price()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PostAsync(s, new StockPost(StockTransactionType.Receipt, s.Part, s.Store, 10, Today, UnitCost: 5));
        await PostAsync(s, new StockPost(StockTransactionType.KitIn, s.Part, s.Store, 10, Today, UnitCost: 8, KitPartId: s.Kit));
        Assert.Equal(5m, (await PartRowAsync(s, s.Part)).LastPurchasePrice);
    }

    [SkippableFact]
    public async Task Kit_entries_carry_the_kit_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PostAsync(s, new StockPost(StockTransactionType.Receipt, s.Part, s.Store, 10, Today, UnitCost: 5));
        var o = await PostAsync(s, new StockPost(StockTransactionType.KitOut, s.Part, s.Store, 2, Today, KitPartId: s.Kit));
        var i = await PostAsync(s, new StockPost(StockTransactionType.KitIn, s.Part, s.Store, 1, Today, UnitCost: 5, KitPartId: s.Kit));
        var rows = await AsAsync(s, (db, _) => db.StockTransactions.AsNoTracking().Where(t => t.Id == o.Id || t.Id == i.Id).ToListAsync());
        Assert.All(rows, t => Assert.Equal(s.Kit, t.KitPartId));
        Assert.Null((await AsAsync(s, (db, _) => db.StockTransactions.AsNoTracking().FirstAsync(t => t.Type == StockTransactionType.Receipt && t.PartId == s.Part))).KitPartId);
    }

    [SkippableFact]
    public async Task Average_basis_counts_stock_in_transit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var site2 = Id(await Ok(await s.Org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Site 2", isActive = true })));
        var store2 = Id(await Ok(await s.Org.Admin.PostAsJsonAsync("/api/stores", new { code = "FAR", name = "Far", siteId = site2 })));
        await PostAsync(s, new StockPost(StockTransactionType.Receipt, s.Part, s.Store, 10, Today, UnitCost: 10));
        var o = await PostAsync(s, new StockPost(StockTransactionType.TransferOut, s.Part, s.Store, 10, Today));
        await AsAsync(s, async (db, _) =>
        {
            var shipment = new Shipment { TenantId = s.Org.Tenant, Number = "SH-1", FromStoreId = s.Store, ToStoreId = store2, FromSiteId = s.Org.Site, ToSiteId = site2, ShippedOn = Today };
            shipment.Lines.Add(new ShipmentLine { TenantId = s.Org.Tenant, PartId = s.Part, Quantity = 10, UnitCost = 10, TransferOutId = o.Id });
            db.Shipments.Add(shipment);
            await db.SaveChangesAsync();
            return 0;
        });
        Assert.Equal(0m, await OnHandAsync(s, s.Part));
        Assert.Equal(10m, await AsAsync(s, (db, _) => StockLedger.AverageBasisAsync(db, s.Part, default)));

        await PostAsync(s, new StockPost(StockTransactionType.Receipt, s.Part, s.Store, 10, Today, UnitCost: 20));
        Assert.Equal(15m, (await PartRowAsync(s, s.Part)).AverageCost);
    }

    [SkippableFact]
    public async Task TransferIn_with_a_cost_does_not_read_the_TransferOut()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var site2 = Id(await Ok(await s.Org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Site 2", isActive = true })));
        var store2 = Id(await Ok(await s.Org.Admin.PostAsJsonAsync("/api/stores", new { code = "FAR", name = "Far", siteId = site2 })));
        await PostAsync(s, new StockPost(StockTransactionType.Receipt, s.Part, s.Store, 10, Today, UnitCost: 5));
        var o = await PostAsync(s, new StockPost(StockTransactionType.TransferOut, s.Part, s.Store, 4, Today));

        // A person who sees only the receiving site can't read the TransferOut's entry; the cost is given, so the post must not try.
        var i = await AsAsync(s, (db, ctx) => StockLedger.PostAsync(db, ctx,
            new StockPost(StockTransactionType.TransferIn, s.Part, store2, 4, Today, UnitCost: 7.5m, RelatedTransactionId: o.Id)), site2);
        Assert.Equal(7.5m, i.UnitCost);
        Assert.Equal(4m, i.Quantity);
    }
}
