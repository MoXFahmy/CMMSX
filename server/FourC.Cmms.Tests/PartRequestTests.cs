using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: a technician asks for parts from the phone and sees where the request stands.</summary>
public class PartRequestTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private sealed record S(Loop.Org O, Guid Store, Guid Part, Guid Me, Guid Wo)
    {
        public HttpClient C => O.Admin;
    }

    /// <summary>An organization whose admin is a technician with one undated job; a store (the site's default) with <paramref name="stock"/> of one part.</summary>
    private async Task<S> SetupAsync(decimal stock = 20, DateOnly? plannedStart = null, bool defaultStore = true)
    {
        var o = await OrgAsync(fx, emailOn: false);
        var store = await StoreAsync(o.Admin, o.Site, "MAIN");
        if (defaultStore) await SiteSettingsTests.SetSiteAsync(o.Admin, o.Site, new { defaultStoreId = store });
        var part = await PartAsync(o.Admin, store);
        if (stock > 0) await ReceiveAsync(o.Admin, part, store, stock);
        var me = await EmployeeAsync(o.Admin, "ME", userId: o.AdminId);
        return new S(o, store, part, me.Id, await JobAsync(o, me.Id, plannedStart: plannedStart));
    }

    private static async Task<Guid> JobAsync(Loop.Org o, Guid assignee, string title = "Swap bearing", DateOnly? plannedStart = null) =>
        Id(await Ok(await o.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title, siteId = o.Site, locationId = o.Location, priority = "Low", type = "Corrective", assigneeIds = new[] { assignee },
            plannedStart = plannedStart is { } p ? Iso(p) : null,
        })));

    private static async Task<Guid> PlanAsync(S s, decimal qty, Guid? wo = null) =>
        Id(await Ok(await s.C.PostAsJsonAsync($"/api/work-orders/{wo ?? s.Wo}/planned-parts", new { partId = s.Part, storeId = s.Store, quantity = qty })));

    private static Task<JsonElement> AskAsync(HttpClient c, S s, decimal qty, string? neededBy = null, Guid? clientId = null, Guid? store = null, DateTimeOffset? at = null) =>
        ActAsync(c, "part.request", new { partId = s.Part, storeId = store, quantity = qty, neededBy }, s.Wo, clientId, at);

    private async Task<List<PartRequest>> RequestsAsync(Guid wo) =>
        await DbAsync(fx, db => db.PartRequests.IgnoreQueryFilters().AsNoTracking().Where(r => r.WorkOrderId == wo).OrderBy(r => r.RequestedAt).ToListAsync());

    private async Task<List<WorkOrderPart>> LinesAsync(Guid wo) =>
        await DbAsync(fx, db => db.WorkOrderParts.IgnoreQueryFilters().AsNoTracking().Where(l => l.WorkOrderId == wo).ToListAsync());

    private static Task<JsonElement> IssueAsync(S s, decimal qty) =>
        ActAsync(s.C, "stock.issue", new { partId = s.Part, storeId = s.Store, quantity = qty, workOrderId = s.Wo }, s.Wo);

    /// <summary>A person with these permissions, linked to an employee.</summary>
    private async Task<HttpClient> PersonAsync(Loop.Org org, params string[] permissions)
    {
        var role = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = $"R{Guid.NewGuid():N}"[..10], description = "Test", permissions })));
        var email = Addr("phone");
        var user = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Phone", email, isActive = true, roleIds = new[] { role }, password = Loop.Password })));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Loop.Password, rememberMe = false }));
        await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = $"E{Guid.NewGuid():N}"[..8], fullName = "Phone", userId = user, isContractor = false }));
        return c;
    }

    private static async Task<JsonElement> JobInFeedAsync(HttpClient c, Guid wo) =>
        (await Ok(await c.GetAsync("/api/tech/bundle"))).GetProperty("jobs").EnumerateArray().Single(j => Id(j) == wo);

    [SkippableFact]
    public async Task Request_adds_its_quantity_to_the_plan()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        var client = Guid.NewGuid();

        var answer = await AskAsync(s.C, s, 2, clientId: client);

        Assert.Equal("done", Status(answer));
        Assert.Equal(6m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        var r = Assert.Single(await RequestsAsync(s.Wo));
        Assert.Equal((2m, 6m, PartRequestStatus.Open, s.Store, s.O.AdminId), (r.Quantity, r.PlannedAfter, r.Status, r.StoreId, r.RequestedById));
        Assert.Equal(client.ToString(), r.ClientId);
        Assert.False(string.IsNullOrWhiteSpace(r.RequestedByName));
    }

    [SkippableFact]
    public async Task Request_creates_the_line_and_defaults_needed_by_to_the_jobs_planned_start()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var start = Today.AddDays(4);
        var s = await SetupAsync(plannedStart: start);

        Assert.Equal("done", Status(await AskAsync(s.C, s, 3)));

        var line = Assert.Single(await LinesAsync(s.Wo));
        Assert.Equal((3m, s.Store), (line.Quantity, line.StoreId));
        Assert.Equal((3m, start), ((await RequestsAsync(s.Wo)).Single().PlannedAfter, (await RequestsAsync(s.Wo)).Single().NeededBy));
    }

    [SkippableFact]
    public async Task Request_with_no_store_anywhere_or_a_bad_quantity_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(defaultStore: false);

        var nowhere = await AskAsync(s.C, s, 1);
        // The job's site has no default store here, so the request names the store itself.
        var named = await AskAsync(s.C, s, 1, store: s.Store);
        var zero = await AskAsync(s.C, s, 0, store: s.Store);

        Assert.Equal(("rejected", "Choose the store."), (Status(nowhere), Message(nowhere)));
        Assert.Equal("done", Status(named));
        Assert.Equal(("rejected", "Quantity must be positive."), (Status(zero), Message(zero)));
        Assert.Single(await RequestsAsync(s.Wo));
    }

    [SkippableFact]
    public async Task Request_uses_the_lines_store_when_the_part_is_already_planned()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var other = await StoreAsync(s.C, s.O.Site, "OTHER");
        await PlanAsync(s, 4);

        Assert.Equal("done", Status(await AskAsync(s.C, s, 2, store: other)));

        var line = Assert.Single(await LinesAsync(s.Wo));
        Assert.Equal((6m, s.Store), (line.Quantity, line.StoreId));
        Assert.Equal(s.Store, Assert.Single(await RequestsAsync(s.Wo)).StoreId);
    }

    [SkippableFact]
    public async Task Used_on_a_part_planned_in_another_store_raises_that_line()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(stock: 0);
        var other = await StoreAsync(s.C, s.O.Site, "OTHER");
        await ReceiveAsync(s.C, s.Part, other, 3);
        await PlanAsync(s, 2); // planned in MAIN

        // 5 are used from OTHER, which has 3: 3 are issued and the plan goes up to cover all 5 (a job has one line per part).
        var answer = await ActAsync(s.C, "part.use", new { partId = s.Part, storeId = other, quantity = 5 }, s.Wo);

        Assert.Equal("done", Status(answer));
        var line = Assert.Single(await LinesAsync(s.Wo));
        Assert.Equal((5m, s.Store), (line.Quantity, line.StoreId));
        Assert.Equal(0m, await OnHandAsync(s.C, s.Part, other));
    }

    [SkippableFact]
    public async Task Ask_records_a_request_for_what_the_plan_went_up_by()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var field = await PersonAsync(s.O, "workorders.view", "workorders.execute");
        await PlanAsync(s, 2);

        // Can't take stock, so the use is an ask: the plan goes from 2 to 3, and that 1 is the request.
        var asked = await ActAsync(field, "part.use", new { partId = s.Part, storeId = s.Store, quantity = 3 }, s.Wo);
        // Asking again for what the plan already covers raises nothing and records nothing.
        var again = await ActAsync(field, "part.use", new { partId = s.Part, storeId = s.Store, quantity = 3 }, s.Wo);

        Assert.Equal(("done", "Added to the job's parts; the store keeper issues them."), (Status(asked), Message(asked)));
        Assert.Equal("done", Status(again));
        Assert.Equal(3m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        var r = Assert.Single(await RequestsAsync(s.Wo));
        Assert.Equal((1m, 3m, PartRequestStatus.Open), (r.Quantity, r.PlannedAfter, r.Status));
    }

    [SkippableFact]
    public async Task Cancel_lowers_only_the_requests_quantity_never_below_issued()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        await AskAsync(s.C, s, 2);
        Assert.Equal(6m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        var first = (await RequestsAsync(s.Wo)).Single();

        var cancelled = await ActAsync(s.C, "part.request.cancel", new { requestId = first.Id }, s.Wo);

        Assert.Equal("done", Status(cancelled));
        Assert.Equal(4m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        var r = Assert.Single(await RequestsAsync(s.Wo));
        Assert.Equal(PartRequestStatus.Cancelled, r.Status);
        Assert.NotNull(r.ClosedAt);

        // The plan was cut by hand meanwhile: cancelling never goes below what was issued.
        await AskAsync(s.C, s, 2); // 4 + 2 = 6
        Assert.Equal("done", Status(await IssueAsync(s, 3)));
        await DbAsync(fx, db => db.WorkOrderParts.IgnoreQueryFilters().Where(l => l.WorkOrderId == s.Wo).ExecuteUpdateAsync(x => x.SetProperty(l => l.Quantity, 4m)));
        var second = (await RequestsAsync(s.Wo)).Single(x => x.Status == PartRequestStatus.Open);
        Assert.Equal("done", Status(await ActAsync(s.C, "part.request.cancel", new { requestId = second.Id }, s.Wo)));
        Assert.Equal(3m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
    }

    [SkippableFact]
    public async Task Request_after_parts_were_used_without_a_plan_asks_for_the_full_quantity()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Assert.Equal("done", Status(await ActAsync(s.C, "part.use", new { partId = s.Part, storeId = s.Store, quantity = 2 }, s.Wo))); // issued, no line

        await AskAsync(s.C, s, 3);

        Assert.Equal(5m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        var r = Assert.Single(await RequestsAsync(s.Wo));
        Assert.Equal((3m, 5m), (r.Quantity, r.PlannedAfter));
        var list = await Ok(await s.C.GetAsync($"/api/inventory/pick-list?storeId={s.Store}&day={Iso(Today)}"));
        Assert.Equal(3m, Assert.Single(list.GetProperty("rows").EnumerateArray()).GetProperty("stillToIssue").GetDecimal());
    }

    [SkippableFact]
    public async Task Request_after_parts_were_used_without_a_plan_can_be_cancelled()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await ActAsync(s.C, "part.use", new { partId = s.Part, storeId = s.Store, quantity = 2 }, s.Wo);
        await AskAsync(s.C, s, 3);
        var request = (await RequestsAsync(s.Wo)).Single();

        Assert.Equal("done", Status(await ActAsync(s.C, "part.request.cancel", new { requestId = request.Id }, s.Wo)));

        Assert.Equal(2m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        Assert.Equal(PartRequestStatus.Cancelled, (await RequestsAsync(s.Wo)).Single().Status);
    }

    [SkippableFact]
    public async Task A_request_over_a_line_already_issued_beyond_its_plan_asks_for_the_full_quantity()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 2);
        await IssueAsync(s, 5); // beyond the plan: the line goes up to 5

        await AskAsync(s.C, s, 3);

        Assert.Equal(8m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        Assert.Equal(8m, Assert.Single(await RequestsAsync(s.Wo)).PlannedAfter);
    }

    [SkippableFact]
    public async Task Ask_excludes_parts_already_issued()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var field = await PersonAsync(s.O, "workorders.view", "workorders.execute");
        await IssueAsync(s, 2); // issued with no line

        // The person can't take stock: asking for 3 more plans 5 in all, and the request is for the 3 that are still needed.
        await ActAsync(field, "part.use", new { partId = s.Part, storeId = s.Store, quantity = 3 }, s.Wo);

        Assert.Equal(5m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        var r = Assert.Single(await RequestsAsync(s.Wo));
        Assert.Equal((3m, 5m), (r.Quantity, r.PlannedAfter));
    }

    [SkippableFact]
    public async Task Cancelling_an_earlier_request_lets_a_later_one_settle()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        await AskAsync(s.C, s, 2, at: DateTimeOffset.UtcNow.AddMinutes(-30)); // 6
        await AskAsync(s.C, s, 3, at: DateTimeOffset.UtcNow.AddMinutes(-20)); // 9
        var (first, second) = ((await RequestsAsync(s.Wo))[0], (await RequestsAsync(s.Wo))[1]);

        Assert.Equal("done", Status(await ActAsync(s.C, "part.request.cancel", new { requestId = first.Id }, s.Wo)));

        Assert.Equal(7m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        Assert.Equal(7m, (await RequestsAsync(s.Wo)).Single(r => r.Id == second.Id).PlannedAfter);
        // Before any issue it can still be cancelled; here instead the store issues the 7 the job now needs.
        Assert.Equal("done", Status(await IssueAsync(s, 7)));
        Assert.Equal(PartRequestStatus.Done, (await RequestsAsync(s.Wo)).Single(r => r.Id == second.Id).Status);
    }

    [SkippableFact]
    public async Task A_later_request_can_be_cancelled_after_an_earlier_one_was()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        await AskAsync(s.C, s, 2, at: DateTimeOffset.UtcNow.AddMinutes(-30));
        await AskAsync(s.C, s, 3, at: DateTimeOffset.UtcNow.AddMinutes(-20));
        var all = await RequestsAsync(s.Wo);
        await ActAsync(s.C, "part.request.cancel", new { requestId = all[0].Id }, s.Wo);

        Assert.Equal("done", Status(await ActAsync(s.C, "part.request.cancel", new { requestId = all[1].Id }, s.Wo)));

        Assert.Equal(4m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
    }

    [SkippableFact]
    public async Task Cancel_refused_once_parts_were_issued_against_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        await AskAsync(s.C, s, 2);
        var request = (await RequestsAsync(s.Wo)).Single();
        Assert.Equal("done", Status(await IssueAsync(s, 5))); // 1 more than the 4 planned before the request: part of it went to this request

        var answer = await ActAsync(s.C, "part.request.cancel", new { requestId = request.Id }, s.Wo);

        Assert.Equal(("rejected", "Parts were already issued against this request."), (Status(answer), Message(answer)));
        Assert.Equal(6m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        Assert.Equal(PartRequestStatus.Open, (await RequestsAsync(s.Wo)).Single().Status);
    }

    [SkippableFact]
    public async Task Only_the_requester_can_cancel_and_only_while_open()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var other = await PersonAsync(s.O, "workorders.view", "workorders.execute");
        await AskAsync(s.C, s, 2);
        var request = (await RequestsAsync(s.Wo)).Single();

        var notYours = await ActAsync(other, "part.request.cancel", new { requestId = request.Id }, s.Wo);
        Assert.Equal(("rejected", "Only the person who asked can cancel this request."), (Status(notYours), Message(notYours)));
        Assert.Equal(PartRequestStatus.Open, (await RequestsAsync(s.Wo)).Single().Status);

        Assert.Equal("done", Status(await ActAsync(s.C, "part.request.cancel", new { requestId = request.Id }, s.Wo)));
        var closed = await ActAsync(s.C, "part.request.cancel", new { requestId = request.Id }, s.Wo);
        Assert.Equal(("rejected", "This request is no longer open."), (Status(closed), Message(closed)));
        var gone = await ActAsync(s.C, "part.request.cancel", new { requestId = Guid.NewGuid() }, s.Wo);
        Assert.Equal(("rejected", "This request no longer exists."), (Status(gone), Message(gone)));
    }

    [SkippableFact]
    public async Task Request_queued_twice_counts_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        var client = Guid.NewGuid();

        await AskAsync(s.C, s, 2, clientId: client);
        await AskAsync(s.C, s, 2, clientId: client);

        Assert.Equal(6m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        Assert.Single(await RequestsAsync(s.Wo));
    }

    [SkippableFact]
    public async Task Request_replayed_after_dropped_connection_adds_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        var client = Guid.NewGuid().ToString();
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(s.O.Tenant, s.O.AdminId, "Admin"));
        var ctx = new FixedTenantContext(s.O.Tenant, s.O.AdminId, "Admin");

        // The change is applied and saved, the answer never reaches the phone, and the same change (the same client id) comes again.
        var w = await db.WorkOrders.SingleAsync(x => x.Id == s.Wo);
        await PartRequests.RequestAsync(db, ctx, w, s.Part, s.Store, 2, null, client, default);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        w = await db.WorkOrders.SingleAsync(x => x.Id == s.Wo);
        await PartRequests.RequestAsync(db, ctx, w, s.Part, s.Store, 2, null, client, default);
        await db.SaveChangesAsync();

        Assert.Equal(6m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        Assert.Single(await RequestsAsync(s.Wo));
    }

    [SkippableFact]
    public async Task Offline_replay_applies_requests_in_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);

        await AskAsync(s.C, s, 2, at: DateTimeOffset.UtcNow.AddMinutes(-30));
        await AskAsync(s.C, s, 3, at: DateTimeOffset.UtcNow.AddMinutes(-20));

        Assert.Equal(9m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        var requests = await RequestsAsync(s.Wo);
        Assert.Equal([(2m, 6m), (3m, 9m)], requests.Select(r => (r.Quantity, r.PlannedAfter)).ToArray());
    }

    [SkippableFact]
    public async Task Request_is_done_when_issued_covers_the_plan_after_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        await AskAsync(s.C, s, 2, at: DateTimeOffset.UtcNow.AddMinutes(-30)); // plan after: 6
        await AskAsync(s.C, s, 3, at: DateTimeOffset.UtcNow.AddMinutes(-20)); // plan after: 9

        await IssueAsync(s, 5);
        Assert.Equal([PartRequestStatus.Open, PartRequestStatus.Open], (await RequestsAsync(s.Wo)).Select(r => r.Status).ToArray());
        await IssueAsync(s, 1);
        var afterSix = await RequestsAsync(s.Wo);
        Assert.Equal([PartRequestStatus.Done, PartRequestStatus.Open], afterSix.Select(r => r.Status).ToArray());
        Assert.NotNull(afterSix[0].ClosedAt);
        await IssueAsync(s, 3);

        Assert.Equal([PartRequestStatus.Done, PartRequestStatus.Done], (await RequestsAsync(s.Wo)).Select(r => r.Status).ToArray());
    }

    [SkippableFact]
    public async Task Requested_line_shows_on_its_needed_by_day_with_the_requesters_name()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var needed = Today.AddDays(2);
        await AskAsync(s.C, s, 3, Iso(needed));
        var request = (await RequestsAsync(s.Wo)).Single();

        var before = await Ok(await s.C.GetAsync($"/api/inventory/pick-list?storeId={s.Store}&day={Iso(Today)}"));
        var onDay = await Ok(await s.C.GetAsync($"/api/inventory/pick-list?storeId={s.Store}&day={Iso(needed)}"));

        Assert.Empty(before.GetProperty("rows").EnumerateArray());
        var row = Assert.Single(onDay.GetProperty("rows").EnumerateArray());
        Assert.Equal((3m, false), (row.GetProperty("stillToIssue").GetDecimal(), row.GetProperty("late").GetBoolean()));
        Assert.Equal(Iso(needed), row.GetProperty("neededOn").GetString());
        var mark = Assert.Single(row.GetProperty("requests").EnumerateArray());
        Assert.Equal((request.Id, request.RequestedByName, 3m, Iso(needed)),
            (mark.GetProperty("requestId").GetGuid(), mark.GetProperty("requestedBy").GetString(), mark.GetProperty("quantity").GetDecimal(), mark.GetProperty("neededBy").GetString()));
    }

    [SkippableFact]
    public async Task Needed_by_defaults_to_the_organizations_day()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        // A zone whose date is not the UTC date right now (at any moment one of these two is a day away).
        var zone = new[] { "Pacific/Kiritimati", "Pacific/Pago_Pago" }.First(z => OrganizationTime.Today(DateTimeOffset.UtcNow, z) != DateOnly.FromDateTime(DateTime.UtcNow));
        await TestSettings.SetSettingsAsync(s.C, x => x["timeZone"] = zone);
        var day = OrganizationTime.Today(DateTimeOffset.UtcNow, zone);

        await AskAsync(s.C, s, 1);

        Assert.NotEqual(DateOnly.FromDateTime(DateTime.UtcNow), day);
        Assert.Equal(day, Assert.Single(await RequestsAsync(s.Wo)).NeededBy);
    }

    [SkippableFact]
    public async Task Jobs_feed_carries_staged_ready_and_request_marks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(stock: 10);
        var other = await PersonAsync(s.O, "workorders.view", "workorders.execute");
        var line = await PlanAsync(s, 4);
        await AskAsync(s.C, s, 2, at: DateTimeOffset.UtcNow.AddMinutes(-30)); // plan after: 6, mine
        await ActAsync(other, "part.request", new { partId = s.Part, quantity = 3 }, s.Wo); // plan after: 9, not mine

        static JsonElement[] Marks(JsonElement job) => job.GetProperty("plannedLines").EnumerateArray().Single().GetProperty("requests").EnumerateArray().ToArray();
        var asked = await JobInFeedAsync(s.C, s.Wo);
        Assert.Equal(JsonValueKind.Null, asked.GetProperty("partsReady").ValueKind);
        Assert.Equal(0m, asked.GetProperty("plannedLines").EnumerateArray().Single().GetProperty("staged").GetDecimal());
        Assert.Equal([(2m, "requested", true), (3m, "requested", false)], Marks(asked).Select(m => (m.GetProperty("quantity").GetDecimal(), m.GetProperty("state").GetString()!, m.GetProperty("mine").GetBoolean())).ToArray());
        Assert.Equal(["Open", "Open"], Marks(asked).Select(m => m.GetProperty("status").GetString()!).ToArray());

        // The store keeper stages the line and says the parts are ready.
        await Ok(await s.C.PostAsJsonAsync("/api/inventory/pick-list/stage", new { lineId = line }));
        await Ok(await s.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = s.Store, workOrderIds = new[] { s.Wo } }));
        var ready = await JobInFeedAsync(s.C, s.Wo);
        Assert.NotEqual(JsonValueKind.Null, ready.GetProperty("partsReady").ValueKind);
        Assert.Equal(9m, ready.GetProperty("plannedLines").EnumerateArray().Single().GetProperty("staged").GetDecimal());
        Assert.Equal(["ready", "ready"], Marks(ready).Select(m => m.GetProperty("state").GetString()!).ToArray());

        // Issuing 6 settles the first request; the second is still waiting for its parts.
        await IssueAsync(s, 6);
        var used = await JobInFeedAsync(s.C, s.Wo);
        Assert.Equal([("used", "Done"), ("ready", "Open")], Marks(used).Select(m => (m.GetProperty("state").GetString()!, m.GetProperty("status").GetString()!)).ToArray());
        Assert.Equal(3m, used.GetProperty("plannedLines").EnumerateArray().Single().GetProperty("staged").GetDecimal());
    }

    [SkippableFact]
    public async Task A_request_made_after_mark_ready_shows_requested_until_the_job_is_marked_ready_again()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(stock: 10);
        var line = await PlanAsync(s, 4);
        await Ok(await s.C.PostAsJsonAsync("/api/inventory/pick-list/stage", new { lineId = line }));
        await Ok(await s.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = s.Store, workOrderIds = new[] { s.Wo } }));
        static string[] States(JsonElement job) => job.GetProperty("plannedLines").EnumerateArray().Single().GetProperty("requests").EnumerateArray().Select(m => m.GetProperty("state").GetString()!).ToArray();

        await AskAsync(s.C, s, 2); // after the keeper said "ready"
        var asked = await JobInFeedAsync(s.C, s.Wo);
        Assert.Equal(["requested"], States(asked));
        Assert.NotEqual(JsonValueKind.Null, asked.GetProperty("partsReady").ValueKind); // the job's own mark stays

        await Ok(await s.C.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = s.Store, workOrderIds = new[] { s.Wo } }));
        Assert.Equal(["ready"], States(await JobInFeedAsync(s.C, s.Wo)));
    }

    [SkippableFact]
    public async Task A_request_on_a_closed_job_cannot_be_cancelled()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await PlanAsync(s, 4);
        await AskAsync(s.C, s, 2);
        var request = (await RequestsAsync(s.Wo)).Single();
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == s.Wo).ExecuteUpdateAsync(x => x.SetProperty(w => w.Status, WorkOrderStatus.Closed)));

        var refused = await ActAsync(s.C, "part.request.cancel", new { requestId = request.Id }, s.Wo);

        Assert.Equal("rejected", Status(refused));
        Assert.Contains("closed", Message(refused));
        Assert.Equal(6m, Assert.Single(await LinesAsync(s.Wo)).Quantity);
        Assert.Equal(PartRequestStatus.Open, (await RequestsAsync(s.Wo)).Single().Status);
    }

    [SkippableFact]
    public async Task Stock_bundle_version_does_not_change_when_staging()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync(stock: 10);
        var line = await PlanAsync(s, 3);
        var first = await s.C.GetAsync("/api/tech/stock");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var version = first.Headers.ETag!;

        await Ok(await s.C.PostAsJsonAsync("/api/inventory/pick-list/stage", new { lineId = line }));

        using var again = new HttpRequestMessage(HttpMethod.Get, "/api/tech/stock");
        again.Headers.IfNoneMatch.Add(version);
        Assert.Equal(HttpStatusCode.NotModified, (await s.C.SendAsync(again)).StatusCode);
    }
}
