using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Ai;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>The AI report (0.15.0): the technician's notes become the completion report's fields, from what the organization has.</summary>
public class AiReportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    public sealed record Job(Loop.Org Org, Guid Wo, Guid P1, Guid P2, string P1No, string P2No, Guid Symptom, Guid Cause, Guid Remedy, string TechEmail);

    public static async Task<Guid> CodeAsync(HttpClient c, string path, string code, string name, bool active = true) =>
        Id(await Ok(await c.PostAsJsonAsync(path, new { code, name, isActive = active })));

    public static async Task<Guid> PartAsync(HttpClient c, string no, string name) => Id(await Ok(await c.PostAsJsonAsync("/api/parts", new
    {
        partNumber = no, name, unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false, levels = Array.Empty<object>(),
    })));

    /// <summary>An organization with AI on and a work order on a categorised pump: one planned part, one spare part on the asset, codes and a technician.</summary>
    public async Task<Job> JobAsync()
    {
        fx.Ai.Reset();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = true));
        var category = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "PMPX", name = "Pumps", isActive = true })));
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            name = "Pump 1", siteId = org.Site, categoryId = category, manufacturer = "Grundfos", model = "CR5", status = "Active", criticality = "High", warrantyType = "None",
        })));
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var (p1No, p2No) = ($"SEAL-{tag}", $"BRG-{tag}");
        var p1 = await PartAsync(org.Admin, p1No, "Mechanical seal");
        var p2 = await PartAsync(org.Admin, p2No, "Bearing");
        await Ok(await org.Admin.PutAsJsonAsync($"/api/assets/{asset}/parts", new[] { new { partId = p2, quantity = 1m, note = (string?)null } }));
        var tech = await EmployeeAsync(org.Admin, $"T{tag}");
        var symptom = await CodeAsync(org.Admin, "/api/symptoms", "SYX", "Leaking");
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "CXA", "Worn seal");
        var remedy = await CodeAsync(org.Admin, "/api/remedies", "RMX", "Replaced");
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Pump leaking", description = "Water under the pump", type = "Corrective", priority = "High", siteId = org.Site, assetId = asset, assigneeIds = new[] { tech.Id },
        })));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = p1, quantity = 2m }));
        return new Job(org, wo, p1, p2, p1No, p2No, symptom, cause, remedy, tech.Email);
    }

    public static Task<HttpResponseMessage> ReportAsync(HttpClient c, Guid wo, string notes) =>
        c.PostAsJsonAsync("/api/ai/report", new { workOrderId = wo, notes });

    private void Answer(object json) => fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer(JsonSerializer.Serialize(json)));

    [SkippableFact]
    public async Task Report_fills_fields_from_the_answer()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        Answer(new
        {
            workDone = "Replaced the seal", causeDetails = "Seal worn", symptomCode = "SYX", causeCode = "CXA", remedyCode = "RMX", hours = 1.5,
            parts = new[] { new { partNumber = j.P1No, quantity = 2m }, new { partNumber = j.P2No, quantity = 1m } },
        });
        var r = await Ok(await ReportAsync(j.Org.Admin, j.Wo, "changed the seal, bearing too, took an hour and a half"));
        Assert.Equal("Replaced the seal", r.GetProperty("workDone").GetString());
        Assert.Equal("Seal worn", r.GetProperty("causeDetails").GetString());
        Assert.Equal((j.Symptom, "SYX"), (r.GetProperty("symptom").GetProperty("id").GetGuid(), r.GetProperty("symptom").GetProperty("code").GetString()));
        Assert.Equal(j.Cause, r.GetProperty("cause").GetProperty("id").GetGuid());
        Assert.Equal(j.Remedy, r.GetProperty("remedy").GetProperty("id").GetGuid());
        Assert.Equal(1.5m, r.GetProperty("hours").GetDecimal());
        var parts = r.GetProperty("parts").EnumerateArray().ToList();
        Assert.Equal([(j.P1, "Mechanical seal", 2m), (j.P2, "Bearing", 1m)],
            parts.Select(p => (p.GetProperty("partId").GetGuid(), p.GetProperty("name").GetString(), p.GetProperty("quantity").GetDecimal())));
        var call = Assert.Single(await DbAsync(fx, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.AiCalls).Where(c => c.TenantId == j.Org.Tenant))));
        Assert.Equal((FourC.Cmms.Core.Ai.AiFeature.Report, FourC.Cmms.Core.Ai.AiResult.Answered, (Guid?)j.Wo), (call.Feature, call.Result, call.WorkOrderId));
        Assert.True(call.EstimatedCost > 0);
        Assert.Equal("Admin", call.UserName);
    }

    [SkippableFact]
    public async Task Report_drops_codes_and_parts_not_offered()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        await CodeAsync(j.Org.Admin, "/api/failure-codes", "CXI", "Old cause", active: false);
        var other = await OrgAsync(fx, emailOn: false);
        await CodeAsync(other.Admin, "/api/remedies", "RMO", "Elsewhere");
        Answer(new
        {
            workDone = "Done", causeDetails = (string?)null, symptomCode = "NOPE", causeCode = "CXI", remedyCode = "RMO", hours = 30,
            parts = new[] { new { partNumber = "NOT-A-PART", quantity = 1m }, new { partNumber = j.P1No, quantity = 0m }, new { partNumber = j.P2No, quantity = 1m }, new { partNumber = j.P2No, quantity = 5m } },
        });
        var r = await Ok(await ReportAsync(j.Org.Admin, j.Wo, "did it"));
        Assert.Equal(JsonValueKind.Null, r.GetProperty("symptom").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("cause").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("remedy").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("hours").ValueKind);
        var part = Assert.Single(r.GetProperty("parts").EnumerateArray());
        Assert.Equal((j.P2, 1m), (part.GetProperty("partId").GetGuid(), part.GetProperty("quantity").GetDecimal()));
    }

    [SkippableFact]
    public async Task Report_prompt_lists_offered_codes_and_parts_and_no_people()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        await CodeAsync(j.Org.Admin, "/api/failure-codes", "CXI", "Old cause", active: false);
        Answer(new { workDone = "x", causeDetails = (string?)null, symptomCode = (string?)null, causeCode = (string?)null, remedyCode = (string?)null, hours = (decimal?)null, parts = Array.Empty<object>() });
        await Ok(await ReportAsync(j.Org.Admin, j.Wo, "seal was leaking, replaced it"));
        var ask = Assert.Single(fx.Ai.Asks);
        Assert.Equal(FourC.Cmms.Core.Ai.AiFeature.Report, ask.Feature);
        Assert.Equal(AiEffort.Low, ask.Effort);
        Assert.Contains("SYX — Leaking", ask.SharedContext);
        Assert.Contains("CXA — Worn seal", ask.SharedContext);
        Assert.Contains("RMX — Replaced", ask.SharedContext);
        Assert.DoesNotContain("CXI", ask.SharedContext);
        Assert.Contains(j.P1No, ask.Prompt);
        Assert.Contains(j.P2No, ask.Prompt);
        Assert.Contains("seal was leaking, replaced it", ask.Prompt);
        Assert.Contains("Grundfos", ask.Prompt);
        Assert.DoesNotContain("Tech T", ask.Prompt);
        Assert.DoesNotContain(j.TechEmail, ask.Prompt);
        Assert.DoesNotContain(j.Org.AdminEmail, ask.Prompt);
    }

    /// <summary>Finished work on the work order's asset, written straight to the database, newest last; returns the numbers in that order.</summary>
    private async Task<List<string>> PastJobsAsync(Job j, int count, Guid? symptom, Guid? cause, Guid? remedy)
    {
        var numbers = new List<string>();
        await DbAsync(fx, async db =>
        {
            var asset = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.WorkOrders).Where(w => w.Id == j.Wo).Select(w => w.AssetId));
            for (var n = 0; n < count; n++)
            {
                var number = $"PAST-{Guid.NewGuid():N}"[..16];
                numbers.Add(number);
                db.WorkOrders.Add(new FourC.Cmms.Core.Work.WorkOrder
                {
                    TenantId = j.Org.Tenant, Number = number, Title = "Past job", SiteId = j.Org.Site, AssetId = asset,
                    Status = FourC.Cmms.Core.Work.WorkOrderStatus.Completed, CompletedAt = DateTimeOffset.UtcNow.AddDays(-(count - n) * 5),
                    SymptomId = symptom, FailureCodeId = cause, RemedyId = remedy,
                });
            }
            return await db.SaveChangesAsync();
        });
        return numbers;
    }

    private static readonly object NoCodes = new { workDone = "x", causeDetails = (string?)null, symptomCode = (string?)null, causeCode = (string?)null, remedyCode = (string?)null, hours = (decimal?)null, parts = Array.Empty<object>() };

    [SkippableFact]
    public async Task Prompt_carries_past_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        var numbers = await PastJobsAsync(j, 4, j.Symptom, j.Cause, j.Remedy);
        Answer(NoCodes);
        await Ok(await ReportAsync(j.Org.Admin, j.Wo, "replaced the seal"));
        var prompt = Assert.Single(fx.Ai.Asks).Prompt;
        Assert.Contains("Past work on this asset", prompt);
        Assert.Contains($"""
            Past work on this asset:
            Symptoms (from asset history):
            SYX — Leaking: 4 of 4
            Causes (from asset history):
            CXA — Worn seal: 4 of 4
            Remedies (from asset history):
            RMX — Replaced: 4 of 4
            Last jobs on this asset (number: symptom / cause / remedy):
            {numbers[^1]}: SYX / CXA / RMX
            {numbers[^2]}: SYX / CXA / RMX
            {numbers[^3]}: SYX / CXA / RMX
            """.Replace("\r\n", "\n"), prompt);
        Assert.DoesNotContain(numbers[0], prompt);
        Assert.DoesNotContain(j.TechEmail, prompt);
    }

    [SkippableFact]
    public async Task Prompt_says_when_there_is_no_past_work()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        Answer(NoCodes);
        await Ok(await ReportAsync(j.Org.Admin, j.Wo, "replaced the seal"));
        Assert.Contains("Past work on this asset:\n(no past work)", Assert.Single(fx.Ai.Asks).Prompt);
    }

    [SkippableFact]
    public async Task Confidence_is_returned_per_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        Answer(new { workDone = "x", causeDetails = (string?)null, symptomCode = "SYX", causeCode = "CXA", remedyCode = (string?)null, symptomConfidence = "high", causeConfidence = "LOW", remedyConfidence = "high", hours = (decimal?)null, parts = Array.Empty<object>() });
        var r = await Ok(await ReportAsync(j.Org.Admin, j.Wo, "seal leaking"));
        Assert.Equal("high", r.GetProperty("symptomConfidence").GetString());
        Assert.Equal("low", r.GetProperty("causeConfidence").GetString());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("remedyConfidence").ValueKind); // a confidence for a code that came back null
        var schema = Assert.Single(fx.Ai.Asks).Schema.ToJsonString();
        Assert.Contains("symptomConfidence", schema);
        Assert.Contains("\"enum\":[\"low\",\"medium\",\"high\"]", schema);
    }

    [SkippableFact]
    public async Task Unknown_confidence_becomes_null()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        Answer(new { workDone = "x", causeDetails = (string?)null, symptomCode = "SYX", causeCode = "CXA", remedyCode = "RMX", symptomConfidence = "certain", causeConfidence = "", remedyConfidence = (string?)null, hours = (decimal?)null, parts = Array.Empty<object>() });
        var r = await Ok(await ReportAsync(j.Org.Admin, j.Wo, "seal leaking"));
        foreach (var f in new[] { "symptomConfidence", "causeConfidence", "remedyConfidence" }) Assert.Equal(JsonValueKind.Null, r.GetProperty(f).ValueKind);
    }

    [SkippableFact]
    public async Task Report_validates_notes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        Assert.Contains("Type or dictate some notes first.", await Bad(await ReportAsync(j.Org.Admin, j.Wo, "  ")));
        Assert.Contains("Notes can be at most 8,000 characters.", await Bad(await ReportAsync(j.Org.Admin, j.Wo, new string('a', 8001))));
        Assert.Empty(fx.Ai.Asks);
        Assert.Equal(HttpStatusCode.NotFound, (await ReportAsync(j.Org.Admin, Guid.NewGuid(), "notes")).StatusCode);
    }

    [SkippableFact]
    public async Task Report_refusal_counts_and_says_so()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        fx.Ai.Responder = _ => Task.FromResult(new AiReply(true, null, "claude-opus-5-5", 100, 5, 0, 0));
        var r = await ReportAsync(j.Org.Admin, j.Wo, "notes");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Contains("The AI assistant couldn't help with these notes.", await r.Content.ReadAsStringAsync());
        Assert.Equal(1, (await AiSettingsTests.StatusAsync(j.Org.Admin)).GetProperty("used").GetInt32());
    }

    [SkippableFact]
    public async Task Completion_sets_symptom_when_given()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var j = await JobAsync();
        await Ok(await j.Org.Admin.PostAsJsonAsync($"/api/work-orders/{j.Wo}/status", new { status = "Completed", completionNotes = "Done", symptomId = j.Symptom }));
        Assert.Equal(j.Symptom, (await Ok(await j.Org.Admin.GetAsync($"/api/work-orders/{j.Wo}"))).GetProperty("symptomId").GetGuid());

        var other = await CodeAsync(j.Org.Admin, "/api/symptoms", "SYO", "Noisy");
        var wo = Id(await Ok(await j.Org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Noise", type = "Corrective", priority = "Low", siteId = j.Org.Site, symptomId = other })));
        await Ok(await j.Org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Completed", completionNotes = "Done" }));
        Assert.Equal(other, (await Ok(await j.Org.Admin.GetAsync($"/api/work-orders/{wo}"))).GetProperty("symptomId").GetGuid());
    }

    [SkippableFact]
    public async Task Bundle_says_when_ai_is_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        fx.Ai.Reset();
        var org = await OrgAsync(fx, emailOn: false);
        await EmployeeAsync(org.Admin, $"B{Guid.NewGuid():N}"[..8], userId: org.AdminId);
        async Task<bool> Enabled() => (await Ok(await org.Admin.GetAsync("/api/tech/bundle"))).GetProperty("ai").GetProperty("enabled").GetBoolean();
        Assert.False(await Enabled());
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = true));
        Assert.True(await Enabled());
        try
        {
            fx.Ai.Configured = false;
            Assert.False(await Enabled());
        }
        finally { fx.Ai.Configured = true; }
    }
}
