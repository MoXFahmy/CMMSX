using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: the store keeper's pick list, staging parts for a job (nothing moves), what goes back, and issuing to the job.</summary>
public class PickListTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private sealed record Ws(Loop.Org O, Guid Store)
    {
        public HttpClient C => O.Admin;
    }

    private async Task<Ws> SetupAsync(string stagingBin = "STAGE-1")
    {
        var o = await OrgAsync(fx, emailOn: false);
        var store = await StoreAsync(o.Admin, o.Site, "MAIN");
        await Ok(await o.Admin.PutAsJsonAsync($"/api/stores/{store}", new { code = "MAIN", name = "Store MAIN", siteId = o.Site, stagingBin }));
        return new Ws(o, store);
    }

    private static async Task<Guid> WoAsync(Ws w, string title, DateOnly? plannedStart = null, DateOnly? dueDate = null, Guid? assignee = null, HttpClient? by = null) =>
        Id(await Ok(await (by ?? w.C).PostAsJsonAsync("/api/work-orders", new
        {
            title, siteId = w.O.Site, locationId = w.O.Location, priority = "Low", type = "Corrective",
            plannedStart = plannedStart is { } p ? Iso(p) : null, dueDate = dueDate is { } d ? Iso(d) : null,
            assigneeIds = assignee is { } a ? new[] { a } : Array.Empty<Guid>(),
        })));

    private static async Task<Guid> PlanAsync(Ws w, Guid wo, Guid part, decimal qty) =>
        Id(await Ok(await w.C.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = part, storeId = w.Store, quantity = qty })));

    private static Task<HttpResponseMessage> StageAsync(Ws w, Guid line, decimal? qty = null) =>
        w.C.PostAsJsonAsync("/api/inventory/pick-list/stage", new { lineId = line, quantity = qty });

    private static async Task<JsonElement> ListAsync(Ws w, string query, HttpClient? by = null) =>
        await Ok(await (by ?? w.C).GetAsync($"/api/inventory/pick-list?storeId={w.Store}&{query}"));

    private static Task<JsonElement> DayAsync(Ws w, DateOnly? day = null, HttpClient? by = null) => ListAsync(w, $"day={Iso(day ?? Today)}", by);

    private static JsonElement RowOf(JsonElement list, Guid line) => list.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("lineId").GetGuid() == line);

    private static string[] PartNumbers(JsonElement list) => list.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("partNumber").GetString()!).ToArray();

    private async Task<WorkOrderPart> LineAsync(Guid line) =>
        await DbAsync(fx, db => db.WorkOrderParts.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == line));

    private async Task<WorkOrder> JobAsync(Guid wo) =>
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(w => w.Id == wo));

    private async Task<int> LedgerCountAsync(Guid store) =>
        await DbAsync(fx, db => db.StockTransactions.IgnoreQueryFilters().CountAsync(t => t.StoreId == store));

    private async Task<decimal> ReservedAsync(Guid part, Guid store) =>
        await DbAsync(fx, db => db.StockReservations.IgnoreQueryFilters().Where(r => r.PartId == part && r.StoreId == store).SumAsync(r => (decimal?)r.Reserved)) ?? 0;

    private async Task<Guid> RequestAsync(Ws w, Guid wo, Guid part, decimal quantity, decimal plannedAfter, DateOnly neededBy)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(),
            new FixedTenantContext(w.O.Tenant, Guid.NewGuid(), "Test", "Test", null));
        var r = new PartRequest { WorkOrderId = wo, PartId = part, StoreId = w.Store, Quantity = quantity, PlannedAfter = plannedAfter, RequestedById = w.O.AdminId,
            RequestedByName = "Tech", RequestedAt = DateTimeOffset.UtcNow, NeededBy = neededBy };
        db.PartRequests.Add(r);
        await db.SaveChangesAsync();
        return r.Id;
    }

    [SkippableFact]
    public async Task Pick_list_for_a_day_and_for_a_work_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var part = await PartAsync(w.C, w.Store, "P-1", bin: "A-3");
        await ReceiveAsync(w.C, part, w.Store, 10);
        var today = await WoAsync(w, "Today", plannedStart: Today);
        var overdue = await WoAsync(w, "Overdue", dueDate: Today.AddDays(-2));
        var later = await WoAsync(w, "Later", plannedStart: Today.AddDays(5));
        var undated = await WoAsync(w, "Undated");
        var closed = await WoAsync(w, "Done", plannedStart: Today);
        var issuedFull = await WoAsync(w, "Issued", plannedStart: Today);
        var lToday = await PlanAsync(w, today, part, 3);
        var lOverdue = await PlanAsync(w, overdue, part, 2);
        var lLater = await PlanAsync(w, later, part, 1);
        var lUndated = await PlanAsync(w, undated, part, 1);
        await PlanAsync(w, closed, part, 1);
        var lIssued = await PlanAsync(w, issuedFull, part, 1);
        await Ok(await w.C.PostAsJsonAsync("/api/work-orders/" + closed + "/status", new { status = "Cancelled", cancelReasonId = await AnyCancelReasonAsync(w.C) }));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = part, storeId = w.Store, quantity = 1, workOrderId = issuedFull, confirmReserved = true }));

        var list = await DayAsync(w);
        var ids = list.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("lineId").GetGuid()).ToHashSet();
        Assert.Equal(new[] { lOverdue, lToday }.ToHashSet(), ids);
        var row = RowOf(list, lToday);
        Assert.Equal((3m, 0m, 3m, 0m), (row.GetProperty("stillToIssue").GetDecimal(), row.GetProperty("staged").GetDecimal(), row.GetProperty("available").GetDecimal(), row.GetProperty("short").GetDecimal()));
        Assert.False(row.GetProperty("late").GetBoolean());
        Assert.Equal("A-3", row.GetProperty("bin").GetString());
        Assert.Equal("P-1", row.GetProperty("partNumber").GetString());
        Assert.Equal(Iso(Today), row.GetProperty("neededOn").GetString());
        Assert.True(RowOf(list, lOverdue).GetProperty("late").GetBoolean());

        // A request needed earlier brings a later job's line in, as late.
        await RequestAsync(w, later, part, 1, 1, Today.AddDays(-1));
        list = await DayAsync(w);
        var pulled = RowOf(list, lLater);
        Assert.True(pulled.GetProperty("late").GetBoolean());
        Assert.Equal(Iso(Today.AddDays(-1)), pulled.GetProperty("neededOn").GetString());
        var mark = Assert.Single(pulled.GetProperty("requests").EnumerateArray());
        Assert.Equal((1m, Iso(Today.AddDays(-1))), (mark.GetProperty("quantity").GetDecimal(), mark.GetProperty("neededBy").GetString()));
        Assert.Equal("Tech", mark.GetProperty("requestedBy").GetString());
        Assert.NotEqual(Guid.Empty, mark.GetProperty("requestId").GetGuid());
        Assert.Equal("P-1", pulled.GetProperty("partNumber").GetString());
        Assert.Equal("Later", pulled.GetProperty("title").GetString());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, pulled.GetProperty("unit").ValueKind);

        // The work order view lists that job's lines whatever their dates, and an undated job too.
        var one = await ListAsync(w, $"workOrderId={undated}");
        var single = Assert.Single(one.GetProperty("rows").EnumerateArray());
        Assert.Equal(lUndated, single.GetProperty("lineId").GetGuid());
        Assert.Equal(JsonValueKind.Null, single.GetProperty("neededOn").ValueKind);
        // And the far-off day lists the later job on its own date.
        Assert.Contains(lLater, (await DayAsync(w, Today.AddDays(5))).GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("lineId").GetGuid()));
        Assert.DoesNotContain(lIssued, ids);   // nothing left to issue on it
    }

    [SkippableFact]
    public async Task Rows_come_in_bin_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var wo = await WoAsync(w, "Job", plannedStart: Today);
        var other = await WoAsync(w, "Other job", plannedStart: Today);
        foreach (var (no, bin) in new[] { ("P-D", "B-1"), ("P-C", "A-10"), ("P-B", "A-2"), ("P-A", (string?)null), ("P-E", "A-2") })
        {
            var part = await PartAsync(w.C, w.Store, no, bin: bin!);
            await ReceiveAsync(w.C, part, w.Store, 5);
            await PlanAsync(w, wo, part, 1);
            if (no == "P-E") await PlanAsync(w, other, part, 1);
        }
        var list = await DayAsync(w);
        // A-2 (P-B, then P-E on two jobs by job number), A-10, B-1, and the part without a bin last.
        Assert.Equal(["P-B", "P-E", "P-E", "P-C", "P-D", "P-A"], PartNumbers(list));
        var numbers = list.GetProperty("rows").EnumerateArray().Where(r => r.GetProperty("partNumber").GetString() == "P-E").Select(r => r.GetProperty("workOrderNumber").GetString()!).ToArray();
        Assert.Equal(numbers.Order(StringComparer.Ordinal), numbers);
    }

    [SkippableFact]
    public async Task Staging_changes_no_stock_and_no_reservation()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var part = await PartAsync(w.C, w.Store, "P-1");
        await ReceiveAsync(w.C, part, w.Store, 10);
        var wo = await WoAsync(w, "Job", plannedStart: Today);
        var line = await PlanAsync(w, wo, part, 4);
        var ledger = await LedgerCountAsync(w.Store);

        var row = await Ok(await StageAsync(w, line));   // the whole line
        Assert.Equal(4m, row.GetProperty("staged").GetDecimal());
        Assert.Equal(line, row.GetProperty("lineId").GetGuid());
        Assert.Equal("P-1", row.GetProperty("partNumber").GetString());
        Assert.Equal(4m, (await LineAsync(line)).StagedQuantity);
        Assert.NotNull((await LineAsync(line)).StagedAt);
        Assert.Equal(w.O.AdminId, (await LineAsync(line)).StagedById);
        Assert.Equal(10m, await OnHandAsync(w.C, part, w.Store));
        Assert.Equal(4m, await ReservedAsync(part, w.Store));
        Assert.Equal(ledger, await LedgerCountAsync(w.Store));

        var less = await Ok(await StageAsync(w, line, 1)); // staging again sets the quantity
        Assert.Equal(1m, less.GetProperty("staged").GetDecimal());

        Assert.Equal(HttpStatusCode.NoContent, (await w.C.PostAsJsonAsync("/api/inventory/pick-list/unstage", new { lineId = line })).StatusCode);
        var after = await LineAsync(line);
        Assert.Equal(0m, after.StagedQuantity);
        Assert.Null(after.StagedAt);
        Assert.Null(after.StagedById);
        Assert.Equal((10m, 4m, ledger), (await OnHandAsync(w.C, part, w.Store), await ReservedAsync(part, w.Store), await LedgerCountAsync(w.Store)));
    }

    [SkippableFact]
    public async Task Staging_is_capped_at_what_the_store_can_give()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var part = await PartAsync(w.C, w.Store, "P-1");
        await ReceiveAsync(w.C, part, w.Store, 5);
        var a = await PlanAsync(w, await WoAsync(w, "A", plannedStart: Today), part, 4);
        var b = await PlanAsync(w, await WoAsync(w, "B", plannedStart: Today), part, 4);

        Assert.Equal(4m, (await Ok(await StageAsync(w, a))).GetProperty("staged").GetDecimal());
        // 5 on hand, 4 staged for A: B can take 1, however much it asks for.
        Assert.Equal(1m, (await Ok(await StageAsync(w, b))).GetProperty("staged").GetDecimal());
        Assert.Equal(1m, (await Ok(await StageAsync(w, b, 3))).GetProperty("staged").GetDecimal());
        Assert.Equal(1m, (await LineAsync(b)).StagedQuantity);
        // A job's own line is capped by what it still needs.
        Assert.Equal(4m, (await Ok(await StageAsync(w, a, 9))).GetProperty("staged").GetDecimal());
        await Bad(await StageAsync(w, a, -1));
        Assert.Equal(HttpStatusCode.NotFound, (await StageAsync(w, Guid.NewGuid())).StatusCode);
    }

    [SkippableFact]
    public async Task Staged_stock_is_not_available_to_another_job()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var part = await PartAsync(w.C, w.Store, "P-1");
        await ReceiveAsync(w.C, part, w.Store, 6);
        var early = await PlanAsync(w, await WoAsync(w, "Early", plannedStart: Today, dueDate: Today.AddDays(1)), part, 5);
        var late = await PlanAsync(w, await WoAsync(w, "Late", plannedStart: Today, dueDate: Today.AddDays(9)), part, 5);

        var before = await DayAsync(w);
        Assert.Equal((5m, 0m), (RowOf(before, early).GetProperty("available").GetDecimal(), RowOf(before, early).GetProperty("short").GetDecimal()));

        await Ok(await StageAsync(w, late, 4));
        var after = await DayAsync(w);
        // The later job's 4 are set aside for it: the earlier job has only the other 2.
        Assert.Equal((2m, 3m), (RowOf(after, early).GetProperty("available").GetDecimal(), RowOf(after, early).GetProperty("short").GetDecimal()));
        Assert.Equal((4m, 1m, 4m), (RowOf(after, late).GetProperty("available").GetDecimal(), RowOf(after, late).GetProperty("short").GetDecimal(), RowOf(after, late).GetProperty("staged").GetDecimal()));
        var shortages = (await Ok(await w.C.GetAsync($"/api/inventory/shortages?storeId={w.Store}"))).EnumerateArray()
            .ToDictionary(r => r.GetProperty("dueDate").GetString()!, r => r.GetProperty("short").GetDecimal());
        Assert.Equal(3m, shortages[Iso(Today.AddDays(1))]);
    }

    [SkippableFact]
    public async Task With_nothing_staged_shortages_are_exactly_as_before()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var part = await PartAsync(w.C, w.Store, "P-1");
        await ReceiveAsync(w.C, part, w.Store, 7);
        var plans = new List<PlanLine>();
        foreach (var (due, start, qty) in new (DateOnly?, DateOnly?, decimal)[] { (Today.AddDays(3), null, 3), (Today.AddDays(1), Today, 2.5m), (null, Today, 4), (Today.AddDays(1), Today.AddDays(-1), 1), (null, null, 2) })
        {
            var wo = await WoAsync(w, "J", plannedStart: start, dueDate: due);
            var job = await Ok(await w.C.GetAsync($"/api/work-orders/{wo}"));
            DateOnly? Date(string name) => job.GetProperty(name).ValueKind == JsonValueKind.Null ? null : DateOnly.Parse(job.GetProperty(name).GetString()!);
            plans.Add(new PlanLine(await PlanAsync(w, wo, part, qty), wo, job.GetProperty("number").GetString()!, Date("dueDate"), Date("plannedStart"), qty));
        }
        var expected = ShortagesOracle.Shortages(7m, plans);
        var served = (await Ok(await w.C.GetAsync($"/api/inventory/shortages?storeId={w.Store}"))).EnumerateArray().ToDictionary(r => r.GetProperty("workOrderNumber").GetString()!, r => r.GetProperty("short").GetDecimal());
        foreach (var p in plans) Assert.Equal(expected[p.LineId], served.GetValueOrDefault(p.WorkOrderNumber));
        Assert.Contains(expected.Values, v => v > 0); // the data does run short
        // The pick list says the same.
        var list = await DayAsync(w);
        foreach (var p in plans.Where(p => (p.PlannedStart ?? p.DueDate) is { } d && d <= Today))
            Assert.Equal(expected[p.LineId], RowOf(list, p.LineId).GetProperty("short").GetDecimal());
    }

    [SkippableFact]
    public async Task Issue_lowers_staged_and_clears_marks_and_ready()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w.C, w.Store, "P-1");
        var q = await PartAsync(w.C, w.Store, "Q-1");
        await ReceiveAsync(w.C, p, w.Store, 10);
        await ReceiveAsync(w.C, q, w.Store, 10);
        var wo = await WoAsync(w, "Job", plannedStart: Today);
        var lp = await PlanAsync(w, wo, p, 4);
        var lq = await PlanAsync(w, wo, q, 2);
        await Ok(await StageAsync(w, lp));
        await Ok(await StageAsync(w, lq));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { wo } }));
        Assert.NotNull((await JobAsync(wo)).PartsReadyAt);

        // Web issue: part of the line lowers the staged amount, the whole of it clears the marks.
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = p, storeId = w.Store, quantity = 1, workOrderId = wo }));
        var one = await LineAsync(lp);
        Assert.Equal(3m, one.StagedQuantity);
        Assert.NotNull(one.StagedAt);
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = p, storeId = w.Store, quantity = 3, workOrderId = wo }));
        var done = await LineAsync(lp);
        Assert.Equal(0m, done.StagedQuantity);
        Assert.Null(done.StagedAt);
        Assert.Null(done.StagedById);
        Assert.NotNull((await JobAsync(wo)).PartsReadyAt);       // the other line is still waiting to be issued
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = q, storeId = w.Store, quantity = 2, workOrderId = wo }));
        Assert.Null((await JobAsync(wo)).PartsReadyAt);          // every line is issued in full

        // Phone "Used": the same.
        var me = await EmployeeAsync(w.C, "ME", userId: w.O.AdminId);
        var phoneJob = await WoAsync(w, "Phone job", plannedStart: Today, assignee: me.Id);
        var phoneLine = await PlanAsync(w, phoneJob, p, 3);
        await Ok(await StageAsync(w, phoneLine));
        Assert.Equal("done", Status(await ActAsync(w.C, "part.use", new { partId = p, storeId = w.Store, quantity = 2, lineId = phoneLine }, phoneJob)));
        Assert.Equal(1m, (await LineAsync(phoneLine)).StagedQuantity);
        Assert.Equal("done", Status(await ActAsync(w.C, "part.use", new { partId = p, storeId = w.Store, quantity = 1, lineId = phoneLine }, phoneJob)));
        var phoneDone = await LineAsync(phoneLine);
        Assert.Equal(0m, phoneDone.StagedQuantity);
        Assert.Null(phoneDone.StagedAt);
    }

    [SkippableFact]
    public async Task A_serial_unit_fitted_to_the_job_lowers_its_staged_amount()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await UnitFitTests.SetupAsync(fx);
        var line = Id(await Ok(await s.O.Admin.PostAsJsonAsync($"/api/work-orders/{s.Wo}/planned-parts", new { partId = s.Part, storeId = s.O.Store, quantity = 1 })));
        var staged = await Ok(await s.O.Admin.PostAsJsonAsync("/api/inventory/pick-list/stage", new { lineId = line }));
        Assert.Equal(1m, staged.GetProperty("staged").GetDecimal());

        await Ok(await UnitFitTests.Fit(s.O.Admin, s.Wo, s.U1, s.Chiller));

        var after = await LineAsync(line);
        Assert.Equal(0m, after.StagedQuantity);
        Assert.Null(after.StagedAt);
        Assert.Null(after.StagedById);
    }

    [SkippableFact]
    public async Task Issue_settles_the_requests_it_covers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var part = await PartAsync(w.C, w.Store, "P-1");
        await ReceiveAsync(w.C, part, w.Store, 10);
        var wo = await WoAsync(w, "Job", plannedStart: Today);
        await PlanAsync(w, wo, part, 5);
        var first = await RequestAsync(w, wo, part, 2, 3, Today);
        var second = await RequestAsync(w, wo, part, 2, 5, Today);

        async Task<(PartRequestStatus, DateTimeOffset?)> StateAsync(Guid id) =>
            await DbAsync(fx, async db => { var r = await db.PartRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id); return (r.Status, r.ClosedAt); });

        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = part, storeId = w.Store, quantity = 3, workOrderId = wo }));
        var (status, closed) = await StateAsync(first);
        Assert.Equal(PartRequestStatus.Done, status);
        Assert.NotNull(closed);
        Assert.Equal((PartRequestStatus.Open, (DateTimeOffset?)null), await StateAsync(second));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = part, storeId = w.Store, quantity = 2, workOrderId = wo }));
        Assert.Equal(PartRequestStatus.Done, (await StateAsync(second)).Item1);
    }

    [SkippableFact]
    public async Task Put_back_lists_closed_jobs_and_cut_plans_and_clears_without_moving_stock()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var part = await PartAsync(w.C, w.Store, "P-1", bin: "A-1");
        await ReceiveAsync(w.C, part, w.Store, 10);
        var cutJob = await WoAsync(w, "Cut", plannedStart: Today);
        var closedJob = await WoAsync(w, "Closed", plannedStart: Today);
        var cut = await PlanAsync(w, cutJob, part, 4);
        var closed = await PlanAsync(w, closedJob, part, 3);
        await Ok(await StageAsync(w, cut));
        await Ok(await StageAsync(w, closed));
        Assert.Empty((await DayAsync(w)).GetProperty("putBack").EnumerateArray());

        await Ok(await w.C.PutAsJsonAsync($"/api/work-orders/{cutJob}/planned-parts/{cut}", new { partId = part, storeId = w.Store, quantity = 1 }));
        await Ok(await w.C.PostAsJsonAsync($"/api/work-orders/{closedJob}/status", new { status = "Cancelled", cancelReasonId = await AnyCancelReasonAsync(w.C) }));
        var ledger = await LedgerCountAsync(w.Store);

        var list = await DayAsync(w);
        var back = list.GetProperty("putBack").EnumerateArray().ToDictionary(r => r.GetProperty("lineId").GetGuid());
        Assert.Equal(2, back.Count);
        Assert.Equal(("cut", 3m, "P-1", "A-1", "STAGE-1"), (back[cut].GetProperty("reason").GetString(), back[cut].GetProperty("quantity").GetDecimal(),
            back[cut].GetProperty("partNumber").GetString(), back[cut].GetProperty("bin").GetString(), back[cut].GetProperty("stagingBin").GetString()));
        Assert.Equal(("closed", 3m), (back[closed].GetProperty("reason").GetString(), back[closed].GetProperty("quantity").GetDecimal()));
        Assert.Equal((await Ok(await w.C.GetAsync($"/api/work-orders/{closedJob}"))).GetProperty("number").GetString(), back[closed].GetProperty("workOrderNumber").GetString());
        Assert.DoesNotContain(closed, list.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("lineId").GetGuid()));

        foreach (var id in new[] { cut, closed })
            Assert.Equal(HttpStatusCode.NoContent, (await w.C.PostAsJsonAsync("/api/inventory/pick-list/put-back", new { lineId = id })).StatusCode);
        Assert.Equal(1m, (await LineAsync(cut)).StagedQuantity);       // still planned: what it needs stays staged
        var gone = await LineAsync(closed);
        Assert.Equal(0m, gone.StagedQuantity);
        Assert.Null(gone.StagedAt);
        Assert.Empty((await DayAsync(w)).GetProperty("putBack").EnumerateArray());
        Assert.Equal((10m, ledger), (await OnHandAsync(w.C, part, w.Store), await LedgerCountAsync(w.Store)));
    }

    [SkippableFact]
    public async Task Pick_list_shows_only_visible_jobs_but_counts_all_reservations()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var far = Id(await Ok(await w.C.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Far site", isActive = true })));
        var part = await PartAsync(w.C, w.Store, "P-1");
        await ReceiveAsync(w.C, part, w.Store, 5);
        var mine = await PlanAsync(w, await WoAsync(w, "Mine", plannedStart: Today, dueDate: Today.AddDays(5)), part, 4);
        // A job at the other site, due earlier, holds 3 of the same store's stock.
        var hidden = Id(await Ok(await w.C.PostAsJsonAsync("/api/work-orders", new { title = "Hidden", siteId = far, priority = "Low", type = "Corrective", plannedStart = Iso(Today), dueDate = Iso(Today.AddDays(1)) })));
        var hiddenLine = Id(await Ok(await w.C.PostAsJsonAsync($"/api/work-orders/{hidden}/planned-parts", new { partId = part, storeId = w.Store, quantity = 3 })));
        await Ok(await StageAsync(w, hiddenLine));

        var keeper = await UserAsync(fx, w.C, "Technician", siteIds: [w.O.Site]);
        var list = await DayAsync(w, by: keeper.Client);

        Assert.Equal([mine], list.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("lineId").GetGuid()).ToArray());
        // 5 on hand, 3 staged for the job the keeper cannot see: only 2 are left for this one.
        var row = RowOf(list, mine);
        Assert.Equal((2m, 2m), (row.GetProperty("available").GetDecimal(), row.GetProperty("short").GetDecimal()));
        Assert.DoesNotContain("Hidden", list.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await keeper.Client.PostAsJsonAsync("/api/inventory/pick-list/stage", new { lineId = hiddenLine })).StatusCode);
    }

    [SkippableFact]
    public async Task Kit_goes_from_assembly_to_issue_through_the_pick_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var a = await PartAsync(w.C, w.Store, "A-1");
        var b = await PartAsync(w.C, w.Store, "B-1");
        var kit = await PartAsync(w.C, w.Store, "K-1");
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/receive", new { partId = a, storeId = w.Store, quantity = 10, unitCost = 10 }));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/receive", new { partId = b, storeId = w.Store, quantity = 10, unitCost = 4 }));
        await Ok(await w.C.PutAsJsonAsync($"/api/inventory/parts/{kit}/kit", new { isKit = true, components = new[] { new { partId = a, quantityPerKit = 2m }, new { partId = b, quantityPerKit = 1m } } }));
        var tech = await UserAsync(fx, w.C, "Technician");
        var token = $"tok-{Guid.NewGuid():N}";
        await Ok(await tech.Client.PostAsJsonAsync("/api/tech/push-token", new { token }));
        var emp = Id(await Ok(await w.C.PostAsJsonAsync("/api/employees", new { code = $"T{Guid.NewGuid():N}"[..8], fullName = "Tech", userId = tech.Id, isContractor = false })));

        // Stock value now: A 100 + B 40.
        async Task<(decimal A, decimal B, decimal Kit, decimal Value)> StockAsync()
        {
            async Task<(decimal OnHand, decimal Cost)> Of(Guid id)
            {
                var part = await Ok(await w.C.GetAsync($"/api/parts/{id}"));
                return (part.GetProperty("onHand").GetDecimal(), part.GetProperty("averageCost").GetDecimal());
            }
            var (oa, ca) = await Of(a); var (ob, cb) = await Of(b); var (ok, ck) = await Of(kit);
            return (oa, ob, ok, oa * ca + ob * cb + ok * ck);
        }
        Assert.Equal((10m, 10m, 0m, 140m), await StockAsync());

        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/parts/{kit}/assemble", new { storeId = w.Store, kits = 3, confirm = false }));
        Assert.Equal((4m, 7m, 3m, 140m), await StockAsync());          // 3 kits at 24: value moved, not made

        var wo = await WoAsync(w, "Pump job", plannedStart: Today, assignee: emp);
        var line = await PlanAsync(w, wo, kit, 2);
        var staged = await Ok(await StageAsync(w, line));
        Assert.Equal((2m, true), (staged.GetProperty("staged").GetDecimal(), staged.GetProperty("isKit").GetBoolean()));
        Assert.Equal((4m, 7m, 3m, 140m), await StockAsync());          // staging moved nothing

        await Ok(await w.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { wo } }));
        Assert.NotNull((await JobAsync(wo)).PartsReadyAt);
        await fx.Factory!.Services.GetRequiredService<FourC.Cmms.Api.Features.PushSenderService>().RunOnceAsync(CancellationToken.None);
        var push = Assert.Single(fx.Pushes.To(token), p => p.Title.StartsWith("Parts ready"));
        Assert.Equal($"Parts ready: {(await Ok(await w.C.GetAsync($"/api/work-orders/{wo}"))).GetProperty("number").GetString()}", push.Title);
        Assert.Contains("are ready at Store MAIN, bin STAGE-1", push.Body);
        Assert.Equal($"/tech/jobs/{wo}", push.Link);

        await Ok(await w.C.PostAsJsonAsync("/api/inventory/issue", new { partId = kit, storeId = w.Store, quantity = 2, workOrderId = wo }));  // one line
        var issued = (await Ok(await w.C.GetAsync($"/api/inventory/transactions?workOrderId={wo}"))).GetProperty("items").EnumerateArray().ToList();
        var issue = Assert.Single(issued);
        Assert.Equal((2m, 24m), (Math.Abs(issue.GetProperty("quantity").GetDecimal()), issue.GetProperty("unitCost").GetDecimal()));
        var (oa2, ob2, ok2, value) = await StockAsync();
        Assert.Equal((4m, 7m, 1m), (oa2, ob2, ok2));
        Assert.Equal(140m - 48m, value);                                 // 48 now sits on the job
        Assert.Equal(0m, (await LineAsync(line)).StagedQuantity);
        Assert.Null((await JobAsync(wo)).PartsReadyAt);

        await Ok(await w.C.PostAsJsonAsync($"/api/inventory/parts/{kit}/break", new { storeId = w.Store, kits = 1 }));  // the spare kit
        var (oa3, ob3, ok3, value3) = await StockAsync();
        Assert.Equal((6m, 8m, 0m), (oa3, ob3, ok3));
        Assert.Equal(140m - 48m, value3);                                // the spare's 24 is back in its parts
    }

    [SkippableFact]
    public async Task A_staged_line_cannot_change_store_or_be_deleted_and_neither_can_its_job()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var other = await StoreAsync(w.C, w.O.Site, "OTHER");
        var part = await PartAsync(w.C, w.Store, "P-1");
        await ReceiveAsync(w.C, part, w.Store, 10);
        var wo = await WoAsync(w, "Job", plannedStart: Today);
        var line = await PlanAsync(w, wo, part, 4);
        await Ok(await StageAsync(w, line));

        await Bad(await w.C.PutAsJsonAsync($"/api/work-orders/{wo}/planned-parts/{line}", new { partId = part, storeId = other, quantity = 4 }));
        Assert.Equal(w.Store, (await LineAsync(line)).StoreId);
        await Bad(await w.C.DeleteAsync($"/api/work-orders/{wo}/planned-parts/{line}"));
        await Bad(await w.C.DeleteAsync($"/api/work-orders/{wo}"));
        Assert.Equal(4m, (await LineAsync(line)).StagedQuantity);

        // The same store (a quantity change) is fine; once put back, each is allowed.
        await Ok(await w.C.PutAsJsonAsync($"/api/work-orders/{wo}/planned-parts/{line}", new { partId = part, storeId = w.Store, quantity = 5 }));
        Assert.Equal(HttpStatusCode.NoContent, (await w.C.PostAsJsonAsync("/api/inventory/pick-list/unstage", new { lineId = line })).StatusCode);
        await Ok(await w.C.PutAsJsonAsync($"/api/work-orders/{wo}/planned-parts/{line}", new { partId = part, storeId = other, quantity = 5 }));
        Assert.Equal(HttpStatusCode.NoContent, (await w.C.DeleteAsync($"/api/work-orders/{wo}/planned-parts/{line}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.C.DeleteAsync($"/api/work-orders/{wo}")).StatusCode);
    }

    [SkippableFact]
    public async Task Unstage_and_put_back_clear_parts_ready_when_nothing_is_staged_any_more()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w.C, w.Store, "P-1");
        var q = await PartAsync(w.C, w.Store, "Q-1");
        await ReceiveAsync(w.C, p, w.Store, 10);
        await ReceiveAsync(w.C, q, w.Store, 10);
        var wo = await WoAsync(w, "Job", plannedStart: Today);
        var lp = await PlanAsync(w, wo, p, 2);
        var lq = await PlanAsync(w, wo, q, 3);
        await Ok(await StageAsync(w, lp));
        await Ok(await StageAsync(w, lq));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { wo } }));

        await w.C.PostAsJsonAsync("/api/inventory/pick-list/unstage", new { lineId = lp });
        Assert.NotNull((await JobAsync(wo)).PartsReadyAt);          // the other line is still staged
        // Cutting the plan below what is staged, then putting back, leaves the line staged at what it needs.
        await Ok(await w.C.PutAsJsonAsync($"/api/work-orders/{wo}/planned-parts/{lq}", new { partId = q, storeId = w.Store, quantity = 1 }));
        await w.C.PostAsJsonAsync("/api/inventory/pick-list/put-back", new { lineId = lq });
        Assert.NotNull((await JobAsync(wo)).PartsReadyAt);
        await w.C.PostAsJsonAsync("/api/inventory/pick-list/unstage", new { lineId = lq });
        Assert.Null((await JobAsync(wo)).PartsReadyAt);

        // Put back on a closed job clears it too.
        var closed = await WoAsync(w, "Closed", plannedStart: Today);
        var lc = await PlanAsync(w, closed, p, 2);
        await Ok(await StageAsync(w, lc));
        await Ok(await w.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { closed } }));
        await Ok(await w.C.PostAsJsonAsync($"/api/work-orders/{closed}/status", new { status = "Cancelled", cancelReasonId = await AnyCancelReasonAsync(w.C) }));
        await w.C.PostAsJsonAsync("/api/inventory/pick-list/put-back", new { lineId = lc });
        Assert.Null((await JobAsync(closed)).PartsReadyAt);
    }

    [SkippableFact]
    public async Task Mark_ready_with_nothing_staged_is_refused_but_a_list_only_takes_staged_jobs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w.C, w.Store, "P-1");
        await ReceiveAsync(w.C, p, w.Store, 10);
        var bare = await WoAsync(w, "Bare", plannedStart: Today);
        await PlanAsync(w, bare, p, 2);
        var staged = await WoAsync(w, "Staged", plannedStart: Today);
        await Ok(await StageAsync(w, await PlanAsync(w, staged, p, 3)));

        var refused = await w.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { bare } });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Nothing is staged for this job yet.", await refused.Content.ReadAsStringAsync());
        Assert.Null((await JobAsync(bare)).PartsReadyAt);

        // Several at once, as "Mark all staged jobs ready" does: the one with nothing staged is left out, not an error.
        var done = await Ok(await w.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { bare, staged } }));
        Assert.Equal(staged, Assert.Single(done.EnumerateArray()).GetProperty("workOrderId").GetGuid());
        Assert.Null((await JobAsync(bare)).PartsReadyAt);
        Assert.NotNull((await JobAsync(staged)).PartsReadyAt);
    }

    [SkippableFact]
    public async Task Pick_list_needs_inventory_transact()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var viewer = await UserAsync(fx, w.C, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync($"/api/inventory/pick-list?storeId={w.Store}&day={Iso(Today)}")).StatusCode);
        foreach (var path in new[] { "stage", "unstage", "put-back" })
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsJsonAsync($"/api/inventory/pick-list/{path}", new { lineId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = Array.Empty<Guid>() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.C.GetAsync($"/api/inventory/pick-list?storeId={w.Store}&day={Iso(Today)}")).StatusCode);
    }
}
