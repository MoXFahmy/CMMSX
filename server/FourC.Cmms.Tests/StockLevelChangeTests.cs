using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.38.0 Task 5: stock level changes. Proposing a batch of recommendations (by id or by the list's filter), approving, rejecting and withdrawing,
/// applying to the store levels, and the change in My approvals and the bell. Calculations run at 00:30 in Cairo on 1 Dec 2026, as in Task 4's tests.
/// </summary>
public class StockLevelChangeTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 22, 30, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly JsonSerializerOptions FactsJson = new(JsonSerializerDefaults.Web);
    private const string Changes = "/api/stock-level-changes";

    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static List<DateOnly> Window() => Enumerable.Range(0, 12).Select(i => D(2025, 12, 1).AddMonths(i)).ToList();
    private static readonly decimal[] Use = [5, 3, 4, 6, 2, 5, 4, 3, 5, 4, 6, 3]; // 50 in the window

    private sealed record W(Loop.Org O, Guid SiteB, Guid StoreA, Guid StoreB)
    {
        public HttpClient C => O.Admin;
        public Guid Tenant => O.Tenant;
        public Guid SiteA => O.Site;
    }

    private sealed record Lv(Guid Store, decimal Min = 0, decimal Reorder = 0, decimal Max = 0, decimal Rq = 0);

    /// <summary>An organization on Cairo time with two sites: store A on the first ("Site"), store B on the second ("Other site").</summary>
    private async Task<W> SetupAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(o.Admin, s => s["timeZone"] = "Africa/Cairo");
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var a = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SA", name = "Store A", siteId = o.Site })));
        var b = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "SB", name = "Store B", siteId = siteB })));
        return new W(o, siteB, a, b);
    }

    private static object PartBody(string no, Lv[] levels) => new
    {
        partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10m, leadTimeDays = (int?)null, isCritical = false, isShelfItem = false, allowNegativeStock = false,
        levels = levels.Select(l => new { storeId = l.Store, bin = (string?)null, minLevel = l.Min, reorderLevel = l.Reorder, maxLevel = l.Max, reorderQuantity = l.Rq }),
    };

    private static async Task<Guid> PartAsync(W w, string no, params Lv[] levels) => Id(await Ok(await w.C.PostAsJsonAsync("/api/parts", PartBody(no, levels))));

    /// <summary>Saves the part with exactly <paramref name="levels"/>: a store left out loses its level.</summary>
    private static async Task PutLevelsAsync(W w, Guid part, string no, params Lv[] levels) => await Ok(await w.C.PutAsJsonAsync($"/api/parts/{part}", PartBody(no, levels)));

    private async Task PostAsync(W w, params StockPost[] posts)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(w.Tenant);
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
        foreach (var p in posts) await StockLedger.PostAsync(db, ctx, p);
    }

    private static StockPost Open(Guid part, Guid store, decimal qty, DateOnly date) => new(StockTransactionType.Adjustment, part, store, qty, date);
    private static StockPost Issue(Guid part, Guid store, decimal qty, DateOnly date) => new(StockTransactionType.Issue, part, store, qty, date);

    /// <summary>Held since 15 Oct 2025 with <paramref name="opening"/>, an issue on the 10th of every window month (50 in all): Regular.</summary>
    private Task RegularAsync(W w, Guid part, Guid store, decimal opening = 60) =>
        PostAsync(w, [Open(part, store, opening, D(2025, 10, 15)), .. Window().Select((m, i) => Issue(part, store, Use[i], m.AddDays(9)))]);

    /// <summary>Held since 1 Jun 2024 and last used on 1 Mar 2025: SlowMoving, 8 on hand, stop numbers.</summary>
    private Task SlowAsync(W w, Guid part, Guid store) => PostAsync(w, Open(part, store, 10, D(2024, 6, 1)), Issue(part, store, 2, D(2025, 3, 1)));

    private Task<T> InDbAsync<T>(Func<CmmsDbContext, Task<T>> work) => DbAsync(fx, work);

    private Task StockSettingsAsync(W w, Action<StockSettings> change) => InDbAsync(async db =>
    {
        var t = await db.Tenants.SingleAsync(x => x.Id == w.Tenant);
        var copy = JsonSerializer.Deserialize<TenantSettings>(JsonSerializer.Serialize(t.Settings, Json), Json)!;
        change(copy.Stock);
        t.Settings = copy;
        return await db.SaveChangesAsync();
    });

    private async Task RecalcAsync(W w)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await StockOptimisationService.RecalculateOrgAsync(scope.ServiceProvider, w.Tenant, Now, default);
    }

    private Task<StockRecommendation> RecAsync(Guid part, Guid store) =>
        InDbAsync(db => db.StockRecommendations.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.PartId == part && r.StoreId == store));

    private Task<StockLevel?> LevelAsync(Guid part, Guid store) =>
        InDbAsync(db => db.StockLevels.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(l => l.PartId == part && l.StoreId == store));

    /// <summary>A role holding only <paramref name="permissions"/>, and a signed-in person with it.</summary>
    private async Task<User> PersonAsync(W w, string role, string[] permissions, string name, Guid[]? sites = null)
    {
        await Ok(await w.C.PostAsJsonAsync("/api/roles", new { name = role, description = "", permissions }));
        return await UserAsync(fx, w.C, role, sites, name);
    }

    private static Task<HttpResponseMessage> ProposeAsync(HttpClient c, object body, string? language = null) => SendAsync(c, HttpMethod.Post, Changes, body, language);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient c, HttpMethod method, string url, object? body, string? language = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        if (language is not null) request.Headers.Add("Accept-Language", language);
        return await c.SendAsync(request);
    }

    private static async Task<JsonElement> ProposeIdsAsync(HttpClient c, params Guid[] recommendationIds) =>
        await Ok(await ProposeAsync(c, new { recommendationIds }));

    private static Task<HttpResponseMessage> ActAsync(HttpClient c, Guid change, string action, object? body = null, string? language = null) =>
        SendAsync(c, HttpMethod.Post, $"{Changes}/{change}/{action}", body, language);

    private static async Task<string> StatusAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expected, $"expected {(int)expected}, got {(int)r.StatusCode}: {body}");
        return body;
    }

    private static List<JsonElement> Lines(JsonElement change) => [.. change.GetProperty("lines").GetProperty("rows").EnumerateArray()];
    private static List<JsonElement> Rows(JsonElement page) => [.. page.GetProperty("rows").EnumerateArray()];
    private static string? S(JsonElement e, string name) => e.GetProperty(name).GetString();
    private static decimal M(JsonElement e, string name) => e.GetProperty(name).GetDecimal();
    private static decimal? N(JsonElement e, string name) => e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : e.GetProperty(name).GetDecimal();
    private static Guid G(JsonElement e, string name) => e.GetProperty(name).GetGuid();
    private static (decimal, decimal, decimal, decimal) Four(JsonElement e) => (M(e, "min"), M(e, "reorder"), M(e, "max"), M(e, "reorderQuantity"));
    private static (decimal, decimal, decimal, decimal) Four(StockRecommendation r) => (r.MinLevel!.Value, r.ReorderLevel!.Value, r.MaxLevel!.Value, r.ReorderQuantity!.Value);
    private static (decimal, decimal, decimal, decimal) Four(StockLevel l) => (l.MinLevel, l.ReorderLevel, l.MaxLevel, l.ReorderQuantity);
    private static JsonElement LineOf(JsonElement change, Guid stockLevelId) => Lines(change).Single(l => G(l, "stockLevelId") == stockLevelId);

    private static async Task<List<JsonElement>> ProposalAsync(HttpClient c) => [.. (await Ok(await c.GetAsync("/api/inventory/proposal"))).EnumerateArray()];

    private static async Task<int?> BellAsync(HttpClient c)
    {
        var v = (await Ok(await c.GetAsync("/api/alerts"))).GetProperty("waitingForMyApproval");
        return v.ValueKind == JsonValueKind.Null ? null : v.GetInt32();
    }

    private static async Task<List<JsonElement>> WaitingChangesAsync(HttpClient c) =>
        [.. (await Ok(await c.GetAsync("/api/approvals/mine"))).GetProperty("stockLevelChanges").EnumerateArray()];

    /// <summary>Whether the person's permissions meet the "my-approvals" home card's needs.</summary>
    private static async Task<bool> MayPlaceApprovalsCardAsync(HttpClient c)
    {
        var mine = (await Ok(await c.GetAsync("/api/auth/me"))).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToHashSet();
        return HomeCardTypes.NeedsOf("my-approvals").All(anyOf => anyOf.Any(mine.Contains));
    }

    [SkippableFact]
    public async Task Propose_then_approve_changes_the_levels_the_proposal_uses()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        // No levels yet (re-order quantity 0: never proposed), and 2 left on hand after the year's use.
        var p = await PartAsync(w, "A-1", new Lv(w.StoreA));
        await RegularAsync(w, p, w.StoreA, opening: 52);
        await RecalcAsync(w);
        var rec = await RecAsync(p, w.StoreA);
        Assert.Equal(StockKind.Regular, rec.Kind);
        Assert.True(rec.ReorderLevel >= 2m && rec.ReorderQuantity > 0m, $"recommended {Four(rec)}");
        Assert.DoesNotContain(await ProposalAsync(w.C), r => G(r, "partId") == p);

        var change = await Ok(await ProposeAsync(w.C, new { recommendationIds = new[] { rec.Id }, note = "Tune A-1" }));
        Assert.Equal(("SLC-000001", "Proposed", 1, "Tune A-1"), (S(change, "number"), S(change, "status"), change.GetProperty("lineCount").GetInt32(), S(change, "note")));
        Assert.Equal((w.O.AdminId, "Admin"), (G(change, "proposedById"), S(change, "proposedByName")));
        Assert.Equal(JsonValueKind.Null, change.GetProperty("decidedById").ValueKind);
        Assert.Equal(1, change.GetProperty("lines").GetProperty("total").GetInt32());
        var line = Assert.Single(Lines(change));
        Assert.Equal((rec.StockLevelId, p, "A-1", "Part A-1", w.StoreA, "Store A"), (G(line, "stockLevelId"), G(line, "partId"), S(line, "partNumber"), S(line, "partName"), G(line, "storeId"), S(line, "storeName")));
        Assert.Equal((0m, 0m, 0m, 0m), Four(line.GetProperty("old")));
        Assert.Equal(Four(rec), Four(line.GetProperty("new")));
        Assert.Equal("Pending", S(line, "result"));
        // Proposing changes nothing yet.
        Assert.Equal((0m, 0m, 0m, 0m), Four((await LevelAsync(p, w.StoreA))!));
        Assert.DoesNotContain(await ProposalAsync(w.C), r => G(r, "partId") == p);

        var approver = await UserAsync(fx, w.C, "Maintenance Manager", name: "Approver");
        var approved = await Ok(await ActAsync(approver.Client, G(change, "id"), "approve"));
        Assert.Equal(("Applied", approver.Id, "Approver"), (S(approved, "status"), G(approved, "decidedById"), S(approved, "decidedByName")));
        Assert.Equal("Applied", S(Assert.Single(Lines(approved)), "result"));
        Assert.Equal(Four(rec), Four((await LevelAsync(p, w.StoreA))!));

        // The purchase proposal now uses the new levels: 2 on hand is at or below the new re-order level.
        var proposed = Assert.Single(await ProposalAsync(w.C), r => G(r, "partId") == p && G(r, "storeId") == w.StoreA);
        Assert.Equal((rec.MinLevel!.Value, rec.ReorderLevel!.Value, rec.MaxLevel!.Value), (M(proposed, "minLevel"), M(proposed, "reorderLevel"), M(proposed, "maxLevel")));

        // The change reads back as applied, in the list and on its own.
        var read = await Ok(await w.C.GetAsync($"{Changes}/{G(change, "id")}"));
        Assert.Equal(("Applied", "Applied"), (S(read, "status"), S(Assert.Single(Lines(read)), "result")));
        var list = await Ok(await w.C.GetAsync($"{Changes}?status=Applied"));
        Assert.Equal([G(change, "id")], Rows(list).Select(r => G(r, "id")));
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        Assert.Empty(Rows(await Ok(await w.C.GetAsync($"{Changes}?status=Proposed"))));
    }

    [SkippableFact]
    public async Task Proposer_cannot_approve_their_own_change()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "B-1", new Lv(w.StoreA, 2, 5, 25, 20));
        await RegularAsync(w, p, w.StoreA);
        await RecalcAsync(w);
        var change = G(await ProposeIdsAsync(w.C, (await RecAsync(p, w.StoreA)).Id), "id");

        Assert.Contains("You can't approve your own change.", await Bad(await ActAsync(w.C, change, "approve")));
        Assert.Contains("لا يمكنك اعتماد تغييرك بنفسك.", await Bad(await ActAsync(w.C, change, "approve", language: "ar")));
        Assert.Contains("You can't reject your own change. Withdraw it instead.", await Bad(await ActAsync(w.C, change, "reject", new { reason = "No" })));
        Assert.Contains("لا يمكنك رفض تغييرك بنفسك. اسحبه بدلًا من ذلك.", await Bad(await ActAsync(w.C, change, "reject", new { reason = "No" }, "ar")));

        Assert.Equal("Proposed", S(await Ok(await w.C.GetAsync($"{Changes}/{change}")), "status"));
        Assert.Equal((2m, 5m, 25m, 20m), Four((await LevelAsync(p, w.StoreA))!));
    }

    [SkippableFact]
    public async Task Edited_level_is_skipped_others_apply()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        // X: used up in store A (nothing left, so its level can be removed), used in store B. Y: used in store A.
        var x = await PartAsync(w, "X-1", new Lv(w.StoreA), new Lv(w.StoreB));
        await RegularAsync(w, x, w.StoreA, opening: 50);
        await RegularAsync(w, x, w.StoreB);
        var y = await PartAsync(w, "Y-1", new Lv(w.StoreA));
        await RegularAsync(w, y, w.StoreA);
        await RecalcAsync(w);
        var (xa, xb, ya) = (await RecAsync(x, w.StoreA), await RecAsync(x, w.StoreB), await RecAsync(y, w.StoreA));
        Assert.Equal([StockKind.Regular, StockKind.Regular, StockKind.Regular], new[] { xa.Kind, xb.Kind, ya.Kind });
        var change = await ProposeIdsAsync(w.C, xa.Id, xb.Id, ya.Id);
        Assert.Equal(3, change.GetProperty("lineCount").GetInt32());

        // After proposing: X's level in store A is removed, its level in store B edited by hand.
        await PutLevelsAsync(w, x, "X-1", new Lv(w.StoreB, 1, 2, 3, 4));
        Assert.Null(await LevelAsync(x, w.StoreA));

        var approver = await UserAsync(fx, w.C, "Maintenance Manager", name: "Approver");
        var approved = await Ok(await ActAsync(approver.Client, G(change, "id"), "approve"));
        Assert.Equal("Applied", S(approved, "status"));
        Assert.Equal(("SkippedGone", "SkippedChanged", "Applied"),
            (S(LineOf(approved, xa.StockLevelId), "result"), S(LineOf(approved, xb.StockLevelId), "result"), S(LineOf(approved, ya.StockLevelId), "result")));
        Assert.Equal((1m, 2m, 3m, 4m), Four((await LevelAsync(x, w.StoreB))!)); // the hand edit stands
        Assert.Equal(Four(ya), Four((await LevelAsync(y, w.StoreA))!));
        Assert.Null(await LevelAsync(x, w.StoreA));
        // The removed level's line keeps its part and store names.
        Assert.Equal(("X-1", "Store A"), (S(LineOf(approved, xa.StockLevelId), "partNumber"), S(LineOf(approved, xa.StockLevelId), "storeName")));
    }

    [SkippableFact]
    public async Task Approver_limited_to_one_site_cannot_approve_another_sites_line()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var k = await PartAsync(w, "K-1", new Lv(w.StoreA), new Lv(w.StoreB));
        await RegularAsync(w, k, w.StoreA);
        await RegularAsync(w, k, w.StoreB);
        var m = await PartAsync(w, "M-1", new Lv(w.StoreB));
        await RegularAsync(w, m, w.StoreB);
        await RecalcAsync(w);
        var both = G(await ProposeIdsAsync(w.C, (await RecAsync(k, w.StoreA)).Id, (await RecAsync(k, w.StoreB)).Id), "id");
        var onlyB = G(await ProposeIdsAsync(w.C, (await RecAsync(m, w.StoreB)).Id), "id");

        var siteA = await UserAsync(fx, w.C, "Maintenance Manager", [w.SiteA], "Site A approver");
        // One of the two lines is in a store they can't see: 403, and nothing changes.
        await StatusAsync(await ActAsync(siteA.Client, both, "approve"), HttpStatusCode.Forbidden);
        await StatusAsync(await ActAsync(siteA.Client, both, "reject", new { reason = "No" }), HttpStatusCode.Forbidden);
        Assert.Equal((0m, 0m, 0m, 0m), Four((await LevelAsync(k, w.StoreA))!));
        Assert.Equal("Proposed", S(await Ok(await w.C.GetAsync($"{Changes}/{both}")), "status"));

        // The list: the change with a line on their site, not the one wholly on the other site; that one is not found.
        var list = await Ok(await siteA.Client.GetAsync(Changes));
        Assert.Equal([both], Rows(list).Select(r => G(r, "id")));
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        await StatusAsync(await siteA.Client.GetAsync($"{Changes}/{onlyB}"), HttpStatusCode.NotFound);
        await StatusAsync(await ActAsync(siteA.Client, onlyB, "approve"), HttpStatusCode.NotFound);
        var seen = await Ok(await siteA.Client.GetAsync($"{Changes}/{both}"));
        Assert.Equal((2, 1), (seen.GetProperty("lineCount").GetInt32(), seen.GetProperty("lines").GetProperty("total").GetInt32()));
        Assert.Equal(w.StoreA, G(Assert.Single(Lines(seen)), "storeId"));
        // Neither change waits for them: they can't approve either.
        Assert.Empty(await WaitingChangesAsync(siteA.Client));
        Assert.Equal(2, Rows(await Ok(await w.C.GetAsync(Changes))).Count);

        // An approver for both sites can.
        var all = await UserAsync(fx, w.C, "Maintenance Manager", name: "Approver");
        Assert.Equal([both, onlyB], (await WaitingChangesAsync(all.Client)).Select(c => G(c, "id")));
        Assert.Equal("Applied", S(await Ok(await ActAsync(all.Client, both, "approve")), "status"));
        Assert.Equal(Four(await RecAsync(k, w.StoreA)), Four((await LevelAsync(k, w.StoreA))!));
    }

    [SkippableFact]
    public async Task Needs_approval_off_applies_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        await StockSettingsAsync(w, s => s.NeedsApproval = false);
        var p = await PartAsync(w, "C-1", new Lv(w.StoreA, 2, 5, 25, 20));
        await RegularAsync(w, p, w.StoreA);
        await RecalcAsync(w);
        var rec = await RecAsync(p, w.StoreA);

        // A storekeeper who manages inventory but approves nothing.
        var keeper = await PersonAsync(w, "Storekeeper", [Permissions.InventoryView, Permissions.InventoryManage], "Keeper");
        var change = await Ok(await ProposeAsync(keeper.Client, new { recommendationIds = new[] { rec.Id } }));
        Assert.Equal(("Applied", keeper.Id, "Keeper", keeper.Id), (S(change, "status"), G(change, "decidedById"), S(change, "decidedByName"), G(change, "proposedById")));
        Assert.Equal(JsonValueKind.String, change.GetProperty("decidedAt").ValueKind);
        Assert.Equal("Applied", S(Assert.Single(Lines(change)), "result"));
        Assert.Equal(Four(rec), Four((await LevelAsync(p, w.StoreA))!));
        Assert.Equal(1, await InDbAsync(db => db.AuditEntries.IgnoreQueryFilters().CountAsync(a => a.TenantId == w.Tenant && a.Action == "StockLevelChangeApplied")));
        // Nothing waits for anyone.
        Assert.Empty(await WaitingChangesAsync(w.C));
    }

    [SkippableFact]
    public async Task Level_in_another_proposed_change_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p1 = await PartAsync(w, "D-1", new Lv(w.StoreA, 2, 5, 25, 20));
        var p2 = await PartAsync(w, "D-2", new Lv(w.StoreA, 2, 5, 25, 20));
        var p3 = await PartAsync(w, "D-3", new Lv(w.StoreA, 2, 5, 25, 20));
        foreach (var p in new[] { p1, p2, p3 }) await RegularAsync(w, p, w.StoreA);
        await RecalcAsync(w);
        var (r1, r2, r3) = (await RecAsync(p1, w.StoreA), await RecAsync(p2, w.StoreA), await RecAsync(p3, w.StoreA));

        var first = await ProposeIdsAsync(w.C, r1.Id);
        Assert.Equal("SLC-000001", S(first, "number"));
        Assert.Contains("Already in change SLC-000001.", await StatusAsync(await ProposeAsync(w.C, new { recommendationIds = new[] { r1.Id, r2.Id } }), HttpStatusCode.Conflict));
        Assert.Contains("مدرج بالفعل في التغيير SLC-000001.",
            await StatusAsync(await ProposeAsync(w.C, new { recommendationIds = new[] { r1.Id, r2.Id } }, "ar"), HttpStatusCode.Conflict));
        Assert.Equal(1, await InDbAsync(db => db.StockLevelChanges.IgnoreQueryFilters().CountAsync(c => c.TenantId == w.Tenant)));

        // Withdrawn, the level is free again; the refused proposals took no number.
        Assert.Equal("Withdrawn", S(await Ok(await ActAsync(w.C, G(first, "id"), "withdraw")), "status"));
        var second = await ProposeIdsAsync(w.C, r1.Id, r2.Id);
        Assert.Equal(("SLC-000002", 2), (S(second, "number"), second.GetProperty("lineCount").GetInt32()));

        // Two proposals of the same level at once: one takes it, the other is refused.
        var racing = await Task.WhenAll(ProposeAsync(w.C, new { recommendationIds = new[] { r3.Id } }), ProposeAsync(w.C, new { recommendationIds = new[] { r3.Id } }));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], racing.Select(r => r.StatusCode).OrderBy(s => (int)s));
        Assert.Equal(1, await InDbAsync(db => db.StockLevelChangeLines.IgnoreQueryFilters().CountAsync(l => l.TenantId == w.Tenant && l.StockLevelId == r3.StockLevelId)));
    }

    [SkippableFact]
    public async Task Propose_with_a_filter_takes_the_same_rows_as_the_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var regular = await PartAsync(w, "F-REG", new Lv(w.StoreA, 2, 5, 25, 20));
        await RegularAsync(w, regular, w.StoreA);
        var slow = await PartAsync(w, "F-SLOW", new Lv(w.StoreA, 1, 2, 5, 3));
        await SlowAsync(w, slow, w.StoreA);
        var young = await PartAsync(w, "F-NEW", new Lv(w.StoreA, 1, 2, 5, 3)); // never moved: no numbers
        var equal = await PartAsync(w, "F-EQ", new Lv(w.StoreA));
        await RegularAsync(w, equal, w.StoreA);
        var other = await PartAsync(w, "F-B", new Lv(w.StoreB, 2, 5, 25, 20)); // the other site
        await RegularAsync(w, other, w.StoreB);
        await RecalcAsync(w);
        // F-EQ's levels are set to its recommendation: nothing to change.
        var eq = await RecAsync(equal, w.StoreA);
        await PutLevelsAsync(w, equal, "F-EQ", new Lv(w.StoreA, eq.MinLevel!.Value, eq.ReorderLevel!.Value, eq.MaxLevel!.Value, eq.ReorderQuantity!.Value));

        var everything = Rows(await Ok(await w.C.GetAsync($"/api/stock-optimisation?siteId={w.SiteA}&sort=part")));
        Assert.Equal(["F-EQ", "F-NEW", "F-REG", "F-SLOW"], everything.Select(r => S(r, "partNumber")));
        var listed = Rows(await Ok(await w.C.GetAsync($"/api/stock-optimisation?siteId={w.SiteA}&changesOnly=true&sort=part")));
        Assert.Equal(["F-REG", "F-SLOW"], listed.Select(r => S(r, "partNumber")));

        // The same filter, with or without "changes only": the list's rows less the new one and the one already at its numbers.
        var change = await Ok(await ProposeAsync(w.C, new { filter = new { siteId = w.SiteA, changesOnly = false, sort = "part" } }));
        Assert.Equal(listed.Select(r => G(r, "stockLevelId")).Order(), Lines(change).Select(l => G(l, "stockLevelId")).Order());
        Assert.Equal(2, change.GetProperty("lineCount").GetInt32());
        Assert.Equal((0m, 0m, 0m, 0m), Four(LineOf(change, (await RecAsync(slow, w.StoreA)).StockLevelId).GetProperty("new"))); // stop numbers
        Assert.DoesNotContain(Lines(change), l => G(l, "partId") == young || G(l, "partId") == equal || G(l, "partId") == other);
        await Ok(await ActAsync(w.C, G(change, "id"), "withdraw"));

        // Another filter: only the slow one.
        var slowOnly = await Ok(await ProposeAsync(w.C, new { filter = new { kind = "SlowMoving" } }));
        Assert.Equal([slow], Lines(slowOnly).Select(l => G(l, "partId")));
        await Ok(await ActAsync(w.C, G(slowOnly, "id"), "withdraw"));

        // A filter that leaves nothing to change, no choice at all, and both ways at once are refused.
        Assert.Contains("None of the chosen levels has a recommended change.", await Bad(await ProposeAsync(w.C, new { filter = new { kind = "New" } })));
        Assert.Contains("None of the chosen levels has a recommended change.", await Bad(await ProposeAsync(w.C, new { recommendationIds = new[] { eq.Id } })));
        Assert.Contains("None of the chosen levels has a recommended change.", await Bad(await ProposeAsync(w.C, new { })));
        Assert.Contains("Send recommendation ids or a filter, not both.",
            await Bad(await ProposeAsync(w.C, new { recommendationIds = new[] { eq.Id }, filter = new { siteId = w.SiteA } })));
        Assert.Contains("Choose a sort from the list.", await Bad(await ProposeAsync(w.C, new { filter = new { sort = "cheapest" } })));
    }

    [SkippableFact]
    public async Task Line_before_figures_follow_the_current_levels()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "G-1", new Lv(w.StoreA, 2, 5, 25, 20));
        await RegularAsync(w, p, w.StoreA);
        await RecalcAsync(w);
        var rec = await RecAsync(p, w.StoreA);
        // Edited after the calculation.
        await PutLevelsAsync(w, p, "G-1", new Lv(w.StoreA, 10, 20, 60, 40));

        var line = Assert.Single(Lines(await ProposeIdsAsync(w.C, rec.Id)));
        Assert.Equal((10m, 20m, 60m, 40m), Four(line.GetProperty("old")));
        var facts = JsonSerializer.Deserialize<StockFacts>(rec.Facts, FactsJson)!;
        var before = StockMath.Outlook(new Levels(10, 20, 60, 40), rec.DailyUse, new LeadTime(rec.LeadTimeDays, rec.LeadTimeSpread, rec.LeadTimeSource, rec.LeadTimeSamples),
            rec.DailySpread, 60m - Use.Sum(), facts.UnitCost);
        Assert.Equal((before.AverageValue, before.StockoutsPerYear), (M(line, "valueBefore"), N(line, "stockoutsBefore")));
        Assert.NotEqual(rec.ValueBefore, M(line, "valueBefore")); // worked out again, not the calculation's figure
        Assert.Equal((rec.ValueAfter, rec.StockoutsAfter), (M(line, "valueAfter"), N(line, "stockoutsAfter")));
        Assert.Equal(Four(rec), Four(line.GetProperty("new")));
    }

    [SkippableFact]
    public async Task Reject_needs_a_reason_and_withdraw_is_only_for_the_proposer()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p = await PartAsync(w, "H-1", new Lv(w.StoreA, 2, 5, 25, 20));
        await RegularAsync(w, p, w.StoreA);
        await RecalcAsync(w);
        var rec = await RecAsync(p, w.StoreA);
        Assert.Contains("Keep the note to 500 characters.", await Bad(await ProposeAsync(w.C, new { recommendationIds = new[] { rec.Id }, note = new string('n', 501) })));
        var change = G(await ProposeIdsAsync(w.C, rec.Id), "id");
        var approver = await UserAsync(fx, w.C, "Maintenance Manager", name: "Approver");

        Assert.Contains("Give a reason.", await Bad(await ActAsync(approver.Client, change, "reject", new { reason = "  " })));
        Assert.Contains("Keep the reason to 500 characters.", await Bad(await ActAsync(approver.Client, change, "reject", new { reason = new string('r', 501) })));
        Assert.Contains("Only the person who proposed this change can withdraw it.", await Bad(await ActAsync(approver.Client, change, "withdraw")));
        // Approving and rejecting need "Approve stock level changes": a technician can't.
        var tech = await UserAsync(fx, w.C, "Technician");
        await StatusAsync(await ActAsync(tech.Client, change, "approve"), HttpStatusCode.Forbidden);
        await StatusAsync(await ActAsync(tech.Client, change, "reject", new { reason = "No" }), HttpStatusCode.Forbidden);

        var rejected = await Ok(await ActAsync(approver.Client, change, "reject", new { reason = " Too high " }));
        Assert.Equal(("Rejected", "Too high", approver.Id, "Approver"), (S(rejected, "status"), S(rejected, "rejectReason"), G(rejected, "decidedById"), S(rejected, "decidedByName")));
        Assert.Equal("Pending", S(Assert.Single(Lines(rejected)), "result"));
        Assert.Equal((2m, 5m, 25m, 20m), Four((await LevelAsync(p, w.StoreA))!));
        Assert.Contains("This change isn't waiting for approval.", await Bad(await ActAsync(approver.Client, change, "approve")));
        Assert.Contains("This change isn't waiting for approval.", await Bad(await ActAsync(w.C, change, "withdraw")));

        // A rejected change frees its levels; the proposer withdraws the next one.
        var next = G(await ProposeIdsAsync(w.C, rec.Id), "id");
        var withdrawn = await Ok(await ActAsync(w.C, next, "withdraw"));
        Assert.Equal(("Withdrawn", w.O.AdminId), (S(withdrawn, "status"), G(withdrawn, "decidedById")));
        Assert.Contains("This change isn't waiting for approval.", await Bad(await ActAsync(approver.Client, next, "approve")));
        Assert.Equal((2m, 5m, 25m, 20m), Four((await LevelAsync(p, w.StoreA))!));
    }

    [SkippableFact]
    public async Task My_approvals_lists_proposed_changes_for_approvers_but_not_the_proposer()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p1 = await PartAsync(w, "J-1", new Lv(w.StoreA, 2, 5, 25, 20));
        var p2 = await PartAsync(w, "J-2", new Lv(w.StoreA, 2, 5, 25, 20));
        await RegularAsync(w, p1, w.StoreA);
        await RegularAsync(w, p2, w.StoreA);
        await RecalcAsync(w);
        var keeper = await PersonAsync(w, "Storekeeper", [Permissions.InventoryView, Permissions.InventoryManage], "Keeper");
        var approver = await PersonAsync(w, "Level approver", [Permissions.InventoryApproveLevels], "Level approver");

        var first = await ProposeIdsAsync(keeper.Client, (await RecAsync(p1, w.StoreA)).Id);
        // The approver (who holds nothing else): the change, the bell, the home card, and the change itself.
        var waiting = Assert.Single(await WaitingChangesAsync(approver.Client));
        Assert.Equal((G(first, "id"), "SLC-000001", "Keeper", 1), (G(waiting, "id"), S(waiting, "number"), S(waiting, "proposedByName"), waiting.GetProperty("lineCount").GetInt32()));
        Assert.Equal(first.GetProperty("proposedAt").GetDateTimeOffset(), waiting.GetProperty("proposedAt").GetDateTimeOffset());
        Assert.Equal(1, await BellAsync(approver.Client));
        Assert.True(await MayPlaceApprovalsCardAsync(approver.Client));
        Assert.Equal("Proposed", S(await Ok(await approver.Client.GetAsync($"{Changes}/{G(first, "id")}")), "status"));
        var mine = await Ok(await approver.Client.GetAsync("/api/approvals/mine"));
        Assert.Equal((0, 0), (mine.GetProperty("requests").GetArrayLength(), mine.GetProperty("orders").GetArrayLength()));

        // The proposer: none of these.
        Assert.Empty(await WaitingChangesAsync(keeper.Client));
        Assert.Null(await BellAsync(keeper.Client));
        Assert.False(await MayPlaceApprovalsCardAsync(keeper.Client));

        // An approver who proposes (the administrator) doesn't wait on their own change, only on others'.
        var second = await ProposeIdsAsync(w.C, (await RecAsync(p2, w.StoreA)).Id);
        Assert.Equal([G(first, "id")], (await WaitingChangesAsync(w.C)).Select(c => G(c, "id")));
        Assert.Equal(1, await BellAsync(w.C));
        Assert.Equal([G(first, "id"), G(second, "id")], (await WaitingChangesAsync(approver.Client)).Select(c => G(c, "id")));
        Assert.Equal(2, await BellAsync(approver.Client));

        // Decided, it waits no more.
        await Ok(await ActAsync(approver.Client, G(first, "id"), "approve"));
        Assert.Equal([G(second, "id")], (await WaitingChangesAsync(approver.Client)).Select(c => G(c, "id")));
        Assert.Equal(0, await BellAsync(w.C));
    }

    [SkippableFact]
    public async Task Approval_is_audited_as_part_edits_by_the_approver_with_one_summary_event()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var p1 = await PartAsync(w, "L-1", new Lv(w.StoreA, 2, 5, 25, 20));
        var p2 = await PartAsync(w, "L-2", new Lv(w.StoreA, 2, 5, 25, 20));
        await RegularAsync(w, p1, w.StoreA);
        await RegularAsync(w, p2, w.StoreA);
        await RecalcAsync(w);
        var (r1, r2) = (await RecAsync(p1, w.StoreA), await RecAsync(p2, w.StoreA));
        var change = G(await ProposeIdsAsync(w.C, r1.Id, r2.Id), "id");
        var approver = await UserAsync(fx, w.C, "Maintenance Manager", name: "Approver");
        var since = DateTimeOffset.UtcNow;
        await Ok(await ActAsync(approver.Client, change, "approve"));

        var entries = await InDbAsync(db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == w.Tenant && a.Timestamp >= since).ToListAsync());
        // Each level: a part edit by the approver.
        var edits = entries.Where(a => a.EntityType == "StockLevel").ToList();
        Assert.Equal(new[] { r1.StockLevelId, r2.StockLevelId }.Order(), edits.Select(a => a.EntityId).Order());
        foreach (var (edit, rec, part) in new[] { (edits.Single(a => a.EntityId == r1.StockLevelId), r1, p1), (edits.Single(a => a.EntityId == r2.StockLevelId), r2, p2) })
        {
            Assert.Equal(("Updated", "Part", (Guid?)part, (Guid?)approver.Id, "Approver"), (edit.Action, edit.ParentType, edit.ParentId, edit.UserId, edit.UserName));
            // Every one of the four that moved, from the old value to the recommended one.
            var changed = JsonDocument.Parse(edit.Changes!).RootElement;
            var moved = new[] { ("MinLevel", 2m, rec.MinLevel!.Value), ("ReorderLevel", 5m, rec.ReorderLevel!.Value), ("MaxLevel", 25m, rec.MaxLevel!.Value), ("ReorderQuantity", 20m, rec.ReorderQuantity!.Value) }
                .Where(f => f.Item2 != f.Item3).ToList();
            Assert.NotEmpty(moved);
            foreach (var (field, from, to) in moved)
                Assert.Equal((from, to), (changed.GetProperty(field).GetProperty("from").GetDecimal(), changed.GetProperty(field).GetProperty("to").GetDecimal()));
        }
        // One summary event for the change.
        var summary = Assert.Single(entries, a => a.Action == "StockLevelChangeApplied");
        Assert.Equal(("StockLevelChange", change, (Guid?)approver.Id, "Approver"), (summary.EntityType, summary.EntityId, summary.UserId, summary.UserName));
        var figures = JsonDocument.Parse(summary.Changes!).RootElement;
        Assert.Equal(("SLC-000001", 2, 0), (figures.GetProperty("number").GetString(), figures.GetProperty("applied").GetInt32(), figures.GetProperty("skipped").GetInt32()));
    }
}
