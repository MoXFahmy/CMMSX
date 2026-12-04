using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>The nameplate readings' own allowance and the mains frequency (0.32.0): two pools that never count each other.</summary>
public class AiPoolTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Answer = """{"workDone":"Done","causeDetails":null,"symptomCode":null,"causeCode":null,"remedyCode":null,"hours":null,"parts":[]}""";

    private async Task<(Loop.Org Org, Guid Wo)> SetupAsync(int? sharedLimit = null, int? readingsLimit = null)
    {
        fx.Ai.Reset();
        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer(Answer));
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => { s["aiEnabled"] = true; s["aiMonthlyLimit"] = sharedLimit; s["aiNameplateLimit"] = readingsLimit; }));
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Leak", type = "Corrective", priority = "High", siteId = org.Site })));
        return (org, wo);
    }

    /// <summary>One nameplate call, run through the service as the readings worker will (no endpoint reads plates yet).</summary>
    private async Task<AiRun> ReadAsync(Loop.Org org)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        await using var db = new CmmsDbContext(options, new FixedTenantContext(org.Tenant, null, "Reader"));
        var ai = new AiService(db, new FixedTenantContext(org.Tenant, null, "Reader"), fx.Ai,
            scope.ServiceProvider.GetRequiredService<IOptions<AiOptions>>(), NullLogger<AiService>.Instance);
        var ask = new AiAsk(AiFeature.Nameplate, "Read the plate", "", "plate", new System.Text.Json.Nodes.JsonObject(), AiEffort.Low, 1000);
        return await ai.RunAsync(AiFeature.Nameplate, null, null, partId: null, ask, CancellationToken.None);
    }

    private Task AddCallAsync(Loop.Org org, AiFeature feature, AiResult result, decimal cost = 0m) => DbAsync(fx, async db =>
    {
        db.AiCalls.Add(new AiCall { TenantId = org.Tenant, UserName = "Seed", Model = "m", Feature = feature, Result = result, EstimatedCost = cost, CreatedAt = DateTimeOffset.UtcNow });
        return await db.SaveChangesAsync();
    });

    [SkippableFact]
    public async Task Readings_do_not_count_in_the_shared_allowance()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, wo) = await SetupAsync(sharedLimit: 1);
        for (var i = 0; i < 3; i++) await ReadAsync(org);
        var status = await AiSettingsTests.StatusAsync(org.Admin);
        Assert.Equal(0, status.GetProperty("used").GetInt32());
        Assert.Equal(3, status.GetProperty("readings").GetProperty("used").GetInt32());
        await Ok(await AiReportTests.ReportAsync(org.Admin, wo, "replaced the seal"));
        Assert.Equal(1, (await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("used").GetInt32());
    }

    [SkippableFact]
    public async Task Shared_calls_do_not_count_in_readings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, wo) = await SetupAsync(readingsLimit: 1);
        await Ok(await AiReportTests.ReportAsync(org.Admin, wo, "replaced the seal"));
        await AddCallAsync(org, AiFeature.Diagnosis, AiResult.Answered);
        var readings = (await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("readings");
        Assert.Equal(0, readings.GetProperty("used").GetInt32());
        Assert.True(readings.GetProperty("available").GetBoolean());
        await ReadAsync(org); // the one reading is still allowed
    }

    [SkippableFact]
    public async Task Readings_limit_zero_is_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, _) = await SetupAsync(readingsLimit: 0);
        var problem = await Assert.ThrowsAsync<AiProblem>(() => ReadAsync(org));
        Assert.Equal((409, AiService.ReadingsOff), (problem.Status, problem.Message));
        Assert.Empty(fx.Ai.Asks);
        var readings = (await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("readings");
        Assert.False(readings.GetProperty("available").GetBoolean());
        Assert.Equal(0, readings.GetProperty("limit").GetInt32());
    }

    [SkippableFact]
    public async Task Readings_need_ai_switched_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, _) = await SetupAsync();
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = false));
        Assert.Equal(409, (await Assert.ThrowsAsync<AiProblem>(() => ReadAsync(org))).Status);
        Assert.False((await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("readings").GetProperty("available").GetBoolean());
    }

    [SkippableFact]
    public async Task Readings_used_up_is_429()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, _) = await SetupAsync(readingsLimit: 2);
        await ReadAsync(org);
        await ReadAsync(org);
        var problem = await Assert.ThrowsAsync<AiProblem>(() => ReadAsync(org));
        Assert.Equal(429, problem.Status);
        Assert.StartsWith("This month's nameplate readings (2) are used up. They renew on ", problem.Message);
        Assert.Equal(2, fx.Ai.Asks.Count);
        var calls = await DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().Where(c => c.TenantId == org.Tenant).OrderBy(c => c.CreatedAt).Select(c => c.Result).ToListAsync());
        Assert.Equal([AiResult.Answered, AiResult.Answered, AiResult.OverLimit], calls);
        var readings = (await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("readings");
        Assert.Equal((2, 2, false), (readings.GetProperty("used").GetInt32(), readings.GetProperty("limit").GetInt32(), readings.GetProperty("available").GetBoolean()));
    }

    [SkippableFact]
    public async Task Readings_limit_cannot_pass_the_ceiling()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Contains("The limit can be at most 2000 a month.", await Bad(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiNameplateLimit"] = 2001)));
        Assert.Contains("The limit can't be below 0.", await Bad(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiNameplateLimit"] = -1)));
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiNameplateLimit"] = 2000));
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiNameplateLimit"] = null));
        var readings = (await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("readings");
        Assert.Equal((2000, 2000), (readings.GetProperty("ceiling").GetInt32(), readings.GetProperty("limit").GetInt32()));
    }

    [SkippableFact]
    public async Task Mains_frequency_is_50_or_60()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Equal(50, (await Ok(await org.Admin.GetAsync("/api/settings"))).GetProperty("settings").GetProperty("mainsFrequency").GetInt32());
        Assert.Contains("The mains frequency is 50 or 60 Hz.", await Bad(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["mainsFrequency"] = 55)));
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["mainsFrequency"] = 60));
        Assert.Equal(60, (await Ok(await org.Admin.GetAsync("/api/settings"))).GetProperty("settings").GetProperty("mainsFrequency").GetInt32());
    }

    [SkippableFact]
    public async Task Usage_summary_has_a_readings_line()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, _) = await SetupAsync(readingsLimit: 500);
        await AddCallAsync(org, AiFeature.Nameplate, AiResult.Answered, 0.03m);
        await AddCallAsync(org, AiFeature.Nameplate, AiResult.Refused, 0.05m);
        await AddCallAsync(org, AiFeature.Nameplate, AiResult.Failed, 0.01m);
        await AddCallAsync(org, AiFeature.Report, AiResult.Answered, 0.4m);
        var u = await Ok(await org.Admin.GetAsync("/api/ai/usage"));
        var readings = u.GetProperty("readings");
        Assert.Equal((500, 2000, 2), (readings.GetProperty("limit").GetInt32(), readings.GetProperty("ceiling").GetInt32(), readings.GetProperty("used").GetInt32()));
        Assert.Equal(0.09m, readings.GetProperty("cost").GetDecimal());
        Assert.Equal(1, u.GetProperty("used").GetInt32()); // the shared line counts the report only
    }
}
