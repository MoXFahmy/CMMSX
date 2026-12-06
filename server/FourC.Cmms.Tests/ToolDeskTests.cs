using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 10: tools. The part's flag and rate, checkout and return on the web and the phone, the charge on the work order, mark lost,
/// and the 0.24.0 unit moves refused while a tool is out; the races (F3), the return time (F19) and the return without a checkout id (F2).
/// </summary>
public class ToolDeskTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Cairo = "Africa/Cairo";

    /// <summary>
    /// A tool part "Insulation tester" (rate <paramref name="rate"/>) with units U1 and U2 in store ST1, Chiller 2, and a work order on it assigned to
    /// Sara Adel, who is a user (Administrator) linked to her employee record. The organization's zone is Cairo.
    /// </summary>
    private sealed record Setup(Loop.Org Org, Loop.User Sara, Guid SaraEmp, Guid Store, Guid Part, Guid U1, Guid U2, string U1Number, string U1Serial,
        Guid Chiller, Guid Wo, string WoNumber);

    private async Task<Setup> SetupAsync(decimal rate = 15)
    {
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = Cairo);
        var store = await StoreAsync(org.Admin, org.Site);
        var part = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/parts", PartBody("IT-1", "Insulation tester", store, serial: true, isTool: true, toolRate: rate))));
        await Ok(await org.Admin.PostAsJsonAsync("/api/inventory/receive", new { partId = part, storeId = store, quantity = 2, unitCost = 900, serials = new[] { "IT-A", "IT-B" } }));
        var units = await SerialReceiptTests.UnitsAsync(fx, part);
        var sara = await UserAsync(fx, org.Admin, "Administrator", name: "Sara Adel");
        var saraEmp = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "SARA", fullName = "Sara Adel", email = Addr("sara"), userId = sara.Id })));
        var chiller = await CostCentreWorkTests.AssetAsync(org.Admin, org.Site, "Chiller 2", org.Location);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Test the motor", siteId = org.Site, assetId = chiller, priority = "Medium", type = "Corrective", assigneeIds = new[] { saraEmp },
        })));
        var u1 = await UnitFitTests.UnitAsync(fx, units[0].Id);
        var number = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).Select(w => w.Number).SingleAsync());
        return new Setup(org, sara, saraEmp, store, part, units[0].Id, units[1].Id, u1.AssetNumber, u1.SerialNumber!, chiller, wo, number);
    }

    private static object PartBody(string number, string name, Guid store, bool serial = false, bool? isTool = null, decimal? toolRate = null, bool shelf = false) => new
    {
        partNumber = number, name, unitOfMeasure = "EA", standardPrice = 900, isCritical = false, isShelfItem = shelf, allowNegativeStock = false,
        isSerialTracked = serial, isTool, toolRate, levels = new[] { new { storeId = store, bin = "T1", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } },
    };

    /// <summary>A part's update as the part screen sends it; <paramref name="isTool"/> and <paramref name="toolRate"/> left out (null) keep what is stored.</summary>
    private static Task<HttpResponseMessage> PutPart(HttpClient c, Guid id, string name, bool? isTool = null, decimal? toolRate = null, bool shelf = false) =>
        c.PutAsJsonAsync($"/api/parts/{id}", new
        {
            partNumber = "ignored", name, unitOfMeasure = "EA", standardPrice = 900, isCritical = false, isShelfItem = shelf, allowNegativeStock = false, isActive = true, isTool, toolRate,
        });

    private static Task<HttpResponseMessage> CheckOut(HttpClient c, Guid unit, Guid? employee, Guid? wo, DateTimeOffset? due = null, string? notes = null) =>
        c.PostAsJsonAsync($"/api/tools/{unit}/checkout", new { employeeId = employee, workOrderId = wo, dueBackAt = due, notes });

    private static Task<HttpResponseMessage> Return(HttpClient c, Guid checkout, decimal? hours = null, string move = "return") =>
        c.PostAsJsonAsync($"/api/tools/checkouts/{checkout}/{move}", new { hours });

    private static async Task<Guid> CheckOutOkAsync(HttpClient c, Guid unit, Guid? employee, Guid? wo) => Id(await Ok(await CheckOut(c, unit, employee, wo)));

    private Task<ToolCheckout> CheckoutAsync(Guid id) => DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == id));

    private Task<List<ToolCheckout>> CheckoutsOfAsync(Guid unit) =>
        DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().AsNoTracking().Where(c => c.UnitId == unit).OrderBy(c => c.OutAt).ToListAsync());

    private Task<List<WorkOrderCost>> ChargesAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().AsNoTracking().Where(c => c.WorkOrderId == wo).ToListAsync());

    /// <summary>Moves a checkout's time out back (and its due back with it), as if it went out <paramref name="ago"/> before now.</summary>
    private Task<int> OutSinceAsync(Guid checkout, TimeSpan ago)
    {
        var at = DateTimeOffset.UtcNow - ago;
        return DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().Where(c => c.Id == checkout)
            .ExecuteUpdateAsync(x => x.SetProperty(c => c.OutAt, at).SetProperty(c => c.DueBackAt, at.AddHours(12))));
    }

    private Task<int> SetStatusAsync(Guid wo, WorkOrderStatus status) =>
        DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, status)));

    private static DateTimeOffset Ago(int minutes)
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        return new DateTimeOffset(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    /// <summary>"5 Dec 14:20" in Cairo, as the tool texts say a time.</summary>
    private static string InCairo(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(Cairo)).ToString("d MMM HH:mm", CultureInfo.InvariantCulture);

    private static async Task<string> TitleAsync(HttpResponseMessage r, HttpStatusCode status = HttpStatusCode.BadRequest)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!;
    }

    private static string CheckedOutText(DateTimeOffset outAt) => $"This tool is checked out to Sara Adel since {InCairo(outAt)}. Return it first.";

    private static string? ScrappedNote(JsonElement unit) =>
        unit.GetProperty("movements").EnumerateArray().Single(m => m.GetProperty("kind").GetString() == "Scrapped").GetProperty("note").GetString();

    /// <summary>What the overdue reminder does to a checkout (a later task): stamps it, which moves its row version.</summary>
    private Task<int> StampAsync(Guid checkout) =>
        DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().Where(c => c.Id == checkout).ExecuteUpdateAsync(x => x.SetProperty(c => c.OverdueNotifiedAt, DateTimeOffset.UtcNow)));

    private static decimal Number(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;

    private static async Task<decimal> ReportOtherAsync(HttpClient c, DateOnly from, DateOnly to) =>
        (await Ok(await c.GetAsync($"/api/reports/maintenance-costs?from={Iso(from)}&to={Iso(to)}"))).GetProperty("rows").EnumerateArray().Sum(r => Number(r, "other"));

    [SkippableFact]
    public async Task Marking_a_part_as_a_tool()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        Assert.Contains(ToolRules.NotSerial, await Bad(await c.PostAsJsonAsync("/api/parts", PartBody("PL-1", "Plain", s.Store, isTool: true))));
        Assert.Contains(ToolRules.KitOrShelf, await Bad(await c.PostAsJsonAsync("/api/parts", PartBody("SH-1", "Shelf", s.Store, isTool: true, shelf: true))));
        var plain = await PartAsync(c, s.Store, "PL-2");
        Assert.Equal(ToolRules.NotSerial, await TitleAsync(await PutPart(c, plain, "Plain", isTool: true)));
        var kit = await PartAsync(c, s.Store, "KT-1");
        await DbAsync(fx, db => db.Parts.IgnoreQueryFilters().Where(p => p.Id == kit).ExecuteUpdateAsync(x => x.SetProperty(p => p.IsKit, true)));
        Assert.Equal(ToolRules.KitOrShelf, await TitleAsync(await PutPart(c, kit, "Kit", isTool: true)));

        // A serial part with a unit fitted to an asset can't become a tool; one with its units in store can.
        var fittedPart = Id(await Ok(await c.PostAsJsonAsync("/api/parts", PartBody("PMP-1", "Pump", s.Store, serial: true))));
        await Ok(await c.PostAsJsonAsync($"/api/parts/{fittedPart}/units/fitted", new { assetId = s.Chiller, serial = "PM-1" }));
        Assert.Equal(ToolRules.UnitsFitted, await TitleAsync(await PutPart(c, fittedPart, "Pump", isTool: true)));
        var meterPart = Id(await Ok(await c.PostAsJsonAsync("/api/parts", PartBody("MM-1", "Multimeter", s.Store, serial: true))));
        await Ok(await c.PostAsJsonAsync("/api/inventory/receive", new { partId = meterPart, storeId = s.Store, quantity = 1, unitCost = 100, serials = new[] { "MM-A" } }));
        await Ok(await PutPart(c, meterPart, "Multimeter", isTool: true, toolRate: 7.5m));
        var detail = await Ok(await c.GetAsync($"/api/parts/{meterPart}"));
        Assert.Equal((true, 7.5m), (detail.GetProperty("isTool").GetBoolean(), detail.GetProperty("toolRate").GetDecimal()));
        await Ok(await PutPart(c, meterPart, "Multimeter")); // left out: kept
        detail = await Ok(await c.GetAsync($"/api/parts/{meterPart}"));
        Assert.Equal((true, 7.5m), (detail.GetProperty("isTool").GetBoolean(), detail.GetProperty("toolRate").GetDecimal()));

        Assert.Contains(ToolRules.RateRange, await Bad(await PutPart(c, s.Part, "Insulation tester", toolRate: 100_000.01m)));
        Assert.Contains(ToolRules.RateRange, await Bad(await PutPart(c, s.Part, "Insulation tester", toolRate: -1m)));
        await CheckOutOkAsync(c, s.U1, s.SaraEmp, null);
        Assert.Equal(ToolRules.StillOut, await TitleAsync(await PutPart(c, s.Part, "Insulation tester", isTool: false)));
        Assert.True((await Ok(await c.GetAsync($"/api/parts/{s.Part}"))).GetProperty("isTool").GetBoolean());
        await Ok(await PutPart(c, meterPart, "Multimeter", isTool: false));
        Assert.False((await Ok(await c.GetAsync($"/api/parts/{meterPart}"))).GetProperty("isTool").GetBoolean());
    }

    [SkippableFact]
    public async Task A_job_checkout_is_charged_at_return()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(rate: 15);
        var c = s.Org.Admin;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (from, to) = (new DateOnly(today.Year, today.Month, 1), new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1));
        var otherBefore = await ReportOtherAsync(c, from, to);
        var ledgerBefore = await DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().CountAsync(t => t.PartId == s.Part));

        var id = await CheckOutOkAsync(c, s.U1, s.SaraEmp, s.Wo);
        await OutSinceAsync(id, TimeSpan.FromHours(3.5));
        var answer = await Ok(await Return(c, id, 3.5m));
        Assert.Equal(52.50m, answer.GetProperty("charge").GetDecimal());

        var back = await CheckoutAsync(id);
        Assert.Equal(3.5m, back.Hours);
        var charge = Assert.Single(await ChargesAsync(s.Wo));
        Assert.Equal(($"Tool: Insulation tester ({s.U1Number})", 3.5m, 15m, s.U1Number, (Guid?)id, back.ReturnedAt!.Value),
            (charge.Description, charge.Quantity, charge.UnitCost, charge.Reference, charge.ToolCheckoutId, charge.CreatedAt));
        var detail = await Ok(await c.GetAsync($"/api/work-orders/{s.Wo}"));
        Assert.Equal(52.50m, detail.GetProperty("totals").GetProperty("otherCost").GetDecimal());
        var line = detail.GetProperty("costs").EnumerateArray().Single();
        Assert.Equal(id, line.GetProperty("toolCheckoutId").GetGuid());
        var lines = await DbAsync(fx, db => ReportEndpoints.CostLinesAsync(db, db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == s.Wo), from, to, CancellationToken.None));
        Assert.Equal(52.50m, lines.Sum(l => l.Other));
        Assert.Equal(otherBefore + 52.50m, await ReportOtherAsync(c, from, to));

        // No stock moved: the unit is in its store all along.
        Assert.Equal(ledgerBefore, await DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().CountAsync(t => t.PartId == s.Part)));
        var unit = await UnitFitTests.UnitAsync(fx, s.U1);
        Assert.Equal((UnitState.InStore, (Guid?)s.Store), (UnitRules.StateOf(unit), unit.StoreId));
        Assert.Equal(2, await OnHandAsync(c, s.Part, s.Store));
    }

    [SkippableFact]
    public async Task The_rate_is_the_one_at_checkout()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(rate: 15);
        var c = s.Org.Admin;
        var id = await CheckOutOkAsync(c, s.U1, s.SaraEmp, s.Wo);
        await Ok(await PutPart(c, s.Part, "Insulation tester", toolRate: 20));
        await OutSinceAsync(id, TimeSpan.FromHours(3.5));
        await Ok(await Return(c, id, 3.5m));
        var charge = Assert.Single(await ChargesAsync(s.Wo));
        Assert.Equal((15m, 52.50m), (charge.UnitCost, charge.Quantity * charge.UnitCost));
        Assert.Equal(15m, (await CheckoutAsync(id)).Rate);
    }

    [SkippableFact]
    public async Task No_charge_for_a_person_only_checkout_or_closed_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var personal = await CheckOutOkAsync(c, s.U1, s.SaraEmp, null);
        await OutSinceAsync(personal, TimeSpan.FromHours(2));
        var answer = await Ok(await Return(c, personal, 2m)); // 2 h and a moment out: the default would be 2.25
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("charge").ValueKind);
        Assert.Equal(2m, (await CheckoutAsync(personal)).Hours);
        Assert.Equal(0, await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().CountAsync(x => x.ToolCheckoutId == personal)));

        var job = await CheckOutOkAsync(c, s.U2, null, s.Wo);
        await OutSinceAsync(job, TimeSpan.FromHours(2));
        await SetStatusAsync(s.Wo, WorkOrderStatus.Closed);
        answer = await Ok(await Return(c, job, 1.5m));
        Assert.Equal(ToolRules.NotCharged, answer.GetProperty("note").GetString());
        Assert.Equal(1.5m, (await CheckoutAsync(job)).Hours);
        Assert.Empty(await ChargesAsync(s.Wo));
    }

    [SkippableFact]
    public async Task Hours_are_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var id = await CheckOutOkAsync(c, s.U1, s.SaraEmp, s.Wo);
        await OutSinceAsync(id, TimeSpan.FromMinutes(170)); // 2 h 50 min: 3 h once rounded up
        Assert.Equal("Hours used can't be more than the time the tool was out (3 h).", await TitleAsync(await Return(c, id, 3.5m)));
        Assert.Equal(ToolRules.HoursStep, await TitleAsync(await Return(c, id, 0.3m)));
        Assert.Equal(ToolRules.HoursStep, await TitleAsync(await Return(c, id, -1m)));
        Assert.Null((await CheckoutAsync(id)).ReturnedAt);
        await Ok(await Return(c, id)); // empty: the default
        Assert.Equal(3m, (await CheckoutAsync(id)).Hours);
        Assert.Equal(45m, Assert.Single(await ChargesAsync(s.Wo)).Quantity * 15m);
    }

    [SkippableFact]
    public async Task The_tool_line_cant_be_deleted_and_changes_follow_the_return()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var id = await CheckOutOkAsync(c, s.U1, s.SaraEmp, s.Wo);
        Assert.Equal(ToolRules.NotBackYet, await TitleAsync(await c.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 1 })));
        await OutSinceAsync(id, TimeSpan.FromHours(3.5));
        var returned = await Ok(await Return(c, id, 3.5m));
        var row = Assert.Single(await ChargesAsync(s.Wo));
        Assert.Equal(ToolRules.CostLocked, await TitleAsync(await c.DeleteAsync($"/api/work-orders/{s.Wo}/costs/{row.Id}")));
        Assert.Single(await ChargesAsync(s.Wo));

        var version = returned.GetProperty("rowVersion").GetString();
        var changed = await Ok(await c.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 2, rowVersion = version }));
        Assert.Equal(2m, Assert.Single(await ChargesAsync(s.Wo)).Quantity);
        Assert.Equal(2m, (await CheckoutAsync(id)).Hours);
        await TitleAsync(await c.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 1, rowVersion = version }), HttpStatusCode.Conflict); // stale
        Assert.Equal("Hours used can't be more than the time the tool was out (3.75 h).",
            await TitleAsync(await c.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 4, rowVersion = changed.GetProperty("rowVersion").GetString() })));
        changed = await Ok(await c.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 0, rowVersion = changed.GetProperty("rowVersion").GetString() }));
        Assert.Empty(await ChargesAsync(s.Wo));
        changed = await Ok(await c.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 1.25 }));
        var again = Assert.Single(await ChargesAsync(s.Wo));
        Assert.Equal((1.25m, (await CheckoutAsync(id)).ReturnedAt!.Value), (again.Quantity, again.CreatedAt));

        await SetStatusAsync(s.Wo, WorkOrderStatus.Closed);
        Assert.Equal(ToolRules.ChargeLocked, await TitleAsync(await c.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 2 })));
        Assert.Equal(1.25m, Assert.Single(await ChargesAsync(s.Wo)).Quantity);
    }

    [SkippableFact]
    public async Task A_second_return_answers_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var id = await CheckOutOkAsync(s.Org.Admin, s.U1, s.SaraEmp, s.Wo);
        await OutSinceAsync(id, TimeSpan.FromHours(1));
        await Ok(await Return(s.Sara.Client, id));
        var at = (await CheckoutAsync(id)).ReturnedAt!.Value;
        var conflict = $"This tool was already returned by Sara Adel at {InCairo(at)}. Reload to see it.";
        Assert.Equal(conflict, await TitleAsync(await Return(s.Org.Admin, id), HttpStatusCode.Conflict));
        Assert.Equal(conflict, await TitleAsync(await Return(s.Org.Admin, id, move: "lost"), HttpStatusCode.Conflict));
        Assert.Single(await ChargesAsync(s.Wo));
        Assert.Equal(AssetStatus.InStorage, (await UnitFitTests.UnitAsync(fx, s.U1)).Status);
    }

    [SkippableFact]
    public async Task Two_checkouts_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        // The other checkout lands between this one reading the unit (in the crib) and writing its own.
        var touch = new TouchOnce(async () => await Ok(await CheckOut(s.Org.Admin, s.U1, s.SaraEmp, s.Wo)));
        var c = await FlakyOnce.HostAsync(fx, touch, s.Org.AdminEmail, "Passw0rd!x");
        touch.Arm("INSERT INTO [ToolCheckouts]");
        var title = await TitleAsync(await CheckOut(c, s.U1, null, s.Wo));
        Assert.True(touch.Fired);
        var open = Assert.Single(await CheckoutsOfAsync(s.U1));
        Assert.Equal($"Already checked out to Sara Adel at {InCairo(open.OutAt)}.", title);
        Assert.Equal(s.SaraEmp, open.EmployeeId);

        // On the phone the loser is rejected with the same sentence: not a server error, not retried.
        var touch2 = new TouchOnce(async () => await Ok(await CheckOut(s.Org.Admin, s.U2, s.SaraEmp, null)));
        var phone = await FlakyOnce.HostAsync(fx, touch2, s.Sara.Email, Loop.Password);
        touch2.Arm("INSERT INTO [ToolCheckouts]");
        var answer = await ActAsync(phone, "tool.checkout", new { unitId = s.U2, workOrderId = s.Wo }, s.Wo);
        Assert.True(touch2.Fired);
        var open2 = Assert.Single(await CheckoutsOfAsync(s.U2));
        Assert.Equal(("rejected", $"Already checked out to Sara Adel at {InCairo(open2.OutAt)}."), (Status(answer), Message(answer)));
        Assert.Null(open2.WorkOrderId);
    }

    [SkippableFact]
    public async Task Two_returns_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        // Sara's return lands just before this return's save (armed on its UPDATE: Fired proves it got past every check to the save).
        var first = await CheckOutOkAsync(s.Org.Admin, s.U1, s.SaraEmp, s.Wo);
        await OutSinceAsync(first, TimeSpan.FromHours(1));
        var touch = new TouchOnce(async () => await Ok(await Return(s.Sara.Client, first)));
        var c = await FlakyOnce.HostAsync(fx, touch, s.Org.AdminEmail, "Passw0rd!x");
        touch.Arm("UPDATE [ToolCheckouts]");
        var title = await TitleAsync(await Return(c, first), HttpStatusCode.Conflict);
        Assert.True(touch.Fired);
        var at = (await CheckoutAsync(first)).ReturnedAt!.Value;
        Assert.Equal($"This tool was already returned by Sara Adel at {InCairo(at)}. Reload to see it.", title);
        Assert.Single(await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().Where(x => x.ToolCheckoutId == first).ToListAsync()));

        // The phone's return is done: the tool is back either way.
        var second = await CheckOutOkAsync(s.Org.Admin, s.U2, s.SaraEmp, s.Wo);
        await OutSinceAsync(second, TimeSpan.FromHours(1));
        var touch2 = new TouchOnce(async () => await Ok(await Return(s.Sara.Client, second)));
        var phone = await FlakyOnce.HostAsync(fx, touch2, s.Org.AdminEmail, "Passw0rd!x");
        touch2.Arm("UPDATE [ToolCheckouts]");
        var answer = await ActAsync(phone, "tool.return", new { checkoutId = second, unitId = s.U2 });
        Assert.True(touch2.Fired);
        var at2 = (await CheckoutAsync(second)).ReturnedAt!.Value;
        Assert.Equal(("done", $"Already returned by Sara Adel at {InCairo(at2)}."), (Status(answer), Message(answer)));
        Assert.Single(await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().Where(x => x.ToolCheckoutId == second).ToListAsync()));

        // Marking lost against a return answers the same, and nothing is scrapped.
        var third = await CheckOutOkAsync(s.Org.Admin, s.U1, s.SaraEmp, s.Wo);
        await OutSinceAsync(third, TimeSpan.FromHours(1));
        var touch3 = new TouchOnce(async () => await Ok(await Return(s.Sara.Client, third)));
        var lost = await FlakyOnce.HostAsync(fx, touch3, s.Org.AdminEmail, "Passw0rd!x");
        touch3.Arm("UPDATE [ToolCheckouts]");
        title = await TitleAsync(await Return(lost, third, 1m, move: "lost"), HttpStatusCode.Conflict);
        Assert.True(touch3.Fired);
        var at3 = (await CheckoutAsync(third)).ReturnedAt!.Value;
        Assert.Equal($"This tool was already returned by Sara Adel at {InCairo(at3)}. Reload to see it.", title);
        Assert.Null((await CheckoutAsync(third)).LostAt);
        Assert.Equal(AssetStatus.InStorage, (await UnitFitTests.UnitAsync(fx, s.U1)).Status);
        Assert.Equal(2, await OnHandAsync(s.Org.Admin, s.Part, s.Store));
    }

    [SkippableFact]
    public async Task Other_save_errors_still_propagate()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await using (await FailureInjection.RefuseAsync(fx, "ToolCheckouts", "[Notes] IS NULL OR [Notes] <> N'refuse-this-checkout'"))
        {
            var r = await CheckOut(s.Org.Admin, s.U1, s.SaraEmp, s.Wo, notes: "refuse-this-checkout");
            var title = await TitleAsync(r, HttpStatusCode.Conflict);
            Assert.DoesNotContain("Already checked out", title);
        }
        Assert.Empty(await CheckoutsOfAsync(s.U1));
    }

    [SkippableFact]
    public async Task The_return_time_is_never_before_the_checkout()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var id = await CheckOutOkAsync(s.Org.Admin, s.U1, s.SaraEmp, s.Wo);
        var outAt = (await CheckoutAsync(id)).OutAt;
        var answer = await ActAsync(s.Sara.Client, "tool.return", new { checkoutId = id, unitId = s.U1 }, at: outAt.AddMinutes(-10));
        Assert.Equal(("done", (string?)null), (Status(answer), Message(answer)));
        var back = await CheckoutAsync(id);
        Assert.Equal((outAt, 0m), (back.ReturnedAt!.Value, back.Hours!.Value));
        Assert.Empty(await ChargesAsync(s.Wo));
    }

    [SkippableFact]
    public async Task Making_a_unit_of_a_tool_part_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var motor = Id(await Ok(await c.PostAsJsonAsync("/api/assets", new
        {
            name = "Motor", siteId = s.Org.Site, parentAssetId = s.Chiller, serialNumber = "MOT-1", status = "Active", criticality = "High", warrantyType = "None",
        })));
        Assert.Equal(ToolRules.NoFit, await TitleAsync(await c.PostAsJsonAsync($"/api/assets/{motor}/make-unit", new { partId = s.Part })));
        Assert.Null((await UnitFitTests.UnitAsync(fx, motor)).PartId);
        Assert.Equal(ToolRules.NoFit, await TitleAsync(await c.PostAsJsonAsync($"/api/parts/{s.Part}/units/fitted", new { assetId = s.Chiller, serial = "IT-Z" })));
        Assert.Equal(2, (await SerialReceiptTests.UnitsAsync(fx, s.Part)).Count);
    }

    [SkippableFact]
    public async Task The_unit_answers_say_it_is_a_tool()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var pump = Id(await Ok(await c.PostAsJsonAsync("/api/parts", PartBody("PMP-2", "Pump", s.Store, serial: true))));
        await Ok(await c.PostAsJsonAsync("/api/inventory/receive", new { partId = pump, storeId = s.Store, quantity = 1, unitCost = 100, serials = new[] { "PP-1" } }));
        var pumpUnit = (await SerialReceiptTests.UnitsAsync(fx, pump)).Single().Id;
        Assert.True((await Ok(await c.GetAsync($"/api/assets/{s.U1}"))).GetProperty("isTool").GetBoolean());
        Assert.False((await Ok(await c.GetAsync($"/api/assets/{pumpUnit}"))).GetProperty("isTool").GetBoolean());
        Assert.False((await Ok(await c.GetAsync($"/api/assets/{s.Chiller}"))).GetProperty("isTool").GetBoolean());
        Assert.True((await Ok(await c.GetAsync($"/api/serial-units/{s.U1}"))).GetProperty("isTool").GetBoolean());
        Assert.False((await Ok(await c.GetAsync($"/api/serial-units/{pumpUnit}"))).GetProperty("isTool").GetBoolean());
    }

    [SkippableFact]
    public async Task Refusals_while_out()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var other = await StoreAsync(c, s.Org.Site, "ST2");
        var id = await CheckOutOkAsync(c, s.U1, s.SaraEmp, s.Wo);
        var refusal = CheckedOutText((await CheckoutAsync(id)).OutAt);
        Assert.Equal(refusal, await TitleAsync(await c.PostAsJsonAsync($"/api/serial-units/{s.U1}/transfer", new { storeId = other })));
        Assert.Equal(refusal, await TitleAsync(await c.PostAsJsonAsync($"/api/serial-units/{s.U1}/send-for-repair", new { note = "Calibration" })));
        Assert.Equal(refusal, await TitleAsync(await c.PostAsJsonAsync($"/api/serial-units/{s.U1}/scrap", new { note = "Broken" })));
        Assert.Equal(ToolRules.NoFit, await TitleAsync(await UnitFitTests.Fit(c, s.Wo, s.U1, s.Chiller)));
        Assert.Equal(ToolRules.NoFit, await TitleAsync(await UnitFitTests.Fit(c, s.Wo, s.U2, s.Chiller))); // in the crib too
        var phoneFit = await ActAsync(s.Sara.Client, "unit.fit", new { unitId = s.U2, assetId = s.Chiller }, s.Wo);
        Assert.Equal(("rejected", ToolRules.NoFit), (Status(phoneFit), Message(phoneFit)));
        var toFit = await Ok(await c.GetAsync("/api/serial-units/to-fit"));
        Assert.DoesNotContain(toFit.EnumerateArray(), u => Id(u) == s.U1 || Id(u) == s.U2);
        var unit = await UnitFitTests.UnitAsync(fx, s.U1);
        Assert.Equal((AssetStatus.InStorage, (Guid?)s.Store), (unit.Status, unit.StoreId));

        // Back in the crib, the unit moves again.
        await Ok(await Return(c, id));
        await Ok(await c.PostAsJsonAsync($"/api/serial-units/{s.U1}/transfer", new { storeId = other }));
    }

    [SkippableFact]
    public async Task Mark_lost()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(rate: 15);
        var c = s.Org.Admin;
        var id = await CheckOutOkAsync(c, s.U1, s.SaraEmp, s.Wo);
        await OutSinceAsync(id, TimeSpan.FromHours(2));
        var answer = await Ok(await Return(c, id, 1.5m, move: "lost"));
        Assert.Equal(22.50m, answer.GetProperty("charge").GetDecimal());
        var gone = await CheckoutAsync(id);
        Assert.Equal((1.5m, (DateTimeOffset?)null), (gone.Hours, gone.ReturnedAt));
        Assert.NotNull(gone.LostAt);
        var unit = await UnitFitTests.UnitAsync(fx, s.U1);
        Assert.Equal((AssetStatus.Disposed, UnitState.Scrapped), (unit.Status, UnitRules.StateOf(unit)));
        var scrapped = (await UnitFitTests.MovesAsync(fx, s.U1)).Single(m => m.Kind == UnitMovementKind.Scrapped);
        Assert.Equal($"Lost while checked out to Sara Adel ({s.WoNumber})", scrapped.Note);
        // Stored in English as written; the unit's history shows it in the reader's language.
        Assert.Equal(scrapped.Note, ScrappedNote(await Ok(await c.GetAsync($"/api/serial-units/{s.U1}"))));
        var arabic = new HttpRequestMessage(HttpMethod.Get, $"/api/serial-units/{s.U1}") { Headers = { { "Accept-Language", "ar" } } };
        Assert.Equal($"فُقدت أثناء صرفها إلى Sara Adel ({s.WoNumber})", ScrappedNote(await Ok(await c.SendAsync(arabic))));
        Assert.Equal(1, await OnHandAsync(c, s.Part, s.Store));
        var ledger = await DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.PartId == s.Part && t.Type == StockTransactionType.Adjustment).ToListAsync());
        Assert.Equal((-1m, $"Unit {s.U1Serial} scrapped"), (Assert.Single(ledger).Quantity, ledger[0].Notes));
        var charge = Assert.Single(await ChargesAsync(s.Wo));
        Assert.Equal((1.5m, 15m, gone.LostAt!.Value), (charge.Quantity, charge.UnitCost, charge.CreatedAt));
        var row = (await Ok(await c.GetAsync($"/api/tools?partId={s.Part}"))).EnumerateArray().Single(r => r.GetProperty("unitId").GetGuid() == s.U1);
        Assert.Equal("lost", row.GetProperty("state").GetString());
    }

    [SkippableFact]
    public async Task Checkout_refusals()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        await Ok(await c.PostAsJsonAsync($"/api/serial-units/{s.U2}/send-for-repair", new { note = "Calibration" }));
        Assert.Equal(ToolRules.NotInCrib, await TitleAsync(await CheckOut(c, s.U2, s.SaraEmp, null)));
        Assert.Equal(ToolRules.NeedTarget, await TitleAsync(await CheckOut(c, s.U1, null, null)));

        var site2 = Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Site 2", isActive = true })));
        var loc2 = Id(await Ok(await c.PostAsJsonAsync("/api/locations", new { siteId = site2, code = "L2", name = "Hall 2", type = "Building", criticality = "Medium", isActive = true })));
        var away = Id(await Ok(await c.PostAsJsonAsync("/api/work-orders", new { title = "Elsewhere", siteId = site2, locationId = loc2, priority = "Low", type = "Corrective" })));
        Assert.Equal(ToolRules.WrongSite, await TitleAsync(await CheckOut(c, s.U1, null, away)));
        foreach (var status in new[] { WorkOrderStatus.Closed, WorkOrderStatus.Cancelled })
        {
            var done = Id(await Ok(await c.PostAsJsonAsync("/api/work-orders", new { title = "Done", siteId = s.Org.Site, locationId = s.Org.Location, priority = "Low", type = "Corrective" })));
            await SetStatusAsync(done, status);
            Assert.Equal(ToolRules.JobClosed, await TitleAsync(await CheckOut(c, s.U1, s.SaraEmp, done)));
        }
        Assert.Equal(ToolRules.DueBackFar, await TitleAsync(await CheckOut(c, s.U1, s.SaraEmp, null, DateTimeOffset.UtcNow.AddDays(31))));
        Assert.Equal(ToolRules.DueBackPast, await TitleAsync(await CheckOut(c, s.U1, s.SaraEmp, null, DateTimeOffset.UtcNow.AddHours(-1))));
        Assert.Equal("Notes must be at most 300 characters.", await TitleAsync(await CheckOut(c, s.U1, s.SaraEmp, null, notes: new string('n', 301))));

        var pump = Id(await Ok(await c.PostAsJsonAsync("/api/parts", PartBody("PMP-3", "Pump", s.Store, serial: true))));
        await Ok(await c.PostAsJsonAsync("/api/inventory/receive", new { partId = pump, storeId = s.Store, quantity = 1, unitCost = 100, serials = new[] { "PQ-1" } }));
        Assert.Equal(ToolRules.NotATool, await TitleAsync(await CheckOut(c, (await SerialReceiptTests.UnitsAsync(fx, pump)).Single().Id, s.SaraEmp, null)));
        Assert.Empty(await CheckoutsOfAsync(s.U1));

        // Due back left out: 23:59 of the day it went out, in Cairo.
        var id = await CheckOutOkAsync(c, s.U1, s.SaraEmp, null);
        var made = await CheckoutAsync(id);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Cairo);
        Assert.Equal(ToolRules.DueBack(made.OutAt, null, zone).DueBack, made.DueBackAt);
        Assert.Equal((15m, s.Store, s.Org.Site, s.Org.AdminId, "Admin"), (made.Rate, made.StoreId, made.SiteId, made.OutById!.Value, made.OutByName));
    }

    [SkippableFact]
    public async Task Offline_checkout_and_return()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(rate: 15);
        var phone = s.Sara.Client;
        var outAt = Ago(120);
        Assert.Equal("done", Status(await ActAsync(phone, "tool.checkout", new { unitId = s.U1, workOrderId = s.Wo }, s.Wo, at: outAt)));
        var made = Assert.Single(await CheckoutsOfAsync(s.U1));
        Assert.Equal((outAt, (Guid?)s.SaraEmp, (Guid?)s.Wo, (Guid?)s.Sara.Id), (made.OutAt, made.EmployeeId, made.WorkOrderId, made.OutById));

        var second = await ActAsync(phone, "tool.checkout", new { unitId = s.U1 }, at: Ago(60));
        Assert.Equal(("rejected", $"Already checked out to Sara Adel at {InCairo(outAt)}."), (Status(second), Message(second)));

        var backAt = Ago(0);
        Assert.Equal("done", Status(await ActAsync(phone, "tool.return", new { checkoutId = made.Id, unitId = s.U1, hours = 1.5 }, at: backAt)));
        var back = await CheckoutAsync(made.Id);
        Assert.Equal((backAt, 1.5m, (Guid?)s.Sara.Id), (back.ReturnedAt!.Value, back.Hours!.Value, back.ReturnedById));
        var charge = Assert.Single(await ChargesAsync(s.Wo));
        Assert.Equal((22.50m, backAt), (charge.Quantity * charge.UnitCost, charge.CreatedAt));

        var repeat = await ActAsync(phone, "tool.return", new { checkoutId = made.Id, unitId = s.U1, hours = 1.5 });
        Assert.Equal(("done", $"Already returned by Sara Adel at {InCairo(backAt)}."), (Status(repeat), Message(repeat)));
        Assert.Single(await ChargesAsync(s.Wo));
    }

    [SkippableFact]
    public async Task A_return_queued_without_a_checkout_id()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(rate: 15);
        var phone = s.Sara.Client;
        // Both queued before the phone synced: the return knows only the unit. An hour apart exactly, so the default is 1 h.
        var outAt = Ago(90);
        var backAt = outAt.AddHours(1);
        Assert.Equal("done", Status(await ActAsync(phone, "tool.checkout", new { unitId = s.U1, workOrderId = s.Wo }, s.Wo, at: outAt)));
        Assert.Equal("done", Status(await ActAsync(phone, "tool.return", new { unitId = s.U1 }, at: backAt)));
        var back = Assert.Single(await CheckoutsOfAsync(s.U1));
        Assert.Equal((backAt, (Guid?)s.Sara.Id, (Guid?)s.Sara.Id, 1m), (back.ReturnedAt!.Value, back.OutById, back.ReturnedById, back.Hours!.Value));
        Assert.Equal(backAt, Assert.Single(await ChargesAsync(s.Wo)).CreatedAt);

        var never = await ActAsync(phone, "tool.return", new { unitId = s.U2 });
        Assert.Equal(("rejected", ToolRules.NotCheckedOut), (Status(never), Message(never)));
        var again = await ActAsync(phone, "tool.return", new { unitId = s.U1 });
        Assert.Equal(("done", $"Already returned by Sara Adel at {InCairo(backAt)}."), (Status(again), Message(again)));
    }

    [SkippableFact]
    public async Task A_return_without_an_id_leaves_other_checkouts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var omar = Id(await Ok(await s.Org.Admin.PostAsJsonAsync("/api/employees", new { code = "OMAR", fullName = "Omar Said", email = Addr("omar") })));
        // The phone queued a checkout of U1 to its job and then a return of U1 with no id; meanwhile the office checked U1 out to Omar.
        var office = await CheckOutOkAsync(s.Org.Admin, s.U1, omar, null);
        var officeAt = (await CheckoutAsync(office)).OutAt;
        var queued = await ActAsync(s.Sara.Client, "tool.checkout", new { unitId = s.U1, workOrderId = s.Wo }, s.Wo, at: Ago(20));
        // A unit with an open checkout answers "Already checked out" (spec 5: a second offline checkout of the same unit), not "isn't in the crib".
        Assert.Equal(("rejected", $"Already checked out to Omar Said at {InCairo(officeAt)}."), (Status(queued), Message(queued)));
        var ret = await ActAsync(s.Sara.Client, "tool.return", new { unitId = s.U1 }, at: Ago(10));
        Assert.Equal(("rejected", ToolRules.NotCheckedOut), (Status(ret), Message(ret)));
        var still = Assert.Single(await CheckoutsOfAsync(s.U1));
        Assert.Equal((office, (DateTimeOffset?)null, (Guid?)null, (decimal?)null), (still.Id, still.ReturnedAt, still.ReturnedById, still.Hours));
        Assert.Equal(0, await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().CountAsync(x => x.ToolCheckoutId == office)));
    }

    [SkippableFact]
    public async Task The_phone_sees_tools()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var id = await CheckOutOkAsync(s.Org.Admin, s.U1, s.SaraEmp, s.Wo);
        var stock = await Ok(await s.Sara.Client.GetAsync("/api/tech/stock"));
        var units = stock.GetProperty("units").EnumerateArray().ToDictionary(u => Id(u));
        Assert.Equal((true, "Sara Adel"), (units[s.U1].GetProperty("isTool").GetBoolean(), units[s.U1].GetProperty("outTo").GetString()));
        Assert.Equal((true, JsonValueKind.Null), (units[s.U2].GetProperty("isTool").GetBoolean(), units[s.U2].GetProperty("outTo").ValueKind));

        var bundle = await Ok(await s.Sara.Client.GetAsync("/api/tech/bundle"));
        var mine = Assert.Single(bundle.GetProperty("myTools").EnumerateArray());
        Assert.Equal((id, s.U1, s.U1Number, "Insulation tester", s.Wo, s.WoNumber, false),
            (mine.GetProperty("checkoutId").GetGuid(), mine.GetProperty("unitId").GetGuid(), mine.GetProperty("unitNumber").GetString(), mine.GetProperty("partName").GetString(),
             mine.GetProperty("workOrderId").GetGuid(), mine.GetProperty("workOrderNumber").GetString(), mine.GetProperty("overdue").GetBoolean()));
        var job = bundle.GetProperty("jobs").EnumerateArray().Single(j => Id(j) == s.Wo);
        var tools = job.GetProperty("tools");
        Assert.Empty(tools.GetProperty("planned").EnumerateArray());
        var outLine = Assert.Single(tools.GetProperty("out").EnumerateArray());
        Assert.Equal((id, s.U1, "Sara Adel"), (outLine.GetProperty("checkoutId").GetGuid(), outLine.GetProperty("unitId").GetGuid(), outLine.GetProperty("employeeName").GetString()));
        Assert.True(bundle.GetProperty("can").GetProperty("tools").GetBoolean());

        await DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().Where(c => c.Id == id).ExecuteUpdateAsync(x => x.SetProperty(c => c.DueBackAt, DateTimeOffset.UtcNow.AddMinutes(-5))));
        bundle = await Ok(await s.Sara.Client.GetAsync("/api/tech/bundle"));
        Assert.True(Assert.Single(bundle.GetProperty("myTools").EnumerateArray()).GetProperty("overdue").GetBoolean());
        var list = (await Ok(await s.Org.Admin.GetAsync($"/api/tools?storeId={s.Store}"))).EnumerateArray().ToDictionary(r => r.GetProperty("unitId").GetGuid());
        Assert.Equal(("overdue", "Sara Adel", id), (list[s.U1].GetProperty("state").GetString(), list[s.U1].GetProperty("holder").GetString(), list[s.U1].GetProperty("checkoutId").GetGuid()));
        Assert.Equal("inCrib", list[s.U2].GetProperty("state").GetString());
        Assert.Single((await Ok(await s.Org.Admin.GetAsync($"/api/tools?state=overdue"))).EnumerateArray());
        var history = Assert.Single((await Ok(await s.Org.Admin.GetAsync($"/api/tools/units/{s.U1}/checkouts"))).EnumerateArray());
        Assert.Equal((id, 15m), (Id(history), history.GetProperty("rate").GetDecimal()));
    }

    [SkippableFact]
    public async Task A_reminder_stamp_doesnt_lose_a_return()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        // The overdue reminder stamps the checkout just before the phone's return saves: the return is made again on the stamped row, once.
        var id = await CheckOutOkAsync(s.Org.Admin, s.U1, s.SaraEmp, s.Wo);
        await OutSinceAsync(id, TimeSpan.FromHours(1));
        var touch = new TouchOnce(async () => await StampAsync(id));
        var phone = await FlakyOnce.HostAsync(fx, touch, s.Org.AdminEmail, "Passw0rd!x");
        touch.Arm("UPDATE [ToolCheckouts]");
        var answer = await ActAsync(phone, "tool.return", new { checkoutId = id, unitId = s.U1 });
        Assert.True(touch.Fired);
        Assert.Equal(("done", (string?)null), (Status(answer), Message(answer)));
        var back = await CheckoutAsync(id);
        Assert.NotNull(back.ReturnedAt);
        Assert.NotNull(back.OverdueNotifiedAt);
        Assert.Single(await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().Where(x => x.ToolCheckoutId == id).ToListAsync()));

        // The web without a row version: the same.
        var second = await CheckOutOkAsync(s.Org.Admin, s.U2, s.SaraEmp, s.Wo);
        await OutSinceAsync(second, TimeSpan.FromHours(1));
        var touch2 = new TouchOnce(async () => await StampAsync(second));
        var web = await FlakyOnce.HostAsync(fx, touch2, s.Org.AdminEmail, "Passw0rd!x");
        touch2.Arm("UPDATE [ToolCheckouts]");
        await Ok(await Return(web, second));
        Assert.True(touch2.Fired);
        Assert.NotNull((await CheckoutAsync(second)).ReturnedAt);
        Assert.Single(await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().Where(x => x.ToolCheckoutId == second).ToListAsync()));

        // With the row version the screen showed, the change in between still answers the usual 409: nothing is closed behind the person's back.
        var third = await CheckOutOkAsync(s.Org.Admin, s.U1, s.SaraEmp, s.Wo);
        await OutSinceAsync(third, TimeSpan.FromHours(1));
        var version = (await Ok(await s.Org.Admin.GetAsync($"/api/tools/units/{s.U1}/checkouts"))).EnumerateArray().Single(h => Id(h) == third).GetProperty("rowVersion").GetString();
        var touch3 = new TouchOnce(async () => await StampAsync(third));
        var held = await FlakyOnce.HostAsync(fx, touch3, s.Org.AdminEmail, "Passw0rd!x");
        touch3.Arm("UPDATE [ToolCheckouts]");
        await TitleAsync(await held.PostAsJsonAsync($"/api/tools/checkouts/{third}/return", new { rowVersion = version }), HttpStatusCode.Conflict);
        Assert.True(touch3.Fired);
        Assert.Null((await CheckoutAsync(third)).ReturnedAt);
    }

    [SkippableFact]
    public async Task Tools_show_on_the_parts_list_and_end_with_serial_numbers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var plain = await PartAsync(c, s.Store, "PL-9");
        var list = (await Ok(await c.GetAsync("/api/parts?pageSize=100"))).GetProperty("items").EnumerateArray().ToDictionary(p => Id(p));
        Assert.Equal((true, false), (list[s.Part].GetProperty("isTool").GetBoolean(), list[plain].GetProperty("isTool").GetBoolean()));

        // Serial numbers switched off (no unit left) on the part page, or by an import: no longer a tool.
        var meter = Id(await Ok(await c.PostAsJsonAsync("/api/parts", PartBody("MM-1", "Multimeter", s.Store, serial: true, isTool: true))));
        await Ok(await c.PostAsJsonAsync($"/api/parts/{meter}/serial-tracking", new { on = false }));
        var detail = await Ok(await c.GetAsync($"/api/parts/{meter}"));
        Assert.Equal((false, false), (detail.GetProperty("isSerialTracked").GetBoolean(), detail.GetProperty("isTool").GetBoolean()));
        var clamp = Id(await Ok(await c.PostAsJsonAsync("/api/parts", PartBody("CM-1", "Clamp meter", s.Store, serial: true, isTool: true))));
        var result = await ImportFiles.RunAsync(c, ImportFiles.Book(new ImportFiles.Sheet("Parts", ["Part number", "Name", "Unit", "Serial tracked", "Unit life (months)"],
            ["CM-1", "Clamp meter", "EA", "no", null])));
        Assert.Empty(ImportFiles.ProblemsOf(ImportFiles.SheetOf(result, "Parts")));
        detail = await Ok(await c.GetAsync($"/api/parts/{clamp}"));
        Assert.Equal((false, false), (detail.GetProperty("isSerialTracked").GetBoolean(), detail.GetProperty("isTool").GetBoolean()));
    }

    [SkippableFact]
    public async Task The_list_shows_tools_at_repair()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        await Ok(await c.PostAsJsonAsync($"/api/serial-units/{s.U2}/send-for-repair", new { note = "Calibration" }));
        var row = Assert.Single((await Ok(await c.GetAsync("/api/tools?state=atRepair"))).EnumerateArray());
        Assert.Equal((s.U2, "atRepair", JsonValueKind.Null), (row.GetProperty("unitId").GetGuid(), row.GetProperty("state").GetString(), row.GetProperty("checkoutId").ValueKind));
        Assert.Equal(s.U1, Assert.Single((await Ok(await c.GetAsync("/api/tools?state=inCrib"))).EnumerateArray()).GetProperty("unitId").GetGuid());
    }

    [SkippableFact]
    public async Task Changing_a_person_only_return_writes_no_charge()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var id = await CheckOutOkAsync(c, s.U1, s.SaraEmp, null);
        await OutSinceAsync(id, TimeSpan.FromHours(2));
        await Ok(await Return(c, id, 1m));
        var changed = await Ok(await c.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 1.5 }));
        Assert.Equal((1.5m, JsonValueKind.Null), (changed.GetProperty("hours").GetDecimal(), changed.GetProperty("charge").ValueKind));
        Assert.Equal(1.5m, (await CheckoutAsync(id)).Hours);
        Assert.Equal(0, await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().CountAsync(x => x.ToolCheckoutId == id)));
    }

    [SkippableFact]
    public async Task Another_sites_checkout_is_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var c = s.Org.Admin;
        var site2 = Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Site 2", isActive = true })));
        var store2 = await StoreAsync(c, site2, "ST3");
        await Ok(await c.PostAsJsonAsync("/api/inventory/receive", new { partId = s.Part, storeId = store2, quantity = 1, unitCost = 900, serials = new[] { "IT-C" } }));
        var away = await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.PartId == s.Part && a.SerialNumber == "IT-C").Select(a => a.Id).SingleAsync());
        var id = await CheckOutOkAsync(c, away, s.SaraEmp, null);

        // A person limited to the first site doesn't reach the second site's tool or its checkout.
        var local = await UserAsync(fx, c, "Technician", siteIds: [s.Org.Site], name: "Local Tech");
        Assert.Equal(HttpStatusCode.NotFound, (await Return(local.Client, id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Return(local.Client, id, move: "lost")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await local.Client.PutAsJsonAsync($"/api/tools/checkouts/{id}", new { hours = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await local.Client.GetAsync($"/api/tools/units/{away}/checkouts")).StatusCode);
        var seen = (await Ok(await local.Client.GetAsync("/api/tools"))).EnumerateArray().Select(r => r.GetProperty("unitId").GetGuid()).ToList();
        Assert.Contains(s.U1, seen);
        Assert.DoesNotContain(away, seen);
        Assert.Null((await CheckoutAsync(id)).ReturnedAt);
    }
}
