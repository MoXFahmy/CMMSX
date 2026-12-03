using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.PurchaseRequestTests;
using static FourC.Cmms.Tests.SerialReceiptTests;
using static FourC.Cmms.Tests.UnitActionTests;
using static FourC.Cmms.Tests.UnitFitTests;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: serial units carry a condition (New, Refurbished, Used) that sets their value, when an administrator turns it on.</summary>
public class UnitConditionTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static Task TurnOnAsync(HttpClient c, bool on = true) => TestSettings.SetSettingsAsync(c, s => s["inventory"]!["trackUnitCondition"] = on);

    private static Task<HttpResponseMessage> SetCondition(HttpClient c, Guid unit, string? condition) =>
        c.PutAsJsonAsync($"/api/serial-units/{unit}/condition", new { condition });

    private async Task<List<(StockTransactionType Type, decimal Cost)>> LedgerAsync(Guid part)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CmmsDbContext>();
        return (await db.StockTransactions.IgnoreQueryFilters().AsNoTracking().Where(t => t.PartId == part && t.Type != StockTransactionType.Receipt).OrderBy(t => t.CreatedAt).ToListAsync())
            .Select(t => (t.Type, t.UnitCost)).ToList();
    }

    private async Task<UnitCondition?> ConditionAsync(Guid unit) => (await UnitAsync(fx, unit)).Condition;

    [Fact]
    public void Rates_follow_the_settings_and_are_one_when_off()
    {
        var off = new InventorySettings { RefurbishedRate = 80, UsedRate = 50 };
        Assert.All(new UnitCondition?[] { null, UnitCondition.New, UnitCondition.Refurbished, UnitCondition.Used }, c => Assert.Equal(1m, UnitConditions.Rate(c, off)));
        Assert.Equal(500m, UnitConditions.Value(500m, UnitCondition.Used, off));

        var on = new InventorySettings { TrackUnitCondition = true, RefurbishedRate = 80, UsedRate = 50 };
        Assert.Equal((1m, 1m, 0.8m, 0.5m), (UnitConditions.Rate(null, on), UnitConditions.Rate(UnitCondition.New, on), UnitConditions.Rate(UnitCondition.Refurbished, on),
            UnitConditions.Rate(UnitCondition.Used, on)));
        Assert.Equal((500m, 400m, 250m, 500m), (UnitConditions.Value(500m, UnitCondition.New, on), UnitConditions.Value(500m, UnitCondition.Refurbished, on),
            UnitConditions.Value(500m, UnitCondition.Used, on), UnitConditions.Value(500m, null, on)));
        // Rounded to four places.
        Assert.Equal(0.2666m, UnitConditions.Value(0.3333m, UnitCondition.Refurbished, on));
        var custom = new InventorySettings { TrackUnitCondition = true, RefurbishedRate = 60, UsedRate = 0 };
        Assert.Equal((0.6m, 0m), (UnitConditions.Rate(UnitCondition.Refurbished, custom), UnitConditions.Rate(UnitCondition.Used, custom)));
        Assert.Equal(UnitCondition.Used, UnitConditions.Parse(" used "));
        Assert.Null(UnitConditions.Parse("3"));
        Assert.Null(UnitConditions.Parse("Broken"));
    }

    [SkippableFact]
    public async Task With_the_setting_off_nothing_changes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(fx);
        // A unit made now is New, setting or not; a payload condition on "found" is ignored while the setting is off.
        Assert.Equal(UnitCondition.New, await ConditionAsync(s.U1));
        var found = Id(await Ok(await s.O.Admin.PostAsJsonAsync($"/api/parts/{s.Part}/units/found", new { storeId = s.O.Store, serial = "F-1", condition = "Used" })));
        Assert.Equal(UnitCondition.New, await ConditionAsync(found));
        await Refused(await SetCondition(s.O.Admin, s.U1, "Used"), "Turn on unit conditions in Settings › Inventory first.");

        await Ok(await Fit(s.O.Admin, s.Wo, s.U1, s.Chiller));
        await Ok(await Remove(s.O.Admin, s.U1, s.Wo, "Store", s.O.Store));
        await Ok(await Act(s.O.Admin, s.U1, "send-for-repair", new { }));
        await Ok(await Act(s.O.Admin, s.U1, "back-from-repair", new { storeId = s.O.Store, cost = 10 }));
        await Ok(await Act(s.O.Admin, s.U1, "scrap", new { note = "Done" }));
        Assert.Equal(UnitCondition.New, await ConditionAsync(s.U1));
        Assert.All(await LedgerAsync(s.Part), t => Assert.Equal(500m, t.Cost));
    }

    [SkippableFact]
    public async Task Transitions_with_the_setting_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(fx);
        await TurnOnAsync(s.O.Admin);
        var store2 = Id(await Ok(await s.O.Admin.PostAsJsonAsync("/api/stores", new { code = "STORE2", name = "Second", siteId = s.O.Site })));
        // Received: New. Found: the chosen condition, New by default.
        Assert.Equal(UnitCondition.New, await ConditionAsync(s.U1));
        var refurb = Id(await Ok(await s.O.Admin.PostAsJsonAsync($"/api/parts/{s.Part}/units/found", new { storeId = s.O.Store, serial = "F-1", condition = "Refurbished" })));
        var plain = Id(await Ok(await s.O.Admin.PostAsJsonAsync($"/api/parts/{s.Part}/units/found", new { storeId = s.O.Store, serial = "F-2" })));
        Assert.Equal((UnitCondition.Refurbished, UnitCondition.New), (await ConditionAsync(refurb), await ConditionAsync(plain)));
        await Refused(await s.O.Admin.PostAsJsonAsync($"/api/parts/{s.Part}/units/found", new { storeId = s.O.Store, serial = "F-3", condition = "Broken" }), "Choose the unit's condition.");

        // Fit, transfer and sent for repair keep it; removed to the store makes it Used; back from repair, Refurbished.
        await Ok(await Fit(s.O.Admin, s.Wo, plain, s.Chiller));
        Assert.Equal(UnitCondition.New, await ConditionAsync(plain));
        await Ok(await Remove(s.O.Admin, plain, s.Wo, "Store", s.O.Store));
        Assert.Equal(UnitCondition.Used, await ConditionAsync(plain));
        await Ok(await Act(s.O.Admin, plain, "transfer", new { storeId = store2 }));
        Assert.Equal(UnitCondition.Used, await ConditionAsync(plain));
        await Ok(await Act(s.O.Admin, plain, "send-for-repair", new { }));
        Assert.Equal(UnitCondition.Used, await ConditionAsync(plain));
        await Ok(await Act(s.O.Admin, plain, "back-from-repair", new { storeId = s.O.Store }));
        Assert.Equal(UnitCondition.Refurbished, await ConditionAsync(plain));
        await Ok(await Act(s.O.Admin, plain, "scrap", new { note = "Cracked" }));
        Assert.Equal(UnitCondition.Refurbished, await ConditionAsync(plain));

        // Removed for repair keeps it; back from repair makes it Refurbished.
        await Ok(await Fit(s.O.Admin, s.Wo, s.U2, s.Chiller));
        await Ok(await Remove(s.O.Admin, s.U2, s.Wo, "Repair"));
        Assert.Equal(UnitCondition.New, await ConditionAsync(s.U2));
        await Ok(await Act(s.O.Admin, s.U2, "back-from-repair", new { storeId = s.O.Store }));
        Assert.Equal(UnitCondition.Refurbished, await ConditionAsync(s.U2));
    }

    [SkippableFact]
    public async Task Every_unit_move_posts_at_the_condition_value()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(fx); // two units received at 500: the part's average cost is 500
        await TurnOnAsync(s.O.Admin);
        var store2 = Id(await Ok(await s.O.Admin.PostAsJsonAsync("/api/stores", new { code = "STORE2", name = "Second", siteId = s.O.Site })));
        await Ok(await SetCondition(s.O.Admin, s.U1, "Refurbished")); // 80% of 500

        await Ok(await Act(s.O.Admin, s.U1, "transfer", new { storeId = store2 }));
        await Ok(await Act(s.O.Admin, s.U1, "send-for-repair", new { }));
        await Ok(await Act(s.O.Admin, s.U1, "back-from-repair", new { storeId = store2 })); // Refurbished again
        await Ok(await Fit(s.O.Admin, s.Wo, s.U1, s.Chiller));
        await Ok(await Remove(s.O.Admin, s.U1, s.Wo, "Store", s.O.Store)); // Used: 50%
        await Ok(await Act(s.O.Admin, s.U1, "scrap", new { note = "Worn out" }));
        Assert.Equal(
            [(StockTransactionType.TransferOut, 400m), (StockTransactionType.TransferIn, 400m), (StockTransactionType.Adjustment, 400m), (StockTransactionType.Adjustment, 400m),
             (StockTransactionType.Issue, 400m), (StockTransactionType.Return, 250m), (StockTransactionType.Adjustment, 250m)],
            await LedgerAsync(s.Part));

        // A unit found in a store posts at its chosen condition's value.
        await Ok(await s.O.Admin.PostAsJsonAsync($"/api/parts/{s.Part}/units/found", new { storeId = s.O.Store, serial = "F-1", condition = "Used" }));
        Assert.Equal((StockTransactionType.Adjustment, 250m), (await LedgerAsync(s.Part)).Last());
        // Moving stock never moves the part's average cost.
        Assert.Equal(500m, (await Ok(await s.O.Admin.GetAsync($"/api/parts/{s.Part}"))).GetProperty("averageCost").GetDecimal());
    }

    [SkippableFact]
    public async Task Refurbished_unit_fitted_charges_the_job_80_percent()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(fx);
        await TurnOnAsync(s.O.Admin);
        // 1. A refurbished unit...
        await Ok(await SetCondition(s.O.Admin, s.U1, "Refurbished"));
        // 2. ...fitted on the job...
        await Ok(await Fit(s.O.Admin, s.Wo, s.U1, s.Chiller));
        // 3. ...is issued to it at 80% of the part's cost...
        var issued = Assert.Single(await TxAsync(s.O.Admin, $"workOrderId={s.Wo}"));
        Assert.Equal(400m, issued.GetProperty("unitCost").GetDecimal());
        // 4. ...so the job's parts cost is that, not the full cost.
        var wo = await Ok(await s.O.Admin.GetAsync($"/api/work-orders/{s.Wo}"));
        Assert.Equal(400m, wo.GetProperty("totals").GetProperty("partsCost").GetDecimal());
        // 5. A new unit fitted to the same job is charged in full.
        await Ok(await Fit(s.O.Admin, s.Wo, s.U2, s.Chiller));
        Assert.Equal(900m, (await Ok(await s.O.Admin.GetAsync($"/api/work-orders/{s.Wo}"))).GetProperty("totals").GetProperty("partsCost").GetDecimal());
    }

    [SkippableFact]
    public async Task Valuation_sums_units_at_their_rates()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx);
        var part = await SerialPartAsync(o.Admin, o, "VAL-1", "V1", "V2", "V3"); // 3 × 500
        var u = await UnitsAsync(fx, part);
        async Task<decimal> Report() => (await Ok(await o.Admin.GetAsync("/api/reports/stock-valuation"))).GetProperty("summary")[0].GetProperty("value").GetDecimal();
        async Task<decimal> StoreValue() => (await Ok(await o.Admin.GetAsync("/api/stores"))).EnumerateArray().Single(x => Id(x) == o.Store).GetProperty("stockValue").GetDecimal();
        async Task<decimal> PartValue() => (await Ok(await o.Admin.GetAsync($"/api/parts/{part}"))).GetProperty("stockValue").GetDecimal();
        Assert.Equal((1500m, 1500m, 1500m), (await Report(), await StoreValue(), await PartValue()));

        await TurnOnAsync(o.Admin);
        Assert.Equal((1500m, 1500m, 1500m), (await Report(), await StoreValue(), await PartValue()));
        await Ok(await SetCondition(o.Admin, u[0].Id, "Refurbished"));
        await Ok(await SetCondition(o.Admin, u[1].Id, "Used"));
        // 400 + 250 + 500
        Assert.Equal((1150m, 1150m, 1150m), (await Report(), await StoreValue(), await PartValue()));
        var rows = (await Ok(await o.Admin.GetAsync("/api/reports/stock-valuation"))).GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("group").GetString()!.StartsWith("MAIN"));
        Assert.Equal(1150m, rows.GetProperty("value").GetDecimal());

        // A unit away from the store is not in its value; one that comes back is valued at its new condition.
        await Ok(await Act(o.Admin, u[2].Id, "send-for-repair", new { }));
        Assert.Equal(650m, await Report());
        await Ok(await Act(o.Admin, u[2].Id, "back-from-repair", new { storeId = o.Store }));
        Assert.Equal(1150m - 100m, await Report()); // Refurbished: 400 instead of 500

        // Off again: quantity × average, as before.
        await TurnOnAsync(o.Admin, on: false);
        Assert.Equal((1500m, 1500m, 1500m), (await Report(), await StoreValue(), await PartValue()));
    }

    [SkippableFact]
    public async Task Manual_change_is_recorded_and_posts_no_stock()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(fx);
        await Refused(await SetCondition(s.O.Admin, s.U1, "Used"), "Turn on unit conditions in Settings › Inventory first.");
        await TurnOnAsync(s.O.Admin);
        var before = (await LedgerAsync(s.Part)).Count;
        var onHand = await OnHandAsync(s.O.Admin, s.Part, s.O.Store);

        await Ok(await SetCondition(s.O.Admin, s.U1, "Used"));
        Assert.Equal(UnitCondition.Used, await ConditionAsync(s.U1));
        var move = (await MovesAsync(fx, s.U1)).Last();
        Assert.Equal((UnitMovementKind.ConditionChanged, "New → Used", s.O.Store), (move.Kind, move.Note, move.StoreId));
        Assert.Equal((before, onHand), ((await LedgerAsync(s.Part)).Count, await OnHandAsync(s.O.Admin, s.Part, s.O.Store)));

        // The same condition again changes nothing and records nothing.
        var moves = (await MovesAsync(fx, s.U1)).Count;
        await Ok(await SetCondition(s.O.Admin, s.U1, "used"));
        Assert.Equal(moves, (await MovesAsync(fx, s.U1)).Count);

        await Refused(await SetCondition(s.O.Admin, s.U1, "Broken"), "Choose the unit's condition.");
        await Refused(await SetCondition(s.O.Admin, s.U1, null), "Choose the unit's condition.");
        Assert.Equal(HttpStatusCode.NotFound, (await SetCondition(s.O.Admin, Guid.NewGuid(), "New")).StatusCode);

        // Only people who manage inventory; a scrapped unit keeps its condition.
        var clerk = await UserAsync(fx, s.O.Admin, "Clerk", ["inventory.view", "inventory.transact"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetCondition(clerk.Client, s.U1, "New")).StatusCode);
        await Ok(await Act(s.O.Admin, s.U2, "scrap", new { note = "Dropped" }));
        await Refused(await SetCondition(s.O.Admin, s.U2, "Used"), "This unit is already scrapped.");
        Assert.Equal(UnitCondition.New, await ConditionAsync(s.U2));
    }

    [SkippableFact]
    public async Task Phone_bundle_carries_the_condition()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(fx);
        var me = await Ok(await s.O.Admin.GetAsync("/api/auth/me"));
        await Loop.EmployeeAsync(s.O.Admin, "ME", userId: me.GetProperty("user").GetProperty("id").GetGuid());
        var first = await s.O.Admin.GetAsync("/api/tech/stock");
        var stock = await Ok(first);
        var spare = stock.GetProperty("units").EnumerateArray().Single(x => Id(x) == s.U1);
        Assert.Equal("New", spare.GetProperty("condition").GetString());

        await TurnOnAsync(s.O.Admin);
        await Ok(await SetCondition(s.O.Admin, s.U1, "Refurbished"));
        using var again = new HttpRequestMessage(HttpMethod.Get, "/api/tech/stock");
        again.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var changed = await s.O.Admin.SendAsync(again);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode); // the version moved: the phone fetches it again
        Assert.Equal("Refurbished", (await Ok(changed)).GetProperty("units").EnumerateArray().Single(x => Id(x) == s.U1).GetProperty("condition").GetString());
    }

    [SkippableFact]
    public async Task Every_valuation_surface_follows_one_rule()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx);
        var part = await SerialPartAsync(o.Admin, o, "ONE-1", "W1", "W2", "W3"); // 3 x 500
        var u = await UnitsAsync(fx, part);
        // Old enough to be dormant.
        await Loop.DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().Where(x => x.PartId == part).ExecuteUpdateAsync(x => x.SetProperty(y => y.Date, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-400)))));
        async Task<decimal[]> Surfaces()
        {
            var list = (await Ok(await o.Admin.GetAsync("/api/parts?search=ONE-1"))).GetProperty("items").EnumerateArray().Single(x => Id(x) == part).GetProperty("value").GetDecimal();
            var detail = (await Ok(await o.Admin.GetAsync($"/api/parts/{part}"))).GetProperty("stockValue").GetDecimal();
            var store = (await Ok(await o.Admin.GetAsync("/api/stores"))).EnumerateArray().Single(x => Id(x) == o.Store).GetProperty("stockValue").GetDecimal();
            var report = (await Ok(await o.Admin.GetAsync("/api/reports/stock-valuation"))).GetProperty("summary")[0].GetProperty("value").GetDecimal();
            var dormant = (await Ok(await o.Admin.GetAsync("/api/reports/dormant-stock?days=30"))).GetProperty("rows").EnumerateArray()
                .Single(r => r.GetProperty("part").GetString()!.StartsWith("ONE-1")).GetProperty("value").GetDecimal();
            return [list, detail, store, report, dormant];
        }
        Assert.All(await Surfaces(), v => Assert.Equal(1500m, v));
        await TurnOnAsync(o.Admin);
        Assert.All(await Surfaces(), v => Assert.Equal(1500m, v));
        await Ok(await SetCondition(o.Admin, u[0].Id, "Refurbished"));
        await Ok(await SetCondition(o.Admin, u[1].Id, "Used"));
        Assert.All(await Surfaces(), v => Assert.Equal(1150m, v)); // 400 + 250 + 500, on all five
        await TurnOnAsync(o.Admin, on: false);
        Assert.All(await Surfaces(), v => Assert.Equal(1500m, v));
    }
}
