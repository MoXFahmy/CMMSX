using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Ck13;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>Shared builders for the 0.42.0 chainage-on-work tests.</summary>
public static class Chain7
{
    /// <summary>A linear asset (start and end chainage, no line) at the organization's location.</summary>
    public static async Task<Guid> LinearAssetAsync(Loop.Org org, string number = "WM-01", decimal start = 0, decimal end = 12.5m) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            assetNumber = number, name = "Water main", siteId = org.Site, locationId = org.Location, status = "Active", criticality = "High", warrantyType = "None",
            managesLinear = true, startChainageKm = start, endChainageKm = end,
        })));

    public static Task<Guid> PlainAssetAsync(Loop.Org org, string name = "Pump") => AssetAsync(org.Admin, org.Site, name, org.Location);

    /// <summary>The spot and chainage part of a body, with the flag a page that manages them sends.</summary>
    public static Dictionary<string, object?> Spot(double? lat, double? lng, decimal? from, decimal? to) => new()
    {
        ["managesSpot"] = true, ["latitude"] = lat, ["longitude"] = lng, ["chainageFromKm"] = from, ["chainageToKm"] = to,
    };

    /// <summary>A work order (or request) body as a 0.41.0 page sends it, plus <paramref name="extra"/>.</summary>
    public static Dictionary<string, object?> Body(Loop.Org org, Guid? asset, string title, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["title"] = title, ["siteId"] = org.Site, ["locationId"] = org.Location, ["assetId"] = asset, ["priority"] = "Medium", ["type"] = "Corrective",
        };
        foreach (var (k, v) in extra ?? []) body[k] = v;
        return body;
    }

    public static async Task<Guid> WorkAsync(Loop.Org org, Guid? asset, string title, Dictionary<string, object?>? extra = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", Body(org, asset, title, extra))));

    /// <summary>The messages of a 400 on one field.</summary>
    public static async Task<List<string>> FieldAsync(HttpResponseMessage r, string field)
    {
        var body = await Bad(r);
        var errors = JsonDocument.Parse(body).RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty(field, out var list), $"no '{field}' error in {body}");
        return list.EnumerateArray().Select(m => m.GetString()!).ToList();
    }

    public static (double? Lat, double? Lng, string? From, string? To) Four(double? lat, double? lng, decimal? from, decimal? to) =>
        (lat, lng, from is { } f ? Chainage.Km(f) : null, to is { } t ? Chainage.Km(t) : null);

    public static (double? Lat, double? Lng, string? From, string? To) Four(WorkOrder w) => Four(w.Latitude, w.Longitude, w.ChainageFromKm, w.ChainageToKm);
    public static (double? Lat, double? Lng, string? From, string? To) Four(WorkRequest r) => Four(r.Latitude, r.Longitude, r.ChainageFromKm, r.ChainageToKm);

    public static readonly (double? Lat, double? Lng, string? From, string? To) Cairo3134 = (30.0444, 31.2357, "3.100", "3.400");
    public static readonly (double? Lat, double? Lng, string? From, string? To) Nothing = (null, null, null, null);

    /// <summary>A signed-in user with a role made of exactly <paramref name="permissions"/>.</summary>
    public static async Task<Loop.User> RoleUserAsync(ApiFixture fx, HttpClient admin, string name, params string[] permissions)
    {
        var role = Id(await Ok(await admin.PostAsJsonAsync("/api/roles", new { name = $"{name} {Guid.NewGuid():N}"[..24], description = (string?)null, permissions })));
        var email = Addr(name.ToLowerInvariant());
        var user = Id(await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = name, email, isActive = true, roleIds = new[] { role }, password = Password })));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        return new Loop.User(c, user, email);
    }
}

