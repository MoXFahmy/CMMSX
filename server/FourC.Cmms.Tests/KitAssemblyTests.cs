using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: assembling kits from parts in a store and breaking them back, through the stock ledger.</summary>
public class KitAssemblyTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    /// <summary>A store with parts A-1 (2 per kit, 10 each) and B-1 (1 per kit, 4 each), 10 of each in stock, and the kit K-1 made of them.</summary>
    private sealed record World(Loop.Org Org, Guid Store, Guid A, Guid B, Guid Kit)
    {
        public HttpClient C => Org.Admin;
    }

    private static async Task<Guid> PartAsync(HttpClient c, Guid store, string no, decimal price = 10) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = price, isCritical = false, isShelfItem = false, allowNegativeStock = false,
            levels = new[] { new { storeId = store, bin = "A1", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } },
        })));

    private static Task<HttpResponseMessage> Receive(HttpClient c, Guid part, Guid store, decimal qty, decimal cost) =>
        c.PostAsJsonAsync("/api/inventory/receive", new { partId = part, storeId = store, quantity = qty, unitCost = cost });

    private async Task<World> WorldAsync(decimal priceA = 10, decimal priceB = 4, decimal stock = 10)
    {
        var org = await OrgAsync(fx, emailOn: false);
        var store = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main", siteId = org.Site })));
        var a = await PartAsync(org.Admin, store, "A-1", priceA);
        var b = await PartAsync(org.Admin, store, "B-1", priceB);
        var kit = await PartAsync(org.Admin, store, "K-1", 0);
        if (stock > 0)
        {
            await Ok(await Receive(org.Admin, a, store, stock, priceA));
            await Ok(await Receive(org.Admin, b, store, stock, priceB));
        }
        await Ok(await org.Admin.PutAsJsonAsync($"/api/inventory/parts/{kit}/kit", new { isKit = true, components = new[] { new { partId = a, quantityPerKit = 2m }, new { partId = b, quantityPerKit = 1m } } }));
        return new World(org, store, a, b, kit);
    }

    private static Task<HttpResponseMessage> Assemble(World w, int kits, bool confirm = false) =>
        w.C.PostAsJsonAsync($"/api/inventory/parts/{w.Kit}/assemble", new { storeId = w.Store, kits, confirm });

    private static Task<HttpResponseMessage> Break(World w, int kits) =>
        w.C.PostAsJsonAsync($"/api/inventory/parts/{w.Kit}/break", new { storeId = w.Store, kits });

    private Task<List<StockTransaction>> LedgerAsync(Guid part) =>
        DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().AsNoTracking().Where(t => t.PartId == part).OrderBy(t => t.CreatedAt).ToListAsync());

    private Task<List<StockTransaction>> KitMovesAsync(World w) =>
        DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.KitPartId == w.Kit && (t.Type == StockTransactionType.KitIn || t.Type == StockTransactionType.KitOut)).OrderBy(t => t.CreatedAt).ToListAsync());

    private static async Task<decimal> OnHandAsync(World w, Guid part) =>
        (await Ok(await w.C.GetAsync($"/api/parts/{part}"))).GetProperty("onHand").GetDecimal();

    private static async Task<decimal> AverageAsync(World w, Guid part) =>
        (await Ok(await w.C.GetAsync($"/api/parts/{part}"))).GetProperty("averageCost").GetDecimal();

    private static async Task Refused(HttpResponseMessage r, string message)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"{(int)r.StatusCode}: {body}");
        Assert.Contains(message, body);
    }

    [SkippableFact]
    public async Task Assemble_moves_parts_out_and_kits_in_at_total_cost()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();

        var result = await Ok(await Assemble(w, 2));
        Assert.Equal(24m, result.GetProperty("kitUnitCost").GetDecimal());
        Assert.Equal(3, result.GetProperty("transactionIds").GetArrayLength());

        Assert.Equal(6m, await OnHandAsync(w, w.A));
        Assert.Equal(8m, await OnHandAsync(w, w.B));
        Assert.Equal(2m, await OnHandAsync(w, w.Kit));
        Assert.Equal(24m, await AverageAsync(w, w.Kit));

        var outA = (await LedgerAsync(w.A)).Single(t => t.Type == StockTransactionType.KitOut);
        Assert.Equal((-4m, 10m), (outA.Quantity, outA.UnitCost));
        var outB = (await LedgerAsync(w.B)).Single(t => t.Type == StockTransactionType.KitOut);
        Assert.Equal((-2m, 4m), (outB.Quantity, outB.UnitCost));
        var kitIn = (await LedgerAsync(w.Kit)).Single(t => t.Type == StockTransactionType.KitIn);
        Assert.Equal((2m, 24m), (kitIn.Quantity, kitIn.UnitCost));
        Assert.Equal(new[] { outA.Id, outB.Id, kitIn.Id }.Order(), result.GetProperty("transactionIds").EnumerateArray().Select(x => x.GetGuid()).Order());
    }

    [SkippableFact]
    public async Task Assemble_posts_nothing_when_a_part_is_short_and_names_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stock: 0);
        await Ok(await Receive(w.C, w.A, w.Store, 3, 10));
        await Ok(await Receive(w.C, w.B, w.Store, 1, 4));

        await Refused(await Assemble(w, 2), "Not enough parts to assemble: A-1 needs 4, has 3; B-1 needs 2, has 1");
        Assert.Equal(3m, await OnHandAsync(w, w.A));
        Assert.Equal(1m, await OnHandAsync(w, w.B));
        Assert.Equal(0m, await OnHandAsync(w, w.Kit));
        Assert.Empty(await KitMovesAsync(w));

        await Refused(await Assemble(w, 0), "Assemble at least one kit.");
        var notKit = await w.C.PostAsJsonAsync($"/api/inventory/parts/{w.A}/assemble", new { storeId = w.Store, kits = 1 });
        await Refused(notKit, "This part isn't a kit.");
    }

    [SkippableFact]
    public async Task Assemble_asks_before_taking_reserved_parts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var wo = Id(await Ok(await w.C.PostAsJsonAsync("/api/work-orders", new { title = "Pump job", siteId = w.Org.Site, type = "Corrective", priority = "Medium" })));
        await Ok(await w.C.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = w.A, storeId = w.Store, quantity = 8 }));

        // 2 kits take 4 of A's 10, leaving 6 against the 8 the work order is waiting for.
        var ask = await Assemble(w, 2);
        var body = await ask.Content.ReadAsStringAsync();
        Assert.True(ask.StatusCode == HttpStatusCode.Conflict, $"{(int)ask.StatusCode}: {body}");
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal("This takes stock reserved for other work.", json.GetProperty("title").GetString());
        var row = Assert.Single(json.GetProperty("reserved").EnumerateArray());
        Assert.Equal(wo, row.GetProperty("workOrderId").GetGuid());
        Assert.Equal("A-1", row.GetProperty("partNumber").GetString());
        Assert.Equal(2m, row.GetProperty("moreShort").GetDecimal());
        Assert.Empty(await KitMovesAsync(w));
        Assert.Equal(10m, await OnHandAsync(w, w.A));

        await Ok(await Assemble(w, 2, confirm: true));
        Assert.Equal(6m, await OnHandAsync(w, w.A));
        Assert.Equal(2m, await OnHandAsync(w, w.Kit));
    }

    [SkippableFact]
    public async Task Break_returns_the_full_value_with_scaled_costs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        await Ok(await Assemble(w, 2)); // kit at 24; A 6 left at 10
        await Ok(await Receive(w.C, w.A, w.Store, 6, 20)); // A's average is now 15
        Assert.Equal(15m, await AverageAsync(w, w.A));

        var result = await Ok(await Break(w, 1));
        Assert.Equal(24m, result.GetProperty("kitUnitCost").GetDecimal());
        Assert.Equal(3, result.GetProperty("transactionIds").GetArrayLength());

        // 24 shared by weight: A 2 x 15 = 30, B 1 x 4 = 4.
        var inA = (await LedgerAsync(w.A)).Single(t => t.Type == StockTransactionType.KitIn);
        var inB = (await LedgerAsync(w.B)).Single(t => t.Type == StockTransactionType.KitIn);
        var kitOut = (await LedgerAsync(w.Kit)).Single(t => t.Type == StockTransactionType.KitOut);
        Assert.Equal((2m, 10.5882m), (inA.Quantity, inA.UnitCost));
        Assert.Equal((1m, 2.8235m), (inB.Quantity, inB.UnitCost));
        Assert.Equal((-1m, 24m), (kitOut.Quantity, kitOut.UnitCost));
        Assert.InRange(inA.Quantity * inA.UnitCost + inB.Quantity * inB.UnitCost, 23.99m, 24.01m);
        Assert.Equal(1m, await OnHandAsync(w, w.Kit));
        Assert.Equal(14m, await OnHandAsync(w, w.A)); // 12 + 2
        Assert.Equal(9m, await OnHandAsync(w, w.B)); // 8 + 1
    }

    [SkippableFact]
    public async Task Break_with_all_zero_cost_parts_shares_by_quantity()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(priceA: 0, priceB: 0, stock: 0);
        await Ok(await Receive(w.C, w.Kit, w.Store, 2, 30)); // two kits worth 60, their parts worth nothing

        await Ok(await Break(w, 2));
        var inA = (await LedgerAsync(w.A)).Single(t => t.Type == StockTransactionType.KitIn);
        var inB = (await LedgerAsync(w.B)).Single(t => t.Type == StockTransactionType.KitIn);
        Assert.Equal((4m, 10m), (inA.Quantity, inA.UnitCost));
        Assert.Equal((2m, 10m), (inB.Quantity, inB.UnitCost));
        Assert.Equal(0m, await OnHandAsync(w, w.Kit));
    }

    [SkippableFact]
    public async Task Break_refuses_more_kits_than_the_store_has()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        await Ok(await Assemble(w, 1));
        var before = (await KitMovesAsync(w)).Count;

        await Refused(await Break(w, 2), "Only 1 kits in MAIN.");
        await Refused(await Break(w, 0), "Break at least one kit.");
        Assert.Equal(before, (await KitMovesAsync(w)).Count);
        Assert.Equal(1m, await OnHandAsync(w, w.Kit));
        Assert.Equal(8m, await OnHandAsync(w, w.A));
    }

    [SkippableFact]
    public async Task Kit_moves_share_one_reference_and_the_kit_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var made = await Ok(await Assemble(w, 2));
        var broken = await Ok(await Break(w, 1));

        var reference = $"KIT-K-1-{Today:yyyyMMdd}";
        Assert.Equal(reference, made.GetProperty("reference").GetString());
        Assert.Equal(reference, broken.GetProperty("reference").GetString());
        var moves = await KitMovesAsync(w);
        Assert.Equal(6, moves.Count);
        Assert.All(moves, t => Assert.Equal(reference, t.Reference));
        Assert.All(moves, t => Assert.Equal(w.Kit, t.KitPartId));
        Assert.Equal(3, moves.Count(t => t.Type == StockTransactionType.KitOut));
        Assert.Equal(3, moves.Count(t => t.Type == StockTransactionType.KitIn));
    }

    [SkippableFact]
    public async Task Editing_the_list_keeps_assembled_kits_cost()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        await Ok(await Assemble(w, 2));
        Assert.Equal(24m, await AverageAsync(w, w.Kit));

        // The list now says 5 of A and no B.
        await Ok(await w.C.PutAsJsonAsync($"/api/inventory/parts/{w.Kit}/kit", new { isKit = true, components = new[] { new { partId = w.A, quantityPerKit = 5m } } }));
        Assert.Equal(24m, await AverageAsync(w, w.Kit));

        // A break brings back the current list, worth what the kit is worth: 24 over 5 of A.
        var result = await Ok(await Break(w, 1));
        Assert.Equal(24m, result.GetProperty("kitUnitCost").GetDecimal());
        var brokenIn = (await KitMovesAsync(w)).Where(t => t.Type == StockTransactionType.KitIn && t.PartId != w.Kit).ToList();
        var inA = Assert.Single(brokenIn, t => t.PartId == w.A);
        Assert.Equal((5m, 4.8m), (inA.Quantity, inA.UnitCost));
        Assert.DoesNotContain(brokenIn, t => t.PartId == w.B && t.Quantity == 1m);
        Assert.Equal(24m, await AverageAsync(w, w.Kit));
    }

    [SkippableFact]
    public async Task Kit_history_lists_assemblies_and_breaks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        Assert.Empty((await Ok(await w.C.GetAsync($"/api/inventory/parts/{w.Kit}/kit"))).GetProperty("history").EnumerateArray());
        await Ok(await Assemble(w, 2));
        await Ok(await Assemble(w, 1)); // the same day, so the same reference: still a row of its own
        await Ok(await Break(w, 1));

        var rows = (await Ok(await w.C.GetAsync($"/api/inventory/parts/{w.Kit}/kit"))).GetProperty("history").EnumerateArray().ToList();
        Assert.Equal(["break", "assemble", "assemble"], rows.Select(r => r.GetProperty("kind").GetString()));
        Assert.Equal([1m, 1m, 2m], rows.Select(r => r.GetProperty("kits").GetDecimal()));
        Assert.All(rows, r =>
        {
            Assert.Equal($"KIT-K-1-{Today:yyyyMMdd}", r.GetProperty("reference").GetString());
            Assert.Equal("MAIN", r.GetProperty("storeCode").GetString());
            Assert.Equal(Iso(Today), r.GetProperty("date").GetString());
            Assert.Equal(24m, r.GetProperty("kitUnitCost").GetDecimal());
        });
        // The parts' own pages have no kit history of their own.
        Assert.Empty((await Ok(await w.C.GetAsync($"/api/inventory/parts/{w.A}/kit"))).GetProperty("history").EnumerateArray());
    }

    [SkippableFact]
    public async Task Assembling_needs_inventory_transact()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync();
        var role = Id(await Ok(await w.C.PostAsJsonAsync("/api/roles", new { name = "Viewer only", description = (string?)null, permissions = new[] { "inventory.view" } })));
        var email = Addr("viewer");
        await Ok(await w.C.PostAsJsonAsync("/api/users", new { fullName = "Viewer", email, isActive = true, roleIds = new[] { role }, password = Password }));
        var viewer = fx.Client();
        await Ok(await viewer.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/inventory/parts/{w.Kit}/assemble", new { storeId = w.Store, kits = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/inventory/parts/{w.Kit}/break", new { storeId = w.Store, kits = 1 })).StatusCode);
        Assert.Empty(await KitMovesAsync(w));
    }
}
