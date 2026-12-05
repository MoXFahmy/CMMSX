using System.Diagnostics;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.39.0: the manual readings' own monthly pool, a cut-off answer as a clean failure, long asks with their own whole-call limit, the API's
/// status on a refused request and the category on the call log. Run through the service, as the FMEA worker will.
/// </summary>
public class AiManualsTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private async Task<Loop.Org> SetupAsync(int? manualLimit = null)
    {
        fx.Ai.Reset();
        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer("{}"));
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => { s["aiEnabled"] = true; s["aiManualLimit"] = manualLimit; }));
        return org;
    }

    private static AiAsk Ask(AiFeature feature, TimeSpan? timeout = null) =>
        new(feature, "Read the manual", "", "manual", new JsonObject(), AiEffort.Medium, 32000, Timeout: timeout);

    /// <summary>One call through the service; <paramref name="options"/> replaces the server's AI settings when given.</summary>
    private async Task<AiRun> RunAsync(Loop.Org org, AiFeature feature, AiAsk? ask = null, AiOptions? options = null, Guid? category = null)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var ctx = new FixedTenantContext(org.Tenant, null, "Reader");
        await using var db = new CmmsDbContext(dbOptions, ctx);
        var ai = new AiService(db, ctx, fx.Ai, options is null ? scope.ServiceProvider.GetRequiredService<IOptions<AiOptions>>() : Options.Create(options),
            NullLogger<AiService>.Instance);
        return await ai.RunAsync(feature, null, null, null, ask ?? Ask(feature), CancellationToken.None, assetCategoryId: category);
    }

    private Task<List<AiCall>> CallsAsync(Loop.Org org) =>
        DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().Where(c => c.TenantId == org.Tenant).OrderBy(c => c.CreatedAt).ToListAsync());

    private Task AddCallAsync(Loop.Org org, AiFeature feature, AiResult result, DateTimeOffset at, decimal cost = 0m) => DbAsync(fx, async db =>
    {
        db.AiCalls.Add(new AiCall { TenantId = org.Tenant, UserName = "Seed", Model = "m", Feature = feature, Result = result, EstimatedCost = cost, CreatedAt = at });
        return await db.SaveChangesAsync();
    });

    private static async Task<System.Text.Json.JsonElement> ManualsAsync(Loop.Org org) => (await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("manuals");

    [SkippableFact]
    public async Task Cut_off_answer_fails_without_using_the_allowance()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var reply = new AiReply(false, null, "claude-opus-5-5", 5000, 32000, 100, 200, CutOff: true);
        fx.Ai.Responder = _ => Task.FromResult(reply);
        var problem = await Assert.ThrowsAsync<AiProblem>(() => RunAsync(org, AiFeature.FmeaDraft));
        Assert.Equal((502, AiService.CutOffText, true), (problem.Status, problem.Message, problem.CutOff));
        // Final review I1: the service's text is neutral (any feature; no "try again", as a cut-off isn't counted); only a manual reading's proposal
        // speaks of the manual. Both have Arabic.
        Assert.Equal("The AI answer was too long and was cut off.", AiService.CutOffText);
        Assert.Equal("The AI answer was cut off. Try again, or use a shorter part of the manual.", AiService.ManualCutOffText);
        Assert.NotEqual(AiService.CutOffText, Translator.T(AiService.CutOffText, "ar"));
        Assert.NotEqual(AiService.ManualCutOffText, Translator.T(AiService.ManualCutOffText, "ar"));
        var call = Assert.Single(await CallsAsync(org));
        Assert.Equal(call.Id, problem.CallId);
        Assert.Equal(AiResult.Failed, call.Result);
        // The API billed the tokens, so they and their cost stay on the row.
        Assert.Equal((5000, 32000, 100, 200), (call.InputTokens, call.OutputTokens, call.CacheReadTokens, call.CacheWriteTokens));
        Assert.Equal(AiService.Cost(reply, fx.Factory!.Services.GetRequiredService<IOptions<AiOptions>>().Value), call.EstimatedCost);
        Assert.True(call.EstimatedCost > 0);
        Assert.Equal(0, (await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("used").GetInt32());

        // The same in the manuals pool: nothing used.
        await Assert.ThrowsAsync<AiProblem>(() => RunAsync(org, AiFeature.ManualReading));
        Assert.Equal(0, (await ManualsAsync(org)).GetProperty("used").GetInt32());
    }

    [SkippableFact]
    public async Task Manual_readings_switched_off_at_run_time_answer_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync(manualLimit: 0);
        var problem = await Assert.ThrowsAsync<AiProblem>(() => RunAsync(org, AiFeature.ManualReading));
        Assert.Equal((409, AiService.ManualsOff), (problem.Status, problem.Message));
        Assert.Equal("Manual readings are off for this organization.", AiService.ManualsOff);
        Assert.Empty(fx.Ai.Asks);
        Assert.Empty(await CallsAsync(org));
        await RunAsync(org, AiFeature.FmeaDraft); // the shared pool is not switched off with it
    }

    [SkippableFact]
    public async Task Manual_readings_have_their_own_pool()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync(manualLimit: 1);
        await RunAsync(org, AiFeature.ManualReading);
        var status = await AiSettingsTests.StatusAsync(org.Admin);
        Assert.Equal(1, status.GetProperty("manuals").GetProperty("used").GetInt32());
        Assert.Equal(0, status.GetProperty("used").GetInt32());
        Assert.False(status.GetProperty("manuals").GetProperty("available").GetBoolean());

        var problem = await Assert.ThrowsAsync<AiProblem>(() => RunAsync(org, AiFeature.ManualReading));
        Assert.Equal(429, problem.Status);
        Assert.StartsWith("This month's manual readings (1) are used up. They renew on ", problem.Message);
        Assert.Single(fx.Ai.Asks);
        Assert.Equal([AiResult.Answered, AiResult.OverLimit], (await CallsAsync(org)).Select(c => c.Result));

        // Drafts count against the shared pool, so they still go ahead; nameplate readings are a pool of their own too.
        await RunAsync(org, AiFeature.FmeaDraft);
        await RunAsync(org, AiFeature.Nameplate);
        status = await AiSettingsTests.StatusAsync(org.Admin);
        Assert.Equal((1, 1, 1), (status.GetProperty("used").GetInt32(), status.GetProperty("manuals").GetProperty("used").GetInt32(),
            status.GetProperty("readings").GetProperty("used").GetInt32()));
    }

    [SkippableFact]
    public async Task Manual_limit_zero_switches_readings_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var manuals = await ManualsAsync(org);
        Assert.True(manuals.GetProperty("available").GetBoolean());
        Assert.Equal((20, 20), (manuals.GetProperty("ceiling").GetInt32(), manuals.GetProperty("limit").GetInt32()));
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiManualLimit"] = 0));
        manuals = await ManualsAsync(org);
        Assert.False(manuals.GetProperty("available").GetBoolean());
        Assert.Equal(0, manuals.GetProperty("limit").GetInt32());
    }

    [SkippableFact]
    public async Task Pending_manual_place_counts_for_15_minutes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var now = DateTimeOffset.UtcNow;
        await AddCallAsync(org, AiFeature.ManualReading, AiResult.Pending, now.AddMinutes(-10));
        await AddCallAsync(org, AiFeature.ManualReading, AiResult.Pending, now.AddMinutes(-16));
        await AddCallAsync(org, AiFeature.Report, AiResult.Pending, now.AddMinutes(-10));
        var status = await AiSettingsTests.StatusAsync(org.Admin);
        Assert.Equal(1, status.GetProperty("manuals").GetProperty("used").GetInt32());
        Assert.Equal(0, status.GetProperty("used").GetInt32());
        Assert.Equal(TimeSpan.FromMinutes(15), AiService.ManualPendingCounts);
        Assert.Equal(TimeSpan.FromMinutes(5), AiService.PendingCounts);
    }

    [SkippableFact]
    public async Task Long_ask_uses_its_own_time_limit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        fx.Ai.TokenResponder = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return FakeAiClient.Answer("{}");
        };
        var watch = Stopwatch.StartNew();
        var problem = await Assert.ThrowsAsync<AiProblem>(() =>
            RunAsync(org, AiFeature.FmeaDraft, Ask(AiFeature.FmeaDraft, TimeSpan.FromSeconds(1)), new AiOptions { TimeoutSeconds = 30 }));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.Equal((502, AiService.NoAnswer, false), (problem.Status, problem.Message, problem.CutOff));
        Assert.Equal(AiResult.Failed, Assert.Single(await CallsAsync(org)).Result);
    }

    [SkippableFact]
    public async Task Ai_call_keeps_its_category()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var category = Guid.NewGuid();
        var run = await RunAsync(org, AiFeature.FmeaDraft, category: category);
        await RunAsync(org, AiFeature.Report);
        var calls = await CallsAsync(org);
        Assert.Equal(category, calls.Single(c => c.Id == run.CallId).AssetCategoryId);
        Assert.Null(calls.Single(c => c.Id != run.CallId).AssetCategoryId);
    }

    [SkippableFact]
    public async Task Refused_request_keeps_the_api_status()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        fx.Ai.Responder = _ => throw new AiRequestRefusedException("Claude's API refused the request.", apiStatus: 413, apiMessage: "request too large");
        var problem = await Assert.ThrowsAsync<AiProblem>(() => RunAsync(org, AiFeature.ManualReading));
        Assert.Equal((502, true, 413, "request too large"), (problem.Status, problem.RequestRefused, problem.ApiStatus, problem.ApiMessage));
        Assert.Equal(AiResult.Failed, Assert.Single(await CallsAsync(org)).Result);

        // Claude not answering is no refusal and carries no status.
        fx.Ai.Responder = _ => throw new AiUnavailableException("network");
        problem = await Assert.ThrowsAsync<AiProblem>(() => RunAsync(org, AiFeature.ManualReading));
        Assert.Equal((false, null, null), (problem.RequestRefused, problem.ApiStatus, problem.ApiMessage));
    }

    [SkippableFact]
    public async Task Manual_limit_above_the_ceiling_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var over = await Bad(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiManualLimit"] = 21));
        Assert.Contains("settings.aiManualLimit", over);
        Assert.Contains("The limit can be at most 20 a month.", over);
        var below = await Bad(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiManualLimit"] = -1));
        Assert.Contains("settings.aiManualLimit", below);
        Assert.Contains("The limit can't be below 0.", below);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiManualLimit"] = 20));
        Assert.Equal(20, (await Ok(await org.Admin.GetAsync("/api/settings"))).GetProperty("settings").GetProperty("aiManualLimit").GetInt32());
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiManualLimit"] = 5));
        Assert.Equal(5, (await ManualsAsync(org)).GetProperty("limit").GetInt32());
    }

    [SkippableFact]
    public async Task Status_lists_the_manuals_pool()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var manuals = await ManualsAsync(org);
        Assert.Equal(20, manuals.GetProperty("ceiling").GetInt32());
        Assert.Equal(20, manuals.GetProperty("limit").GetInt32());
        Assert.Equal(0, manuals.GetProperty("used").GetInt32());
        Assert.False(manuals.GetProperty("available").GetBoolean()); // AI is off for a new organization
        Assert.Equal((await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("renewsOn").GetString(), manuals.GetProperty("renewsOn").GetString());
    }

    [SkippableFact]
    public async Task Usage_summary_has_a_manuals_line()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync(manualLimit: 10);
        var now = DateTimeOffset.UtcNow;
        await AddCallAsync(org, AiFeature.ManualReading, AiResult.Answered, now, 0.5m);
        await AddCallAsync(org, AiFeature.ManualReading, AiResult.Failed, now, 0.25m); // a cut-off answer: billed, not counted
        await AddCallAsync(org, AiFeature.FmeaDraft, AiResult.Answered, now, 0.1m);
        var u = await Ok(await org.Admin.GetAsync("/api/ai/usage"));
        var manuals = u.GetProperty("manuals");
        Assert.Equal((10, 20, 1), (manuals.GetProperty("limit").GetInt32(), manuals.GetProperty("ceiling").GetInt32(), manuals.GetProperty("used").GetInt32()));
        Assert.Equal(0.75m, manuals.GetProperty("cost").GetDecimal());
        Assert.Equal(1, u.GetProperty("used").GetInt32()); // the shared line counts the draft only
    }
}
