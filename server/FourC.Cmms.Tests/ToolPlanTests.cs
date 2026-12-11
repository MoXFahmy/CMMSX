using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 11: planned tools on templates and work orders (copied at creation, by PM generation, on a group and by Duplicate), their limits,
/// the shortage warning on the job day that never blocks, the planned tool cost, and the board's qualification and tool marks, teams and
/// "people with" filter. With nothing set up, the board, the costs and generation are as in 0.40.0 and do no tool work.
/// </summary>
public class ToolPlanTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string AdminPassword = "Passw0rd!x"; // the admin Loop.OrgAsync signs up (test data)
    private const string Closed = "This work order is no longer open, so its plan can't change. Reopen it first.";

    /// <summary>A date as the server's English texts say it.</summary>
    private static string D(DateOnly d) => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private static string ShortText(DateOnly day, int planned = 2, int supply = 1) =>
        $"Short of Insulation tester on {D(day)}: {planned} planned, {supply} in Main store.";

    // ---------------- Helpers ----------------

    private sealed record Rig(Loop.Org Org, Guid Store, Guid Megger);

    /// <summary>
    /// A store "Main store", the site's default store, and a tool part "Insulation tester" (rate 15 an hour) with <paramref name="units"/> units in it.
    /// </summary>
    private async Task<Rig> RigAsync(int units = 1)
    {
        var org = await OrgAsync(fx, emailOn: false);
        var store = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main store", siteId = org.Site })));
        await SiteSettingsTests.SetSiteAsync(org.Admin, org.Site, new { defaultStoreId = store });
        var megger = await ToolPartAsync(org.Admin, store, "IT-1", "Insulation tester", 15, Enumerable.Range(1, units).Select(n => $"IT-{n}").ToArray());
        return new Rig(org, store, megger);
    }

    /// <summary>A serial part marked as a tool at <paramref name="rate"/> an hour, with a unit in <paramref name="store"/> for each serial.</summary>
    private static async Task<Guid> ToolPartAsync(HttpClient c, Guid store, string number, string name, decimal rate, params string[] serials)
    {
        var part = Id(await Ok(await c.PostAsJsonAsync("/api/parts", new
        {
            partNumber = number, name, unitOfMeasure = "EA", standardPrice = 900, isCritical = false, isShelfItem = false, allowNegativeStock = false,
            isSerialTracked = true, isTool = true, toolRate = rate,
            levels = new[] { new { storeId = store, bin = "T1", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } },
        })));
        if (serials.Length > 0)
            await Ok(await c.PostAsJsonAsync("/api/inventory/receive", new { partId = part, storeId = store, quantity = serials.Length, unitCost = 900, serials }));
        return part;
    }

    private static object Tool(Guid part, int quantity = 1, decimal? hours = 2m) => new { partId = part, quantity, plannedHours = hours };

    private static async Task<Guid> WorkAsync(Loop.Org org, string title, DateOnly? planned = null, Guid[]? assignees = null, Guid? template = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title, siteId = org.Site, locationId = org.Location, type = "Corrective", priority = "Medium", plannedStart = planned is { } p ? Iso(p) : null,
            assigneeIds = assignees ?? [], templateId = template,
        })));

    private static Task<HttpResponseMessage> AddToolAsync(HttpClient c, Guid wo, Guid part, int quantity = 1, decimal? hours = 2m, Guid? store = null, string? notes = null) =>
        c.PostAsJsonAsync($"/api/work-orders/{wo}/tools", new { partId = part, storeId = store, quantity, plannedHours = hours, notes });

    private static Task<HttpResponseMessage> PutToolAsync(HttpClient c, Guid wo, Guid line, Guid part, int quantity = 1, decimal? hours = 2m, string? notes = null) =>
        c.PutAsJsonAsync($"/api/work-orders/{wo}/tools/{line}", new { partId = part, storeId = (Guid?)null, quantity, plannedHours = hours, notes });

    private Task<List<WorkOrderTool>> LinesAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderTools.IgnoreQueryFilters().AsNoTracking().Where(l => l.WorkOrderId == wo).OrderBy(l => l.Sequence).ToListAsync());

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid wo) => await Ok(await c.GetAsync($"/api/work-orders/{wo}"));

    private static async Task<List<JsonElement>> PlannedToolsAsync(HttpClient c, Guid wo) =>
        (await DetailAsync(c, wo)).GetProperty("tools").GetProperty("planned").EnumerateArray().ToList();

    private static string? Str(JsonElement e, string name) => e.GetProperty(name) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    /// <summary>A 400's messages: its title and every field error, decoded.</summary>
    private static async Task<List<string>> MessagesAsync(HttpResponseMessage r)
    {
        var root = JsonDocument.Parse(await Bad(r)).RootElement;
        var all = new List<string>();
        if (root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String) all.Add(t.GetString()!);
        if (root.TryGetProperty("errors", out var e)) foreach (var f in e.EnumerateObject()) all.AddRange(f.Value.EnumerateArray().Select(m => m.GetString()!));
        return all;
    }

    private static async Task<string> TitleAsync(HttpResponseMessage r) => JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("title").GetString()!;

    private static Task<HttpResponseMessage> TemplateWith(HttpClient c, string code, object[] tools) =>
        c.PostAsJsonAsync("/api/pm-tasks", new { code, name = $"Template {code}", steps = new[] { "Check" }, isActive = true, tools });

    private static async Task<JsonElement> BoardAsync(HttpClient c, DateOnly from, DateOnly to, string extra = "") =>
        await Ok(await c.GetAsync($"/api/planning/board?from={Iso(from)}&to={Iso(to)}{extra}"));

    private static JsonElement Card(JsonElement board, Guid id) =>
        new[] { "jobs", "earlier", "unscheduled" }.SelectMany(list => board.GetProperty(list).EnumerateArray()).Single(j => Id(j) == id);

    private static decimal Num(JsonElement e, string name) => e.GetProperty(name).GetDecimal();

    // ---------------- Tests ----------------

    /// <summary>Spec §1: the template's tools are copied to the work order made from it, by PM generation (a round sums its templates' lines), on a group and by Duplicate.</summary>
    [SkippableFact]
    public async Task Template_tools_are_copied()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var c = r.Org.Admin;
        var wrench = await ToolPartAsync(c, r.Store, "TW-1", "Torque wrench", 8);
        var template = await TemplateAsync(c, "MEG", ["Test the windings"], new() { ["tools"] = new[] { Tool(r.Megger, 1, 2m) } });

        // The template's detail: the tools with rate and planned cost; left out on an update, they are kept.
        var detail = await Ok(await c.GetAsync($"/api/pm-tasks/{template}"));
        var row = Assert.Single(detail.GetProperty("tools").EnumerateArray());
        Assert.Equal((r.Megger, "Insulation tester", 1, 2m, 15m, 30m), (row.GetProperty("partId").GetGuid(), Str(row, "partName"), row.GetProperty("quantity").GetInt32(),
            Num(row, "plannedHours"), Num(row, "rate"), Num(row, "plannedCost")));
        await Ok(await c.PutAsJsonAsync($"/api/pm-tasks/{template}", new { code = "MEG", name = "Template MEG", steps = new[] { "Test the windings" }, isActive = true }));
        Assert.Single((await Ok(await c.GetAsync($"/api/pm-tasks/{template}"))).GetProperty("tools").EnumerateArray());

        // A work order from the template: the line in the site's default store.
        var wo = await WorkAsync(r.Org, "Megger test", template: template);
        var line = Assert.Single(await LinesAsync(wo));
        Assert.Equal((r.Megger, (Guid?)r.Store, 1, (decimal?)2m), (line.PartId, line.StoreId, line.Quantity, line.PlannedHours));

        // A round where pump B has its own template (megger 1 × 3 h and a wrench): both templates' lines, summed per part.
        var own = await TemplateAsync(c, "MEG-B", ["Test pump B"], new() { ["tools"] = new[] { Tool(r.Megger, 1, 3m), Tool(wrench, 1, 1m) } });
        var (a, b) = (await AssetAsync(c, r.Org.Site, "Pump A"), await AssetAsync(c, r.Org.Site, "Pump B"));
        var round = Id(await SaveScheduleAsync(c, Schedule(r.Org.Site, template, Today, assets: [a, b],
            extra: new() { ["code"] = "RND", ["assetTemplates"] = new[] { new { assetId = b, pmTaskId = (Guid?)own } } })));
        var roundWo = (await GenerateAsync(c, Today, round)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();
        var lines = await LinesAsync(roundWo);
        Assert.Equal(2, lines.Count);
        var meggers = lines.Single(l => l.PartId == r.Megger);
        Assert.Equal((2, (decimal?)2.5m, (Guid?)r.Store), (meggers.Quantity, meggers.PlannedHours, meggers.StoreId)); // 2 h + 3 h of tool time over 2 units
        Assert.Equal((1, (decimal?)1m), (lines.Single(l => l.PartId == wrench).Quantity, lines.Single(l => l.PartId == wrench).PlannedHours));
        var planned = (await DetailAsync(c, roundWo)).GetProperty("planned");
        Assert.Equal((6m, 83m), (Num(planned, "toolHours"), Num(planned, "toolCost"))); // 5 h × 15 + 1 h × 8

        // A group split between two work orders: each keeps the whole quantity, with the hours halved.
        var (c1, c2) = (await AssetAsync(c, r.Org.Site, "Chiller 1"), await AssetAsync(c, r.Org.Site, "Chiller 2"));
        var group = Id(await SaveScheduleAsync(c, Schedule(r.Org.Site, template, Today, assets: [c1, c2],
            extra: new() { ["code"] = "GRP", ["multiAssetMode"] = "Group", ["groupPlan"] = "Split", ["name"] = "Chillers" })));
        var groupId = (await GenerateAsync(c, Today, group)).EnumerateArray().Single().GetProperty("groupId").GetGuid();
        var children = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.GroupId == groupId).Select(w => w.Id).ToListAsync());
        Assert.Equal(2, children.Count);
        foreach (var child in children)
        {
            var split = Assert.Single(await LinesAsync(child));
            Assert.Equal((r.Megger, 1, (decimal?)1m), (split.PartId, split.Quantity, split.PlannedHours));
        }

        // Duplicate: the copy plans the same tools, its store picked again for its site.
        await Ok(await PutToolAsync(c, wo, line.Id, r.Megger, 2, 1.5m, "Bring the long leads"));
        var copy = Id(await Ok(await c.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Megger test (copy)", siteId = r.Org.Site, locationId = r.Org.Location, type = "Corrective", priority = "Medium", copyPlanFromId = wo,
        })));
        var copied = Assert.Single(await LinesAsync(copy));
        Assert.Equal((r.Megger, (Guid?)r.Store, 2, (decimal?)1.5m, "Bring the long leads"), (copied.PartId, copied.StoreId, copied.Quantity, copied.PlannedHours, copied.Notes));
    }

    /// <summary>At most 30 tools, 1 to 10 units, 0 to 1,000 hours, tool parts only: on the template and on the work order.</summary>
    [SkippableFact]
    public async Task Limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var c = r.Org.Admin;
        var plain = await Phone.PartAsync(c, r.Store, "PL-1");

        Assert.Contains(ToolRules.TooManyTools, await MessagesAsync(await TemplateWith(c, "T31", Enumerable.Range(0, 31).Select(_ => Tool(Guid.NewGuid())).ToArray())));
        Assert.Contains(ToolRules.QuantityRange, await MessagesAsync(await TemplateWith(c, "TQ", [Tool(r.Megger, 11)])));
        Assert.Contains(ToolRules.QuantityRange, await MessagesAsync(await TemplateWith(c, "TQ0", [Tool(r.Megger, 0)])));
        Assert.Contains(ToolRules.PlannedHoursRange, await MessagesAsync(await TemplateWith(c, "TH", [Tool(r.Megger, 1, 1001m)])));
        Assert.Contains(ToolRules.NotATool, await MessagesAsync(await TemplateWith(c, "TP", [Tool(plain)])));
        var ok = Id(await Ok(await TemplateWith(c, "T30", [Tool(r.Megger, 10, 1000m)])));
        Assert.Contains(ToolRules.NotATool, await MessagesAsync(await c.PutAsJsonAsync($"/api/pm-tasks/{ok}",
            new { code = "T30", name = "Template T30", steps = new[] { "Check" }, isActive = true, tools = new[] { Tool(plain) } })));
        Assert.Equal(10, Assert.Single(await DbAsync(fx, db => db.PmTaskTools.IgnoreQueryFilters().Where(l => l.PmTaskId == ok).ToListAsync())).Quantity);

        var wo = await WorkAsync(r.Org, "Thirty tools");
        Assert.Contains(ToolRules.QuantityRange, await MessagesAsync(await AddToolAsync(c, wo, r.Megger, quantity: 11)));
        Assert.Contains(ToolRules.PlannedHoursRange, await MessagesAsync(await AddToolAsync(c, wo, r.Megger, hours: 1001m)));
        Assert.Contains(ToolRules.NotATool, await MessagesAsync(await AddToolAsync(c, wo, plain)));
        for (var n = 0; n < 30; n++) await Ok(await AddToolAsync(c, wo, r.Megger, hours: n));
        Assert.Contains(ToolRules.TooManyTools, await MessagesAsync(await AddToolAsync(c, wo, r.Megger)));
        var lines = await LinesAsync(wo);
        Assert.Equal(30, lines.Count);
        Assert.Equal(Enumerable.Range(1, 30), lines.Select(l => l.Sequence));
        Assert.Contains(ToolRules.QuantityRange, await MessagesAsync(await PutToolAsync(c, wo, lines[0].Id, r.Megger, quantity: 11)));
        Assert.Contains(ToolRules.NotATool, await MessagesAsync(await PutToolAsync(c, wo, lines[0].Id, plain)));
        Assert.Equal((1, r.Megger), ((await LinesAsync(wo))[0].Quantity, (await LinesAsync(wo))[0].PartId));
    }

    /// <summary>F21: the plan of closed work can't change; the tool routes answer as the planned parts' do and change nothing.</summary>
    [SkippableFact]
    public async Task Planned_tools_refuse_closed_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var c = r.Org.Admin;
        var wo = await WorkAsync(r.Org, "Closed job");
        var line = Id(await Ok(await AddToolAsync(c, wo, r.Megger, 1, 2m)));
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WorkOrderStatus.Closed)));

        Assert.Equal(Closed, await TitleAsync(await AddToolAsync(c, wo, r.Megger)));
        Assert.Equal(Closed, await TitleAsync(await PutToolAsync(c, wo, line, r.Megger, 3, 5m)));
        Assert.Equal(Closed, await TitleAsync(await c.DeleteAsync($"/api/work-orders/{wo}/tools/{line}")));
        var kept = Assert.Single(await LinesAsync(wo));
        Assert.Equal((line, 1, (decimal?)2m), (kept.Id, kept.Quantity, kept.PlannedHours));
        // Its detail shows the line, with no shortage (closed work plans for no day).
        Assert.Null(Str(Assert.Single(await PlannedToolsAsync(c, wo)), "shortage"));
    }

    /// <summary>
    /// A tool line's store passes the planned parts' check, with its text: a store at a site the person isn't given, or an inactive store, is refused on
    /// adding and on changing a line. Unlike a planned part, a tool line's store must also be at the job's site, as checking a unit out to the job needs
    /// (R2-M4): someone who sees both sites is refused another site's store on the store field, while a planned part may still come from it.
    /// </summary>
    [SkippableFact]
    public async Task Planned_tools_take_a_store_at_the_jobs_site_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        const string NoStore = "Choose an active store.";
        var r = await RigAsync();
        var c = r.Org.Admin;
        var away = Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Away", isActive = true })));
        var awayStore = Id(await Ok(await c.PostAsJsonAsync("/api/stores", new { code = "AWAY", name = "Away store", siteId = away })));
        var bearing = await Phone.PartAsync(c, r.Store, "BRG-1");
        var wo = await WorkAsync(r.Org, "Rewind the motor");
        var line = Id(await Ok(await AddToolAsync(c, wo, r.Megger)));
        var local = await UserAsync(fx, c, "Maintenance Manager", siteIds: [r.Org.Site]);
        Task<HttpResponseMessage> PutStore(HttpClient who, Guid store) =>
            who.PutAsJsonAsync($"/api/work-orders/{wo}/tools/{line}", new { partId = r.Megger, storeId = store, quantity = 1, plannedHours = 2m, notes = (string?)null });

        // Limited to the first site: the away store is refused for a part and for a tool, added or changed; the line keeps its store.
        Assert.Equal(NoStore, await TitleAsync(await local.Client.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = bearing, storeId = awayStore, quantity = 1m })));
        Assert.Equal(NoStore, await TitleAsync(await AddToolAsync(local.Client, wo, r.Megger, store: awayStore)));
        Assert.Equal(NoStore, await TitleAsync(await PutStore(local.Client, awayStore)));
        var kept = Assert.Single(await LinesAsync(wo));
        Assert.Equal((line, (Guid?)r.Store), (kept.Id, kept.StoreId));

        // An inactive store: refused for everyone, both ways.
        await DbAsync(fx, db => db.Stores.IgnoreQueryFilters().Where(s => s.Id == awayStore).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false)));
        Assert.Equal(NoStore, await TitleAsync(await c.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = bearing, storeId = awayStore, quantity = 1m })));
        Assert.Equal(NoStore, await TitleAsync(await AddToolAsync(c, wo, r.Megger, store: awayStore)));
        Assert.Equal(NoStore, await TitleAsync(await PutStore(c, awayStore)));

        // Active again, for someone who sees both sites: accepted for a part, as before 0.41.0; refused for a tool, added or changed, on the store field.
        await DbAsync(fx, db => db.Stores.IgnoreQueryFilters().Where(s => s.Id == awayStore).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, true)));
        await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = bearing, storeId = awayStore, quantity = 1m }));
        const string StoreSite = "Choose a store at the job's site.";
        Assert.Equal([StoreSite], await FieldErrorsAsync(await PutStore(c, awayStore), "storeId"));
        Assert.Equal([StoreSite], await FieldErrorsAsync(await AddToolAsync(c, wo, r.Megger, store: awayStore), "storeId"));
        Assert.Equal((Guid?)r.Store, Assert.Single(await LinesAsync(wo)).StoreId);
        // The line's own store, sent back unchanged, is accepted.
        await Ok(await PutStore(c, r.Store));
    }

    private static async Task<string[]> FieldErrorsAsync(HttpResponseMessage response, string field) =>
        JsonDocument.Parse(await Bad(response)).RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(m => m.GetString()!).ToArray();

    /// <summary>8.9, C29: two jobs on one day planning the store's only megger are both warned; moved apart, neither is. It never blocks.</summary>
    [SkippableFact]
    public async Task Shortage_on_the_day_never_blocks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync(units: 1);
        var c = r.Org.Admin;
        var (ali, sara) = (await EmployeeAsync(c, "ALI"), await EmployeeAsync(c, "SARA"));
        var day = Today.AddDays(4);
        var first = await WorkAsync(r.Org, "Test motor 1", day, [ali.Id]);
        var second = await WorkAsync(r.Org, "Test motor 2", day, [ali.Id]);
        var firstLine = Id(await Ok(await AddToolAsync(c, first, r.Megger, 1, 1m)));
        await Ok(await AddToolAsync(c, second, r.Megger, 1, 1m));

        foreach (var wo in new[] { first, second })
        {
            var line = Assert.Single(await PlannedToolsAsync(c, wo));
            Assert.Equal((ShortText(day), (Guid?)r.Store, "MAIN"), (Str(line, "shortage"), line.GetProperty("storeId").GetGuid(), Str(line, "storeCode")));
        }
        // In the reader's language: the Arabic sentence with the date in Arabic.
        var arabic = (await BilingualEditTests.GetAsync(c, $"/api/work-orders/{first}", "ar")).GetProperty("tools").GetProperty("planned")[0].GetProperty("shortage").GetString()!;
        Assert.StartsWith("نقص في Insulation tester يوم ", arabic);
        Assert.Contains(day.ToString("d MMM yyyy", CultureInfo.GetCultureInfo("ar-EG")), arabic);

        // One moved a day later: neither is short.
        await Ok(await c.PostAsJsonAsync("/api/planning/move", new { workOrderId = second, day = Iso(day.AddDays(1)) }));
        Assert.Null(Str(Assert.Single(await PlannedToolsAsync(c, first)), "shortage"));
        Assert.Null(Str(Assert.Single(await PlannedToolsAsync(c, second)), "shortage"));

        // Back on the same day: warned again, and still saved, started and assigned.
        await Ok(await c.PostAsJsonAsync("/api/planning/move", new { workOrderId = second, day = Iso(day) }));
        Assert.Equal(ShortText(day), Str(Assert.Single(await PlannedToolsAsync(c, second)), "shortage"));
        await Ok(await PutToolAsync(c, first, firstLine, r.Megger, 1, 1.5m, "Short, borrow one"));
        await Ok(await c.PostAsJsonAsync($"/api/work-orders/{first}/status", new { status = "InProgress" }));
        await Ok(await c.PostAsJsonAsync("/api/planning/move", new { workOrderId = second, toEmployeeId = sara.Id }));
        Assert.Equal(ShortText(day), Str(Assert.Single(await PlannedToolsAsync(c, first)), "shortage"));
        // Two lines of the same work order count together: 2 planned against 1, though the other job is gone.
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == second).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WorkOrderStatus.Cancelled)));
        Assert.Null(Str(Assert.Single(await PlannedToolsAsync(c, first)), "shortage"));
        await Ok(await AddToolAsync(c, first, r.Megger, 1, 1m));
        Assert.All(await PlannedToolsAsync(c, first), l => Assert.Equal(ShortText(day), Str(l, "shortage")));
    }

    /// <summary>
    /// Spec §5: a store's demand and supply don't depend on who reads them. A reader limited to the first site sees the shortage on their job when the
    /// second planned unit is on a work order at a site they can't see, planning from the same store on the same day; that work order stays hidden.
    /// </summary>
    [SkippableFact]
    public async Task Shortage_counts_work_at_sites_the_reader_cannot_see()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync(units: 1);
        var c = r.Org.Admin;
        var away = Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Away", isActive = true })));
        var awayHall = Id(await Ok(await c.PostAsJsonAsync("/api/locations", new { siteId = away, code = "L2", name = "Away hall", type = "Building", criticality = "Medium", isActive = true })));
        var day = Today.AddDays(2);
        var here = await WorkAsync(r.Org, "Test motor here", day);
        var there = Id(await Ok(await c.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Test motor away", siteId = away, locationId = awayHall, type = "Corrective", priority = "Medium", plannedStart = Iso(day), assigneeIds = Array.Empty<Guid>(),
        })));
        await Ok(await AddToolAsync(c, here, r.Megger, 1, 1m));
        // The away site has no store: its line takes the default store, the one holding the tool, though at the first site (a store picked by hand
        // must be at the job's site; the default may not be).
        await Ok(await AddToolAsync(c, there, r.Megger, 1, 1m));
        Assert.Equal((Guid?)r.Store, Assert.Single(await LinesAsync(there)).StoreId);
        var local = await UserAsync(fx, c, "Maintenance Manager", siteIds: [r.Org.Site]);

        // The away work order stays hidden from them, on its own and on the board.
        Assert.Equal(HttpStatusCode.NotFound, (await local.Client.GetAsync($"/api/work-orders/{there}")).StatusCode);
        var board = await BoardAsync(local.Client, Today, Today.AddDays(6));
        Assert.DoesNotContain(new[] { "jobs", "earlier", "unscheduled" }.SelectMany(list => board.GetProperty(list).EnumerateArray()), j => Id(j) == there);
        // Their own job: 2 planned against 1, on the work order's line and on the board's card, as the unlimited admin sees it.
        Assert.Equal(ShortText(day), Str(Assert.Single(await PlannedToolsAsync(local.Client, here)), "shortage"));
        Assert.Equal(ShortText(day), Str(Card(board, here), "toolText"));
        Assert.Equal(ShortText(day), Str(Assert.Single(await PlannedToolsAsync(c, here)), "shortage"));
    }

    /// <summary>C37: planned tool cost is planned hours × quantity × rate, inside the planned total; without planned tools nothing changes.</summary>
    [SkippableFact]
    public async Task Planned_tool_cost_is_in_the_planned_total()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync();
        var c = r.Org.Admin;
        var fitter = Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code = "FIT", fullName = "Fitter", hourlyRate = 50m })));
        var part = await Phone.PartAsync(c, r.Store, "BRG-1");
        await Phone.ReceiveAsync(c, part, r.Store, 10); // at 5
        var lift = await CompanyTests.ContractorAsync(c, "LIFT");
        var wo = await WorkAsync(r.Org, "Rewind the motor", assignees: [fitter]);
        await Ok(await c.PutAsJsonAsync($"/api/work-orders/{wo}/planned-hours", new { lines = new[] { new { employeeId = fitter, plannedHours = 4m } } }));
        await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = part, storeId = r.Store, quantity = 2m }));
        await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/contractors", new { supplierId = lift, personName = "Omar", plannedHours = 3m, rate = 20m, hoursDone = 0m }));

        var before = await DetailAsync(c, wo);
        var planned = before.GetProperty("planned");
        Assert.Equal((200m, 10m, 60m, 0m, 0m, 270m), (Num(planned, "laborCost"), Num(planned, "partsCost"), Num(planned, "contractorCost"), Num(planned, "toolHours"),
            Num(planned, "toolCost"), Num(planned, "totalCost")));
        Assert.Empty(before.GetProperty("tools").GetProperty("planned").EnumerateArray());

        await Ok(await AddToolAsync(c, wo, r.Megger, 1, 2m));
        var after = await DetailAsync(c, wo);
        planned = after.GetProperty("planned");
        Assert.Equal((2m, 30m, 300m), (Num(planned, "toolHours"), Num(planned, "toolCost"), Num(planned, "totalCost")));
        Assert.Equal((200m, 10m, 60m), (Num(planned, "laborCost"), Num(planned, "partsCost"), Num(planned, "contractorCost")));
        var line = Assert.Single(after.GetProperty("tools").GetProperty("planned").EnumerateArray());
        Assert.Equal((15m, 30m, "IT-1"), (Num(line, "rate"), Num(line, "plannedCost"), Str(line, "partNumber")));
        // What was spent is untouched by a plan.
        Assert.Equal(before.GetProperty("totals").GetRawText(), after.GetProperty("totals").GetRawText());
        Assert.Empty(after.GetProperty("tools").GetProperty("out").EnumerateArray());
        Assert.Empty(after.GetProperty("tools").GetProperty("returned").EnumerateArray());

        // A tool returned from the job: in Returned with its hours and charge.
        var units = await SerialReceiptTests.UnitsAsync(fx, r.Megger);
        var checkout = Id(await Ok(await c.PostAsJsonAsync($"/api/tools/{units[0].Id}/checkout", new { employeeId = fitter, workOrderId = wo })));
        Assert.Equal(checkout, (await DetailAsync(c, wo)).GetProperty("tools").GetProperty("out")[0].GetProperty("checkoutId").GetGuid());
        await DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().Where(x => x.Id == checkout)
            .ExecuteUpdateAsync(x => x.SetProperty(k => k.OutAt, DateTimeOffset.UtcNow.AddHours(-3))));
        await Ok(await c.PostAsJsonAsync($"/api/tools/checkouts/{checkout}/return", new { hours = 2.5m }));
        var tools = (await DetailAsync(c, wo)).GetProperty("tools");
        Assert.Empty(tools.GetProperty("out").EnumerateArray());
        var back = Assert.Single(tools.GetProperty("returned").EnumerateArray());
        Assert.Equal((checkout, 2.5m, 15m, 37.5m, "Fitter"), (back.GetProperty("checkoutId").GetGuid(), Num(back, "hours"), Num(back, "rate"), Num(back, "charge"),
            Str(back, "employeeName")));
    }

    /// <summary>
    /// With no tool part the work order says tools: null (no Tools tab) and /auth/me says toolParts false. One tool part brings the tab (empty lists) to
    /// every work order. When no part is a tool any more, a job with a line keeps its tab and a job without one goes back to none.
    /// </summary>
    [SkippableFact]
    public async Task The_tools_tab_shows_only_once_something_is_set_up()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = org.Admin;
        async Task<bool> ToolPartsAsync() => (await Ok(await c.GetAsync("/api/auth/me"))).GetProperty("toolParts").GetBoolean();
        var store = Id(await Ok(await c.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main store", siteId = org.Site })));
        var wo = await WorkAsync(org, "Nothing set up");
        Assert.Equal(JsonValueKind.Null, (await DetailAsync(c, wo)).GetProperty("tools").ValueKind);
        Assert.False(await ToolPartsAsync());

        var megger = await ToolPartAsync(c, store, "IT-1", "Insulation tester", 15, "IT-1");
        var tools = (await DetailAsync(c, wo)).GetProperty("tools");
        Assert.Equal(["planned", "out", "returned"], tools.EnumerateObject().Select(p => p.Name));
        Assert.All(tools.EnumerateObject(), p => Assert.Empty(p.Value.EnumerateArray()));
        Assert.True(await ToolPartsAsync());

        var planned = await WorkAsync(org, "Planned");
        await Ok(await AddToolAsync(c, planned, megger, store: store));
        await DbAsync(fx, db => db.Parts.IgnoreQueryFilters().Where(p => p.Id == megger).ExecuteUpdateAsync(x => x.SetProperty(p => p.IsTool, false)));
        Assert.Single((await DetailAsync(c, planned)).GetProperty("tools").GetProperty("planned").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, (await DetailAsync(c, wo)).GetProperty("tools").ValueKind);
        Assert.False(await ToolPartsAsync());
    }

    /// <summary>The board: red and amber qualification marks, the tool mark, the teams with their leads, and "people with" a qualification all week.</summary>
    [SkippableFact]
    public async Task The_board_marks_and_groups()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await RigAsync(units: 1);
        var c = r.Org.Admin;
        var elec = await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == r.Org.Tenant && t.Code == "ELEC" && !t.IsDeleted).Select(t => t.Id).SingleAsync());
        var panel = await TemplateAsync(c, "PANEL", ["Open the panel"]);
        await Ok(await c.PostAsJsonAsync($"/api/pm-tasks/{panel}/safety-items", new { items = new[] { new { permitTypeId = elec, fromAi = false } } }));
        var ali = Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan" })));
        var sara = Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code = "SARA", fullName = "Sara Adel" })));
        var omar = Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code = "OMAR", fullName = "Omar Nabil" })));
        // Made before anything was set up, so nothing refused it.
        var elecJob = await WorkAsync(r.Org, "Panel job", Today.AddDays(1), [ali], panel);

        var elic = Id(await Ok(await c.PostAsJsonAsync("/api/qualifications", new { code = "ELIC", name = "Electrical licence", kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));
        var fork = Id(await Ok(await c.PostAsJsonAsync("/api/qualifications", new { code = "FORK", name = "Forklift licence", kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));
        var type = (await Ok(await c.GetAsync("/api/permit-types"))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == elec);
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(type.GetRawText())!;
        body["qualificationIds"] = new[] { elic };
        await Ok(await c.PutAsJsonAsync($"/api/permit-types/{elec}", body));
        var ended = Today.AddDays(-10);
        await Ok(await c.PostAsJsonAsync($"/api/employees/{ali}/qualifications", new { qualificationId = elic, issuedOn = Iso(Today.AddYears(-3)), expiresOn = Iso(ended) }));
        await Ok(await c.PostAsJsonAsync($"/api/employees/{sara}/qualifications", new { qualificationId = elic, issuedOn = Iso(Today.AddYears(-1)), expiresOn = (string?)null }));
        await Ok(await c.PostAsJsonAsync($"/api/employees/{omar}/qualifications", new { qualificationId = elic, issuedOn = Iso(Today.AddDays(3)), expiresOn = (string?)null }));

        var forkJob = await WorkAsync(r.Org, "Move the drums", Today.AddDays(2), [sara]);
        await Ok(await c.PutAsJsonAsync($"/api/work-orders/{forkJob}/qualifications", new { qualificationIds = new[] { fork } }));
        var toolDay = Today.AddDays(3);
        var (tool1, tool2) = (await WorkAsync(r.Org, "Megger 1", toolDay), await WorkAsync(r.Org, "Megger 2", toolDay));
        await Ok(await AddToolAsync(c, tool1, r.Megger));
        await Ok(await AddToolAsync(c, tool2, r.Megger));
        var team = Id(await Ok(await c.PostAsJsonAsync("/api/teams", new { code = "ELT", name = "Electricians", memberIds = new[] { ali, omar }, leadEmployeeId = ali })));

        var board = await BoardAsync(c, Today, Today.AddDays(6));
        var red = Card(board, elecJob);
        Assert.Equal(("block", $"Ali Hassan can't be put on this job. Electrical work needs a valid Electrical licence: ended on {D(ended)}.", (string?)null),
            (Str(red, "qualificationMark"), Str(red, "qualificationText"), Str(red, "toolText")));
        var amber = Card(board, forkJob);
        Assert.Equal(("warn", "Sara Adel has no valid Forklift licence for this job: none recorded."), (Str(amber, "qualificationMark"), Str(amber, "qualificationText")));
        foreach (var job in new[] { tool1, tool2 })
            Assert.Equal(((string?)null, ShortText(toolDay)), (Str(Card(board, job), "qualificationMark"), Str(Card(board, job), "toolText")));
        var teams = Assert.Single(board.GetProperty("teams").EnumerateArray());
        Assert.Equal((team, "Electricians", ali), (Id(teams), Str(teams, "name"), teams.GetProperty("leadEmployeeId").GetGuid()));
        Assert.Equal(new[] { ali, omar }.OrderBy(x => x), teams.GetProperty("memberIds").EnumerateArray().Select(x => x.GetGuid()).OrderBy(x => x));
        Assert.Equal(new[] { ali, omar, sara }.OrderBy(x => x), board.GetProperty("people").EnumerateArray().Select(Id).OrderBy(x => x));

        // In Arabic: the mark's text in the reader's language.
        var ar = await BilingualEditTests.GetAsync(c, $"/api/planning/board?from={Iso(Today)}&to={Iso(Today.AddDays(6))}", "ar");
        Assert.StartsWith("لا يمكن إضافة Ali Hassan", Str(Card(ar, elecJob), "qualificationText"));

        // People with the electrical licence on every shown day: Sara (Ali's ended; Omar's starts in three days).
        var holders = await BoardAsync(c, Today, Today.AddDays(6), $"&qualificationId={elic}");
        Assert.Equal([sara], holders.GetProperty("people").EnumerateArray().Select(Id).ToList());
        Assert.Empty(holders.GetProperty("teams").EnumerateArray()); // no shown person is in a team
        Assert.Equal(board.GetProperty("jobs").GetArrayLength(), holders.GetProperty("jobs").GetArrayLength()); // the jobs stay
        var later = await BoardAsync(c, Today.AddDays(3), Today.AddDays(6), $"&qualificationId={elic}");
        Assert.Equal(new[] { omar, sara }.OrderBy(x => x), later.GetProperty("people").EnumerateArray().Select(Id).OrderBy(x => x));

        // An inactive or unknown (deleted) qualification is checked nowhere, so it matches no one; the jobs stay.
        await DbAsync(fx, db => db.Qualifications.IgnoreQueryFilters().Where(q => q.Id == elic).ExecuteUpdateAsync(s => s.SetProperty(q => q.IsActive, false)));
        foreach (var gone in new[] { elic, Guid.NewGuid() })
        {
            var none = await BoardAsync(c, Today.AddDays(3), Today.AddDays(6), $"&qualificationId={gone}");
            Assert.Equal((0, later.GetProperty("jobs").GetArrayLength()), (none.GetProperty("people").GetArrayLength(), none.GetProperty("jobs").GetArrayLength()));
        }
    }

    /// <summary>
    /// 8.1: with nothing set up the board is 0.40.0's: the same cards with the new fields null, the same people, no teams; and it reads
    /// [WorkOrderTools] and [Qualifications] once each (the gates), nothing more.
    /// </summary>
    [SkippableFact]
    public async Task Nothing_set_up_board_is_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var a = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "A", fullName = "Ann Fitter" })));
        var b = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "B", fullName = "Bob Electrician" })));
        var planned = await WorkAsync(org, "Planned", Today.AddDays(2), [a]);
        var dueOnly = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Due only", siteId = org.Site, type = "Corrective", priority = "Medium", assigneeIds = new[] { b }, dueDate = Iso(Today.AddDays(3)),
        })));
        var earlier = await WorkAsync(org, "Left over", Today.AddDays(-5), [a]);
        var unscheduled = await WorkAsync(org, "No dates", null, [a]);

        var tools = new CommandRecorder("[WorkOrderTools]");
        var qualifications = new CommandRecorder("[Qualifications]");
        var c = await FlakyOnce.HostAsync(fx, new CompositeRecorder(tools, qualifications), org.AdminEmail, AdminPassword);
        var (toolsBefore, qualificationsBefore) = (tools.Seen.Count, qualifications.Seen.Count);
        var board = await BoardAsync(c, Today, Today.AddDays(6));
        Assert.Equal((1, 1), (tools.Seen.Count - toolsBefore, qualifications.Seen.Count - qualificationsBefore));

        string[] fields040 = ["id", "number", "title", "priority", "status", "siteId", "assetId", "assetNumber", "assetName", "day", "plannedStart", "dueAt", "sla",
            "estimatedHours", "assignees", "accessWindows", "outsideWindows", "onlyWhenStopped", "expectedStopHours"];
        string[] added = ["qualificationMark", "qualificationText", "toolText"];
        var cards = new[] { "jobs", "earlier", "unscheduled" }.SelectMany(list => board.GetProperty(list).EnumerateArray()).ToList();
        Assert.Equal(4, cards.Count);
        foreach (var card in cards)
        {
            Assert.Equal(fields040.Concat(added), card.EnumerateObject().Select(p => p.Name));
            Assert.All(added, name => Assert.Equal(JsonValueKind.Null, card.GetProperty(name).ValueKind));
        }
        Assert.Equal([planned, dueOnly], board.GetProperty("jobs").EnumerateArray().Select(Id).OrderBy(id => id == planned ? 0 : 1).ToList());
        Assert.Equal(Iso(Today.AddDays(3)), Str(Card(board, dueOnly), "day"));
        Assert.Equal([earlier], board.GetProperty("earlier").EnumerateArray().Select(Id).ToList());
        Assert.Equal([unscheduled], board.GetProperty("unscheduled").EnumerateArray().Select(Id).ToList());
        Assert.Equal(new[] { a, b }.OrderBy(x => x), board.GetProperty("people").EnumerateArray().Select(Id).OrderBy(x => x));
        Assert.All(board.GetProperty("people").EnumerateArray(), p => Assert.Equal(["id", "name", "tradeIds", "hours", "days"], p.EnumerateObject().Select(x => x.Name)));
        Assert.Equal(["capacityHours", "people", "jobs", "earlier", "unscheduled", "pms", "teams"], board.EnumerateObject().Select(p => p.Name));
        Assert.Empty(board.GetProperty("teams").EnumerateArray());
    }

    /// <summary>
    /// 8.1: with no tools, the costs are 0.40.0's: the cost lines, the work order's totals and plan, the group's totals, budget against actual and
    /// the KPI cost tile each equal the sum of the rows (labour, issued parts, a contractor line and an "other" cost), and no line is a tool's.
    /// </summary>
    [SkippableFact]
    public async Task Nothing_set_up_costs_are_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = org.Admin;
        var store = await Phone.StoreAsync(c, org.Site);
        var part = await Phone.PartAsync(c, store, "BRG-1");
        await Phone.ReceiveAsync(c, part, store, 10); // at 5
        var fitter = Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code = "FIT", fullName = "Fitter", hourlyRate = 50m })));
        var lift = await CompanyTests.ContractorAsync(c, "LIFT");

        async Task CostRowsAsync(Guid wo)
        {
            await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/labor", new { employeeId = fitter, workDate = Iso(Today), hours = 2m, overtimeHours = 0m })); // 100
            await Ok(await c.PostAsJsonAsync("/api/inventory/issue", new { partId = part, storeId = store, quantity = 2, workOrderId = wo })); // 10
            await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/contractors", new
            {
                supplierId = lift, personName = "Omar", plannedHours = 3m, rate = 20m, hoursDone = 2m, doneOn = Iso(Today),
            })); // 40 (planned 60)
            await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/costs", new { description = "Crane hire", quantity = 1m, unitCost = 40m })); // 40
        }

        var wo = await CostCentreWorkTests.WorkOrderAsync(c, org.Site, null, "Costs");
        await CostRowsAsync(wo);
        var template = await TemplateAsync(c, "GRP", ["Check"]);
        var (p1, p2) = (await AssetAsync(c, org.Site, "Pump 1"), await AssetAsync(c, org.Site, "Pump 2"));
        var schedule = Id(await SaveScheduleAsync(c, Schedule(org.Site, template, Today, assets: [p1, p2],
            extra: new() { ["multiAssetMode"] = "Group", ["groupPlan"] = "Copy", ["name"] = "Pumps" })));
        var groupId = (await GenerateAsync(c, Today, schedule)).EnumerateArray().Single().GetProperty("groupId").GetGuid();
        var child = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.GroupId == groupId).OrderBy(w => w.Number).Select(w => w.Id).FirstAsync());
        await CostRowsAsync(child);

        var (from, to) = (new DateOnly(Today.Year, Today.Month, 1), new DateOnly(Today.Year, Today.Month, 1).AddMonths(1).AddDays(-1));
        var lines = await DbAsync(fx, db => ReportEndpoints.CostLinesAsync(db, db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo), from, to, CancellationToken.None));
        Assert.Equal((100m, 10m, 40m, 40m, 190m), (lines.Sum(l => l.Labor), lines.Sum(l => l.Parts), lines.Sum(l => l.Contractor), lines.Sum(l => l.Other), lines.Sum(l => l.Total)));

        var detail = await DetailAsync(c, wo);
        var totals = detail.GetProperty("totals");
        Assert.Equal((100m, 10m, 40m, 40m, 190m), (Num(totals, "laborCost"), Num(totals, "partsCost"), Num(totals, "contractorCost"), Num(totals, "otherCost"), Num(totals, "totalCost")));
        var plan = detail.GetProperty("planned");
        Assert.Equal((0m, 0m, 60m, 60m), (Num(plan, "toolHours"), Num(plan, "toolCost"), Num(plan, "contractorCost"), Num(plan, "totalCost")));
        Assert.All(detail.GetProperty("costs").EnumerateArray(), x => Assert.Equal(JsonValueKind.Null, x.GetProperty("toolCheckoutId").ValueKind));

        var groupTotals = (await Ok(await c.GetAsync($"/api/work-groups/{groupId}"))).GetProperty("totals");
        Assert.Equal((100m, 10m, 40m, 40m, 190m), (Num(groupTotals, "laborCost"), Num(groupTotals, "partsCost"), Num(groupTotals, "contractorCost"),
            Num(groupTotals, "otherCost"), Num(groupTotals, "totalCost")));

        var budget = await Ok(await c.GetAsync($"/api/reports/budget-vs-actual?from={Iso(from.AddMonths(-1))}&to={Iso(Today.AddDays(40))}"));
        var top = budget.GetProperty("rows").EnumerateArray().Where(x => x.GetProperty("level").GetInt32() == 0).ToList();
        Assert.Equal(380m, top.Sum(x => Num(x, "labor") + Num(x, "parts") + Num(x, "contractor") + Num(x, "other")));

        var trend = await Ok(await c.GetAsync("/api/kpis/trend?keys=maintenance-cost&months=3"));
        var values = Assert.Single(trend.GetProperty("series").EnumerateArray()).GetProperty("values").EnumerateArray().ToList();
        Assert.Equal(380m, values[^1].GetDecimal()); // this month

        Assert.True(await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().Where(x => x.TenantId == org.Tenant).AllAsync(x => x.ToolCheckoutId == null)));
        Assert.False(await DbAsync(fx, db => db.WorkOrderTools.IgnoreQueryFilters().AnyAsync(x => x.TenantId == org.Tenant)));
    }

    /// <summary>
    /// Per-record cost (controller ruling 1): in an organization with no template tool lines, PM generation on every path (single schedules, a round
    /// with an asset's own template, a group with one, and a template create) asks "any template tools?" once for the life of the context, reads no
    /// template's tools, adds no DetectChanges pass and writes no tool line. The baselines are the counts measured with the tool copy taken out of all
    /// three paths: 4 for a work order (on its own, on a round or from a template), 9 for a group of two. A template tool line made in the same context
    /// is seen on the next work order.
    /// </summary>
    [SkippableFact]
    public async Task Nothing_set_up_generation_does_no_tool_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        const int Baseline = 4, RoundBaseline = 4, GroupBaseline = 9;
        // A month ahead: tests that run the PM scheduler for every organisation in the shared database run in parallel and would
        // generate a schedule due today before this test makes its own work orders for those dates (duplicate PM due date).
        var start = Today.AddDays(30);
        var org = await OrgAsync(fx, emailOn: false);
        var store = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main store", siteId = org.Site })));
        var template = await TemplateAsync(org.Admin, "RUN1", ["Look", "Grease"]);
        var other = await TemplateAsync(org.Admin, "RUN2", ["Listen"]);
        var (a1, a2, a3) = (await AssetAsync(org.Admin, org.Site, "Run A"), await AssetAsync(org.Admin, org.Site, "Run B"), await AssetAsync(org.Admin, org.Site, "Run C"));
        var ali = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan" })));
        var schedules = new List<Guid>
        {
            Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, start, asset: a1, extra: new() { ["code"] = "S1", ["assigneeIds"] = new[] { ali } }))),
            Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, other, start, asset: a2, extra: new() { ["code"] = "S2" }))),
            Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, start, assets: [a2, a3],
                extra: new() { ["code"] = "S3", ["assetTemplates"] = new[] { new { assetId = a3, pmTaskId = (Guid?)other } } }))),
        };
        var groupSchedule = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, start, assets: [a1, a3], extra: new()
        {
            ["code"] = "S4", ["name"] = "Group run", ["multiAssetMode"] = "Group", ["groupPlan"] = "Split",
            ["assetTemplates"] = new[] { new { assetId = a3, pmTaskId = (Guid?)other } },
        })));

        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(org.Tenant, null, "PM scheduler");
        var (taskTools, workTools) = (new CommandRecorder("[PmTaskTools]"), new CommandRecorder("[WorkOrderTools]"));
        var options = new DbContextOptionsBuilder<CmmsDbContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>())
            .AddInterceptors(taskTools, workTools).Options;
        await using var db = new CmmsDbContext(options, ctx);
        var ct = CancellationToken.None;
        var detections = 0;
        db.ChangeTracker.DetectingAllChanges += (_, _) => detections++;
        var made = new List<WorkOrder>();
        var counts = new List<(string Path, int Detections)>();
        foreach (var id in schedules)
        {
            var s = await ScheduleAsync(id);
            var task = await db.PmTasks.AsNoTracking().Include(t => t.Steps).FirstAsync(t => t.Id == s.PmTaskId);
            for (var i = 0; i < 3; i++)
            {
                detections = 0;
                made.Add(await PmGenerator.CreateWorkOrderAsync(db, ctx, s, task, start.AddDays(i), null, ct));
                counts.Add((s.Assets.Count == 0 ? "single" : "round", detections));
            }
        }
        detections = 0;
        var input = new WorkOrderEndpoints.WorkOrderInput("From a template", null, WorkType.Corrective, WorkPriority.Medium, org.Site, null, a1, null, [ali], null, null, null, null,
            TemplateId: template);
        made.Add(await WorkOrderEndpoints.CreateAsync(db, ctx, input, null, ct, check: CheckMode.Person));
        counts.Add(("template", detections));
        // A group PM, as the generator runs it: its assets, then the group with a work order each (configure included).
        var g = await ScheduleAsync(groupSchedule);
        var groupTask = await db.PmTasks.AsNoTracking().Include(t => t.Steps).FirstAsync(t => t.Id == g.PmTaskId);
        var groups = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            detections = 0;
            var covered = await PmGenerator.RoundAssetsAsync(db, g, ct);
            groups.Add((await WorkGroups.CreateGroupAsync(db, ctx, g, groupTask, start.AddDays(i), covered, [], ct)).Id);
            counts.Add(("group", detections));
        }
        Assert.Equal(counts.Select(x => (x.Path, x.Path switch { "round" => RoundBaseline, "group" => GroupBaseline, _ => Baseline })).ToList(), counts);
        // Fourteen work orders on every path, one question, no tool line read or written.
        Assert.Equal(1, taskTools.Seen.Count + workTools.Seen.Count);
        Assert.Single(taskTools.Seen);
        var ids = made.Select(w => w.Id).ToList();
        var children = await db.WorkOrders.IgnoreQueryFilters().Where(w => w.GroupId != null && groups.Contains(w.GroupId.Value)).Select(w => w.Id).ToListAsync(ct);
        Assert.Equal(4, children.Count);
        ids.AddRange(children);
        Assert.False(await db.WorkOrderTools.IgnoreQueryFilters().AnyAsync(l => ids.Contains(l.WorkOrderId), ct));

        // A template tool line made in this context: seen on the next work order, which plans the tool in the site's store.
        var megger = await ToolPartAsync(org.Admin, store, "IT-1", "Insulation tester", 15);
        db.PmTaskTools.Add(new PmTaskTool { PmTaskId = template, PartId = megger, Quantity = 1, PlannedHours = 2m, Sequence = 1 });
        await db.SaveChangesAsync(ct);
        var first = await ScheduleAsync(schedules[0]);
        var firstTask = await db.PmTasks.AsNoTracking().Include(t => t.Steps).FirstAsync(t => t.Id == template);
        var next = await PmGenerator.CreateWorkOrderAsync(db, ctx, first, firstTask, start.AddDays(5), null, ct);
        var line = Assert.Single(await db.WorkOrderTools.IgnoreQueryFilters().AsNoTracking().Where(l => l.WorkOrderId == next.Id).ToListAsync(ct));
        Assert.Equal((megger, (Guid?)store, 1, (decimal?)2m), (line.PartId, line.StoreId, line.Quantity, line.PlannedHours));
        // ...and the template's lines are read once for the context, not once per work order.
        var seen = taskTools.Seen.Count;
        await PmGenerator.CreateWorkOrderAsync(db, ctx, first, firstTask, start.AddDays(6), null, ct);
        Assert.Equal(seen, taskTools.Seen.Count);
        Assert.True(db.ChangeTracker.AutoDetectChangesEnabled);

        Task<PmSchedule> ScheduleAsync(Guid id) => db.PmSchedules.Include(x => x.ExtraTasks).Include(x => x.Asset).Include(x => x.Assets).Include(x => x.Calendars)
            .Include(x => x.ExtraMeters).AsSplitQuery().FirstAsync(x => x.Id == id);
    }
}

/// <summary>Passes each command to several recorders (a second host takes one interceptor in these tests' helper).</summary>
internal sealed class CompositeRecorder(params CommandRecorder[] recorders) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken ct = default)
    {
        foreach (var r in recorders) await r.ReaderExecutingAsync(command, eventData, result, ct);
        return result;
    }
}