/// <summary>
/// Maps 0.42.0, Task 7: the tapped spot and chainage on work orders and requests through every way they are made (the forms, the phone,
/// approval, auto-approval, checklist follow-ups), the rules (only with <c>managesSpot</c> and only on a change), old bodies unchanged, and
/// the defects strip's answer. Accepted whatever the maps switch says, so these run on the plain fixture.
/// </summary>
public class ChainageWorkTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private Task<WorkOrder> StoredWorkAsync(Guid id) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(w => w.Id == id));
    private Task<WorkRequest> StoredRequestAsync(Guid id) => DbAsync(fx, db => db.WorkRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id));

    private Task SetAsync(Guid workOrder, WorkOrderStatus status, DateTimeOffset? completedAt) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters()
        .Where(w => w.Id == workOrder).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, status).SetProperty(w => w.CompletedAt, completedAt)));

    private static Dictionary<string, object?> With(Dictionary<string, object?> a, Dictionary<string, object?> b)
    {
        var all = new Dictionary<string, object?>(a);
        foreach (var (k, v) in b) all[k] = v;
        return all;
    }

    [SkippableFact]
    public async Task Work_chainage_rules()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wm = await Chain7.LinearAssetAsync(org);
        var pump = await Chain7.PlainAssetAsync(org);

        // A point at 7.25 km is kept with 3 decimals; a fourth decimal is rounded, not refused (D6).
        var at = await Chain7.WorkAsync(org, wm, "Leak at 7.25", Chain7.Spot(null, null, 7.25m, null));
        Assert.Equal(Chain7.Four(null, null, 7.25m, null), Chain7.Four(await StoredWorkAsync(at)));
        Assert.Equal("7.250", Chainage.Km((await StoredWorkAsync(at)).ChainageFromKm!.Value));
        var rounded = await Chain7.WorkAsync(org, wm, "Leak at 7.2504", Chain7.Spot(null, null, 7.2504m, 7.2516m));
        Assert.Equal(Chain7.Four(null, null, 7.25m, 7.252m), Chain7.Four(await StoredWorkAsync(rounded)));

        async Task<List<string>> Refused(Guid asset, Dictionary<string, object?> spot, string field) =>
            await Chain7.FieldAsync(await org.Admin.PostAsJsonAsync("/api/work-orders", Chain7.Body(org, asset, "Refused", spot)), field);
        Assert.Contains("Chainage must be between 0.000 and 12.500 km.", await Refused(wm, Chain7.Spot(null, null, 13m, null), "chainageFromKm"));
        Assert.Contains("Chainage must be between 0.000 and 12.500 km.", await Refused(wm, Chain7.Spot(null, null, 3m, 13m), "chainageToKm"));
        Assert.Contains("The end must be after the start.", await Refused(wm, Chain7.Spot(null, null, 3.4m, 3.1m), "chainageToKm"));
        Assert.Contains("Enter From when you enter To.", await Refused(wm, Chain7.Spot(null, null, null, 3.1m), "chainageFromKm"));
        Assert.Contains("Chainage is only for linear assets.", await Refused(pump, Chain7.Spot(null, null, 1m, null), "chainageFromKm"));
        Assert.Contains(Geo.ZeroZero, await Refused(wm, Chain7.Spot(0, 0, null, null), "latitude"));
        Assert.Contains(Geo.BothOrNeither, await Refused(wm, Chain7.Spot(30.0444, null, null, null), "latitude"));
        Assert.Contains(Geo.LatitudeRange, await Refused(wm, Chain7.Spot(91, 31, null, null), "latitude"));

        // An edit: checked when the chainage or the asset changes (moving 7.25 km onto a pump is refused), not when nothing changed —
        // a stored value from before the rules (here 20 km, past the end) still saves with the page sending it back.
        var put = Chain7.Body(org, pump, "Leak at 7.25", Chain7.Spot(null, null, 7.25m, null));
        Assert.Contains("Chainage is only for linear assets.", await Chain7.FieldAsync(await org.Admin.PutAsJsonAsync($"/api/work-orders/{at}", put), "chainageFromKm"));
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == at).ExecuteUpdateAsync(s => s.SetProperty(w => w.ChainageFromKm, 20m)));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{at}", Chain7.Body(org, wm, "Leak renamed", Chain7.Spot(null, null, 20m, null))));
        Assert.Equal(("Leak renamed", "20.000"), ((await StoredWorkAsync(at)).Title, Chainage.Km((await StoredWorkAsync(at)).ChainageFromKm!.Value)));
        Assert.Contains("Chainage must be between 0.000 and 12.500 km.",
            await Chain7.FieldAsync(await org.Admin.PutAsJsonAsync($"/api/work-orders/{at}", Chain7.Body(org, wm, "Leak", Chain7.Spot(null, null, 21m, null))), "chainageFromKm"));
        // Clearing them with the flag clears them.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{at}", Chain7.Body(org, wm, "Leak", Chain7.Spot(null, null, null, null))));
        Assert.Equal(Chain7.Nothing, Chain7.Four(await StoredWorkAsync(at)));

        // The work order's page carries the four.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{at}", Chain7.Body(org, wm, "Leak", Chain7.Spot(30.0444, 31.2357, 3.1m, 3.4m))));
        var d = await Ok(await org.Admin.GetAsync($"/api/work-orders/{at}"));
        Assert.Equal((30.0444, 31.2357, 3.1m, 3.4m), (d.GetProperty("latitude").GetDouble(), d.GetProperty("longitude").GetDouble(),
            d.GetProperty("chainageFromKm").GetDecimal(), d.GetProperty("chainageToKm").GetDecimal()));
    }

    [SkippableFact]
    public async Task Requests_take_spot_and_chainage_and_approval_copies_them()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wm = await Chain7.LinearAssetAsync(org);
        var spot = Chain7.Spot(30.0444, 31.2357, 3.1m, 3.4m);

        var request = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-requests", Chain7.Body(org, wm, "Burst pipe", spot))));
        Assert.Equal(Chain7.Cairo3134, Chain7.Four(await StoredRequestAsync(request)));
        var page = await Ok(await org.Admin.GetAsync($"/api/work-requests/{request}"));
        Assert.Equal((30.0444, 31.2357, 3.1m, 3.4m), (page.GetProperty("latitude").GetDouble(), page.GetProperty("longitude").GetDouble(),
            page.GetProperty("chainageFromKm").GetDecimal(), page.GetProperty("chainageToKm").GetDecimal()));
        var wo = (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { }))).GetProperty("workOrderId").GetGuid();
        Assert.Equal(Chain7.Cairo3134, Chain7.Four(await StoredWorkAsync(wo)));

        // The same rules as on work orders.
        Assert.Contains("The end must be after the start.", await Chain7.FieldAsync(
            await org.Admin.PostAsJsonAsync("/api/work-requests", Chain7.Body(org, wm, "Backwards", Chain7.Spot(null, null, 3.4m, 3.1m))), "chainageToKm"));
        Assert.Contains(Geo.ZeroZero, await Chain7.FieldAsync(
            await org.Admin.PostAsJsonAsync("/api/work-requests", Chain7.Body(org, wm, "In the sea", Chain7.Spot(0, 0, null, null))), "latitude"));

        // A request type that approves by itself copies them through the same approval.
        var trade = Id((await Ok(await org.Admin.GetAsync("/api/trades"))).EnumerateArray().First());
        var type = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/request-types", new { code = "AUTO", name = "Straight to work", isActive = true, autoApprove = true, defaultTradeId = trade })));
        var auto = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-requests", Chain7.Body(org, wm, "Valve stuck", With(spot, new() { ["requestTypeId"] = type })))));
        var autoRequest = await StoredRequestAsync(auto);
        Assert.Equal(WorkRequestStatus.Approved, autoRequest.Status);
        Assert.Equal(Chain7.Cairo3134, Chain7.Four(await StoredWorkAsync(autoRequest.WorkOrderId!.Value)));
    }

    [SkippableFact]
    public async Task Follow_ups_copy_when_the_asset_is_the_same()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wm = await Chain7.LinearAssetAsync(org);
        var other = await Chain7.PlainAssetAsync(org, "Booster pump");
        var repair = await TemplateAsync(org.Admin, "REP", extra: new() { ["title"] = "Repair" });
        object Check(string text, string followUp = "Default", Guid? template = null) => new { description = text, type = "Check", followUp, followUpTemplateId = template };
        var checklist = await TypedTemplateAsync(org.Admin, "WALK", [Check("Joint"), Check("Valve", "WorkOrder", repair), Check("Gauge"), Check("Seal", "WorkOrder", repair)]);
        var job = await Chain7.WorkAsync(org, wm, "Line walk", With(Chain7.Spot(30.0444, 31.2357, 3.1m, 3.4m), new() { ["templateId"] = checklist, ["type"] = "Preventive" }));
        var steps = await DbAsync(fx, db => db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.WorkOrderId == job).OrderBy(t => t.Sequence).ToListAsync());
        // The last two steps are about another asset (as a round's steps are).
        foreach (var step in steps.Skip(2))
            await DbAsync(fx, db => db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.Id == step.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.AssetId, other)));
        foreach (var step in steps) await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{job}/tasks/{step.Id}", new { answer = "NotOk" }));

        var requests = await DbAsync(fx, db => db.WorkRequests.IgnoreQueryFilters().AsNoTracking().Where(r => r.SourceWorkOrderId == job).ToListAsync());
        var work = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().AsNoTracking().Where(w => w.SourceWorkOrderId == job).ToListAsync());
        Assert.Equal(Chain7.Cairo3134, Chain7.Four(requests.Single(r => r.SourceTaskId == steps[0].Id)));
        Assert.Equal(Chain7.Cairo3134, Chain7.Four(work.Single(w => w.SourceTaskId == steps[1].Id)));
        var elsewhere = (requests.Single(r => r.SourceTaskId == steps[2].Id), work.Single(w => w.SourceTaskId == steps[3].Id));
        Assert.Equal((other, other), (elsewhere.Item1.AssetId!.Value, elsewhere.Item2.AssetId!.Value));
        Assert.Equal(Chain7.Nothing, Chain7.Four(elsewhere.Item1));
        Assert.Equal(Chain7.Nothing, Chain7.Four(elsewhere.Item2));
    }

    [SkippableFact]
    public async Task Old_bodies_change_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wm = await Chain7.LinearAssetAsync(org);
        var wo = await Chain7.WorkAsync(org, wm, "Leak", Chain7.Spot(30.0444, 31.2357, 3.1m, 3.4m));

        // A 0.41.0 page's edit, and one that sends the values without the flag: both keep what is stored.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{wo}", Chain7.Body(org, wm, "Leak (old page)")));
        Assert.Equal((Chain7.Cairo3134, "Leak (old page)"), (Chain7.Four(await StoredWorkAsync(wo)), (await StoredWorkAsync(wo)).Title));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{wo}", Chain7.Body(org, wm, "Leak (no flag)",
            new() { ["latitude"] = null, ["longitude"] = null, ["chainageFromKm"] = 99m, ["chainageToKm"] = null })));
        Assert.Equal(Chain7.Cairo3134, Chain7.Four(await StoredWorkAsync(wo)));

        // Creates without the flag store nothing and check nothing (0, 0 and 99 km are simply not taken).
        var plain = await Chain7.WorkAsync(org, wm, "Old create");
        Assert.Equal(Chain7.Nothing, Chain7.Four(await StoredWorkAsync(plain)));
        var unflagged = await Chain7.WorkAsync(org, wm, "Unflagged create", new() { ["latitude"] = 0, ["longitude"] = 0, ["chainageFromKm"] = 99m });
        Assert.Equal(Chain7.Nothing, Chain7.Four(await StoredWorkAsync(unflagged)));
        var request = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-requests", Chain7.Body(org, wm, "Old request", new() { ["latitude"] = 30.0, ["longitude"] = 31.0 }))));
        Assert.Equal(Chain7.Nothing, Chain7.Four(await StoredRequestAsync(request)));
        var approved = (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { }))).GetProperty("workOrderId").GetGuid();
        Assert.Equal(Chain7.Nothing, Chain7.Four(await StoredWorkAsync(approved)));
    }

    /// <summary>Final review M-d: an edit without the flag that moves the job to another asset drops the old asset's chainage (the spot stays).</summary>
    [SkippableFact]
    public async Task Moving_a_job_to_another_asset_without_the_flag_drops_its_chainage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wm = await Chain7.LinearAssetAsync(org);
        var other = await Chain7.LinearAssetAsync(org, "WM-02", 0, 2m);
        var wo = await Chain7.WorkAsync(org, wm, "Leak", Chain7.Spot(30.0444, 31.2357, 3.1m, 3.4m));

        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{wo}", Chain7.Body(org, other, "Leak (other main)")));
        Assert.Equal((30.0444, 31.2357, (string?)null, (string?)null), Chain7.Four(await StoredWorkAsync(wo)));

        // The same asset kept by an old page keeps the chainage (see Old_bodies_change_nothing); the flag still sets what it sends.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{wo}", Chain7.Body(org, wm, "Leak", Chain7.Spot(30.0444, 31.2357, 3.1m, 3.4m))));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{wo}", Chain7.Body(org, null, "Leak (no asset)")));
        Assert.Equal((30.0444, 31.2357, (string?)null, (string?)null), Chain7.Four(await StoredWorkAsync(wo)));
    }

    [SkippableFact]
    public async Task Phone_creates_with_spot_and_chainage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await EmployeeAsync(org.Admin, "ME", userId: org.AdminId);
        var wm = await Chain7.LinearAssetAsync(org);
        Task<WorkOrder> WorkTitled(string title) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(w => w.TenantId == org.Tenant && w.Title == title));
        Task<WorkRequest> RequestTitled(string title) => DbAsync(fx, db => db.WorkRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.TenantId == org.Tenant && r.Title == title));

        var withSpot = await ActAsync(org.Admin, "workorder.create", new
        {
            title = "Burst on the phone", siteId = org.Site, assetId = wm, priority = "High", type = "Corrective",
            latitude = 30.0444, longitude = 31.2357, chainageFromKm = 3.1m, chainageToKm = 3.4m,
        });
        Assert.Equal(("done", (string?)null), (Status(withSpot), Message(withSpot)));
        Assert.Equal(Chain7.Cairo3134, Chain7.Four(await WorkTitled("Burst on the phone")));
        var without = await ActAsync(org.Admin, "workorder.create", new { title = "Plain on the phone", siteId = org.Site, assetId = wm, priority = "High", type = "Corrective" });
        Assert.Equal(("done", (string?)null), (Status(without), Message(without)));
        Assert.Equal(Chain7.Nothing, Chain7.Four(await WorkTitled("Plain on the phone")));
        var bad = await ActAsync(org.Admin, "workorder.create", new { title = "Past the end", siteId = org.Site, assetId = wm, priority = "High", type = "Corrective", chainageFromKm = 13m });
        Assert.Equal("rejected", Status(bad));
        Assert.Contains("Chainage must be between 0.000 and 12.500 km.", Message(bad));

        var request = await ActAsync(org.Admin, "request.create", new
        {
            title = "Leak seen from the road", assetId = wm, priority = "Medium", latitude = 30.0444, longitude = 31.2357, chainageFromKm = 3.1m, chainageToKm = 3.4m,
        });
        Assert.Equal(("done", (string?)null), (Status(request), Message(request)));
        Assert.Equal(Chain7.Cairo3134, Chain7.Four(await RequestTitled("Leak seen from the road")));
        var plainRequest = await ActAsync(org.Admin, "request.create", new { title = "Plain request", assetId = wm, priority = "Medium" });
        Assert.Equal(("done", (string?)null), (Status(plainRequest), Message(plainRequest)));
        Assert.Equal(Chain7.Nothing, Chain7.Four(await RequestTitled("Plain request")));
        var sea = await ActAsync(org.Admin, "request.create", new { title = "In the sea", assetId = wm, priority = "Medium", latitude = 0, longitude = 0 });
        Assert.Equal(("rejected", Geo.ZeroZero), (Status(sea), Message(sea)));
    }

    [SkippableFact]
    public async Task Defects_strip_follows_the_request_rule()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wm = await Chain7.LinearAssetAsync(org);
        var pump = await Chain7.PlainAssetAsync(org);
        var a = await Chain7.RoleUserAsync(fx, org.Admin, "Walker A", "requests.create", "assets.view", "workorders.view");
        var b = await Chain7.RoleUserAsync(fx, org.Admin, "Walker B", "requests.create", "assets.view", "workorders.view");
        var requester = await UserAsync(fx, org.Admin, "Requester"); // requests.create and assets.view: no work

        async Task<Guid> RequestAsync(HttpClient c, string title, decimal from) =>
            Id(await Ok(await c.PostAsJsonAsync("/api/work-requests", Chain7.Body(org, wm, title, Chain7.Spot(null, null, from, null)))));
        var mineA = await RequestAsync(a.Client, "A's leak", 1m);
        var mineB = await RequestAsync(b.Client, "B's leak", 2m);
        var mineR = await RequestAsync(requester.Client, "Requester's leak", 8m);
        var open = await Chain7.WorkAsync(org, wm, "Open repair", Chain7.Spot(null, null, 3.1m, 3.4m));
        var old = await Chain7.WorkAsync(org, wm, "Old repair", Chain7.Spot(null, null, 4m, null));
        await SetAsync(old, WorkOrderStatus.Completed, DateTimeOffset.UtcNow.AddMonths(-13));
        var recent = await Chain7.WorkAsync(org, wm, "Recent repair", Chain7.Spot(null, null, 5m, 5.5m));
        await SetAsync(recent, WorkOrderStatus.Completed, DateTimeOffset.UtcNow.AddMonths(-2));
        var cancelled = await Chain7.WorkAsync(org, wm, "Cancelled repair", Chain7.Spot(null, null, 6m, null));
        await SetAsync(cancelled, WorkOrderStatus.Cancelled, null);
        await Chain7.WorkAsync(org, wm, "No chainage");
        var approvedRequest = await RequestAsync(org.Admin, "Approved leak", 7m);
        var approvedWork = (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-requests/{approvedRequest}/approve", new { }))).GetProperty("workOrderId").GetGuid();

        static List<(string Kind, Guid Id, string Number, string Title, string From, string? To, string Status, bool Closed)> Items(JsonElement strip) =>
            strip.GetProperty("items").EnumerateArray().Select(i => (i[0].GetString()!, i[1].GetGuid(), i[2].GetString()!, i[3].GetString()!, Chainage.Km(i[4].GetDecimal()),
                i[5].ValueKind == JsonValueKind.Null ? null : Chainage.Km(i[5].GetDecimal()), i[6].GetString()!, i[7].GetBoolean())).ToList();
        async Task<List<(string Kind, Guid Id, string Title, string From, string? To, string Status, bool Closed)>> StripAsync(HttpClient c)
        {
            var strip = await Ok(await c.GetAsync($"/api/assets/{wm}/defects"));
            Assert.Equal((0m, 12.5m), (strip.GetProperty("startKm").GetDecimal(), strip.GetProperty("endKm").GetDecimal()));
            return Items(strip).Select(i => (i.Kind, i.Id, i.Title, i.From, i.To, i.Status, i.Closed)).ToList();
        }

        // A sees their own new request and the work (open in red, recently finished in grey), by chainage; not B's request, not finished
        // work older than 12 months, not cancelled work, not an approved request (its work order shows instead).
        Assert.Equal(
            [
                ("request", mineA, "A's leak", "1.000", null, "New", false),
                ("workOrder", open, "Open repair", "3.100", "3.400", "Open", false),
                ("workOrder", recent, "Recent repair", "5.000", "5.500", "Completed", true),
                ("workOrder", approvedWork, "Approved leak", "7.000", null, "Open", false),
            ], await StripAsync(a.Client));
        // An administrator sees every new request.
        Assert.Equal(
            [
                ("request", mineA, "1.000"), ("request", mineB, "2.000"), ("workOrder", open, "3.100"), ("workOrder", recent, "5.000"), ("workOrder", approvedWork, "7.000"),
                ("request", mineR, "8.000"),
            ], (await StripAsync(org.Admin)).Select(i => (i.Kind, i.Id, i.From)).ToList());
        // Without workorders.view: only their own request.
        Assert.Equal([("request", mineR)], (await StripAsync(requester.Client)).Select(i => (i.Kind, i.Id)).ToList());
        // The number is the record's.
        var numbers = Items(await Ok(await org.Admin.GetAsync($"/api/assets/{wm}/defects"))).ToDictionary(i => i.Id, i => i.Number);
        Assert.Equal((await StoredWorkAsync(open)).Number, numbers[open]);
        Assert.Equal((await StoredRequestAsync(mineA)).Number, numbers[mineA]);

        // A non-linear asset: no ends, nothing. An asset that can't be seen: 404.
        var plain = await Ok(await a.Client.GetAsync($"/api/assets/{pump}/defects"));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, 0), (plain.GetProperty("startKm").ValueKind, plain.GetProperty("endKm").ValueKind, plain.GetProperty("items").GetArrayLength()));
        var stranger = await OrgAsync(fx, emailOn: false);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Admin.GetAsync($"/api/assets/{wm}/defects")).StatusCode);
        // assets.view is needed.
        var noAssets = await Chain7.RoleUserAsync(fx, org.Admin, "Work only", "workorders.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await noAssets.Client.GetAsync($"/api/assets/{wm}/defects")).StatusCode);
    }
}

