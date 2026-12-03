using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>Symptom, cause and remedy on the phone (0.14.0), offline-friendly.</summary>
public class TechCodeTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> CodeAsync(HttpClient c, string path, string code, bool active = true) =>
        Id(await Ok(await c.PostAsJsonAsync(path, new { code, name = $"{code} name", isActive = active })));

    private static readonly Dictionary<Guid, Guid> Mine = [];

    /// <summary>A job assigned to the admin's own employee (made once per organization).</summary>
    private static async Task<Guid> JobAsync(Loop.Org org, Guid? asset = null)
    {
        if (!Mine.TryGetValue(org.Tenant, out var me))
            Mine[org.Tenant] = me = (await EmployeeAsync(org.Admin, $"ME{Guid.NewGuid():N}"[..8], userId: org.AdminId)).Id;
        return await AssignedAsync(org, me, asset);
    }

    private static async Task<Guid> AssignedAsync(Loop.Org org, Guid employee, Guid? asset) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Job", siteId = org.Site, assetId = asset, priority = "High", type = "Corrective", assigneeIds = new[] { employee } })));

    private static async Task<Guid> CategoryAsync(HttpClient c, string code) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/asset-categories", new { code, name = code, isActive = true })));

    private static async Task<Guid> PumpAsync(HttpClient c, Guid site, Guid? category, string name, string? maker, string? model) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new
        {
            name, siteId = site, categoryId = category, manufacturer = maker, model, status = "Active", criticality = "High", warrantyType = "None",
        })));

    /// <summary>Finished work written straight to the database (0.31.0 history); <paramref name="codes"/> gives each job's symptom, cause and remedy.</summary>
    private Task AddDoneAsync(Loop.Org org, Guid site, Guid? asset, DateTimeOffset completed, Func<int, (Guid?, Guid?, Guid?)> codes, int count = 1) =>
        DbAsync(fx, db =>
        {
            for (var n = 0; n < count; n++)
            {
                var (symptom, cause, remedy) = codes(n);
                db.WorkOrders.Add(new WorkOrder
                {
                    TenantId = org.Tenant, Number = $"H-{Guid.NewGuid():N}"[..20], Title = "Coded work", TitleAr = "عمل", SiteId = site, AssetId = asset,
                    Status = WorkOrderStatus.Completed, CompletedAt = completed, SymptomId = symptom, FailureCodeId = cause, RemedyId = remedy,
                });
            }
            return db.SaveChangesAsync();
        });

    private Task<WorkOrder> WoAsync(Guid id) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.Id == id));

    private static object Completion(Guid? failureCodeId = null, Guid? remedyId = null) => failureCodeId is null && remedyId is null
        ? new { status = "Completed", completionNotes = "Done" }
        : new { status = "Completed", completionNotes = "Done", failureCodeId, remedyId };

    [SkippableFact]
    public async Task Phone_request_and_work_order_take_a_symptom()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s1 = await CodeAsync(org.Admin, "/api/symptoms", "S1");
        Assert.Equal("done", Status(await ActAsync(org.Admin, "request.create", new { title = "Phone leak", siteId = org.Site, symptomId = s1 })));
        Assert.Equal("done", Status(await ActAsync(org.Admin, "workorder.create", new { title = "Phone job", siteId = org.Site, symptomId = s1 })));
        var (request, work) = await DbAsync(fx, async db => (
            await db.WorkRequests.IgnoreQueryFilters().SingleAsync(r => r.TenantId == org.Tenant && r.Title == "Phone leak"),
            await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.TenantId == org.Tenant && w.Title == "Phone job")));
        Assert.Equal((s1, s1), (request.SymptomId!.Value, work.SymptomId!.Value));
    }

    [SkippableFact]
    public async Task Phone_completion_records_cause_and_remedy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (cause, remedy) = (await CodeAsync(org.Admin, "/api/failure-codes", "CXP1"), await CodeAsync(org.Admin, "/api/remedies", "R1"));
        var wo = await JobAsync(org);
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", Completion(cause, remedy), wo)));
        var w = await WoAsync(wo);
        Assert.Equal((cause, remedy), (w.FailureCodeId!.Value, w.RemedyId!.Value));
    }

    [SkippableFact]
    public async Task Old_phone_completion_keeps_codes_set_on_the_web()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (cause, remedy) = (await CodeAsync(org.Admin, "/api/failure-codes", "CXP2"), await CodeAsync(org.Admin, "/api/remedies", "R2"));
        var wo = await JobAsync(org);
        await DbAsync(fx, async db => { var w = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(x => x.Id == wo); w.FailureCodeId = cause; w.RemedyId = remedy; return await db.SaveChangesAsync(); });
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", Completion(), wo))); // a 0.13 phone sends neither
        var after = await WoAsync(wo);
        Assert.Equal((WorkOrderStatus.Completed, cause, remedy), (after.Status, after.FailureCodeId!.Value, after.RemedyId!.Value));
    }

    [SkippableFact]
    public async Task Phone_inactive_code_already_on_the_job_is_accepted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var remedy = await CodeAsync(org.Admin, "/api/remedies", "R3");
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "CXP3", active: false); // made inactive while the phone was offline
        var wo = await JobAsync(org);
        await DbAsync(fx, async db => { (await db.WorkOrders.IgnoreQueryFilters().SingleAsync(x => x.Id == wo)).RemedyId = remedy; return await db.SaveChangesAsync(); });
        await Ok(await org.Admin.PutAsJsonAsync($"/api/remedies/{remedy}", new { code = "R3", name = "R3 name", isActive = false }));
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", Completion(cause, remedy), wo)));
        var w = await WoAsync(wo);
        Assert.Equal((cause, remedy), (w.FailureCodeId!.Value, w.RemedyId!.Value));
    }

    [SkippableFact]
    public async Task Bundle_has_codes_and_pairs_for_my_sites()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s1 = await CodeAsync(org.Admin, "/api/symptoms", "S1");
        await CodeAsync(org.Admin, "/api/symptoms", "OLD", active: false);
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "CXP4");
        var remedy = await CodeAsync(org.Admin, "/api/remedies", "R4");
        var wo = await JobAsync(org);
        var done = await JobAsync(org);
        await DbAsync(fx, async db =>
        {
            (await db.WorkOrders.IgnoreQueryFilters().SingleAsync(x => x.Id == wo)).SymptomId = s1;
            var d = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(x => x.Id == done);
            d.SymptomId = s1; d.FailureCodeId = cause; d.RemedyId = remedy; d.Status = WorkOrderStatus.Completed; d.CompletedAt = DateTimeOffset.UtcNow.AddDays(-1);
            return await db.SaveChangesAsync();
        });
        var bundle = await Ok(await org.Admin.GetAsync("/api/tech/bundle"));
        Assert.Equal(["S1"], bundle.GetProperty("symptoms").EnumerateArray().Select(x => x.GetProperty("code").GetString()));
        Assert.Contains(bundle.GetProperty("remedies").EnumerateArray(), x => x.GetProperty("id").GetGuid() == remedy);
        var pair = bundle.GetProperty("codePairs").GetProperty("symptomCause").EnumerateArray().Single();
        Assert.Equal((s1, cause, 1), (pair.GetProperty("first").GetGuid(), pair.GetProperty("second").GetGuid(), pair.GetProperty("count").GetInt32()));
        var job = bundle.GetProperty("jobs").EnumerateArray().Single(j => Id(j) == wo);
        Assert.Equal(s1, job.GetProperty("symptomId").GetGuid());
    }

    [SkippableFact]
    public async Task Bundle_bytes_and_etag_are_the_same_for_the_same_data()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s1 = await CodeAsync(org.Admin, "/api/symptoms", "S1");
        var category = await CategoryAsync(org.Admin, "PMP");
        // Several assets, each with finished work, so the last jobs of more than one asset are in the bundle.
        for (var i = 0; i < 6; i++)
        {
            var pump = await PumpAsync(org.Admin, org.Site, category, $"Pump {i}", "Grundfos", $"CR{i % 3}");
            await AddDoneAsync(org, org.Site, pump, DateTimeOffset.UtcNow.AddDays(-5 - i), _ => (s1, null, null), count: 2);
            await JobAsync(org, pump);
        }
        async Task<(byte[] Bytes, string? ETag)> GetAsync()
        {
            var answer = await org.Admin.GetAsync("/api/tech/bundle");
            Assert.True(answer.IsSuccessStatusCode);
            return (await answer.Content.ReadAsByteArrayAsync(), answer.Headers.ETag?.Tag);
        }
        var (first, second) = (await GetAsync(), await GetAsync());
        Assert.NotNull(first.ETag);
        Assert.Equal(first.ETag, second.ETag);
        Assert.True(first.Bytes.AsSpan().SequenceEqual(second.Bytes), "The bundle's bytes changed between two builds over the same data.");
        Assert.Equal(6, JsonDocument.Parse(first.Bytes).RootElement.GetProperty("codeHistory").GetProperty("lastJobs").EnumerateObject().Count());
    }

    [SkippableFact]
    public async Task Bundle_carries_code_history_once_per_key()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s1 = await CodeAsync(org.Admin, "/api/symptoms", "S1");
        var category = await CategoryAsync(org.Admin, "PMP");
        var pump = await PumpAsync(org.Admin, org.Site, category, "Pump A", " Grundfos", "CR5 ");
        await AddDoneAsync(org, org.Site, pump, DateTimeOffset.UtcNow.AddDays(-5), _ => (s1, null, null), count: 2);
        var (first, second) = (await JobAsync(org, pump), await JobAsync(org, pump));

        var bundle = await Ok(await org.Admin.GetAsync("/api/tech/bundle"));
        var history = bundle.GetProperty("codeHistory");
        var modelKey = $"{category}|grundfos|cr5";
        Assert.Equal(pump.ToString(), Assert.Single(history.GetProperty("assets").EnumerateObject()).Name);
        Assert.Equal(modelKey, Assert.Single(history.GetProperty("models").EnumerateObject()).Name);
        Assert.Equal(category.ToString(), Assert.Single(history.GetProperty("categories").EnumerateObject()).Name);
        Assert.Equal(pump.ToString(), Assert.Single(history.GetProperty("lastJobs").EnumerateObject()).Name);
        var row = Assert.Single(history.GetProperty("assets").GetProperty(pump.ToString()).EnumerateArray());
        Assert.Equal((s1, 2), (row.GetProperty("symptomId").GetGuid(), row.GetProperty("count").GetInt32()));
        foreach (var id in new[] { first, second })
        {
            var key = bundle.GetProperty("jobs").EnumerateArray().Single(j => Id(j) == id).GetProperty("historyKey");
            Assert.Equal((pump, modelKey, category), (key.GetProperty("assetId").GetGuid(), key.GetProperty("modelKey").GetString(), key.GetProperty("categoryId").GetGuid()));
        }
    }

    /// <summary>
    /// The bundle's shared block, put together for each job as the phone does (its asset's, model's and category's rows and the organization's),
    /// equals <c>GET /work-orders/{id}/code-history</c> row for row for the same person: here a technician limited to one of two sites.
    /// </summary>
    [SkippableFact]
    public async Task Bundle_history_matches_the_endpoint()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var symptoms = new[] { await CodeAsync(org.Admin, "/api/symptoms", "S1"), await CodeAsync(org.Admin, "/api/symptoms", "S2"), await CodeAsync(org.Admin, "/api/symptoms", "S3") };
        var causes = new[] { await CodeAsync(org.Admin, "/api/failure-codes", "C1"), await CodeAsync(org.Admin, "/api/failure-codes", "C2") };
        var remedy = await CodeAsync(org.Admin, "/api/remedies", "R1");
        var (pumps, fans) = (await CategoryAsync(org.Admin, "PMP"), await CategoryAsync(org.Admin, "FAN"));
        var a = await PumpAsync(org.Admin, org.Site, pumps, "Pump A", "Grundfos", "CR5");
        var b = await PumpAsync(org.Admin, org.Site, pumps, "Pump B", "GRUNDFOS ", "cr5"); // the same model, in other case and spacing
        var c = await PumpAsync(org.Admin, org.Site, pumps, "Pump C", "KSB", "Etanorm"); // the same kind of asset, another model
        var hidden = await PumpAsync(org.Admin, other, pumps, "Pump D", "Grundfos", "CR5"); // at a site the technician can't see
        var fan = await PumpAsync(org.Admin, org.Site, fans, "Fan", null, null); // a category without maker or model
        var bare = await PumpAsync(org.Admin, org.Site, null, "Bare", "Grundfos", "CR5"); // no category: the asset tier only
        var now = DateTimeOffset.UtcNow;
        (Guid?, Guid?, Guid?) Mix(int n) => (symptoms[n % 3], n % 4 == 0 ? null : causes[n % 2], n % 5 == 0 ? remedy : null);
        // 205 jobs finished at one moment: the 200 cap is cut by the jobs' ids, which the bundle and the endpoint must agree on.
        await AddDoneAsync(org, org.Site, a, now.AddDays(-20), Mix, count: 205);
        await AddDoneAsync(org, org.Site, b, now.AddDays(-2), n => Mix(n + 1), count: 4);
        await AddDoneAsync(org, org.Site, c, now.AddDays(-3), n => Mix(n + 2), count: 3);
        await AddDoneAsync(org, other, hidden, now.AddDays(-1), Mix, count: 6);
        await AddDoneAsync(org, other, a, now.AddDays(-1), n => Mix(n + 3), count: 2); // on a visible asset, but at the other site
        await AddDoneAsync(org, org.Site, fan, now.AddDays(-4), n => Mix(n + 4), count: 3);
        await AddDoneAsync(org, org.Site, bare, now.AddDays(-6), n => Mix(n + 5), count: 2);
        await AddDoneAsync(org, org.Site, null, now.AddDays(-7), n => Mix(n + 6), count: 3);
        await AddDoneAsync(org, org.Site, a, now.AddYears(-3).AddDays(-5), Mix, count: 4); // older than the window

        var tech = await UserAsync(fx, org.Admin, "Technician", [org.Site]);
        var employee = (await EmployeeAsync(org.Admin, $"TC{Guid.NewGuid():N}"[..8], userId: tech.Id)).Id;
        var jobs = new List<Guid>();
        foreach (var asset in new Guid?[] { a, a, b, c, fan, bare, null }) jobs.Add(await AssignedAsync(org, employee, asset));

        var bundle = await Ok(await tech.Client.GetAsync("/api/tech/bundle"));
        var history = bundle.GetProperty("codeHistory");
        static List<string> Rows(JsonElement list) => list.EnumerateArray().Select(r => r.GetRawText()).ToList();
        List<string> Keyed(JsonElement key, string name, string map) =>
            key.GetProperty(name) is { ValueKind: JsonValueKind.String } k && history.GetProperty(map).TryGetProperty(k.GetString()!, out var rows) ? Rows(rows) : [];
        foreach (var id in jobs)
        {
            var key = bundle.GetProperty("jobs").EnumerateArray().Single(j => Id(j) == id).GetProperty("historyKey");
            var endpoint = await Ok(await tech.Client.GetAsync($"/api/work-orders/{id}/code-history"));
            Assert.Equal(Rows(endpoint.GetProperty("asset")), Keyed(key, "assetId", "assets"));
            Assert.Equal(Rows(endpoint.GetProperty("model")), Keyed(key, "modelKey", "models"));
            Assert.Equal(Rows(endpoint.GetProperty("category")), Keyed(key, "categoryId", "categories"));
            Assert.Equal(Rows(endpoint.GetProperty("organization")), Rows(history.GetProperty("organization")));
            Assert.Equal(Rows(endpoint.GetProperty("lastJobs")), Keyed(key, "assetId", "lastJobs"));
        }

        // Not a match of empty lists: the cap cuts the asset, model and category tiers, and the other site is left out.
        static int Total(JsonElement rows) => rows.EnumerateArray().Sum(r => r.GetProperty("count").GetInt32());
        Assert.Equal(200, Total(history.GetProperty("assets").GetProperty(a.ToString())));
        Assert.Equal(200, Total(history.GetProperty("models").GetProperty($"{pumps}|grundfos|cr5")));
        Assert.Equal(200, Total(history.GetProperty("categories").GetProperty(pumps.ToString())));
        Assert.Equal(3, history.GetProperty("lastJobs").GetProperty(a.ToString()).GetArrayLength());
        Assert.False(history.GetProperty("assets").TryGetProperty(hidden.ToString(), out _));
        var none = bundle.GetProperty("jobs").EnumerateArray().Single(j => Id(j) == jobs[^1]).GetProperty("historyKey");
        Assert.All(new[] { "assetId", "modelKey", "categoryId" }, k => Assert.Equal(JsonValueKind.Null, none.GetProperty(k).ValueKind));
    }

    [SkippableFact]
    public async Task Completion_rules_carry_required_codes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await JobAsync(org);
        async Task<JsonElement> Rules() => (await Ok(await org.Admin.GetAsync("/api/tech/bundle"))).GetProperty("completionRules");
        static (bool, bool, bool, string, bool) Shape(JsonElement r) => (r.GetProperty("symptom").GetBoolean(), r.GetProperty("cause").GetBoolean(), r.GetProperty("remedy").GetBoolean(),
            string.Join(",", r.GetProperty("workTypes").EnumerateArray().Select(t => t.GetString())), r.GetProperty("whenAssetWasDown").GetBoolean());

        // An organization with only the older flag: cause on breakdowns, also under the old name for phones still running an older copy.
        await TestSettings.SetSettingsAsync(org.Admin, x => x["requireFailureCodeForBreakdowns"] = true);
        var old = await Rules();
        Assert.True(old.GetProperty("failureCodeOnBreakdown").GetBoolean());
        Assert.Equal((false, true, false, "Breakdown", false), Shape(old.GetProperty("requiredCodes")));

        await TestSettings.SetSettingsAsync(org.Admin, x => x["requiredCodes"] = new System.Text.Json.Nodes.JsonObject
        {
            ["symptom"] = true, ["cause"] = false, ["remedy"] = true, ["whenAssetWasDown"] = true,
            ["workTypes"] = new System.Text.Json.Nodes.JsonArray("Corrective", "Breakdown"),
        });
        var rules = await Rules();
        Assert.False(rules.GetProperty("failureCodeOnBreakdown").GetBoolean());
        Assert.Equal((true, false, true, "Corrective,Breakdown", true), Shape(rules.GetProperty("requiredCodes")));
    }
}
