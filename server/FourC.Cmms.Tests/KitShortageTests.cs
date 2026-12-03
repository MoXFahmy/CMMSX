using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: kits on work orders and purchasing: a short kit lists its component parts, and kits are never bought.</summary>
public class KitShortageTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Refusal = "K-1 is a kit: assemble it from its parts instead of buying it.";

    /// <summary>A store MAIN with parts A-1 (2 per kit) and B-1 (1 per kit), and the kit K-1; every part is at its re-order level so it would be proposed.</summary>
    private sealed record World(Loop.Org Org, Guid Store, Guid A, Guid B, Guid Kit)
    {
        public HttpClient C => Org.Admin;
    }

    private static async Task<Guid> PartAsync(HttpClient c, Guid store, string no) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false,
            levels = new[] { new { storeId = store, bin = "A1", minLevel = 0, reorderLevel = 100, maxLevel = 0, reorderQuantity = 10 } },
        })));

    private async Task<World> WorldAsync(decimal stockA, decimal stockB)
    {
        var org = await OrgAsync(fx, emailOn: false);
        var store = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main", siteId = org.Site })));
        var a = await PartAsync(org.Admin, store, "A-1");
        var b = await PartAsync(org.Admin, store, "B-1");
        var kit = await PartAsync(org.Admin, store, "K-1");
        await Ok(await org.Admin.PostAsJsonAsync("/api/inventory/receive", new { partId = a, storeId = store, quantity = stockA, unitCost = 10 }));
        await Ok(await org.Admin.PostAsJsonAsync("/api/inventory/receive", new { partId = b, storeId = store, quantity = stockB, unitCost = 4 }));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/inventory/parts/{kit}/kit", new { isKit = true, components = new[] { new { partId = a, quantityPerKit = 2m }, new { partId = b, quantityPerKit = 1m } } }));
        return new World(org, store, a, b, kit);
    }

    private static async Task<Guid> WorkOrderAsync(World w, string title = "Job") =>
        Id(await Ok(await w.C.PostAsJsonAsync("/api/work-orders", new { title, siteId = w.Org.Site, type = "Corrective", priority = "Medium" })));

    private static Task<HttpResponseMessage> Plan(World w, Guid wo, Guid part, decimal qty) =>
        w.C.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = part, storeId = w.Store, quantity = qty });

    private static Task<HttpResponseMessage> Assemble(World w, int kits) =>
        w.C.PostAsJsonAsync($"/api/inventory/parts/{w.Kit}/assemble", new { storeId = w.Store, kits, confirm = false });

    private static async Task<JsonElement[]> ShortagesAsync(World w) =>
        (await Ok(await w.C.GetAsync($"/api/inventory/shortages?storeId={w.Store}"))).EnumerateArray().ToArray();

    private static async Task<decimal> OnHandAsync(World w, Guid part) =>
        (await Ok(await w.C.GetAsync($"/api/parts/{part}"))).GetProperty("onHand").GetDecimal();

    private static async Task<JsonElement?> ProposalRowAsync(World w, Guid part) =>
        (await Ok(await w.C.GetAsync("/api/inventory/proposal"))).EnumerateArray().Select(r => (JsonElement?)r).FirstOrDefault(r => r!.Value.GetProperty("partId").GetGuid() == part);

    [SkippableFact]
    public async Task Short_kit_lists_its_short_parts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stockA: 5, stockB: 5);
        await Ok(await Assemble(w, 1)); // 1 kit, 3 of A and 4 of B left
        await Ok(await Plan(w, await WorkOrderAsync(w), w.Kit, 3));
        await Ok(await Plan(w, await WorkOrderAsync(w, "Other job"), w.A, 1)); // A is reserved elsewhere: 1 of the 3 on hand

        var row = Assert.Single(await ShortagesAsync(w), r => r.GetProperty("partId").GetGuid() == w.Kit);
        Assert.True(row.GetProperty("isKit").GetBoolean());
        Assert.Equal(2m, row.GetProperty("short").GetDecimal());
        var parts = row.GetProperty("kitParts").EnumerateArray().ToList();
        Assert.Equal(["A-1", "B-1"], parts.Select(p => p.GetProperty("partNumber").GetString()));
        Assert.Equal((4m, 2m, 2m), (parts[0].GetProperty("needed").GetDecimal(), parts[0].GetProperty("available").GetDecimal(), parts[0].GetProperty("short").GetDecimal()));
        Assert.Equal((2m, 4m, 0m), (parts[1].GetProperty("needed").GetDecimal(), parts[1].GetProperty("available").GetDecimal(), parts[1].GetProperty("short").GetDecimal()));
        Assert.Equal("EA", parts[0].GetProperty("unit").GetString());
        Assert.Equal(w.A, parts[0].GetProperty("partId").GetGuid());
    }

    [SkippableFact]
    public async Task A_part_that_is_not_a_kit_has_no_kit_parts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stockA: 1, stockB: 5);
        await Ok(await Plan(w, await WorkOrderAsync(w), w.A, 3));
        var row = Assert.Single(await ShortagesAsync(w));
        Assert.False(row.GetProperty("isKit").GetBoolean());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("kitParts").ValueKind);
    }

    [SkippableFact]
    public async Task Kit_shortage_cannot_become_a_purchase_request()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stockA: 5, stockB: 5);
        await Ok(await Plan(w, await WorkOrderAsync(w), w.Kit, 3));

        var refused = await Bad(await w.C.PostAsJsonAsync("/api/purchase-requests", new
        {
            siteId = w.Org.Site, lines = new[] { new { partId = w.Kit, storeId = w.Store, quantity = 2m } },
        }));
        Assert.Contains(Refusal, refused);
        // A component part can still be requested.
        await Ok(await w.C.PostAsJsonAsync("/api/purchase-requests", new { siteId = w.Org.Site, lines = new[] { new { partId = w.A, storeId = w.Store, quantity = 2m } } }));
        // And a purchase order is not made from a proposal line for a kit.
        Assert.Contains(Refusal, await Bad(await w.C.PostAsJsonAsync("/api/purchase-orders/from-proposal", new { lines = new[] { new { partId = w.Kit, storeId = w.Store, quantity = 2m } } })));
    }

    [SkippableFact]
    public async Task Kits_stay_out_of_the_purchase_proposal_and_reorder_report()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stockA: 5, stockB: 5);
        Assert.NotNull(await ProposalRowAsync(w, w.A)); // parts at or below re-order are proposed…
        Assert.Null(await ProposalRowAsync(w, w.Kit)); // …a kit at the same levels is not
        var rows = (await Ok(await w.C.GetAsync("/api/reports/stock-reorder"))).GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("partId").GetGuid()).ToList();
        Assert.Contains(w.A, rows);
        Assert.DoesNotContain(w.Kit, rows);
    }

    [SkippableFact]
    public async Task Kit_is_reserved_issued_and_returned_as_one_line()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stockA: 10, stockB: 10);
        await Ok(await Assemble(w, 2));
        var wo = await WorkOrderAsync(w);
        await Ok(await Plan(w, wo, w.Kit, 2));
        Assert.Empty(await ShortagesAsync(w)); // two kits in the store cover the line

        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = w.Kit, storeId = w.Store, quantity = 2, workOrderId = wo }));
        Assert.Equal(0m, await OnHandAsync(w, w.Kit));
        Assert.Equal(6m, await OnHandAsync(w, w.A)); // the parts stay as assembled: the kit is the one line
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/return", new { partId = w.Kit, storeId = w.Store, quantity = 1, workOrderId = wo }));
        Assert.Equal(1m, await OnHandAsync(w, w.Kit));
        var line = (await Ok(await w.C.GetAsync($"/api/work-orders/{wo}"))).GetProperty("plannedParts").EnumerateArray().Single();
        Assert.Equal(w.Kit, line.GetProperty("partId").GetGuid());
        Assert.Equal(1m, line.GetProperty("issued").GetDecimal());
    }

    [SkippableFact]
    public async Task Kit_on_a_PM_template_is_planned_on_generated_jobs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stockA: 10, stockB: 10);
        var asset = Id(await Ok(await w.C.PostAsJsonAsync("/api/assets", new { name = "Chiller", siteId = w.Org.Site, locationId = w.Org.Location, status = "Active", criticality = "High", warrantyType = "None" })));
        var task = Id(await Ok(await w.C.PostAsJsonAsync("/api/pm-tasks", new { code = "C1", name = "Service", steps = new[] { "Service" }, parts = new[] { new { partId = w.Kit, quantity = 1m } } })));
        await Ok(await w.C.PostAsJsonAsync("/api/pm-schedules", new
        {
            name = "Monthly", siteId = w.Org.Site, locationId = w.Org.Location, assetId = asset, priority = "Medium", pmTaskId = task, type = "FixedInterval", basis = "Scheduled",
            frequency = 1, unit = "Month", workPeriodDays = 2, wholeMonth = false, leadDays = 0, startDate = Iso(Today), timeBased = false, extraTasks = Array.Empty<object>(),
        }));
        await Ok(await w.C.PostAsJsonAsync("/api/pm/generate", new { until = Iso(Today) }));
        var job = Assert.Single((await Ok(await w.C.GetAsync("/api/work-orders?source=pm&pageSize=50"))).GetProperty("items").EnumerateArray());
        var line = Assert.Single((await Ok(await w.C.GetAsync($"/api/work-orders/{Id(job)}"))).GetProperty("plannedParts").EnumerateArray());
        Assert.Equal((w.Kit, 1m), (line.GetProperty("partId").GetGuid(), line.GetProperty("quantity").GetDecimal()));
        var row = Assert.Single(await ShortagesAsync(w)); // no kit assembled yet: the line is short
        Assert.Equal(w.Kit, row.GetProperty("partId").GetGuid());
        Assert.True(row.GetProperty("isKit").GetBoolean());
    }

    [SkippableFact]
    public async Task Short_kits_do_not_reserve_their_parts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await WorldAsync(stockA: 5, stockB: 5);
        await Ok(await Plan(w, await WorkOrderAsync(w), w.Kit, 3)); // nothing assembled: the kit line is wholly short
        Assert.Equal(3m, (await ShortagesAsync(w)).Single(r => r.GetProperty("partId").GetGuid() == w.Kit).GetProperty("short").GetDecimal());
        var a = (await ProposalRowAsync(w, w.A))!.Value;
        Assert.Equal((0m, 5m), (a.GetProperty("reserved").GetDecimal(), a.GetProperty("available").GetDecimal()));
        Assert.Equal(6m, (await Ok(await w.C.GetAsync("/api/inventory/shortages?storeId=" + w.Store))).EnumerateArray().Single().GetProperty("kitParts").EnumerateArray().First().GetProperty("needed").GetDecimal());
    }
}
