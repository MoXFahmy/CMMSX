using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: stock sent from one store to another travels "in transit" until it is received, sent back or written off.</summary>
public class ShipmentTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    /// <summary>MAIN at the organization's site with 10 of P-1 bought at 5; FAR, an empty store at a second site.</summary>
    private sealed record World(Loop.Org Org, Guid Main, Guid SiteB, Guid Far, Guid Part)
    {
        public HttpClient C => Org.Admin;
    }

    private static async Task<Guid> PartAsync(HttpClient c, string no, Guid[] stores, bool shelf = false, bool serial = false, decimal reorderLevel = 0, decimal reorderQty = 0) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 5, isCritical = false, isShelfItem = shelf, allowNegativeStock = false, isSerialTracked = serial,
            levels = stores.Select(s => new { storeId = s, bin = "A1", minLevel = 0, reorderLevel, maxLevel = 0, reorderQuantity = reorderQty }).ToArray(),
        })));

    private static Task<HttpResponseMessage> Receive(HttpClient c, Guid part, Guid store, decimal qty, decimal cost, string? batch = null, DateOnly? expiry = null) =>
        c.PostAsJsonAsync("/api/inventory/receive", new { partId = part, storeId = store, quantity = qty, unitCost = cost, batchNumber = batch, expiryDate = expiry });

    private async Task<World> WorldAsync(decimal stock = 10, decimal cost = 5)
    {
        var org = await OrgAsync(fx, emailOn: false);
        var main = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main", siteId = org.Site })));
        var siteB = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Far site", isActive = true })));
        var far = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/stores", new { code = "FAR", name = "Far", siteId = siteB })));
        var part = await PartAsync(org.Admin, "P-1", [main, far]);
        if (stock > 0) await Ok(await Receive(org.Admin, part, main, stock, cost));
        return new World(org, main, siteB, far, part);
    }

    private static Task<HttpResponseMessage> Ship(HttpClient c, Guid from, Guid to, object[] lines, bool confirm = false) =>
        c.PostAsJsonAsync("/api/inventory/shipments", new { fromStoreId = from, toStoreId = to, lines, confirm });

    /// <summary>Ships <paramref name="qty"/> of the world's part from MAIN to FAR; returns the shipment's id and its one line's id.</summary>
    private static async Task<(Guid Id, Guid Line, string Number)> ShipAsync(World w, decimal qty, HttpClient? as_ = null)
    {
        var s = await Ok(await Ship(as_ ?? w.C, w.Main, w.Far, [new { partId = w.Part, quantity = qty }]));
        return (Id(s), s.GetProperty("lines")[0].GetProperty("id").GetGuid(), s.GetProperty("number").GetString()!);
    }

    private static Task<HttpResponseMessage> ReceiveLines(HttpClient c, Guid shipment, params (Guid Line, decimal Qty)[] lines) =>
        c.PostAsJsonAsync($"/api/inventory/shipments/{shipment}/receive", new { lines = lines.Select(l => new { lineId = l.Line, quantity = l.Qty }).ToArray() });

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid shipment) => await Ok(await c.GetAsync($"/api/inventory/shipments/{shipment}"));

    private static async Task<string> StatusAsync(HttpClient c, Guid shipment) => (await DetailAsync(c, shipment)).GetProperty("status").GetString()!;

    private static async Task<decimal> LevelAsync(HttpClient c, Guid part, Guid store) =>
        (await Ok(await c.GetAsync($"/api/parts/{part}"))).GetProperty("levels").EnumerateArray()
            .Where(l => l.GetProperty("storeId").GetGuid() == store).Select(l => l.GetProperty("quantityOnHand").GetDecimal()).SingleOrDefault();

    private Task<List<StockTransaction>> LedgerAsync(Guid part) =>
        DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().AsNoTracking().Where(t => t.PartId == part).OrderBy(t => t.CreatedAt).ToListAsync());

    private Task<ShipmentLine> LineRowAsync(Guid line) => DbAsync(fx, db => db.ShipmentLines.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == line));

    private static async Task Refused(HttpResponseMessage r, string message)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"{(int)r.StatusCode}: {body}");
        Assert.Contains(message, body);
    }

    private static async Task<decimal> StockValueAsync(HttpClient c) =>
        (await Ok(await c.GetAsync("/api/reports/stock-valuation"))).GetProperty("summary")[0].GetProperty("value").GetDecimal();

    private static async Task<Dictionary<string, decimal>> ValuationRowsAsync(HttpClient c) =>
        (await Ok(await c.GetAsync("/api/reports/stock-valuation"))).GetProperty("rows").EnumerateArray()
            .ToDictionary(r => r.GetProperty("group").GetString()!, r => r.GetProperty("value").GetDecimal());

    [Fact]
    public void Status_follows_what_became_of_the_lines()
    {
        static ShipmentLine L(decimal q, decimal received = 0, decimal back = 0, decimal lost = 0) => new() { Quantity = q, Received = received, SentBack = back, Lost = lost };
        Assert.Equal(6m, Shipments.InTransit(L(10, 3, 1)));
        Assert.Equal(ShipmentStatus.InTransit, Shipments.StatusOf([L(10), L(2)]));
        Assert.Equal(ShipmentStatus.PartlyReceived, Shipments.StatusOf([L(10, 4), L(2)]));
        Assert.Equal(ShipmentStatus.Received, Shipments.StatusOf([L(10, 10), L(2, 2)]));
        Assert.Equal(ShipmentStatus.Returned, Shipments.StatusOf([L(10, back: 10), L(2, back: 2)]));
        Assert.Equal(ShipmentStatus.Closed, Shipments.StatusOf([L(10, 4, lost: 6)]));
        Assert.Equal(ShipmentStatus.Closed, Shipments.StatusOf([L(10, lost: 10)]));
        Assert.Equal(ShipmentStatus.Closed, Shipments.StatusOf([L(10, 10), L(2, back: 2)]));
        // The refusal a part switch gets is said in Arabic too (it is returned, not thrown, so the coverage scan can't see it).
        Assert.NotEqual(Shipments.InTransitSwitch, Translator.T(Shipments.InTransitSwitch, "ar"));
    }

    [SkippableFact]
    public async Task Shipping_takes_stock_out_of_the_sender_and_into_neither_store()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();

        var (id, line, number) = await ShipAsync(w, 4);
        Assert.StartsWith("TR-", number);
        Assert.Equal(6m, await LevelAsync(w.C, w.Part, w.Main));
        Assert.Equal(0m, await LevelAsync(w.C, w.Part, w.Far));
        var page = await Ok(await w.C.GetAsync($"/api/parts/{w.Part}"));
        Assert.Equal(6m, page.GetProperty("onHand").GetDecimal());
        var transit = Assert.Single(page.GetProperty("inTransit").EnumerateArray());
        Assert.Equal((w.Far, "FAR", 4m), (transit.GetProperty("toStoreId").GetGuid(), transit.GetProperty("code").GetString(), transit.GetProperty("quantity").GetDecimal()));

        var o = (await LedgerAsync(w.Part)).Single(t => t.Type == StockTransactionType.TransferOut);
        Assert.Equal((-4m, 5m, w.Main, number), (o.Quantity, o.UnitCost, o.StoreId, o.Reference));
        Assert.Equal($"Shipment {number} to FAR", o.Notes);
        Assert.DoesNotContain(await LedgerAsync(w.Part), t => t.Type == StockTransactionType.TransferIn);
        var row = await LineRowAsync(line);
        Assert.Equal((4m, 5m, o.Id), (row.Quantity, row.UnitCost, row.TransferOutId));

        var shipment = await DetailAsync(w.C, id);
        Assert.Equal("InTransit", shipment.GetProperty("status").GetString());
        Assert.Equal("MAIN", shipment.GetProperty("from").GetProperty("code").GetString());
        Assert.Equal("FAR", shipment.GetProperty("to").GetProperty("code").GetString());
        var listed = Assert.Single((await Ok(await w.C.GetAsync($"/api/inventory/shipments?storeId={w.Far}"))).EnumerateArray());
        Assert.Equal(id, Id(listed));
        Assert.Equal(20m, listed.GetProperty("valueInTransit").GetDecimal());
        Assert.Empty((await Ok(await w.C.GetAsync("/api/inventory/shipments?status=Received"))).EnumerateArray());
    }

    [SkippableFact]
    public async Task Partial_receipts_move_status_to_partly_received_then_received()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, line, number) = await ShipAsync(w, 10);

        await Ok(await ReceiveLines(w.C, id, (line, 4)));
        Assert.Equal("PartlyReceived", await StatusAsync(w.C, id));
        Assert.Equal(4m, await LevelAsync(w.C, w.Part, w.Far));

        await Ok(await ReceiveLines(w.C, id, (line, 6)));
        Assert.Equal("Received", await StatusAsync(w.C, id));
        Assert.Equal(10m, await LevelAsync(w.C, w.Part, w.Far));
        Assert.Equal(0m, await LevelAsync(w.C, w.Part, w.Main));
        Assert.Empty((await Ok(await w.C.GetAsync($"/api/parts/{w.Part}"))).GetProperty("inTransit").EnumerateArray());

        var ledger = await LedgerAsync(w.Part);
        var o = ledger.Single(t => t.Type == StockTransactionType.TransferOut);
        var ins = ledger.Where(t => t.Type == StockTransactionType.TransferIn).ToList();
        Assert.Equal([4m, 6m], ins.Select(t => t.Quantity));
        Assert.All(ins, t => Assert.Equal((w.Far, 5m, o.Id, number), (t.StoreId, t.UnitCost, t.RelatedTransactionId, t.Reference)));
    }

    [SkippableFact]
    public async Task Receiving_more_than_in_transit_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, line, _) = await ShipAsync(w, 10);

        await Refused(await ReceiveLines(w.C, id, (line, 11)), "Only 10 of P-1 is still in transit.");
        await Refused(await ReceiveLines(w.C, id, (line, 0)), "Quantity must be positive.");
        Assert.Equal(0m, await LevelAsync(w.C, w.Part, w.Far));
        Assert.Equal(0m, (await LineRowAsync(line)).Received);
        Assert.Equal("InTransit", await StatusAsync(w.C, id));

        await Ok(await ReceiveLines(w.C, id, (line, 7)));
        await Refused(await ReceiveLines(w.C, id, (line, 4)), "Only 3 of P-1 is still in transit.");
        Assert.Equal(7m, await LevelAsync(w.C, w.Part, w.Far));
    }

    [SkippableFact]
    public async Task Receipts_racing_never_exceed_in_transit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, line, _) = await ShipAsync(w, 10);
        await Ok(await ReceiveLines(w.C, id, (line, 5)));

        // Two people, each on their own connection, receive the last 5 at the same moment: one gets them, the other is told none are left.
        async Task<DomainException?> TryAsync()
        {
            using var scope = fx.Factory!.Services.CreateScope();
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
            var ctx = new FixedTenantContext(w.Org.Tenant, w.Org.AdminId, "Racer", source: "Web");
            await using var db = new CmmsDbContext(options, ctx);
            try { await ShipmentService.ReceiveAsync(db, ctx, id, Today, [(line, 5m)], default); return null; }
            catch (DomainException e) { return e; }
        }
        var results = await Task.WhenAll(TryAsync(), TryAsync());

        Assert.Single(results, r => r is null);
        Assert.Equal("Only 0 of P-1 is still in transit.", Assert.Single(results, r => r is not null)!.Message);
        Assert.Equal(10m, (await LineRowAsync(line)).Received);
        Assert.Equal(10m, await LevelAsync(w.C, w.Part, w.Far));
        Assert.Equal([5m, 5m], (await LedgerAsync(w.Part)).Where(t => t.Type == StockTransactionType.TransferIn).Select(t => t.Quantity)); // 5 by hand, 5 by the winner
        Assert.Equal("Received", await StatusAsync(w.C, id));
    }

    [SkippableFact]
    public async Task Send_back_returns_to_the_sender_at_the_line_cost()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, line, number) = await ShipAsync(w, 10);
        await Ok(await Receive(w.C, w.Part, w.Main, 10, 20)); // the average moves on (to 12.5) while the parts travel

        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/shipments/{id}/send-back", new { }));
        Assert.Equal("Returned", await StatusAsync(w.C, id));
        Assert.Equal(20m, await LevelAsync(w.C, w.Part, w.Main));
        Assert.Equal(0m, await LevelAsync(w.C, w.Part, w.Far));
        Assert.Equal(10m, (await LineRowAsync(line)).SentBack);
        var back = (await LedgerAsync(w.Part)).Single(t => t.Type == StockTransactionType.TransferIn);
        var o = (await LedgerAsync(w.Part)).Single(t => t.Type == StockTransactionType.TransferOut);
        Assert.Equal((w.Main, 10m, 5m, o.Id, number), (back.StoreId, back.Quantity, back.UnitCost, back.RelatedTransactionId, back.Reference));

        await Refused(await w.C.PostAsJsonAsync($"/api/inventory/shipments/{id}/send-back", new { }), "Nothing on this shipment is still in transit.");
        await Refused(await ReceiveLines(w.C, id, (line, 1)), "Only 0 of P-1 is still in transit.");
    }

    [SkippableFact]
    public async Task Close_short_needs_a_reason_and_leaves_the_sender_balance_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, line, number) = await ShipAsync(w, 10);

        await Refused(await w.C.PostAsJsonAsync($"/api/inventory/shipments/{id}/close-short", new { reason = " " }), "Enter the reason for the loss.");
        Assert.Equal("InTransit", await StatusAsync(w.C, id));

        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/shipments/{id}/close-short", new { reason = "Fell off the truck" }));
        Assert.Equal("Closed", await StatusAsync(w.C, id));
        Assert.Equal(0m, await LevelAsync(w.C, w.Part, w.Main));
        Assert.Equal(0m, await LevelAsync(w.C, w.Part, w.Far));
        var row = await LineRowAsync(line);
        Assert.Equal((10m, "Fell off the truck"), (row.Lost, row.LossReason));
        var ledger = await LedgerAsync(w.Part);
        var lost = ledger.Single(t => t.Type == StockTransactionType.Adjustment);
        Assert.Equal((w.Main, -10m, 5m, number), (lost.StoreId, lost.Quantity, lost.UnitCost, lost.Reference));
        Assert.Equal($"Lost in transit, shipment {number}: Fell off the truck", lost.Notes);
        Assert.Equal((w.Main, 10m, 5m), ledger.Where(t => t.Type == StockTransactionType.TransferIn).Select(t => (t.StoreId, t.Quantity, t.UnitCost)).Single());
        Assert.Equal(0m, await StockValueAsync(w.C));
    }

    [SkippableFact]
    public async Task Close_short_after_partial_receipt_takes_only_what_is_left()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, line, _) = await ShipAsync(w, 10);
        await Ok(await ReceiveLines(w.C, id, (line, 4)));

        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/shipments/{id}/close-short", new { reason = "Short delivered" }));
        Assert.Equal("Closed", await StatusAsync(w.C, id));
        var row = await LineRowAsync(line);
        Assert.Equal((4m, 0m, 6m), (row.Received, row.SentBack, row.Lost));
        Assert.Equal(4m, await LevelAsync(w.C, w.Part, w.Far));
        Assert.Equal(0m, await LevelAsync(w.C, w.Part, w.Main));
        Assert.Equal(-6m, (await LedgerAsync(w.Part)).Single(t => t.Type == StockTransactionType.Adjustment).Quantity);
        Assert.Equal(20m, await StockValueAsync(w.C));
    }

    [SkippableFact]
    public async Task Batch_and_expiry_travel_with_the_line()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stock: 0);
        var oil = await PartAsync(w.C, "OIL-1", [w.Main, w.Far], shelf: true);
        var expiry = new DateOnly(2027, 6, 30);
        await Ok(await Receive(w.C, oil, w.Main, 10, 3, "B1", expiry));

        await Refused(await Ship(w.C, w.Main, w.Far, [new { partId = oil, quantity = 4 }]), "OIL-1 is a shelf-life item: enter the batch number.");
        var s = await Ok(await Ship(w.C, w.Main, w.Far, [new { partId = oil, quantity = 4, batchNumber = "B1" }]));
        var line = s.GetProperty("lines")[0].GetProperty("id").GetGuid();
        var row = await LineRowAsync(line);
        Assert.Equal(("B1", (DateOnly?)expiry, 3m), (row.BatchNumber, row.ExpiryDate, row.UnitCost));

        await Ok(await ReceiveLines(w.C, Id(s), (line, 4)));
        var transferIn = (await LedgerAsync(oil)).Single(t => t.Type == StockTransactionType.TransferIn);
        Assert.Equal(("B1", (DateOnly?)expiry, w.Far), (transferIn.BatchNumber, transferIn.ExpiryDate, transferIn.StoreId));
        var batches = (await Ok(await w.C.GetAsync($"/api/parts/{oil}"))).GetProperty("batches").EnumerateArray()
            .ToDictionary(b => b.GetProperty("storeId").GetGuid(), b => (b.GetProperty("quantity").GetDecimal(), b.GetProperty("expiry").GetString()));
        Assert.Equal((4m, "2027-06-30"), batches[w.Far]);
        Assert.Equal((6m, "2027-06-30"), batches[w.Main]);
    }

    [SkippableFact]
    public async Task Total_valuation_is_unchanged_across_ship_and_receive()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        Assert.Equal(50m, await StockValueAsync(w.C));

        var (id, line, _) = await ShipAsync(w, 4);
        Assert.Equal(50m, await StockValueAsync(w.C));
        var rows = await ValuationRowsAsync(w.C);
        Assert.Equal(30m, rows["MAIN · Main"]);
        Assert.Equal(20m, rows["FAR · Far (in transit)"]);
        Assert.False(rows.ContainsKey("FAR · Far"));

        await Ok(await ReceiveLines(w.C, id, (line, 4)));
        Assert.Equal(50m, await StockValueAsync(w.C));
        rows = await ValuationRowsAsync(w.C);
        Assert.Equal(20m, rows["FAR · Far"]);
        Assert.False(rows.ContainsKey("FAR · Far (in transit)"));
    }

    [SkippableFact]
    public async Task Average_cost_basis_includes_stock_in_transit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stock: 10, cost: 10);
        await ShipAsync(w, 10); // nothing left on hand anywhere: all 10 are on the road

        await Ok(await Receive(w.C, w.Part, w.Main, 10, 20));
        Assert.Equal(15m, (await Ok(await w.C.GetAsync($"/api/parts/{w.Part}"))).GetProperty("averageCost").GetDecimal());
    }

    [SkippableFact]
    public async Task Proposal_counts_in_transit_as_on_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stock: 0);
        var part = await PartAsync(w.C, "R-1", [w.Main, w.Far], reorderLevel: 5, reorderQty: 10);
        await Ok(await Receive(w.C, part, w.Main, 50, 5));

        async Task<JsonElement?> FarRow() => (await Ok(await w.C.GetAsync($"/api/inventory/proposal?storeId={w.Far}"))).EnumerateArray()
            .Where(r => r.GetProperty("partId").GetGuid() == part).Select(r => (JsonElement?)r).SingleOrDefault();

        Assert.Equal(0m, (await FarRow())!.Value.GetProperty("onOrder").GetDecimal());
        await Ok(await Ship(w.C, w.Main, w.Far, [new { partId = part, quantity = 3 }]));
        Assert.Equal(3m, (await FarRow())!.Value.GetProperty("onOrder").GetDecimal());
        await Ok(await Ship(w.C, w.Main, w.Far, [new { partId = part, quantity = 5 }]));
        Assert.Null(await FarRow()); // 8 on the way: above the re-order level of 5
    }

    [SkippableFact]
    public async Task Shortage_shows_on_its_way()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var wo = Id(await Ok(await w.C.PostAsJsonAsync("/api/work-orders", new { title = "Far job", siteId = w.SiteB, type = "Corrective", priority = "Medium" })));
        await Ok(await w.C.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = w.Part, storeId = w.Far, quantity = 5 }));

        async Task<JsonElement> FarShortage() => (await Ok(await w.C.GetAsync($"/api/inventory/shortages?storeId={w.Far}"))).EnumerateArray()
            .Single(r => r.GetProperty("partId").GetGuid() == w.Part);
        Assert.Equal(0m, (await FarShortage()).GetProperty("onItsWay").GetDecimal());

        await ShipAsync(w, 3);
        var row = await FarShortage();
        Assert.Equal((5m, 3m), (row.GetProperty("short").GetDecimal(), row.GetProperty("onItsWay").GetDecimal()));
    }

    [SkippableFact]
    public async Task Shipment_visible_from_either_end_and_receivable_without_seeing_the_sender()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var siteC = Id(await Ok(await w.C.PostAsJsonAsync("/api/sites", new { code = "S3", name = "Third site", isActive = true })));
        var farKeeper = await UserAsync(fx, w.C, "Technician", [w.SiteB], "Far keeper");
        var stranger = await UserAsync(fx, w.C, "Technician", [siteC], "Stranger");
        var (id, line, _) = await ShipAsync(w, 4);

        Assert.Equal(id, Id(Assert.Single((await Ok(await farKeeper.Client.GetAsync("/api/inventory/shipments"))).EnumerateArray())));
        var seen = await DetailAsync(farKeeper.Client, id);
        Assert.Equal("MAIN", seen.GetProperty("from").GetProperty("code").GetString());
        Assert.Empty((await Ok(await stranger.Client.GetAsync("/api/inventory/shipments"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.GetAsync($"/api/inventory/shipments/{id}")).StatusCode);
        await Refused(await ReceiveLines(stranger.Client, id, (line, 1)), "Shipment not found.");

        // The far keeper can't see MAIN or its TransferOut, yet receives at the line's cost; sending back posts into MAIN, which they can't see.
        await Refused(await farKeeper.Client.PostAsJsonAsync($"/api/inventory/shipments/{id}/send-back", new { }), "Store not found.");
        await Refused(await farKeeper.Client.PostAsJsonAsync($"/api/inventory/shipments/{id}/close-short", new { reason = "Lost" }), "Store not found.");
        await Ok(await ReceiveLines(farKeeper.Client, id, (line, 4)));
        Assert.Equal(4m, await LevelAsync(w.C, w.Part, w.Far));
        var transferIn = (await LedgerAsync(w.Part)).Single(t => t.Type == StockTransactionType.TransferIn);
        Assert.Equal((5m, w.Far), (transferIn.UnitCost, transferIn.StoreId));
        Assert.Equal("Received", await StatusAsync(farKeeper.Client, id));
    }

    [SkippableFact]
    public async Task Site_limited_keeper_can_ship_to_any_store_seeing_code_name_site_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var mainKeeper = await UserAsync(fx, w.C, "Technician", [w.Org.Site], "Main keeper");
        var closed = Id(await Ok(await w.C.PostAsJsonAsync("/api/stores", new { code = "OLD", name = "Old", siteId = w.SiteB, isActive = false })));

        var stores = (await Ok(await mainKeeper.Client.GetAsync("/api/stores"))).EnumerateArray().Select(s => s.GetProperty("code").GetString()).ToList();
        Assert.Equal(["MAIN"], stores);
        var destinations = (await Ok(await mainKeeper.Client.GetAsync("/api/inventory/stores/destinations"))).EnumerateArray().ToList();
        Assert.Equal(["FAR", "MAIN"], destinations.Select(d => d.GetProperty("code").GetString()));
        var far = destinations.Single(d => d.GetProperty("code").GetString() == "FAR");
        Assert.Equal(["id", "code", "name", "siteId", "siteName"], far.EnumerateObject().Select(p => p.Name));
        Assert.Equal((w.Far, "Far", "Far site"), (Id(far), far.GetProperty("name").GetString(), far.GetProperty("siteName").GetString()));

        var (id, _, _) = await ShipAsync(w, 4, mainKeeper.Client);
        Assert.Equal(6m, await LevelAsync(w.C, w.Part, w.Main));
        Assert.Equal("FAR", (await DetailAsync(mainKeeper.Client, id)).GetProperty("to").GetProperty("code").GetString());
        // Shipping reveals nothing more of the far store: its stock stays out of sight.
        Assert.DoesNotContain((await Ok(await mainKeeper.Client.GetAsync($"/api/parts/{w.Part}"))).GetProperty("levels").EnumerateArray(), l => l.GetProperty("storeId").GetGuid() == w.Far);
        Assert.Equal(["MAIN"], (await Ok(await mainKeeper.Client.GetAsync("/api/stores"))).EnumerateArray().Select(s => s.GetProperty("code").GetString()));
        await Refused(await Ship(mainKeeper.Client, w.Main, closed, [new { partId = w.Part, quantity = 1 }]), "Store OLD is inactive.");
        await Refused(await Ship(mainKeeper.Client, w.Main, w.Main, [new { partId = w.Part, quantity = 1 }]), "Choose a different store to ship to.");
        await Refused(await Ship(mainKeeper.Client, w.Far, w.Main, [new { partId = w.Part, quantity = 1 }]), "Store not found.");
        await Refused(await Ship(mainKeeper.Client, w.Main, w.Far, [new { partId = w.Part, quantity = 0 }]), "Quantity must not be zero.");
    }

    [SkippableFact]
    public async Task Serial_parts_cannot_be_shipped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var pump = await PartAsync(w.C, "PUMP-1", [w.Main, w.Far], serial: true);

        await Refused(await Ship(w.C, w.Main, w.Far, [new { partId = pump, quantity = 1 }]), "PUMP-1 is serial-tracked: transfer its units one by one.");
        await Refused(await w.C.PostAsJsonAsync("/api/inventory/transfer", new { partId = pump, fromStoreId = w.Main, toStoreId = w.Far, quantity = 1, mode = "ship" }),
            "PUMP-1 is serial-tracked: transfer its units one by one.");
        Assert.Empty((await Ok(await w.C.GetAsync("/api/inventory/shipments"))).EnumerateArray());
    }

    [SkippableFact]
    public async Task Part_in_transit_cannot_switch_to_serial_or_shelf()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, line, _) = await ShipAsync(w, 4);
        object Edit(bool shelf) => new { partNumber = "P-1", name = "Part P-1", unitOfMeasure = "EA", standardPrice = 5, isCritical = false, isShelfItem = shelf, allowNegativeStock = false };

        const string Refusal = "P-1 has stock in transit: receive or close its shipments first.";
        await Refused(await w.C.PutAsJsonAsync($"/api/parts/{w.Part}", Edit(shelf: true)), Refusal);
        await Refused(await w.C.PostAsJsonAsync($"/api/parts/{w.Part}/serial-tracking", new { on = true, stores = Array.Empty<object>() }), Refusal);
        // Other edits of the part still go through.
        await Ok(await w.C.PutAsJsonAsync($"/api/parts/{w.Part}", Edit(shelf: false)));

        await Ok(await ReceiveLines(w.C, id, (line, 4)));
        await Ok(await w.C.PutAsJsonAsync($"/api/parts/{w.Part}", Edit(shelf: true)));
    }

    private const string OpenShipments = "Receive or send back this store's open shipments first.";

    private static Task<HttpResponseMessage> EditStore(World w, Guid store, string code, string name, Guid site, bool active) =>
        w.C.PutAsJsonAsync($"/api/stores/{store}", new { code, name, siteId = site, isActive = active });

    [SkippableFact]
    public async Task A_store_with_an_open_shipment_cannot_be_deleted_until_it_is_closed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, _, _) = await ShipAsync(w, 4);

        await Refused(await w.C.DeleteAsync($"/api/stores/{w.Far}"), OpenShipments); // the receiving end
        await Refused(await w.C.DeleteAsync($"/api/stores/{w.Main}"), OpenShipments); // the sending end

        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/shipments/{id}/send-back", new { }));
        Assert.Equal(HttpStatusCode.NoContent, (await w.C.DeleteAsync($"/api/stores/{w.Far}")).StatusCode);
    }

    [SkippableFact]
    public async Task A_store_with_an_open_shipment_cannot_change_site_until_it_is_closed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, _, _) = await ShipAsync(w, 4);

        await Refused(await EditStore(w, w.Far, "FAR", "Far", w.Org.Site, true), OpenShipments);
        // Other edits of the store still go through while the shipment is on its way.
        await Ok(await EditStore(w, w.Far, "FAR", "Far store", w.SiteB, true));

        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/shipments/{id}/send-back", new { }));
        await Ok(await EditStore(w, w.Far, "FAR", "Far store", w.Org.Site, true));
    }

    [SkippableFact]
    public async Task A_store_with_an_open_shipment_cannot_be_switched_off_until_it_is_closed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var (id, line, _) = await ShipAsync(w, 4);

        await Refused(await EditStore(w, w.Far, "FAR", "Far", w.SiteB, false), OpenShipments);
        await Refused(await EditStore(w, w.Main, "MAIN", "Main", w.Org.Site, false), OpenShipments);
        // Partly received is still open.
        await Ok(await ReceiveLines(w.C, id, (line, 1)));
        Assert.Equal("PartlyReceived", await StatusAsync(w.C, id));
        await Refused(await EditStore(w, w.Far, "FAR", "Far", w.SiteB, false), OpenShipments);

        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/shipments/{id}/send-back", new { }));
        await Ok(await EditStore(w, w.Far, "FAR", "Far", w.SiteB, false));
        // Switching it back on was never blocked.
        await Ok(await EditStore(w, w.Far, "FAR", "Far", w.SiteB, true));
    }

    [SkippableFact]
    public async Task Arrives_now_to_a_store_at_another_site_says_to_ship_instead()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var mainKeeper = await UserAsync(fx, w.C, "Technician", [w.Org.Site], "Main keeper");

        await Refused(await mainKeeper.Client.PostAsJsonAsync("/api/inventory/transfer", new { partId = w.Part, fromStoreId = w.Main, toStoreId = w.Far, quantity = 1, mode = "now" }),
            "That store is at another site. Ship the stock instead.");
        await Refused(await mainKeeper.Client.PostAsJsonAsync("/api/inventory/transfer", new { partId = w.Part, fromStoreId = w.Main, toStoreId = Guid.NewGuid(), quantity = 1, mode = "now" }),
            "Store not found.");
        Assert.Equal(10m, await LevelAsync(w.C, w.Part, w.Main));
        // Shipping it is what works.
        await Ok(await mainKeeper.Client.PostAsJsonAsync("/api/inventory/transfer", new { partId = w.Part, fromStoreId = w.Main, toStoreId = w.Far, quantity = 1, mode = "ship" }));
    }

    [SkippableFact]
    public async Task Transfer_now_is_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var sat = Id(await Ok(await w.C.PostAsJsonAsync("/api/stores", new { code = "SAT", name = "Satellite", siteId = w.Org.Site })));

        var plain = await Ok(await w.C.PostAsJsonAsync("/api/inventory/transfer", new { partId = w.Part, fromStoreId = w.Main, toStoreId = sat, quantity = 2 }));
        var now = await Ok(await w.C.PostAsJsonAsync("/api/inventory/transfer", new { partId = w.Part, fromStoreId = w.Main, toStoreId = w.Far, quantity = 1, mode = "now" }));
        Assert.Equal(7m, await LevelAsync(w.C, w.Part, w.Main));
        Assert.Equal(2m, await LevelAsync(w.C, w.Part, sat));
        Assert.Equal(1m, await LevelAsync(w.C, w.Part, w.Far));
        var ledger = await LedgerAsync(w.Part);
        foreach (var o in new[] { Id(plain), Id(now) })
        {
            var outRow = ledger.Single(t => t.Id == o);
            Assert.Equal(StockTransactionType.TransferOut, outRow.Type);
            var inRow = ledger.Single(t => t.Id == outRow.RelatedTransactionId);
            Assert.Equal((StockTransactionType.TransferIn, o), (inRow.Type, inRow.RelatedTransactionId));
        }
        Assert.Empty((await Ok(await w.C.GetAsync("/api/inventory/shipments"))).EnumerateArray());

        // "ship" makes a one-line shipment instead: out of MAIN, into nowhere yet.
        var shipped = await Ok(await w.C.PostAsJsonAsync("/api/inventory/transfer", new { partId = w.Part, fromStoreId = w.Main, toStoreId = w.Far, quantity = 3, mode = "ship", notes = "By van" }));
        Assert.Equal(4m, await LevelAsync(w.C, w.Part, w.Main));
        Assert.Equal(1m, await LevelAsync(w.C, w.Part, w.Far));
        var shipment = await DetailAsync(w.C, shipped.GetProperty("shipmentId").GetGuid());
        Assert.Equal(shipped.GetProperty("number").GetString(), shipment.GetProperty("number").GetString());
        Assert.Equal("By van", shipment.GetProperty("note").GetString());
        var l = Assert.Single(shipment.GetProperty("lines").EnumerateArray());
        Assert.Equal((3m, 3m), (l.GetProperty("quantity").GetDecimal(), l.GetProperty("inTransit").GetDecimal()));
        Assert.Equal(Id(shipped), (await LineRowAsync(Id(l))).TransferOutId);

        var bad = await w.C.PostAsJsonAsync("/api/inventory/transfer", new { partId = w.Part, fromStoreId = w.Main, toStoreId = w.Far, quantity = 1, mode = "fly" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(4m, await LevelAsync(w.C, w.Part, w.Main));
    }
}
