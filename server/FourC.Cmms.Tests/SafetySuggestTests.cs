using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Core.Ai;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.SafetyRig;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.40.0 Task 11: AI suggestions of hazards, permit types and isolation points. The suggest route only answers: the prompt holds the asset, the
/// task and the organization's lists, the answer is checked against them, and nothing is stored but the call-log row. Claude never answers for
/// real (<c>fx.Ai</c> is the fake).
/// </summary>
public class SafetySuggestTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string ChooseOne = "Choose one asset, work template or work order.";

    private async Task<Loop.Org> SetupAsync()
    {
        fx.Ai.Reset();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = true));
        return org;
    }

    private static Task<HttpResponseMessage> SuggestAsync(HttpClient c, object body) => c.PostAsJsonAsync("/api/safety/suggest", body);

    private static string Json(object o) => JsonSerializer.Serialize(o);

    private static async Task<Guid> RoomAsync(Loop.Org org, string name) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/locations", new { siteId = org.Site, parentId = org.Location, code = "R1", name, type = "Room", criticality = "Medium", isActive = true })));

    private void Answering(string json) => fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer(json));

    private static string Hazards(params string[] codes) => string.Join(",", codes.Select(c => Json(new { code = c, reason = $"because of {c}" })));

    private Task<int> CountsAsync(Guid tenant) => DbAsync(fx, async db =>
        await db.Hazards.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant) * 1_000_000
        + await db.PermitTypes.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant) * 100_000
        + await db.IsolationPoints.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant) * 10_000
        + await db.PmTaskSafetyItems.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant) * 1_000
        + await db.AssetSafetyItems.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant) * 100
        + await db.WorkOrderPermitRequirements.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant) * 10
        + await db.WorkOrderIsolations.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant)
        + await db.WorkOrderTasks.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant) * 100_000_000);

    [SkippableFact]
    public async Task The_prompt_holds_the_asset_the_task_and_the_lists()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var room = await RoomAsync(org, "Pump room");
        var asset = await Pm12.AssetAsync(org.Admin, org.Site, "Cooling pump", room);
        var template = await Pm12.TemplateAsync(org.Admin, "SG1", ["Open the breaker panel"]);
        for (var i = 1; i <= 60; i++) await PointAsync(fx, org.Site, $"PT{i:D2}", asset);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders",
            new { title = "Replace the seal", siteId = org.Site, assetId = asset, templateId = template, priority = "Medium", type = "Corrective" })));
        Answering("""{"hazards":[],"permitTypes":[],"points":[],"newPoints":[]}""");

        await Ok(await SuggestAsync(org.Admin, new { workOrderId = wo }));

        var ask = Assert.Single(fx.Ai.Asks);
        Assert.Equal((AiFeature.SafetyPlan, AiEffort.Low, 4000), (ask.Feature, ask.Effort, ask.MaxTokens));
        Assert.Contains("Cooling pump", ask.Prompt);
        Assert.Contains("Hall › Pump room", ask.Prompt);
        Assert.Contains("Replace the seal", ask.Prompt);
        Assert.Contains("Open the breaker panel", ask.Prompt);
        Assert.Contains("HOT", ask.Prompt);
        Assert.Contains("Hot work", ask.Prompt);
        var codes = Regex.Matches(ask.Prompt, @"\bPT\d{2}\b").Select(m => m.Value).Distinct().ToList();
        Assert.Equal(50, codes.Count);
        Assert.Contains("PT50", codes);
        Assert.DoesNotContain("PT51", codes);
    }

    [SkippableFact]
    public async Task Unknown_codes_are_dropped_and_limits_kept()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await Pm12.AssetAsync(org.Admin, org.Site, "Cooling pump", org.Location);
        for (var i = 1; i <= 8; i++) await PointAsync(fx, org.Site, $"PT{i:D2}", asset);
        var longReason = new string('x', 300);
        var hazards = string.Join(",", new[] { Json(new { code = "XYZ", reason = "unknown" }), Json(new { code = "ELEC", reason = longReason }) }
            .Concat(new[] { "MECH", "PRESS", "HOT", "FIRE", "AIR", "CHEM", "FALL", "DROP", "NOISE", "LIFT", "DIG" }.Select(c => Json(new { code = c, reason = "ok" }))));
        var points = string.Join(",", Enumerable.Range(1, 8).Select(i => Json(new { code = $"PT{i:D2}", reason = "near" })).Append(Json(new { code = "NOPE", reason = "none" })));
        var fresh = string.Join(",", Enumerable.Range(1, 5).Select(i => Json(new { where = $"Valve {i}", energyType = "Hydraulic", lockType = "ValveLock", verifyMethod = "PressureGauge", reason = longReason })));
        Answering($$"""
            {"hazards":[{{hazards}}],
             "permitTypes":[{{Hazards("NOPE", "HOT", "CSE", "ELEC", "HGT")}}],
             "points":[{{points}}],
             "newPoints":[{{fresh}}]}
            """);

        var r = await Ok(await SuggestAsync(org.Admin, new { assetId = asset }));

        var h = r.GetProperty("hazards").EnumerateArray().ToList();
        Assert.Equal(10, h.Count);
        Assert.DoesNotContain(h, x => x.GetProperty("code").GetString() == "XYZ");
        Assert.Equal(["ELEC", "MECH", "PRESS", "HOT", "FIRE", "AIR", "CHEM", "FALL", "DROP", "NOISE"], h.Select(x => x.GetProperty("code").GetString()));
        Assert.Equal(200, h[0].GetProperty("reason").GetString()!.Length);
        Assert.Equal("Electricity", h[0].GetProperty("name").GetString());
        Assert.NotEqual(Guid.Empty, h[0].GetProperty("id").GetGuid());
        var types = r.GetProperty("permitTypes").EnumerateArray().Select(x => x.GetProperty("code").GetString()).ToList();
        Assert.Equal(["HOT", "CSE", "ELEC"], types);
        // Points and new points together make at most 10: the 8 known points, then 2 new ones.
        var known = r.GetProperty("points").EnumerateArray().ToList();
        var added = r.GetProperty("newPoints").EnumerateArray().ToList();
        Assert.Equal(8, known.Count);
        Assert.DoesNotContain(known, x => x.GetProperty("code").GetString() == "NOPE");
        Assert.Equal("Panel PT01", known[0].GetProperty("where").GetString());
        Assert.Equal(2, added.Count);
        Assert.Equal(200, added[0].GetProperty("reason").GetString()!.Length);
        Assert.Equal(("Valve 1", "Hydraulic", "ValveLock", "PressureGauge"), (added[0].GetProperty("where").GetString(), added[0].GetProperty("energyType").GetString(),
            added[0].GetProperty("lockType").GetString(), added[0].GetProperty("verifyMethod").GetString()));
    }

    [SkippableFact]
    public async Task Inactive_hazards_types_and_points_are_not_offered()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await Pm12.AssetAsync(org.Admin, org.Site, "Cooling pump", org.Location);
        var off = await PointAsync(fx, org.Site, "PTOFF", asset);
        await DbAsync(fx, async db =>
        {
            (await db.IsolationPoints.IgnoreQueryFilters().SingleAsync(p => p.Id == off)).IsActive = false;
            (await db.Hazards.IgnoreQueryFilters().SingleAsync(h => h.TenantId == org.Tenant && h.Code == "NOISE")).IsActive = false;
            (await db.PermitTypes.IgnoreQueryFilters().SingleAsync(t => t.TenantId == org.Tenant && t.Code == "EXC")).IsActive = false;
            return await db.SaveChangesAsync();
        });
        Answering($$"""{"hazards":[{{Hazards("NOISE", "ELEC")}}],"permitTypes":[{{Hazards("EXC", "HOT")}}],"points":[{{Hazards("PTOFF")}}],"newPoints":[]}""");

        var r = await Ok(await SuggestAsync(org.Admin, new { assetId = asset }));

        var ask = Assert.Single(fx.Ai.Asks);
        Assert.DoesNotContain("PTOFF", ask.Prompt);
        Assert.DoesNotContain("NOISE", ask.Prompt);
        Assert.DoesNotContain("EXC", ask.Prompt);
        Assert.Equal(["ELEC"], r.GetProperty("hazards").EnumerateArray().Select(x => x.GetProperty("code").GetString()));
        Assert.Equal(["HOT"], r.GetProperty("permitTypes").EnumerateArray().Select(x => x.GetProperty("code").GetString()));
        Assert.Empty(r.GetProperty("points").EnumerateArray());
    }

    [SkippableFact]
    public async Task Nothing_is_stored()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await Pm12.AssetAsync(org.Admin, org.Site, "Cooling pump", org.Location);
        await PointAsync(fx, org.Site, "PT01", asset);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Fix", siteId = org.Site, assetId = asset, priority = "Medium", type = "Corrective" })));
        Answering($$"""
            {"hazards":[{{Hazards("ELEC")}}],"permitTypes":[{{Hazards("HOT")}}],"points":[{{Hazards("PT01")}}],
             "newPoints":[{"where":"Main valve","energyType":"Process","lockType":"ValveLock","verifyMethod":"Visual","reason":"feeds the pump"}]}
            """);
        var template = await Pm12.TemplateAsync(org.Admin, "SG2");
        var before = await CountsAsync(org.Tenant);

        foreach (var body in new object[] { new { assetId = asset }, new { workOrderId = wo }, new { pmTaskId = template } })
            await Ok(await SuggestAsync(org.Admin, body));

        // The library, the three plans, the work order's requirements, lock rows and steps are all as they were.
        Assert.Equal(before, await CountsAsync(org.Tenant));
        Assert.Equal(3, await DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().CountAsync(c => c.TenantId == org.Tenant && c.Feature == AiFeature.SafetyPlan)));
    }

    [SkippableFact]
    public async Task Permissions_and_ai_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await Pm12.AssetAsync(org.Admin, org.Site, "Cooling pump", org.Location);
        var tech = await UserAsync(fx, org.Admin, "Technician");

        Assert.Equal(HttpStatusCode.Forbidden, (await SuggestAsync(tech.Client, new { assetId = asset })).StatusCode);
        Assert.Contains(ChooseOne, await Bad(await SuggestAsync(org.Admin, new { assetId = asset, workOrderId = Guid.NewGuid() })));
        Assert.Contains(ChooseOne, await Bad(await SuggestAsync(org.Admin, new { })));
        Assert.Equal(HttpStatusCode.NotFound, (await SuggestAsync(org.Admin, new { assetId = Guid.NewGuid() })).StatusCode);
        Assert.Empty(fx.Ai.Asks);

        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = false));
        var off = await SuggestAsync(org.Admin, new { assetId = asset });
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Contains(AiService.SwitchedOff, await off.Content.ReadAsStringAsync());
        Assert.Empty(fx.Ai.Asks);
    }

    [SkippableFact]
    public async Task A_template_gets_no_points()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await PointAsync(fx, org.Site, "PT77");
        var template = await Pm12.TemplateAsync(org.Admin, "SG3", ["Isolate the feed"]);
        Answering($$"""
            {"hazards":[{{Hazards("ELEC")}}],"permitTypes":[{{Hazards("HOT")}}],"points":[{{Hazards("PT77")}}],
             "newPoints":[{"where":"Main valve","energyType":"Process","lockType":"ValveLock","verifyMethod":"Visual","reason":"feeds the pump"}]}
            """);

        var r = await Ok(await SuggestAsync(org.Admin, new { pmTaskId = template }));

        var ask = Assert.Single(fx.Ai.Asks);
        Assert.Contains("Isolate the feed", ask.Prompt);
        Assert.DoesNotContain("PT77", ask.Prompt);
        Assert.DoesNotContain("Asset:", ask.Prompt);
        Assert.Single(r.GetProperty("hazards").EnumerateArray());
        Assert.Single(r.GetProperty("permitTypes").EnumerateArray());
        Assert.Empty(r.GetProperty("points").EnumerateArray());
        Assert.Empty(r.GetProperty("newPoints").EnumerateArray());
    }

    [SkippableFact]
    public async Task One_call_is_logged_as_a_safety_plan()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await Pm12.AssetAsync(org.Admin, org.Site, "Cooling pump", org.Location);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Fix", siteId = org.Site, assetId = asset, priority = "Medium", type = "Corrective" })));
        Answering("""{"hazards":[],"permitTypes":[],"points":[],"newPoints":[]}""");

        await Ok(await SuggestAsync(org.Admin, new { workOrderId = wo }));

        var call = Assert.Single(await DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().AsNoTracking().Where(c => c.TenantId == org.Tenant).ToListAsync()));
        Assert.Equal((AiFeature.SafetyPlan, AiResult.Answered, wo), (call.Feature, call.Result, call.WorkOrderId));
    }

    [SkippableFact]
    public async Task New_points_come_once_and_only_to_someone_who_may_add_them()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await Pm12.AssetAsync(org.Admin, org.Site, "Cooling pump", org.Location);
        await PointAsync(fx, org.Site, "PT01", asset); // its place is "Panel PT01"
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Fix", siteId = org.Site, assetId = asset, priority = "Medium", type = "Corrective" })));
        static string Fresh(string where) => Json(new { where, energyType = "Process", lockType = "ValveLock", verifyMethod = "Visual", reason = "feeds the pump" });
        Answering($$"""
            {"hazards":[{{Hazards("ELEC")}}],"permitTypes":[],"points":[{{Hazards("PT01")}}],
             "newPoints":[{{Fresh("Main valve")}},{{Fresh(" main VALVE ")}},{{Fresh("panel pt01")}},{{Fresh("pt01")}},{{Fresh("Drain valve")}}]}
            """);

        // Each place once, and none that is already a listed point by its code or its place.
        var r = await Ok(await SuggestAsync(org.Admin, new { workOrderId = wo }));
        Assert.Equal(["Main valve", "Drain valve"], r.GetProperty("newPoints").EnumerateArray().Select(x => x.GetProperty("where").GetString()).ToList());
        Assert.Single(r.GetProperty("points").EnumerateArray());

        // A planner may plan the work order but can't add points to the library: the known point and the hazard, no new points.
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Work planner", description = "", permissions = new[] { "workorders.view", "workorders.edit" } }));
        var planner = await UserAsync(fx, org.Admin, "Work planner");
        var p = await Ok(await SuggestAsync(planner.Client, new { workOrderId = wo }));
        Assert.Empty(p.GetProperty("newPoints").EnumerateArray());
        Assert.Single(p.GetProperty("points").EnumerateArray());
        Assert.Single(p.GetProperty("hazards").EnumerateArray());
    }
}
