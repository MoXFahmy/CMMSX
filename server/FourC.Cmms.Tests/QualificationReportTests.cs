using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.BilingualEditTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>0.41.0 Task 12: the "Expiring qualifications" and "Tool use" reports, their Arabic, their saved choices, and "show ended" defaulting to yes.</summary>
public class QualificationReportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Cairo = "Africa/Cairo";

    private static DateOnly OrgToday => OrganizationTime.Today(DateTimeOffset.UtcNow, Cairo);

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static List<JsonElement> Rows(JsonElement r) => r.GetProperty("rows").EnumerateArray().ToList();

    private static decimal? Num(JsonElement row, string name) => row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

    private static Dictionary<string, decimal> Summary(JsonElement r) =>
        r.GetProperty("summary").EnumerateArray().ToDictionary(k => Str(k, "label")!, k => k.GetProperty("value").GetDecimal());

    private static string[] People(JsonElement r) => Rows(r).Select(x => Str(x, "person")!).ToArray();

    private sealed record People3(Loop.Org Org, Guid Sparks, Guid OtherSite, Guid Ali, Guid Sara, Guid Omar, Guid Hoda, Guid Mona);

    /// <summary>
    /// An Electrical licence and five people: Ali (Sparks, this site) ended 20 days ago; Sara (other site) ends in 10 days; Omar's ends in 5 days but he
    /// renewed it (a later record to next year); Hoda (no sites) ends in 75 days; Mona ended 100 days ago (too long ago to list).
    /// </summary>
    private async Task<People3> SetupPeopleAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = Cairo);
        var sparks = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/trades", new { code = "SPARK", name = "Sparks", isActive = true })));
        var other = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var q = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications", new { code = "ELEC", name = "Electrical licence", nameAr = "رخصة كهرباء", kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));
        async Task<Guid> Person(string code, string name, Guid[]? trades = null, Guid[]? sites = null) =>
            Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code, fullName = name, tradeIds = trades, siteIds = sites })));
        var ali = await Person("ALI", "Ali Hassan", [sparks], [org.Site]);
        var sara = await Person("SARA", "Sara Adel", null, [other]);
        var omar = await Person("OMAR", "Omar Nabil");
        var hoda = await Person("HODA", "Hoda Fathy");
        var mona = await Person("MONA", "Mona Said");
        var today = OrgToday;
        async Task Record(Guid who, int issuedDaysAgo, int endsInDays, string? number = null) => await Ok(await org.Admin.PostAsJsonAsync($"/api/employees/{who}/qualifications",
            new { qualificationId = q, number, issuedOn = Iso(today.AddDays(-issuedDaysAgo)), expiresOn = Iso(today.AddDays(endsInDays)) }));
        await Record(ali, 1000, -20, "EL-1");
        await Record(sara, 1000, 10);
        await Record(omar, 1000, 5);
        await Record(omar, 2, 400);
        await Record(hoda, 1000, 75);
        await Record(mona, 1500, -100);
        return new People3(org, sparks, other, ali, sara, omar, hoda, mona);
    }

    [SkippableFact]
    public async Task Expiring_lists_latest_records_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var p = await SetupPeopleAsync();
        var c = p.Org.Admin;
        var today = OrgToday;

        // No choice at all: the window counts as 60 days (the runner's 180 is not a choice), ended ones show, Omar's renewal replaced his old record.
        var r = await Ok(await c.GetAsync("/api/reports/expiring-qualifications"));
        Assert.Equal(["Ali Hassan", "Sara Adel"], People(r));
        var ali = Rows(r)[0];
        Assert.Equal(-20, Num(ali, "daysLeft"));
        Assert.Equal(("ALI", "Electrical licence", "Licence", "EL-1", "Ended", ""), (Str(ali, "code"), Str(ali, "qualification"), Str(ali, "kind"), Str(ali, "number"), Str(ali, "state"), Str(ali, "hasFile")));
        Assert.Equal("Sparks", Str(ali, "trades"));
        Assert.Equal(Iso(today.AddDays(-20)), Str(ali, "ends"));
        var sara = Rows(r)[1];
        Assert.Equal((10, "Ending soon"), (Num(sara, "daysLeft"), Str(sara, "state")));
        Assert.Equal(new Dictionary<string, decimal> { ["Ended"] = 1, ["Ending within 30 days"] = 1, ["Ending within 60 days"] = 1, ["People affected"] = 2 }, Summary(r));

        // 90 days brings Hoda in; the summary follows the window.
        var wide = await Ok(await c.GetAsync("/api/reports/expiring-qualifications?days=90"));
        Assert.Equal(["Ali Hassan", "Sara Adel", "Hoda Fathy"], People(wide));
        Assert.Equal(new Dictionary<string, decimal> { ["Ended"] = 1, ["Ending within 30 days"] = 1, ["Ending within 90 days"] = 2, ["People affected"] = 3 }, Summary(wide));
        Assert.Equal(["Ali Hassan", "Sara Adel"], People(await Ok(await c.GetAsync("/api/reports/expiring-qualifications?days=45")))); // only 30, 60 or 90 are choices: 45 counts as 60

        // At 30 days the window figure would repeat the 30-day one, so it is left out: no two figures share a label.
        var narrow = await Ok(await c.GetAsync("/api/reports/expiring-qualifications?days=30"));
        Assert.Equal(["Ended", "Ending within 30 days", "People affected"], narrow.GetProperty("summary").EnumerateArray().Select(k => Str(k, "label")!).ToArray());

        // Only active people are listed: an inactive and an anonymised person with a record ending soon are not.
        var gone = Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code = "GONE", fullName = "Gone Left" })));
        var anon = Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code = "ANON", fullName = "Anon Person" })));
        var q = await DbAsync(fx, db => db.Qualifications.IgnoreQueryFilters().Where(x => x.TenantId == p.Org.Tenant).Select(x => x.Id).SingleAsync());
        foreach (var who in new[] { gone, anon })
            await Ok(await c.PostAsJsonAsync($"/api/employees/{who}/qualifications", new { qualificationId = q, issuedOn = Iso(today.AddDays(-300)), expiresOn = Iso(today.AddDays(8)) }));
        await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().Where(x => x.Id == gone).ExecuteUpdateAsync(x => x.SetProperty(e => e.IsActive, false)));
        await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().Where(x => x.Id == anon).ExecuteUpdateAsync(x => x.SetProperty(e => e.AnonymisedAt, DateTimeOffset.UtcNow)));
        Assert.Equal(["Ali Hassan", "Sara Adel"], People(await Ok(await c.GetAsync("/api/reports/expiring-qualifications"))));

        // Show ended off hides Ali (and so the ended count).
        var open = await Ok(await c.GetAsync("/api/reports/expiring-qualifications?showEnded=false"));
        Assert.Equal(["Sara Adel"], People(open));
        Assert.Equal(0, Summary(open)["Ended"]);

        // Trade and site narrow: a trade keeps its people; a site keeps people whose sites include it, and people with no sites (all of them).
        Assert.Equal(["Ali Hassan"], People(await Ok(await c.GetAsync($"/api/reports/expiring-qualifications?tradeId={p.Sparks}"))));
        Assert.Equal(["Sara Adel", "Hoda Fathy"], People(await Ok(await c.GetAsync($"/api/reports/expiring-qualifications?days=90&siteId={p.OtherSite}"))));
        Assert.Equal(["Ali Hassan", "Hoda Fathy"], People(await Ok(await c.GetAsync($"/api/reports/expiring-qualifications?days=90&siteId={p.Org.Site}"))));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await c.GetAsync($"/api/reports/expiring-qualifications?tradeId={Guid.NewGuid()}")).StatusCode);
    }

    [SkippableFact]
    public async Task Show_ended_defaults_to_true()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var p = await SetupPeopleAsync();
        var c = p.Org.Admin;
        Assert.Contains("Ali Hassan", People(await Ok(await c.GetAsync("/api/reports/expiring-qualifications"))));
        Assert.Contains("Ali Hassan", People(await Ok(await c.GetAsync("/api/reports/expiring-qualifications?showEnded=true"))));
        Assert.DoesNotContain("Ali Hassan", People(await Ok(await c.GetAsync("/api/reports/expiring-qualifications?showEnded=false"))));
    }

    [SkippableFact]
    public async Task A_saved_report_keeps_trade_and_show_ended()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var p = await SetupPeopleAsync();
        var c = p.Org.Admin;
        // A second Sparks person, Sara, so the trade alone doesn't pick one.
        await Ok(await c.PutAsJsonAsync($"/api/employees/{p.Sara}", new { code = "SARA", fullName = "Sara Adel", tradeIds = new[] { p.Sparks }, siteIds = new[] { p.OtherSite }, isActive = true }));
        async Task<Guid> Save(object choices) => Id(await Ok(await c.PostAsJsonAsync("/api/saved-reports", new { name = $"Expiring {Guid.NewGuid():N}", reportKey = "expiring-qualifications", choices, sharedRoleIds = Array.Empty<Guid>() })));
        var hidden = await Save(new { showEnded = false, tradeId = p.Sparks });
        Assert.Equal(["Sara Adel"], People(await Ok(await c.GetAsync($"/api/saved-reports/{hidden}/run"))));
        var saved = await Ok(await c.GetAsync($"/api/saved-reports/{hidden}"));
        Assert.False(saved.GetProperty("choices").GetProperty("showEnded").GetBoolean());
        Assert.Equal(p.Sparks, saved.GetProperty("choices").GetProperty("tradeId").GetGuid());
        // Saved without "show ended", it still shows the ended ones; the trade still narrows.
        var shown = await Save(new { tradeId = p.Sparks });
        Assert.Equal(["Ali Hassan", "Sara Adel"], People(await Ok(await c.GetAsync($"/api/saved-reports/{shown}/run"))));
        Assert.Equal(["Ali Hassan", "Sara Adel", "Hoda Fathy"], People(await Ok(await c.GetAsync($"/api/saved-reports/{await Save(new { days = 90 })}/run"))));
    }

    // ------------------------------------------------------------------ tool use

    private sealed record Tools(Loop.Org Org, Guid Store, Guid Part, Guid U1, Guid U2, string U1Number, Guid Sara, Guid Wo, string WoNumber);

    private async Task<Tools> SetupToolsAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = Cairo);
        var store = await StoreAsync(org.Admin, org.Site);
        var part = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/parts", new
        {
            partNumber = "IT-1", name = "Insulation tester", unitOfMeasure = "EA", standardPrice = 900, isCritical = false, isShelfItem = false, allowNegativeStock = false,
            isSerialTracked = true, isTool = true, toolRate = 15m, levels = new[] { new { storeId = store, bin = "T1", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } },
        })));
        await Ok(await org.Admin.PostAsJsonAsync("/api/inventory/receive", new { partId = part, storeId = store, quantity = 2, unitCost = 900, serials = new[] { "IT-A", "IT-B" } }));
        var units = await SerialReceiptTests.UnitsAsync(fx, part);
        var sara = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "SARA", fullName = "Sara Adel" })));
        var chiller = await CostCentreWorkTests.AssetAsync(org.Admin, org.Site, "Chiller 2", org.Location);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Test the motor", siteId = org.Site, assetId = chiller, priority = "Medium", type = "Corrective", assigneeIds = new[] { sara },
        })));
        var number = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).Select(w => w.Number).SingleAsync());
        var u1 = await UnitFitTests.UnitAsync(fx, units[0].Id);
        return new Tools(org, store, part, units[0].Id, units[1].Id, u1.AssetNumber, sara, wo, number);
    }

    private static async Task<Guid> OutAsync(HttpClient c, Guid unit, Guid? employee, Guid? wo) =>
        Id(await Ok(await c.PostAsJsonAsync($"/api/tools/{unit}/checkout", new { employeeId = employee, workOrderId = wo })));

    private Task<int> MoveAsync(Guid checkout, TimeSpan outAgo, TimeSpan dueIn)
    {
        var now = DateTimeOffset.UtcNow;
        return DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().Where(x => x.Id == checkout)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.OutAt, now - outAgo).SetProperty(x => x.DueBackAt, now + dueIn)));
    }

    private static string Period() => $"from={Iso(OrgToday.AddDays(-2))}&to={Iso(OrgToday.AddDays(1))}";

    /// <summary>Three checkouts: U1 to Sara for her job, returned after 3.5 h; U2 out and past due; U1 again, to Sara alone, lost.</summary>
    private async Task<Tools> UseToolsAsync()
    {
        var t = await SetupToolsAsync();
        var c = t.Org.Admin;
        var first = await OutAsync(c, t.U1, t.Sara, t.Wo);
        await MoveAsync(first, TimeSpan.FromHours(4), TimeSpan.FromHours(8));
        await Ok(await c.PostAsJsonAsync($"/api/tools/checkouts/{first}/return", new { hours = 3.5m }));
        var late = await OutAsync(c, t.U2, t.Sara, t.Wo);
        await MoveAsync(late, TimeSpan.FromHours(3), TimeSpan.FromHours(-1));
        var gone = await OutAsync(c, t.U1, t.Sara, null);
        await Ok(await c.PostAsJsonAsync($"/api/tools/checkouts/{gone}/lost", new { hours = 0m }));
        return t;
    }

    [SkippableFact]
    public async Task Tool_use_lists_checkouts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await UseToolsAsync();
        var c = t.Org.Admin;
        var r = await Ok(await c.GetAsync($"/api/reports/tool-use?{Period()}"));
        var rows = Rows(r);
        Assert.Equal(["Returned", "Overdue", "Lost"], rows.Select(x => Str(x, "state")!).ToArray()); // in the order they went out
        var back = rows[0];
        Assert.Equal(("IT-1 · Insulation tester", t.U1Number, "Store ST1", "Sara Adel", t.WoNumber), (Str(back, "tool"), Str(back, "unit"), Str(back, "store"), Str(back, "heldBy"), Str(back, "workOrder")));
        Assert.Equal((3.5m, 15m, 52.50m), (Num(back, "hours"), Num(back, "rate"), Num(back, "charge")));
        Assert.Null(Num(rows[1], "rate"));
        Assert.NotNull(Str(back, "back"));
        Assert.NotNull(Str(back, "dueBack"));
        var late = rows[1];
        Assert.Null(Num(late, "hours"));
        Assert.Null(Num(late, "charge"));
        Assert.Null(Str(late, "back"));
        Assert.Null(Str(rows[2], "workOrder")); // lent to Sara alone: no job, so no charge
        Assert.Null(Num(rows[2], "charge"));
        Assert.Equal(new Dictionary<string, decimal> { ["Checkouts"] = 3, ["Hours charged"] = 3.5m, ["Charges"] = 52.50m, ["Overdue now"] = 1, ["Lost in the period"] = 1 }, Summary(r));

        // Outside the period nothing is listed; another site holds nothing.
        var later = await Ok(await c.GetAsync($"/api/reports/tool-use?from={Iso(OrgToday.AddDays(5))}&to={Iso(OrgToday.AddDays(9))}"));
        Assert.Empty(Rows(later));
        Assert.Equal(0, Summary(later)["Checkouts"]);
        var elsewhere = Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        Assert.Empty(Rows(await Ok(await c.GetAsync($"/api/reports/tool-use?{Period()}&siteId={elsewhere}"))));
        Assert.Equal(3, Rows(await Ok(await c.GetAsync($"/api/reports/tool-use?{Period()}&siteId={t.Org.Site}"))).Count);
    }

    [SkippableFact]
    public async Task A_tool_returned_on_closed_work_shows_its_hours_and_no_charge()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await SetupToolsAsync();
        var c = t.Org.Admin;
        var out1 = await OutAsync(c, t.U1, t.Sara, t.Wo);
        await MoveAsync(out1, TimeSpan.FromHours(4), TimeSpan.FromHours(8));
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == t.Wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, Core.Work.WorkOrderStatus.Closed)));
        await Ok(await c.PostAsJsonAsync($"/api/tools/checkouts/{out1}/return", new { hours = 2m }));
        var row = Rows(await Ok(await c.GetAsync($"/api/reports/tool-use?{Period()}"))).Single();
        Assert.Equal("Returned", Str(row, "state"));
        Assert.Equal(2m, Num(row, "hours"));
        Assert.Null(Num(row, "rate"));
        Assert.Null(Num(row, "charge"));
    }

    // ------------------------------------------------------------------ catalog and Arabic

    [SkippableFact]
    public async Task Both_reports_are_in_Arabic_and_in_their_categories()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var t = await UseToolsAsync();
        var c = t.Org.Admin;
        // One organization has both kinds of rows: a person's licence that ended, and the three checkouts.
        var q = Id(await Ok(await c.PostAsJsonAsync("/api/qualifications", new { code = "CONF", name = "Confined space", nameAr = "الأماكن المغلقة", kind = "Training", remindDays = 30, isActive = true })));
        var hoda = Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code = "HODA", fullName = "Hoda Fathy" })));
        await Ok(await c.PostAsJsonAsync($"/api/employees/{hoda}/qualifications", new { qualificationId = q, issuedOn = Iso(OrgToday.AddDays(-400)), expiresOn = Iso(OrgToday.AddDays(-3)) }));
        await Ok(await c.PostAsJsonAsync($"/api/employees/{t.Sara}/qualifications", new { qualificationId = q, number = "CS-1", issuedOn = Iso(OrgToday.AddDays(-100)), expiresOn = Iso(OrgToday.AddDays(12)) }));

        var catalog = await Ok(await c.GetAsync("/api/reports"));
        var def = (string key) => catalog.EnumerateArray().Single(x => Str(x, "key") == key);
        Assert.Equal(("People", "people.view"), (Str(def("expiring-qualifications"), "category"), Str(def("expiring-qualifications"), "permission")));
        Assert.Equal(("Inventory", "inventory.view"), (Str(def("tool-use"), "category"), Str(def("tool-use"), "permission")));
        var days = def("expiring-qualifications").GetProperty("params").EnumerateArray().Single(x => Str(x, "name") == "days");
        Assert.Equal(["30", "60", "90"], days.GetProperty("options").EnumerateArray().Select(x => Str(x, "value")!).ToArray());
        Assert.Equal("60", Str(days, "default"));
        Assert.Equal(["days", "showEnded", "siteId", "tradeId"], def("expiring-qualifications").GetProperty("params").EnumerateArray().Select(x => Str(x, "name")!).ToArray());
        Assert.Equal(["range", "siteId"], def("tool-use").GetProperty("params").EnumerateArray().Select(x => Str(x, "name")!).ToArray());

        var problems = new List<string>();
        void Check(string where, string? text)
        {
            if (text is not null && ArabicCoverageTests.EnglishLeft(text) is { Count: > 0 } left) problems.Add($"{where}: \"{text}\" (English: {string.Join(", ", left)})");
        }
        foreach (var (url, data) in new[]
        {
            ("/api/reports/expiring-qualifications", new[] { "person", "code", "trades", "qualification", "number" }),
            ($"/api/reports/tool-use?{Period()}", ["tool", "unit", "store", "heldBy", "workOrder"]),
        })
        {
            var r = await GetAsync(c, url, "ar");
            Assert.NotEmpty(Rows(r));
            Check($"{url} title", Str(r, "title"));
            Check($"{url} subtitle", Str(r, "subtitle"));
            foreach (var col in r.GetProperty("columns").EnumerateArray()) Check($"{url} column {Str(col, "key")}", Str(col, "label"));
            foreach (var k in r.GetProperty("summary").EnumerateArray()) Check($"{url} summary", Str(k, "label"));
            foreach (var row in Rows(r))
                foreach (var cell in row.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.String && !data.Contains(x.Name) && x.Name is not ("ends" or "issued" or "out" or "dueBack" or "back")))
                    Check($"{url} cell {cell.Name}", cell.Value.GetString());
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));

        var ar = await GetAsync(c, "/api/reports/expiring-qualifications", "ar");
        var ended = Rows(ar).Single(x => Num(x, "daysLeft") == -3);
        Assert.Equal(("انتهت الصلاحية", "تدريب", "الأماكن المغلقة"), (Str(ended, "state"), Str(ended, "kind"), Str(ended, "qualification")));
        Assert.Equal("تنتهي الصلاحية قريبًا", Str(Rows(ar).Single(x => Num(x, "daysLeft") == 12), "state"));
        Assert.Equal("المؤهلات المنتهية قريبًا", Str(ar, "title"));
        Assert.Equal(["أُعيدت", "متأخر", "مفقودة"], Rows(await GetAsync(c, $"/api/reports/tool-use?{Period()}", "ar")).Select(x => Str(x, "state")!).ToArray());
        // English is word for word.
        Assert.Equal("Expiring qualifications", Str(await GetAsync(c, "/api/reports/expiring-qualifications", "en"), "title"));
    }
}
