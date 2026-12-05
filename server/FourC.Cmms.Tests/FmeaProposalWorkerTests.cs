using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Features.Fmea;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.39.0 Task 8: the proposal worker (two lanes, the claim, the retry waits, the stuck sweep and a stop) and the review routes (queue a draft or a manual
/// reading, list, show, add, dismiss, retry). Claude never answers for real (<c>fx.Ai</c> is the fake); the worker's own loops are off in tests, which call
/// <see cref="FmeaProposalWorker.RunNextAsync"/>.
/// </summary>
public class FmeaProposalWorkerTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly byte[] Pdf = [.. "%PDF-1.4\n%%EOF"u8];
    private static readonly CancellationToken None = CancellationToken.None;

    private const string TooLongText = "The manual is too long to read in one go. Upload the maintenance chapter on its own.";
    private const string AlreadyHandled = "This proposal was already handled. Reload.";

    private const string DraftJson = """
        {"modes":[
          {"name":"Bearing seizure","effect":"Motor stops","causes":"Lack of grease","controls":"Vibration checks","severity":8,"occurrence":5,"detection":4,
           "ratingReason":"Common on these motors","failureCodeIds":[],
           "tasks":[{"description":"Grease the bearings","strategy":"service","frequency":1,"unit":"month","estimatedHours":0.5,
                     "steps":[{"text":"Grease both bearings","type":"check","unit":null}]}]},
          {"name":"Seal leak","effect":"Oil on the floor","causes":"Worn seal","controls":"Walk-round","severity":5,"occurrence":4,"detection":3,
           "ratingReason":"Seen twice","failureCodeIds":[],
           "tasks":[{"description":"Look for oil","strategy":"inspect","frequency":1,"unit":"week","estimatedHours":0.25,
                     "steps":[{"text":"Look under the seal","type":"check","unit":null}]}]}
        ]}
        """;

    private const string ManualJson = """
        {"pageCount":40,"templates":[
          {"name":"Monthly inspection","frequency":1,"unit":"month","trade":null,"estimatedHours":1.5,"page":12,"quote":"Inspect monthly.",
           "steps":[{"text":"Check the oil level","type":"check","unit":null,"page":12}]},
          {"name":"Yearly overhaul","frequency":1,"unit":"year","trade":null,"estimatedHours":8,"page":20,"quote":"Overhaul yearly.",
           "steps":[{"text":"Replace the seals","type":"check","unit":null,"page":20}]}
        ]}
        """;

    private FmeaProposalWorker Worker => fx.Factory!.Services.GetRequiredService<FmeaProposalWorker>();

    // ---------------- Seeding and calls ----------------

    /// <summary>
    /// A new organization with AI on and the fake answering a draft or a manual. Proposals an earlier test of this class left waiting are closed first:
    /// the worker claims across organizations.
    /// </summary>
    private async Task<Loop.Org> SetupAsync()
    {
        fx.Ai.Reset();
        await DbAsync(fx, db => db.FmeaProposals.IgnoreQueryFilters()
            .Where(p => p.Status == FmeaProposalStatus.Queued || p.Status == FmeaProposalStatus.Reading)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, FmeaProposalStatus.Closed)));
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => { s["aiEnabled"] = true; s["aiManualLimit"] = null; }));
        Answers();
        return org;
    }

    private void Answers() =>
        fx.Ai.Responder = ask => Task.FromResult(FakeAiClient.Answer(ask.Feature == AiFeature.ManualReading ? ManualJson : DraftJson));

    private static async Task<Guid> CategoryAsync(HttpClient c, string code = "MOT", string name = "Motors") =>
        Id(await Ok(await c.PostAsJsonAsync("/api/asset-categories", new { code, name, isActive = true })));

    /// <summary>Uploads a PDF manual to the category the way the screen does; answers the attachment's id.</summary>
    private static async Task<Guid> ManualAsync(HttpClient c, Guid category, string fileName = "pump.pdf")
    {
        using var form = new MultipartFormDataContent { { new StringContent("AssetCategory"), "entityType" }, { new StringContent(category.ToString()), "entityId" } };
        var file = new ByteArrayContent(Pdf);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "files", fileName);
        return (await Ok(await c.PostAsync("/api/attachments", form)))[0].GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> DraftAsync(HttpClient c, Guid category) => c.PostAsJsonAsync("/api/failure-modes/draft", new { categoryId = category });

    private static Task<HttpResponseMessage> ReadManualAsync(HttpClient c, Guid attachment) => c.PostAsync($"/api/failure-modes/manuals/{attachment}/read", null);

    private static async Task<Guid> QueuedAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.Accepted, $"expected 202, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Asserts the status and answers the problem's title.</summary>
    private static async Task<string> ProblemAsync(HttpResponseMessage r, int status)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True((int)r.StatusCode == status, $"expected {status}, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!;
    }

    private static async Task<List<JsonElement>> ListAsync(HttpClient c, string query) =>
        (await Ok(await c.GetAsync($"/api/failure-modes/proposals?{query}"))).EnumerateArray().ToList();

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid id) => await Ok(await c.GetAsync($"/api/failure-modes/proposals/{id}"));

    private static async Task<List<Guid>> ItemsAsync(HttpClient c, Guid id) =>
        (await DetailAsync(c, id)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

    private static Task<HttpResponseMessage> DismissAsync(HttpClient c, Guid id, params Guid[] items) =>
        c.PostAsJsonAsync($"/api/failure-modes/proposals/{id}/dismiss", new { itemIds = items });

    private static Task<HttpResponseMessage> AddModesAsync(HttpClient c, Guid id, params Guid[] items) =>
        c.PostAsJsonAsync($"/api/failure-modes/proposals/{id}/add-modes", new { itemIds = items });

    private static Task<HttpResponseMessage> RetryAsync(HttpClient c, Guid id) => c.PostAsync($"/api/failure-modes/proposals/{id}/retry", null);

    private static object Rows(params (Guid Item, string Code)[] rows) =>
        new { rows = rows.Select(r => new { itemId = r.Item, code = r.Code, name = $"Template {r.Code}", failureModeId = (Guid?)null, pageNumbers = true }).ToArray() };

    private static HttpRequestMessage Arabic(HttpMethod method, string url, object? body = null)
    {
        var m = new HttpRequestMessage(method, url);
        m.Headers.AcceptLanguage.ParseAdd("ar");
        if (body is not null) m.Content = JsonContent.Create(body);
        return m;
    }

    /// <summary>Runs a route's result the way the server would and answers the HTTP status and the problem's title.</summary>
    private static async Task<(int Status, string? Title)> ExecuteAsync(IResult result, IServiceProvider services)
    {
        var http = new DefaultHttpContext { RequestServices = services };
        http.Response.Body = new MemoryStream();
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        var body = JsonDocument.Parse(await new StreamReader(http.Response.Body).ReadToEndAsync()).RootElement;
        return (http.Response.StatusCode, body.TryGetProperty("title", out var title) ? title.GetString() : null);
    }

    private Task<FmeaProposal> RowAsync(Guid id) =>
        DbAsync(fx, db => db.FmeaProposals.IgnoreQueryFilters().AsNoTracking().Include(p => p.Items).SingleAsync(p => p.Id == id));

    private Task SetAsync(Guid id, Action<FmeaProposal> change) => DbAsync(fx, async db =>
    {
        var p = await db.FmeaProposals.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
        change(p);
        await db.SaveChangesAsync();
        return 0;
    });

    private Task<List<AiCall>> CallsAsync(Guid tenant) =>
        DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().AsNoTracking().Where(c => c.TenantId == tenant).OrderBy(c => c.CreatedAt).ToListAsync());

    /// <summary>A call this month that used one place of the pool <paramref name="feature"/> counts against.</summary>
    private Task UsedAsync(Guid tenant, AiFeature feature) => DbAsync(fx, async db =>
    {
        db.AiCalls.Add(new AiCall { TenantId = tenant, UserName = "Seed", Model = "m", Feature = feature, Result = AiResult.Answered, CreatedAt = DateTimeOffset.UtcNow });
        return await db.SaveChangesAsync();
    });

    private Task<int> ProposalCountAsync(Guid tenant) => DbAsync(fx, db => db.FmeaProposals.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenant));

    private async Task<FmeaProposal> RunAsync(FmeaProposalKind lane, Guid id)
    {
        Assert.True(await Worker.RunNextAsync(lane, None));
        return await RowAsync(id);
    }

    /// <summary>A draft queued and read: Ready with its two failure modes.</summary>
    private async Task<(Guid Category, Guid Proposal, List<Guid> Items)> ReadyDraftAsync(Loop.Org o)
    {
        var category = await CategoryAsync(o.Admin);
        var id = await QueuedAsync(await DraftAsync(o.Admin, category));
        Assert.Equal(FmeaProposalStatus.Ready, (await RunAsync(FmeaProposalKind.Draft, id)).Status);
        return (category, id, await ItemsAsync(o.Admin, id));
    }

    /// <summary>A manual uploaded, queued and read: Ready with its two templates.</summary>
    private async Task<(Guid Category, Guid Attachment, Guid Proposal, List<Guid> Items)> ReadyManualAsync(Loop.Org o)
    {
        var category = await CategoryAsync(o.Admin, "PMP", "Pumps");
        var attachment = await ManualAsync(o.Admin, category);
        var id = await QueuedAsync(await ReadManualAsync(o.Admin, attachment));
        Assert.Equal(FmeaProposalStatus.Ready, (await RunAsync(FmeaProposalKind.Manual, id)).Status);
        return (category, attachment, id, await ItemsAsync(o.Admin, id));
    }

    // ---------------- The worker ----------------

    [SkippableFact]
    public async Task A_draft_is_queued_read_and_ready()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Admin);
        var id = await QueuedAsync(await DraftAsync(o.Admin, category));

        var queued = await RowAsync(id);
        Assert.Equal((FmeaProposalKind.Draft, FmeaProposalStatus.Queued, 0, category), (queued.Kind, queued.Status, queued.Attempts, queued.AssetCategoryId));
        Assert.Equal((o.AdminId, "Admin"), (queued.RequestedById, queued.RequestedByName));
        Assert.Null(queued.AttachmentId);

        var ready = await RunAsync(FmeaProposalKind.Draft, id);
        Assert.Equal((FmeaProposalStatus.Ready, 1, 2), (ready.Status, ready.Attempts, ready.Items.Count));
        Assert.NotNull(ready.AiCallId);
        Assert.Contains("Bearing seizure", ready.AnswerJson);
        Assert.Null(ready.Error);
        Assert.Null(ready.NextTryAt);
        Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Draft, None));

        // The list shows it with its open items.
        var row = Assert.Single(await ListAsync(o.Admin, $"categoryId={category}"));
        Assert.Equal((id, "Draft", "Ready", 2, 0, 0, false), (Id(row), row.GetProperty("kind").GetString(), row.GetProperty("status").GetString(),
            row.GetProperty("open").GetInt32(), row.GetProperty("added").GetInt32(), row.GetProperty("dismissed").GetInt32(), row.GetProperty("canRetry").GetBoolean()));
        Assert.Equal("Admin", row.GetProperty("requestedByName").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("error").ValueKind);
        Assert.Contains("Choose a category.", await Bad(await o.Admin.GetAsync("/api/failure-modes/proposals")));

        // The detail shows the items in answer order, each with its payload.
        var detail = await DetailAsync(o.Admin, id);
        Assert.Equal((category, "MOT"), (detail.GetProperty("assetCategoryId").GetGuid(), detail.GetProperty("categoryCode").GetString()));
        var items = detail.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([1, 2], items.Select(i => i.GetProperty("sequence").GetInt32()).ToList());
        Assert.Equal(("Mode", "Open"), (items[0].GetProperty("kind").GetString(), items[0].GetProperty("state").GetString()));
        Assert.Equal("Bearing seizure", items[0].GetProperty("payload").GetProperty("name").GetString());

        // Adding the first makes a failure mode; the other stays open.
        var created = await Ok(await AddModesAsync(o.Admin, id, Id(items[0])));
        var mode = Assert.Single(created.GetProperty("created").EnumerateArray()).GetGuid();
        var after = Assert.Single(await ListAsync(o.Admin, $"categoryId={category}"));
        Assert.Equal(("Ready", 1, 1), (after.GetProperty("status").GetString(), after.GetProperty("open").GetInt32(), after.GetProperty("added").GetInt32()));
        var first = (await DetailAsync(o.Admin, id)).GetProperty("items")[0];
        Assert.Equal(("Added", mode), (first.GetProperty("state").GetString(), first.GetProperty("createdId").GetGuid()));
    }

    [SkippableFact]
    public async Task Lanes_are_separate()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var pumps = await CategoryAsync(o.Admin, "PMP", "Pumps");
        var motors = await CategoryAsync(o.Admin);
        var attachment = await ManualAsync(o.Admin, pumps);
        var manual = await QueuedAsync(await ReadManualAsync(o.Admin, attachment)); // older
        var draft = await QueuedAsync(await DraftAsync(o.Admin, motors));

        // The draft lane reads the draft and leaves the older manual queued.
        Assert.Equal(FmeaProposalStatus.Ready, (await RunAsync(FmeaProposalKind.Draft, draft)).Status);
        Assert.Equal((FmeaProposalStatus.Queued, 0), ((await RowAsync(manual)).Status, (await RowAsync(manual)).Attempts));
        Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Draft, None));
        Assert.Equal(AiFeature.FmeaDraft, Assert.Single(fx.Ai.Asks).Feature);

        // The manual lane reads the manual.
        var read = await RunAsync(FmeaProposalKind.Manual, manual);
        Assert.Equal((FmeaProposalStatus.Ready, 40, 2, attachment), (read.Status, read.PageCount, read.Items.Count, read.AttachmentId));
        Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Manual, None));
        var row = Assert.Single(await ListAsync(o.Admin, $"attachmentId={attachment}"));
        Assert.Equal(("Manual", "pump.pdf"), (row.GetProperty("kind").GetString(), row.GetProperty("fileName").GetString()));
        var detail = await DetailAsync(o.Admin, manual);
        Assert.Equal((40, "pump.pdf", "Template"), (detail.GetProperty("pageCount").GetInt32(), detail.GetProperty("fileName").GetString(),
            detail.GetProperty("items")[0].GetProperty("kind").GetString()));
    }

    [SkippableFact]
    public async Task A_second_open_draft_for_a_category_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Admin);
        var first = await QueuedAsync(await DraftAsync(o.Admin, category));
        Assert.Equal("An AI draft for this category is already being made.", await ProblemAsync(await DraftAsync(o.Admin, category), 409));

        // Still open while it is being read; once ready, another may be asked for.
        await SetAsync(first, p => (p.Status, p.StartedAt) = (FmeaProposalStatus.Reading, DateTimeOffset.UtcNow));
        Assert.Equal("An AI draft for this category is already being made.", await ProblemAsync(await DraftAsync(o.Admin, category), 409));
        await SetAsync(first, p => p.Status = FmeaProposalStatus.Ready);
        await QueuedAsync(await DraftAsync(o.Admin, category));

        // One manual is read once at a time; another manual of the category may be read meanwhile.
        var manual = await ManualAsync(o.Admin, category);
        await QueuedAsync(await ReadManualAsync(o.Admin, manual));
        Assert.Equal("This manual is already being read.", await ProblemAsync(await ReadManualAsync(o.Admin, manual), 409));
        await QueuedAsync(await ReadManualAsync(o.Admin, await ManualAsync(o.Admin, category, "other.pdf")));

        // An unknown category or manual is not found.
        Assert.Equal(HttpStatusCode.NotFound, (await DraftAsync(o.Admin, Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReadManualAsync(o.Admin, Guid.NewGuid())).StatusCode);
    }

    [SkippableFact]
    public async Task Drafts_are_refused_when_ai_is_off_or_used_up()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Admin);
        var manual = await ManualAsync(o.Admin, category);

        // Not set up on this server.
        fx.Ai.Configured = false;
        Assert.Equal(AiService.NotSetUp, await ProblemAsync(await DraftAsync(o.Admin, category), 409));
        Assert.Equal(AiService.NotSetUp, await ProblemAsync(await ReadManualAsync(o.Admin, manual), 409));
        fx.Ai.Configured = true;

        // Switched off for the organization: the manual readings are off too.
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => s["aiEnabled"] = false));
        Assert.Equal(AiService.SwitchedOff, await ProblemAsync(await DraftAsync(o.Admin, category), 409));
        Assert.Equal(AiService.ManualsOff, await ProblemAsync(await ReadManualAsync(o.Admin, manual), 409));
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => s["aiEnabled"] = true));

        // Manual readings off (their limit 0).
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => s["aiManualLimit"] = 0));
        Assert.Equal(AiService.ManualsOff, await ProblemAsync(await ReadManualAsync(o.Admin, manual), 409));

        // This month's allowance used up.
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => { s["aiMonthlyLimit"] = 1; s["aiManualLimit"] = 1; }));
        await UsedAsync(o.Tenant, AiFeature.FmeaDraft);
        await UsedAsync(o.Tenant, AiFeature.ManualReading);
        Assert.StartsWith("This month's AI allowance (1) is used up.", await ProblemAsync(await DraftAsync(o.Admin, category), 429));
        Assert.StartsWith("This month's manual readings (1) are used up.", await ProblemAsync(await ReadManualAsync(o.Admin, manual), 429));

        Assert.Equal(0, await ProposalCountAsync(o.Tenant));
        Assert.Empty(fx.Ai.Asks);
    }

    [SkippableFact]
    public async Task No_answer_waits_30_seconds_then_2_then_8_minutes_then_fails()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        fx.Ai.Responder = _ => throw new AiUnavailableException("no answer");
        var category = await CategoryAsync(o.Admin);
        var id = await QueuedAsync(await DraftAsync(o.Admin, category));

        foreach (var (attempts, wait) in new[] { (1, TimeSpan.FromSeconds(30)), (2, TimeSpan.FromMinutes(2)), (3, TimeSpan.FromMinutes(8)) })
        {
            var before = DateTimeOffset.UtcNow;
            var row = await RunAsync(FmeaProposalKind.Draft, id);
            var after = DateTimeOffset.UtcNow;
            Assert.Equal((FmeaProposalStatus.Queued, attempts), (row.Status, row.Attempts));
            Assert.InRange(row.NextTryAt!.Value, before + wait, after + wait);
            Assert.Null(row.Error);
            Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Draft, None)); // not due yet
            await SetAsync(id, p => p.NextTryAt = DateTimeOffset.UtcNow.AddSeconds(-1));
        }

        var failed = await RunAsync(FmeaProposalKind.Draft, id);
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.NoAnswer, 4), (failed.Status, failed.Error, failed.Attempts));
        Assert.Null(failed.NextTryAt);
        Assert.Equal(4, fx.Ai.Asks.Count);
        Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Draft, None));

        var listed = Assert.Single(await ListAsync(o.Admin, $"categoryId={category}"));
        Assert.Equal(("Failed", true, "The AI assistant didn't answer. Try again."),
            (listed.GetProperty("status").GetString(), listed.GetProperty("canRetry").GetBoolean(), listed.GetProperty("error").GetString()));
    }

    [SkippableFact]
    public async Task A_too_long_manual_fails_without_retry()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        fx.Ai.Responder = _ => throw new AiRequestRefusedException("request too large", apiStatus: 413, apiMessage: "Request too large");
        var category = await CategoryAsync(o.Admin, "PMP", "Pumps");
        var attachment = await ManualAsync(o.Admin, category);
        var id = await QueuedAsync(await ReadManualAsync(o.Admin, attachment));

        var row = await RunAsync(FmeaProposalKind.Manual, id);
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.TooLong, 1), (row.Status, row.Error, row.Attempts));
        Assert.Null(row.NextTryAt);
        Assert.Single(fx.Ai.Asks);
        Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Manual, None));

        var listed = Assert.Single(await ListAsync(o.Admin, $"attachmentId={attachment}"));
        Assert.Equal((false, TooLongText), (listed.GetProperty("canRetry").GetBoolean(), listed.GetProperty("error").GetString()));
    }

    [SkippableFact]
    public async Task Used_up_at_run_time_fails_with_its_message()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Admin);
        var draft = await QueuedAsync(await DraftAsync(o.Admin, category));
        var manual = await QueuedAsync(await ReadManualAsync(o.Admin, await ManualAsync(o.Admin, category)));
        // The month's one place of each pool was used meanwhile.
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => { s["aiMonthlyLimit"] = 1; s["aiManualLimit"] = 1; }));
        await UsedAsync(o.Tenant, AiFeature.FmeaDraft);
        await UsedAsync(o.Tenant, AiFeature.ManualReading);

        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.UsedUp, 1), ((await RunAsync(FmeaProposalKind.Draft, draft)).Status, (await RowAsync(draft)).Error, (await RowAsync(draft)).Attempts));
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.UsedUp), ((await RunAsync(FmeaProposalKind.Manual, manual)).Status, (await RowAsync(manual)).Error));
        Assert.Empty(fx.Ai.Asks);
        Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Draft, None));

        var rows = (await ListAsync(o.Admin, $"categoryId={category}")).ToDictionary(r => Id(r));
        Assert.Equal(("This month's AI allowance is used up.", false), (rows[draft].GetProperty("error").GetString(), rows[draft].GetProperty("canRetry").GetBoolean()));
        Assert.Equal("This month's manual readings are used up.", rows[manual].GetProperty("error").GetString());
    }

    [SkippableFact]
    public async Task A_stuck_reading_returns_to_the_queue_after_15_minutes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var stuck = await QueuedAsync(await DraftAsync(o.Admin, await CategoryAsync(o.Admin)));
        var recent = await QueuedAsync(await DraftAsync(o.Admin, await CategoryAsync(o.Admin, "PMP", "Pumps")));
        await SetAsync(stuck, p => (p.Status, p.StartedAt, p.Attempts) = (FmeaProposalStatus.Reading, DateTimeOffset.UtcNow.AddMinutes(-16), 1));
        await SetAsync(recent, p => (p.Status, p.StartedAt, p.Attempts) = (FmeaProposalStatus.Reading, DateTimeOffset.UtcNow.AddMinutes(-14), 1));

        await Worker.FreeStuckAsync(None);
        var freed = await RowAsync(stuck);
        Assert.Equal((FmeaProposalStatus.Queued, 1), (freed.Status, freed.Attempts)); // the stopped try counts
        Assert.Null(freed.NextTryAt);
        Assert.Null(freed.StartedAt);
        Assert.Equal(FmeaProposalStatus.Reading, (await RowAsync(recent)).Status);

        // It is read the next time its lane runs, as its second try; the one 14 minutes in is left alone.
        Assert.Equal((FmeaProposalStatus.Ready, 2), ((await RunAsync(FmeaProposalKind.Draft, stuck)).Status, (await RowAsync(stuck)).Attempts));
        Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Draft, None));
        Assert.Equal(FmeaProposalStatus.Reading, (await RowAsync(recent)).Status);

        // Stuck on its last try, it fails instead of being read a fifth time (and can be tried again by hand).
        await SetAsync(recent, p => (p.StartedAt, p.Attempts) = (DateTimeOffset.UtcNow.AddMinutes(-16), 4));
        await Worker.FreeStuckAsync(None);
        var gaveUp = await RowAsync(recent);
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.NoAnswer), (gaveUp.Status, gaveUp.Error));
    }

    [SkippableFact]
    public async Task A_stop_puts_the_proposal_back_in_the_queue_uncounted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var id = await QueuedAsync(await DraftAsync(o.Admin, await CategoryAsync(o.Admin)));
        using var stop = new CancellationTokenSource();
        // The server stops while Claude is thinking.
        fx.Ai.TokenResponder = async (_, token) =>
        {
            await stop.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
            return FakeAiClient.Answer(DraftJson);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Worker.RunNextAsync(FmeaProposalKind.Draft, stop.Token));
        var row = await RowAsync(id);
        Assert.Equal((FmeaProposalStatus.Queued, 0), (row.Status, row.Attempts));
        Assert.Null(row.StartedAt);
        Assert.Null(row.Error);

        // The next run reads it from the start.
        Answers();
        Assert.Equal((FmeaProposalStatus.Ready, 1), ((await RunAsync(FmeaProposalKind.Draft, id)).Status, (await RowAsync(id)).Attempts));
    }

    /// <summary>
    /// Final review M5: a run whose proposal was freed by the sweep and claimed again by another server (a new start, one more try) drops its result;
    /// the other server's claim stands.
    /// </summary>
    [SkippableFact]
    public async Task A_result_is_dropped_when_another_server_claimed_the_proposal_again()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var id = await QueuedAsync(await DraftAsync(o.Admin, await CategoryAsync(o.Admin)));
        var reclaimed = DateTimeOffset.UtcNow.AddMinutes(1);
        // While Claude is thinking, the proposal is swept and claimed again elsewhere.
        fx.Ai.Responder = async _ =>
        {
            await SetAsync(id, p => (p.StartedAt, p.Attempts) = (reclaimed, p.Attempts + 1));
            return FakeAiClient.Answer(DraftJson);
        };

        Assert.True(await Worker.RunNextAsync(FmeaProposalKind.Draft, None));
        var row = await RowAsync(id);
        Assert.Equal((FmeaProposalStatus.Reading, 2, 0), (row.Status, row.Attempts, row.Items.Count));
        Assert.Equal(reclaimed, row.StartedAt);
        Assert.Null(row.Error);
        Assert.Null(row.AiCallId);

        // The same when only the try count moved on (the sweep freed it and it was claimed again within the same instant).
        await SetAsync(id, p => (p.Status, p.StartedAt, p.Attempts) = (FmeaProposalStatus.Queued, null, 0));
        fx.Ai.Responder = async _ =>
        {
            await SetAsync(id, p => p.Attempts += 1);
            return FakeAiClient.Answer(DraftJson);
        };
        Assert.True(await Worker.RunNextAsync(FmeaProposalKind.Draft, None));
        Assert.Equal((FmeaProposalStatus.Reading, 2, 0), ((await RowAsync(id)).Status, (await RowAsync(id)).Attempts, (await RowAsync(id)).Items.Count));
    }

    /// <summary>Final review M4: manual readings switched off while one waits fail with "manual readings are off", not "the AI is off"; a draft keeps its own text.</summary>
    [SkippableFact]
    public async Task Readings_switched_off_at_run_time_fail_with_their_own_message()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Admin, "PMP", "Pumps");
        var manual = await QueuedAsync(await ReadManualAsync(o.Admin, await ManualAsync(o.Admin, category)));
        var draft = await QueuedAsync(await DraftAsync(o.Admin, category));

        // The owner sets the manual limit to 0 while the reading waits.
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => s["aiManualLimit"] = 0));
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.Off), ((await RunAsync(FmeaProposalKind.Manual, manual)).Status, (await RowAsync(manual)).Error));
        // Then switches the AI off while the draft waits.
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => s["aiEnabled"] = false));
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.Off), ((await RunAsync(FmeaProposalKind.Draft, draft)).Status, (await RowAsync(draft)).Error));
        Assert.Empty(fx.Ai.Asks);

        var rows = (await ListAsync(o.Admin, $"categoryId={category}")).ToDictionary(r => Id(r));
        Assert.Equal((AiService.ManualsOff, false), (rows[manual].GetProperty("error").GetString(), rows[manual].GetProperty("canRetry").GetBoolean()));
        Assert.Equal(AiService.SwitchedOff, rows[draft].GetProperty("error").GetString());
        Assert.Equal(Translator.T(AiService.ManualsOff, "ar"),
            (await Ok(await o.Admin.SendAsync(Arabic(HttpMethod.Get, $"/api/failure-modes/proposals/{manual}")))).GetProperty("error").GetString());
    }

    /// <summary>Ruling 2: a category deleted while its draft or reading waited fails the proposal cleanly at once, without asking Claude.</summary>
    [SkippableFact]
    public async Task A_proposal_of_a_deleted_category_fails_as_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var motors = await CategoryAsync(o.Admin);
        var pumps = await CategoryAsync(o.Admin, "PMP", "Pumps");
        var draft = await QueuedAsync(await DraftAsync(o.Admin, motors));
        var manual = await QueuedAsync(await ReadManualAsync(o.Admin, await ManualAsync(o.Admin, pumps)));
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/asset-categories/{motors}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/asset-categories/{pumps}")).StatusCode);

        var failed = await RunAsync(FmeaProposalKind.Draft, draft);
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.Refused, 1), (failed.Status, failed.Error, failed.Attempts));
        var read = await RunAsync(FmeaProposalKind.Manual, manual);
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.Refused, 1), (read.Status, read.Error, read.Attempts));
        Assert.Empty(fx.Ai.Asks);
        Assert.False(await Worker.RunNextAsync(FmeaProposalKind.Draft, None));
    }

    // ---------------- Review ----------------

    [SkippableFact]
    public async Task Retry_puts_a_failed_proposal_back_in_the_queue()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Admin);
        var id = await QueuedAsync(await DraftAsync(o.Admin, category));
        // The AI is switched off before the worker gets to it.
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => s["aiEnabled"] = false));
        Assert.Equal((FmeaProposalStatus.Failed, FmeaFailures.Off), ((await RunAsync(FmeaProposalKind.Draft, id)).Status, (await RowAsync(id)).Error));

        // Still off: trying again is refused as a new press would be.
        Assert.Equal(AiService.SwitchedOff, await ProblemAsync(await RetryAsync(o.Admin, id), 409));
        await Ok(await AiSettingsTests.PutSettingsAsync(o.Admin, s => s["aiEnabled"] = true));

        await Ok(await RetryAsync(o.Admin, id));
        var queued = await RowAsync(id);
        Assert.Equal((FmeaProposalStatus.Queued, 0), (queued.Status, queued.Attempts));
        Assert.Null(queued.Error);
        Assert.Null(queued.NextTryAt);

        Assert.Equal((FmeaProposalStatus.Ready, 1), ((await RunAsync(FmeaProposalKind.Draft, id)).Status, (await RowAsync(id)).Attempts));
        // Only a failed proposal can be tried again.
        Assert.Equal("Only a failed proposal can be tried again.", await ProblemAsync(await RetryAsync(o.Admin, id), 409));
        Assert.Equal(HttpStatusCode.NotFound, (await RetryAsync(o.Admin, Guid.NewGuid())).StatusCode);
    }

    [SkippableFact]
    public async Task Dismissing_the_last_open_item_closes_the_proposal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var (category, id, items) = await ReadyDraftAsync(o);
        var version = (await RowAsync(id)).RowVersion;

        await Ok(await DismissAsync(o.Admin, id, items[0]));
        var row = Assert.Single(await ListAsync(o.Admin, $"categoryId={category}"));
        Assert.Equal(("Ready", 1, 1), (row.GetProperty("status").GetString(), row.GetProperty("open").GetInt32(), row.GetProperty("dismissed").GetInt32()));
        Assert.NotEqual(version, (await RowAsync(id)).RowVersion); // the proposal itself changed (its version guards a concurrent add)

        // Nothing open among the ticked rows.
        Assert.Contains("Tick at least one row to dismiss.", await Bad(await DismissAsync(o.Admin, id, items[0])));

        await Ok(await DismissAsync(o.Admin, id, items[1]));
        var closed = await RowAsync(id);
        Assert.Equal(FmeaProposalStatus.Closed, closed.Status);
        Assert.All(closed.Items, i => Assert.Equal(FmeaItemState.Dismissed, i.State));
        var listed = Assert.Single(await ListAsync(o.Admin, $"categoryId={category}"));
        Assert.Equal(("Closed", 0, 2), (listed.GetProperty("status").GetString(), listed.GetProperty("open").GetInt32(), listed.GetProperty("dismissed").GetInt32()));
    }

    /// <summary>Ruling 1: a dismiss saves the proposal, so an add that loaded it before the dismiss is refused with the add's own 409.</summary>
    [SkippableFact]
    public async Task An_add_that_crosses_a_dismiss_answers_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var (category, id, items) = await ReadyDraftAsync(o);

        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(o.Tenant));
        var stale = await db.FmeaProposals.SingleAsync(p => p.Id == id); // loaded before the dismiss
        await Ok(await DismissAsync(o.Admin, id, items[1]));

        var result = await FmeaDraft.AddAsync(stale, [items[0]], db, None);
        Assert.Equal((409, FmeaDraft.Stale), await ExecuteAsync(result, scope.ServiceProvider));
        Assert.Equal(0, await DbAsync(fx, d => d.FailureModes.IgnoreQueryFilters().CountAsync(m => m.AssetCategoryId == category)));
    }

    /// <summary>Final review M3: a manual reading's 409s speak of the proposal, not of a draft.</summary>
    [SkippableFact]
    public async Task A_manual_add_that_crosses_a_dismiss_answers_409_in_proposal_words()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var (_, _, id, items) = await ReadyManualAsync(o);

        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(o.Tenant));
        var stale = await db.FmeaProposals.SingleAsync(p => p.Id == id); // loaded before the dismiss
        await Ok(await DismissAsync(o.Admin, id, items[1]));

        var result = await ManualReading.AddAsync(stale, [new ManualAddRow(items[0], "MAN-1", "Monthly inspection", null)], db, None);
        Assert.Equal((409, FmeaProposalEndpoints.Changed), await ExecuteAsync(result, scope.ServiceProvider));
        Assert.Equal("This proposal was changed by someone else. Reload.", FmeaProposalEndpoints.Changed);
        Assert.NotEqual(FmeaProposalEndpoints.Changed, Translator.T(FmeaProposalEndpoints.Changed, "ar"));
        Assert.Equal(0, await DbAsync(fx, d => d.PmTasks.IgnoreQueryFilters().CountAsync(t => t.TenantId == o.Tenant && t.Code == "MAN-1")));

        // Once it is closed, adding answers that it was already handled (not "this draft is no longer open").
        await Ok(await DismissAsync(o.Admin, id, items[0]));
        await using var after = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(o.Tenant));
        var closed = await after.FmeaProposals.SingleAsync(p => p.Id == id);
        Assert.Equal((409, AlreadyHandled), await ExecuteAsync(await ManualReading.AddAsync(closed, [new ManualAddRow(items[0], "MAN-1", "Monthly inspection", null)], after, None), scope.ServiceProvider));
    }

    [SkippableFact]
    public async Task A_handled_proposal_answers_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var (category, id, items) = await ReadyDraftAsync(o);
        await Ok(await DismissAsync(o.Admin, id, [.. items]));
        Assert.Equal(FmeaProposalStatus.Closed, (await RowAsync(id)).Status);

        Assert.Equal(AlreadyHandled, await ProblemAsync(await AddModesAsync(o.Admin, id, items[0]), 409));
        Assert.Equal(AlreadyHandled, await ProblemAsync(await DismissAsync(o.Admin, id, items[0]), 409));
        Assert.Equal(AlreadyHandled, await ProblemAsync(await RetryAsync(o.Admin, id), 409));

        // A draft still waiting for the AI has nothing to add yet.
        var waiting = await QueuedAsync(await DraftAsync(o.Admin, category));
        Assert.Equal(AlreadyHandled, await ProblemAsync(await AddModesAsync(o.Admin, waiting, items[0]), 409));
        // Templates are added from a manual reading, not a draft.
        Assert.Equal(HttpStatusCode.NotFound, (await o.Admin.PostAsJsonAsync($"/api/failure-modes/proposals/{id}/add-templates", Rows((items[0], "T-1")))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AddModesAsync(o.Admin, Guid.NewGuid(), items[0])).StatusCode);
    }

    [SkippableFact]
    public async Task Add_templates_needs_pm_manage_and_fmea_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var (category, _, id, items) = await ReadyManualAsync(o);
        await Ok(await o.Admin.PostAsJsonAsync("/api/roles", new { name = "FMEA only", description = "", permissions = new[] { "fmea.manage", "assets.view" } }));
        await Ok(await o.Admin.PostAsJsonAsync("/api/roles", new { name = "PM only", description = "", permissions = new[] { "pm.manage", "pm.view", "assets.view" } }));
        await Ok(await o.Admin.PostAsJsonAsync("/api/roles", new { name = "FMEA and PM", description = "", permissions = new[] { "fmea.manage", "pm.manage", "pm.view", "assets.view" } }));
        var fmea = await UserAsync(fx, o.Admin, "FMEA only");
        var pm = await UserAsync(fx, o.Admin, "PM only");
        var both = await UserAsync(fx, o.Admin, "FMEA and PM");
        var url = $"/api/failure-modes/proposals/{id}/add-templates";

        Assert.Equal(HttpStatusCode.Forbidden, (await fmea.Client.PostAsJsonAsync(url, Rows((items[0], "MAN-1")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pm.Client.PostAsJsonAsync(url, Rows((items[0], "MAN-1")))).StatusCode);

        var created = await Ok(await both.Client.PostAsJsonAsync(url, Rows((items[0], "MAN-1"))));
        Assert.Single(created.GetProperty("created").EnumerateArray());
        var row = Assert.Single(await ListAsync(both.Client, $"categoryId={category}"));
        Assert.Equal(("Ready", 1, 1), (row.GetProperty("status").GetString(), row.GetProperty("open").GetInt32(), row.GetProperty("added").GetInt32()));
        // Dismissing needs only fmea.manage.
        Assert.Equal(HttpStatusCode.Forbidden, (await DismissAsync(pm.Client, id, items[1])).StatusCode);
        await Ok(await DismissAsync(fmea.Client, id, items[1]));
        Assert.Equal(FmeaProposalStatus.Closed, (await RowAsync(id)).Status);
    }

    [SkippableFact]
    public async Task Errors_are_shown_in_the_readers_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        fx.Ai.Responder = _ => throw new AiRequestRefusedException("request too large", apiStatus: 413);
        var category = await CategoryAsync(o.Admin, "PMP", "Pumps");
        var attachment = await ManualAsync(o.Admin, category);
        var id = await QueuedAsync(await ReadManualAsync(o.Admin, attachment));
        Assert.Equal(FmeaProposalStatus.Failed, (await RunAsync(FmeaProposalKind.Manual, id)).Status);

        var arabic = Translator.T(TooLongText, "ar");
        Assert.NotEqual(TooLongText, arabic);
        var row = Assert.Single((await Ok(await o.Admin.SendAsync(Arabic(HttpMethod.Get, $"/api/failure-modes/proposals?categoryId={category}")))).EnumerateArray());
        Assert.Equal(arabic, row.GetProperty("error").GetString());
        Assert.Equal(arabic, (await Ok(await o.Admin.SendAsync(Arabic(HttpMethod.Get, $"/api/failure-modes/proposals/{id}")))).GetProperty("error").GetString());
        Assert.Equal(TooLongText, (await DetailAsync(o.Admin, id)).GetProperty("error").GetString());
    }

    /// <summary>Ruling 4: the duplicate-code refusal of "Add ticked" comes back in the reader's language, with the code in it.</summary>
    [SkippableFact]
    public async Task Two_templates_with_one_code_are_refused_in_the_readers_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var (_, _, id, items) = await ReadyManualAsync(o);
        var url = $"/api/failure-modes/proposals/{id}/add-templates";

        Assert.Contains("Two templates have the code MAN-1.", await Bad(await o.Admin.PostAsJsonAsync(url, Rows((items[0], "MAN-1"), (items[1], "MAN-1")))));
        var arabic = await Bad(await o.Admin.SendAsync(Arabic(HttpMethod.Post, url, Rows((items[0], "MAN-1"), (items[1], "MAN-1")))));
        Assert.Contains("يوجد قالبان بالرمز MAN-1.", JsonDocument.Parse(arabic).RootElement.GetProperty("errors").GetProperty("code")[0].GetString());
        Assert.Equal(FmeaProposalStatus.Ready, (await RowAsync(id)).Status);
    }

    [Fact]
    public void Every_failure_message_has_arabic_for_both_kinds()
    {
        var keys = typeof(FmeaFailures).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(9, keys.Count);
        using var stream = typeof(Translator).Assembly.GetManifestResourceStream("FourC.Cmms.Api.Localization.ar.json")!;
        using var file = JsonDocument.Parse(stream);
        var missing = new List<string>();
        foreach (var kind in new[] { FmeaProposalKind.Draft, FmeaProposalKind.Manual })
            foreach (var key in keys)
            {
                var english = FmeaProposalEndpoints.Message(key, kind);
                Assert.NotEqual(key, english); // every key has its own words
                if (!file.RootElement.TryGetProperty(english, out var arabic) || string.IsNullOrWhiteSpace(arabic.GetString())) missing.Add($"{kind} {key}: {english}");
            }
        Assert.Empty(missing);
        Assert.NotEqual(FmeaProposalEndpoints.Message(FmeaFailures.UsedUp, FmeaProposalKind.Draft), FmeaProposalEndpoints.Message(FmeaFailures.UsedUp, FmeaProposalKind.Manual));
        Assert.Equal((FmeaDraft.Refused, ManualReading.Refused),
            (FmeaProposalEndpoints.Message(FmeaFailures.Refused, FmeaProposalKind.Draft), FmeaProposalEndpoints.Message(FmeaFailures.Refused, FmeaProposalKind.Manual)));
        // Final review I1 and M4: only a manual's cut-off speaks of the manual; a manual's "off" is the manual readings' own text.
        Assert.Equal((AiService.CutOffText, AiService.ManualCutOffText),
            (FmeaProposalEndpoints.Message(FmeaFailures.CutOff, FmeaProposalKind.Draft), FmeaProposalEndpoints.Message(FmeaFailures.CutOff, FmeaProposalKind.Manual)));
        Assert.Equal((AiService.SwitchedOff, AiService.ManualsOff),
            (FmeaProposalEndpoints.Message(FmeaFailures.Off, FmeaProposalKind.Draft), FmeaProposalEndpoints.Message(FmeaFailures.Off, FmeaProposalKind.Manual)));
    }

    [SkippableFact]
    public async Task The_ai_call_names_the_requester()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Admin);
        await Ok(await o.Admin.PostAsJsonAsync("/api/roles", new { name = "FMEA recorder", description = "", permissions = new[] { "fmea.manage", "assets.view" } }));
        var recorder = await UserAsync(fx, o.Admin, "FMEA recorder", name: "Rita Recorder");
        var id = await QueuedAsync(await DraftAsync(recorder.Client, category));
        Assert.Equal((recorder.Id, "Rita Recorder"), ((await RowAsync(id)).RequestedById, (await RowAsync(id)).RequestedByName));

        Assert.Equal(FmeaProposalStatus.Ready, (await RunAsync(FmeaProposalKind.Draft, id)).Status);
        var call = Assert.Single(await CallsAsync(o.Tenant));
        Assert.Equal((recorder.Id, "Rita Recorder", AiFeature.FmeaDraft, AiResult.Answered, category),
            (call.UserId, call.UserName, call.Feature, call.Result, call.AssetCategoryId));
        // Viewing needs only assets.view; asking for a draft needs fmea.manage.
        await Ok(await o.Admin.PostAsJsonAsync("/api/roles", new { name = "Viewer only", description = "", permissions = new[] { "assets.view" } }));
        var viewer = await UserAsync(fx, o.Admin, "Viewer only");
        Assert.Single(await ListAsync(viewer.Client, $"categoryId={category}"));
        Assert.Equal(HttpStatusCode.Forbidden, (await DraftAsync(viewer.Client, category)).StatusCode);
    }
}