/// <summary>The Chainage column of the work-order list and its export (0.42.0, D9): in the export's default columns only while maps are on.</summary>
public class ChainageListTests(MapsFixture fx) : IClassFixture<MapsFixture>
{
    private static async Task<string> CsvAsync(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return Encoding.UTF8.GetString(await r.Content.ReadAsByteArrayAsync()).TrimStart('﻿');
    }

    [SkippableFact]
    public async Task List_and_export_chainage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false); // self sign-up: maps on, and this server has a style
        var wm = await Chain7.LinearAssetAsync(org);
        await Chain7.WorkAsync(org, wm, "Point job", Chain7.Spot(null, null, 7.25m, null));
        await Chain7.WorkAsync(org, wm, "Segment job", Chain7.Spot(null, null, 3.1m, 3.4m));
        await Chain7.WorkAsync(org, wm, "Plain job");

        var list = (await Ok(await org.Admin.GetAsync("/api/work-orders?pageSize=100"))).GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("title").GetString()!, i => i.GetProperty("chainage").ValueKind == JsonValueKind.Null ? null : i.GetProperty("chainage").GetString());
        Assert.Equal(("7.250", "3.100–3.400", (string?)null), (list["Point job"], list["Segment job"], list["Plain job"]));

        var on = await CsvAsync(await org.Admin.GetAsync("/api/work-orders/export?format=csv"));
        var header = on.Split('\n')[0].Split(',').Select(h => h.Trim().Trim('"')).ToList();
        Assert.Contains("chainage", header);
        Assert.Contains("3.100–3.400", on);

        await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["on"] = false);
        var off = await CsvAsync(await org.Admin.GetAsync("/api/work-orders/export?format=csv"));
        var offHeader = off.Split('\n')[0].Split(',').Select(h => h.Trim().Trim('"')).ToList();
        Assert.DoesNotContain("chainage", offHeader);
        Assert.DoesNotContain("3.100–3.400", off);
        Assert.Equal(header.Count - 1, offHeader.Count);
    }
}
