using System.Net.Http.Json;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Data.Migrations;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0 data model: kits, cycle counts, shipments, part requests, staging and unit condition (tables, defaults, filters, indexes).</summary>
public class StoresModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private CmmsDbContext Db(IServiceScope scope, Guid tenant, params Guid[] siteIds) =>
        new(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(),
            new FixedTenantContext(tenant, Guid.NewGuid(), "Test", "Test", siteIds.Length == 0 ? null : siteIds));

    private static Store NewStore(Guid siteId, string code) => new() { Code = code, Name = code, SiteId = siteId };
    private static Part NewPart(string number) => new() { PartNumber = number, Name = number, UnitOfMeasure = "ea" };

    [SkippableFact]
    public async Task New_tables_round_trip_under_tenant_filters()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        using var scope = fx.Factory!.Services.CreateScope();
        var today = Today;
        await using (var db = Db(scope, org.Tenant))
        {
            var kit = NewPart("KIT-1"); kit.IsKit = true;
            var comp = NewPart("COMP-1");
            var store = NewStore(org.Site, "ST1"); store.StagingBin = "STAGE-1";
            var wo = new WorkOrder { Number = "WO-1", Title = "T", SiteId = org.Site, PartsReadyAt = DateTimeOffset.UtcNow };
            var tx = new StockTransaction { Type = StockTransactionType.KitOut, PartId = comp.Id, StoreId = store.Id, Quantity = -2, Date = today, KitPartId = kit.Id, CreatedAt = DateTimeOffset.UtcNow };
            var count = new StockCount { StoreId = store.Id, Name = "Cycle", Kind = StockCountKind.Cycle };
            db.AddRange(kit, comp, store, wo, tx, count,
                new StockLevel { PartId = comp.Id, StoreId = store.Id, QuantityOnHand = 5, AbcClass = AbcClass.A, AbcValue = 12.5m, AbcSetAt = DateTimeOffset.UtcNow, AbcPinned = true, LastCountedOn = today, NextCountOn = today.AddDays(30) },
                new KitComponent { KitPartId = kit.Id, ComponentPartId = comp.Id, QuantityPerKit = 2 },
                new StockCountItem { StockCountId = count.Id, PartId = comp.Id, Order = 1 },
                new WorkOrderPart { WorkOrderId = wo.Id, PartId = comp.Id, StoreId = store.Id, Quantity = 3, StagedQuantity = 1, StagedAt = DateTimeOffset.UtcNow, StagedById = org.AdminId },
                new PartRequest { WorkOrderId = wo.Id, PartId = comp.Id, StoreId = store.Id, Quantity = 1, PlannedAfter = 4, RequestedById = org.AdminId, RequestedByName = "Admin", RequestedAt = DateTimeOffset.UtcNow, NeededBy = today, ClientId = "c1" });
            var shipment = new Shipment { Number = "TR-00001", FromStoreId = store.Id, ToStoreId = store.Id, FromSiteId = org.Site, ToSiteId = org.Site, ShippedOn = today };
            shipment.Lines.Add(new ShipmentLine { PartId = comp.Id, Quantity = 2, UnitCost = 1.5m, TransferOutId = tx.Id, Lost = 0.5m, LossReason = "Damaged" });
            db.Add(shipment);
            await db.SaveChangesAsync();
        }

        async Task<int[]> Counts(Guid tenant)
        {
            await using var db = Db(scope, tenant);
            return
            [
                await db.KitComponents.CountAsync(), await db.StockCountItems.CountAsync(), await db.Shipments.CountAsync(), await db.ShipmentLines.CountAsync(),
                await db.PartRequests.CountAsync(), await db.StockCounts.CountAsync(x => x.Kind == StockCountKind.Cycle), await db.WorkOrderParts.CountAsync(x => x.StagedQuantity == 1),
                await db.StockLevels.CountAsync(x => x.AbcClass == AbcClass.A && x.AbcPinned), await db.Stores.CountAsync(x => x.StagingBin == "STAGE-1"),
                await db.Parts.CountAsync(x => x.IsKit), await db.StockTransactions.CountAsync(x => x.KitPartId != null && x.Type == StockTransactionType.KitOut),
                await db.WorkOrders.CountAsync(x => x.PartsReadyAt != null),
            ];
        }
        Assert.Equal(Enumerable.Repeat(1, 12), await Counts(org.Tenant));
        Assert.Equal(Enumerable.Repeat(0, 12), await Counts(other.Tenant));
    }

    [SkippableFact]
    public async Task Shipment_is_visible_from_either_end_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var from = org.Site;
        var to = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "To", isActive = true })));
        var third = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S3", name = "Third", isActive = true })));
        using var scope = fx.Factory!.Services.CreateScope();
        Guid shipmentId;
        await using (var db = Db(scope, org.Tenant))
        {
            var part = NewPart("SH-1");
            var a = NewStore(from, "A"); var b = NewStore(to, "B");
            var tx = new StockTransaction { Type = StockTransactionType.TransferOut, PartId = part.Id, StoreId = a.Id, Quantity = -1, Date = Today, CreatedAt = DateTimeOffset.UtcNow };
            var s = new Shipment { Number = "TR-00002", FromStoreId = a.Id, ToStoreId = b.Id, FromSiteId = from, ToSiteId = to, ShippedOn = Today };
            s.Lines.Add(new ShipmentLine { PartId = part.Id, Quantity = 1, TransferOutId = tx.Id });
            db.AddRange(part, a, b, tx, s);
            await db.SaveChangesAsync();
            shipmentId = s.Id;
        }
        async Task<(int Shipments, int Lines)> SeenBy(params Guid[] sites)
        {
            await using var db = Db(scope, org.Tenant, sites);
            return (await db.Shipments.CountAsync(x => x.Id == shipmentId), await db.ShipmentLines.CountAsync(x => x.ShipmentId == shipmentId));
        }
        Assert.Equal((1, 1), await SeenBy(to));
        Assert.Equal((1, 1), await SeenBy(from));
        Assert.Equal((0, 0), await SeenBy(third));
        Assert.Equal((1, 1), await SeenBy());
    }

    [SkippableFact]
    public async Task One_open_cycle_count_per_store()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var scope = fx.Factory!.Services.CreateScope();
        Guid storeId;
        await using (var db = Db(scope, org.Tenant))
        {
            var store = NewStore(org.Site, "CC1");
            db.AddRange(store, new StockCount { StoreId = store.Id, Name = "Cycle 1", Kind = StockCountKind.Cycle });
            // A full count and a posted cycle count do not block a new cycle count.
            db.AddRange(new StockCount { StoreId = store.Id, Name = "Full", Kind = StockCountKind.Full },
                new StockCount { StoreId = store.Id, Name = "Old cycle", Kind = StockCountKind.Cycle, Status = StockCountStatus.Posted });
            await db.SaveChangesAsync();
            storeId = store.Id;
        }
        await using var db2 = Db(scope, org.Tenant);
        db2.Add(new StockCount { StoreId = storeId, Name = "Cycle 2", Kind = StockCountKind.Cycle });
        await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync());
    }

    [Fact]
    public void Existing_counts_are_full_and_existing_units_are_new()
    {
        Assert.Equal(StockCountKind.Full, new StockCount { StoreId = Guid.NewGuid(), Name = "N" }.Kind);
        // The model leaves a new unit's condition empty; only the migration marks the units that already exist as New.
        Assert.Null(new Asset { Name = "U", AssetNumber = "A-1", SiteId = Guid.NewGuid(), PartId = Guid.NewGuid() }.Condition);
        Assert.Equal(0m, new WorkOrderPart().StagedQuantity);
        var settings = new TenantSettings();
        Assert.Equal("TR-", settings.ShipmentNumberPrefix);
        Assert.False(settings.Inventory.CycleCounting);
        Assert.Equal((80, 15, 30, 90, 365, 80, 50), (settings.Inventory.AbcShareA, settings.Inventory.AbcShareB, settings.Inventory.IntervalA, settings.Inventory.IntervalB, settings.Inventory.IntervalC, settings.Inventory.RefurbishedRate, settings.Inventory.UsedRate));
        Assert.Empty(settings.Inventory.DailyLines);
    }

    [Fact]
    public void Migration_marks_existing_counts_full_and_existing_units_new()
    {
        var up = new KitsAbcStaging0340().UpOperations.OfType<SqlOperation>().Select(o => o.Sql).ToList();
        Assert.Contains("UPDATE [StockCounts] SET [Kind] = 1", up);
        Assert.Contains("UPDATE [Assets] SET [Condition] = 1 WHERE [PartId] IS NOT NULL", up);
        Assert.Equal(2, up.Count);
    }

    [Fact]
    public void Shipments_are_numbered_with_their_own_prefix()
    {
        var (sequence, prefix) = Numbering.For(new TenantSettings { ShipmentNumberPrefix = "SH-" }, null, NumberKind.Shipment);
        Assert.Equal(("Shipment", "SH-"), (sequence, prefix));
        Assert.Equal("shipment", Numbering.KindWords(sequence));
    }
}
