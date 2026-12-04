using System.Net;
using System.Net.Http.Json;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.38.0 Task 7: the AI explanation of one stock level recommendation: one call, cached, in the person's language, inside the allowance.</summary>
public class AiStockLevelsTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 22, 30, 0, TimeSpan.Zero);
    private const string Words = "Used about four a month and delivered in a month, so the re-order level covers the wait.";

    private sealed record S(Loop.Org Org, Guid Regular, Guid RegularLevel, Guid Young, Guid YoungLevel);

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static async Task<Guid> PartAsync(HttpClient c, string no, Guid store) => Id(await Ok(await c.PostAsJsonAsync("/api/parts", new
    {
        partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10m, isCritical = false, isShelfItem = false, allowNegativeStock = false,
        levels = new[] { new { storeId = store, bin = (string?)null, minLevel = 2m, reorderLevel = 5m, maxLevel = 25m, reorderQuantity = 20m } },
    })));

    /// <summary>An organization with AI on: a Regular level (used every month of the window) and a New one (never moved).</summary>
    private async Task<S> SetupAsync()
    {
        fx.Ai.Reset();
        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer($$"""{"text":"{{Words}}"}"""));
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = true));
        var store = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/stores", new { code = "SA", name = "Store A", siteId = org.Site })));
        var reg = await PartAsync(org.Admin, "P-REG", store);
        var young = await PartAsync(org.Admin, "P-NEW", store);
        decimal[] use = [5, 3, 4, 6, 2, 5, 4, 3, 5, 4, 6, 3];
        using (var scope = fx.Factory!.Services.CreateScope())
        {
            var ctx = new FixedTenantContext(org.Tenant);
            await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
            await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Adjustment, reg, store, 60, D(2025, 10, 15)));
            for (var i = 0; i < 12; i++)
                await StockLedger.PostAsync(db, ctx, new StockPost(StockTransactionType.Issue, reg, store, use[i], D(2025, 12, 1).AddMonths(i).AddDays(9)));
            await StockOptimisationService.RecalculateOrgAsync(scope.ServiceProvider, org.Tenant, Now, default);
        }
        var levels = await DbAsync(fx, db => db.StockRecommendations.IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == org.Tenant).ToListAsync());
        return new S(org, reg, levels.Single(r => r.PartId == reg).StockLevelId, young, levels.Single(r => r.PartId == young).StockLevelId);
    }

    private static Task<HttpResponseMessage> ExplainAsync(HttpClient c, Guid level, string? language = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"/api/stock-optimisation/{level}/explain");
        if (language is not null) req.Headers.Add("Accept-Language", language);
        return c.SendAsync(req);
    }

    private Task<StockRecommendation> RowAsync(Guid level) => DbAsync(fx, db => db.StockRecommendations.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.StockLevelId == level));

    [SkippableFact]
    public async Task Explain_calls_ai_once_and_caches()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var first = await Ok(await ExplainAsync(s.Org.Admin, s.RegularLevel));
        Assert.Equal((Words, false), (first.GetProperty("text").GetString(), first.GetProperty("cached").GetBoolean()));
        var again = await Ok(await ExplainAsync(s.Org.Admin, s.RegularLevel));
        Assert.Equal((Words, true), (again.GetProperty("text").GetString(), again.GetProperty("cached").GetBoolean()));
        Assert.Single(fx.Ai.Asks);
        var row = await RowAsync(s.RegularLevel);
        Assert.Equal((Words, "en"), (row.AiText, row.AiLanguage));
        Assert.NotNull(row.AiAt);
        // The prompt holds this level's numbers and the why lines, and asks for few words.
        var ask = fx.Ai.Asks[0];
        Assert.Equal(AiFeature.StockLevels, ask.Feature);
        Assert.Contains("Kind: Regular", ask.Prompt);
        Assert.Contains("demand: perMonth=", ask.Prompt);
        Assert.Contains("serviceLevel: percent=", ask.Prompt);
        Assert.Contains("at most 3", ask.Instructions);
    }

    [SkippableFact]
    public async Task Explain_in_arabic_asks_in_arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Assert.False((await Ok(await ExplainAsync(s.Org.Admin, s.RegularLevel))).GetProperty("cached").GetBoolean());
        var ar = await Ok(await ExplainAsync(s.Org.Admin, s.RegularLevel, "ar"));
        Assert.False(ar.GetProperty("cached").GetBoolean()); // another language makes a new call
        Assert.Equal(2, fx.Ai.Asks.Count);
        Assert.Contains("Write the text in English.", fx.Ai.Asks[0].Prompt);
        Assert.Contains("Write the text in Arabic.", fx.Ai.Asks[1].Prompt);
        Assert.Equal("ar", (await RowAsync(s.RegularLevel)).AiLanguage);
        Assert.True((await Ok(await ExplainAsync(s.Org.Admin, s.RegularLevel, "ar"))).GetProperty("cached").GetBoolean());
        Assert.Equal(2, fx.Ai.Asks.Count);
    }

    [SkippableFact]
    public async Task Explain_refused_when_ai_off_or_no_numbers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var young = await ExplainAsync(s.Org.Admin, s.YoungLevel);
        Assert.Equal(HttpStatusCode.BadRequest, young.StatusCode);
        Assert.Equal(StockKind.New, (await RowAsync(s.YoungLevel)).Kind);
        Assert.Empty(fx.Ai.Asks);
        await Ok(await AiSettingsTests.PutSettingsAsync(s.Org.Admin, x => x["aiEnabled"] = false));
        var off = await ExplainAsync(s.Org.Admin, s.RegularLevel);
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode); // off is 409, not 403
        Assert.Contains(AiService.SwitchedOff, await off.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await ExplainAsync(s.Org.Admin, Guid.NewGuid())).StatusCode);
        Assert.Empty(fx.Ai.Asks);
    }

    [SkippableFact]
    public async Task Ai_off_refuses_even_a_saved_explanation()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await Ok(await ExplainAsync(s.Org.Admin, s.RegularLevel));
        Assert.Equal(Words, (await RowAsync(s.RegularLevel)).AiText); // saved on the recommendation
        var calls = await DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().CountAsync(c => c.TenantId == s.Org.Tenant));
        await Ok(await AiSettingsTests.PutSettingsAsync(s.Org.Admin, x => x["aiEnabled"] = false));
        var off = await ExplainAsync(s.Org.Admin, s.RegularLevel);
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Contains(AiService.SwitchedOff, await off.Content.ReadAsStringAsync());
        Assert.Single(fx.Ai.Asks); // no new call, and the saved text isn't served
        Assert.Equal(calls, await DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().CountAsync(c => c.TenantId == s.Org.Tenant)));
        // The order holds: not found and no numbers still answer before the switch.
        Assert.Equal(HttpStatusCode.NotFound, (await ExplainAsync(s.Org.Admin, Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ExplainAsync(s.Org.Admin, s.YoungLevel)).StatusCode);
    }

    [SkippableFact]
    public async Task Explain_counts_against_the_allowance_and_logs_part_id()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Assert.Equal(0, (await AiSettingsTests.StatusAsync(s.Org.Admin)).GetProperty("used").GetInt32());
        await Ok(await ExplainAsync(s.Org.Admin, s.RegularLevel));
        Assert.Equal(1, (await AiSettingsTests.StatusAsync(s.Org.Admin)).GetProperty("used").GetInt32());
        var calls = await DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().Where(c => c.TenantId == s.Org.Tenant).ToListAsync());
        var call = Assert.Single(calls);
        Assert.Equal((AiFeature.StockLevels, AiResult.Answered, (Guid?)s.Regular, (Guid?)null), (call.Feature, call.Result, call.PartId, call.WorkOrderId));
        Assert.Equal(AiPool.Shared, AiService.PoolOf(AiFeature.StockLevels));
    }

    [SkippableFact]
    public async Task Over_limit_uses_the_existing_message()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await Ok(await AiSettingsTests.PutSettingsAsync(s.Org.Admin, x => x["aiMonthlyLimit"] = 1));
        await Ok(await ExplainAsync(s.Org.Admin, s.RegularLevel, "ar"));
        // Another language is a new call, which the allowance of one refuses (the message in English).
        var over = await ExplainAsync(s.Org.Admin, s.RegularLevel);
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Contains("allowance", await over.Content.ReadAsStringAsync());
        Assert.Single(fx.Ai.Asks);
    }
}
