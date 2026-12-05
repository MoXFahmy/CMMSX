using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Features.Fmea;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.39.0 Task 7: the AI reading of an OEM manual: the upload rule of a category's files, the ask, the check of the answer, how a failure is classified,
/// the stored items and "Add ticked". Claude never answers for real (<c>fx.Ai</c> is the fake).
/// </summary>
public class ManualReadingTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string TooLargeText = "This manual is larger than 20 MB. Upload the maintenance chapter on its own.";
    private const string OnlyPdfText = "Only PDF manuals can be added to a category.";
    private static readonly JsonSerializerOptions Json = FmeaProposals.PayloadJson;
    private static readonly byte[] Pdf = [.. "%PDF-1.4\n%%EOF"u8];

    // ---------------- Seeding and calls ----------------

    private async Task<Loop.Org> SetupAsync()
    {
        fx.Ai.Reset();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = true));
        return org;
    }

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }

    private Task<Guid> CategoryAsync(Guid tenant, string name = "Pumps") => InTenantAsync(tenant, async db =>
    {
        var c = new AssetCategory { TenantId = tenant, Code = $"MR{Guid.NewGuid():N}"[..10], Name = name };
        db.AssetCategories.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    });

    /// <summary>A category's manual: its attachment record and, unless <paramref name="stored"/> is false, the file in the store.</summary>
    private async Task<Guid> ManualAsync(Guid tenant, Guid category, string fileName, byte[] bytes, bool stored = true, long? size = null)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        var att = new Attachment { TenantId = tenant, EntityType = "AssetCategory", EntityId = category, FileName = fileName, ContentType = "application/pdf", Size = size ?? bytes.Length, StorageKey = "" };
        att.StorageKey = $"{tenant:N}/assetcategory/{category:N}/{att.Id:N}";
        if (stored) await scope.ServiceProvider.GetRequiredService<IFileStorage>().SaveAsync(att.StorageKey, new MemoryStream(bytes));
        db.Attachments.Add(att);
        await db.SaveChangesAsync();
        return att.Id;
    }

    private static ManualTemplateDraft Tpl(string name, int? page = 12, int? frequency = 1, FrequencyUnit? unit = FrequencyUnit.Month, string? trade = null, decimal? hours = 1.5m,
        (string Text, int? Page)[]? steps = null) =>
        new(name, frequency, unit, trade, hours, page, "Check the oil level monthly.",
            (steps ?? [("Check oil", 12), ("Read pressure", 14)]).Select(s => new ManualStepDraft(s.Text, s.Text.StartsWith("Read") ? StepType.Number : StepType.Check, s.Text.StartsWith("Read") ? "bar" : null, s.Page)).ToList());

    /// <summary>A Ready manual proposal with one Open Template item per draft; answers the proposal and its item ids in order.</summary>
    private Task<(Guid Proposal, List<Guid> Items)> ProposalAsync(Guid tenant, Guid category, Guid? attachment, params ManualTemplateDraft[] drafts) => InTenantAsync(tenant, async db =>
    {
        var p = new FmeaProposal { TenantId = tenant, AssetCategoryId = category, Kind = FmeaProposalKind.Manual, Status = FmeaProposalStatus.Ready, AttachmentId = attachment, RequestedByName = "Reader" };
        var n = 0;
        foreach (var d in drafts)
            p.Items.Add(new FmeaProposalItem { Sequence = ++n, Kind = FmeaItemKind.Template, State = FmeaItemState.Open, PayloadJson = JsonSerializer.Serialize(d, Json) });
        db.FmeaProposals.Add(p);
        await db.SaveChangesAsync();
        return (p.Id, p.Items.OrderBy(i => i.Sequence).Select(i => i.Id).ToList());
    });

    /// <summary>Runs Add ticked as the reading's organization and answers the HTTP status and body it would send.</summary>
    private async Task<(int Status, JsonElement Body)> AddAsync(Guid tenant, Guid proposal, params ManualAddRow[] rows)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        var p = await db.FmeaProposals.Include(x => x.Items).SingleAsync(x => x.Id == proposal);
        var result = await ManualReading.AddAsync(p, rows, db, CancellationToken.None);
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Response.Body = new MemoryStream();
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        var text = await new StreamReader(http.Response.Body).ReadToEndAsync();
        return (http.Response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static List<string> Messages(JsonElement body)
    {
        var all = new List<string>();
        if (body.TryGetProperty("errors", out var errors)) all.AddRange(errors.EnumerateObject().SelectMany(p => p.Value.EnumerateArray().Select(m => m.GetString()!)));
        if (body.TryGetProperty("title", out var title)) all.Add(title.GetString()!);
        return all;
    }

    private Task<FmeaProposal> LoadAsync(Guid tenant, Guid proposal) =>
        InTenantAsync(tenant, db => db.FmeaProposals.AsNoTracking().Include(p => p.Items).SingleAsync(p => p.Id == proposal));

    private Task<List<PmTask>> TemplatesAsync(Guid tenant, params string[] codes) => InTenantAsync(tenant, db =>
        db.PmTasks.AsNoTracking().Include(t => t.Steps).AsSplitQuery().Where(t => codes.Contains(t.Code)).OrderBy(t => t.Code).ToListAsync());

    private Task<Guid> ModeAsync(Guid tenant, Guid category, string name, int tasks = 0) => InTenantAsync(tenant, async db =>
    {
        var m = new FailureMode { TenantId = tenant, AssetCategoryId = category, Name = name, Severity = 5, Occurrence = 5, Detection = 5, Sequence = 1 };
        for (var n = 1; n <= tasks; n++) m.Tasks.Add(new FailureModeTask { Sequence = n, Description = $"Existing {n}", Strategy = FmeaStrategy.Inspect });
        db.FailureModes.Add(m);
        await db.SaveChangesAsync();
        return m.Id;
    });

    private Task<List<FailureModeTask>> ModeTasksAsync(Guid tenant, Guid mode) =>
        InTenantAsync(tenant, db => db.FailureModeTasks.AsNoTracking().Where(t => t.FailureModeId == mode).OrderBy(t => t.Sequence).ToListAsync());

    // ---------------- Upload ----------------

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient c, Guid category, string fileName, byte[] bytes, string contentType = "application/pdf")
    {
        using var form = new MultipartFormDataContent { { new StringContent("AssetCategory"), "entityType" }, { new StringContent(category.ToString()), "entityId" } };
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "files", fileName);
        return await c.PostAsync("/api/attachments", form);
    }

    private static byte[] PdfOf(int megabytes)
    {
        var bytes = new byte[megabytes * 1024 * 1024];
        Pdf.AsSpan(0, 5).CopyTo(bytes);
        return bytes;
    }

    [SkippableFact]
    public async Task Only_pdfs_up_to_20_mb_are_uploaded_to_a_category()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);

        Assert.Contains(TooLargeText, await Bad(await UploadAsync(o.Admin, category, "big.pdf", PdfOf(21))));
        // Over the general 25 MB rule too: still the 20 MB text.
        Assert.Contains(TooLargeText, await Bad(await UploadAsync(o.Admin, category, "huge.pdf", PdfOf(30))));
        Assert.Contains(OnlyPdfText, await Bad(await UploadAsync(o.Admin, category, "notes.txt", Pdf, "text/plain")));
        Assert.Contains(OnlyPdfText, await Bad(await UploadAsync(o.Admin, category, "notes.txt", Pdf)));        // the extension decides, not the claimed type
        Assert.Contains(OnlyPdfText, await Bad(await UploadAsync(o.Admin, category, "fake.pdf", "hello, not a pdf"u8.ToArray())));
        Assert.Contains(OnlyPdfText, await Bad(await UploadAsync(o.Admin, category, "short.pdf", "%PD"u8.ToArray())));
        Assert.Equal(0, await InTenantAsync(o.Tenant, db => db.Attachments.CountAsync(a => a.EntityId == category)));          // nothing was stored

        var ok = await Ok(await UploadAsync(o.Admin, category, "pump.pdf", Pdf));
        Assert.Equal("pump.pdf", ok[0].GetProperty("fileName").GetString());
        Assert.Equal(1, await InTenantAsync(o.Tenant, db => db.Attachments.CountAsync(a => a.EntityId == category)));
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(o.Admin, Guid.NewGuid(), "pump.pdf", Pdf)).StatusCode);
    }

    [SkippableFact]
    public async Task Without_fmea_manage_a_category_s_manuals_can_be_seen_but_not_added()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);
        await Ok(await o.Admin.PostAsJsonAsync("/api/roles", new { name = "Assets only", description = "", permissions = new[] { "assets.view" } }));
        var viewer = await UserAsync(fx, o.Admin, "Assets only");

        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(viewer.Client, category, "other.pdf", Pdf)).StatusCode);
        var list = await Ok(await viewer.Client.GetAsync($"/api/attachments?entityType=AssetCategory&entityId={category}"));
        Assert.Equal(manual, list[0].GetProperty("id").GetGuid());
        var content = await viewer.Client.GetAsync($"/api/attachments/{manual}/content");
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.Equal(Pdf, await content.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.DeleteAsync($"/api/attachments/{manual}")).StatusCode);
    }

    [Fact]
    public void Upload_refusals_have_arabic()
    {
        using var stream = typeof(Translator).Assembly.GetManifestResourceStream("FourC.Cmms.Api.Localization.ar.json")!;
        var catalogue = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
        Assert.Equal(TooLargeText, ManualReading.TooLarge);
        Assert.Equal(OnlyPdfText, ManualReading.NotAPdf);
        foreach (var text in new[] { TooLargeText, OnlyPdfText, ManualReading.Refused, ManualReading.NothingTicked, ManualReading.NoMode, ManualReading.TooManyModeTasks, "Two templates have the code {0}." })
        {
            Assert.True(catalogue.TryGetValue(text, out var arabic), $"No Arabic for: {text}");
            Assert.Matches(new Regex(@"\p{IsArabic}"), arabic!);
        }
    }

    // ---------------- The ask ----------------

    [Fact]
    public void Ask_sends_the_pdf_first_with_the_long_limit()
    {
        byte[] pdf = [.. Pdf, 1, 2, 3];
        var ask = ManualReading.BuildAsk("Pumps", ["Weekly check"], pdf);

        Assert.Equal(AiFeature.ManualReading, ask.Feature);
        Assert.Equal(AiEffort.Medium, ask.Effort);
        var document = Assert.Single(ask.Documents!);
        Assert.Equal(("application/pdf", pdf), (document.MediaType, document.Data));
        Assert.Null(ask.Images);
        Assert.Equal(TimeSpan.FromSeconds(600), ask.Timeout);
        Assert.Equal(32000, ask.MaxTokens);
        Assert.Equal((20L * 1024 * 1024, 600, 15, 25, 32000), (ManualReading.MaxSize, ManualReading.MaxPages, ManualReading.MaxTemplates, ManualReading.MaxSteps, ManualReading.MaxTokens));
        Assert.Equal(TimeSpan.FromSeconds(600), ManualReading.Timeout);
        Assert.Contains("Pumps", ask.Prompt);
        Assert.Contains("Weekly check", ask.Prompt);
        Assert.Contains("counting the first page of the file as 1", ask.SharedContext);
        Assert.Contains("not the number printed", ask.SharedContext);
        Assert.Contains("at most 15 templates", ask.SharedContext);
        Assert.Contains("English", ask.Instructions + ask.SharedContext);
        var schema = ask.Schema.ToJsonString();
        Assert.DoesNotContain("maxItems", schema);
        Assert.Contains("pageCount", schema);
        Assert.Contains("quote", schema);
        Assert.NotSame(ask.Schema, ManualReading.BuildAsk("Pumps", [], pdf).Schema);
    }

    // ---------------- Validation ----------------

    private static JsonObject TemplateJson(string name, object? page = null, bool withPage = true, object? stepPage = null, int steps = 2, string stepType = "check") => new JsonObject
    {
        ["name"] = name, ["frequency"] = 1, ["unit"] = "month", ["trade"] = "Mechanical", ["estimatedHours"] = 1.5, ["quote"] = "Oil level",
        ["steps"] = new JsonArray(Enumerable.Range(1, steps).Select(s => (JsonNode)new JsonObject { ["text"] = $"Step {s}", ["type"] = stepType, ["unit"] = null, ["page"] = JsonValue.Create(stepPage) }).ToArray()),
    }.With(withPage, "page", page);

    private static string AnswerOf(object? pageCount, params JsonObject[] templates) =>
        new JsonObject { ["pageCount"] = JsonValue.Create(pageCount), ["templates"] = new JsonArray(templates.Select(t => (JsonNode)t).ToArray()) }.ToJsonString();

    [Fact]
    public void Pages_outside_the_document_are_dropped()
    {
        var templates = new[]
        {
            TemplateJson("Zero", 0, stepPage: 0), TemplateJson("Negative", -2, stepPage: -2), TemplateJson("Past the end", 41, stepPage: 41), TemplateJson("Missing", withPage: false),
            TemplateJson("Last page", 40, stepPage: 40), TemplateJson("First page", 1, stepPage: 1), TemplateJson("Fraction", 3.5, stepPage: 3.5), TemplateJson("Text", "7", stepPage: "7"),
        };
        var (count, result) = ManualReading.Validate(AnswerOf(40, templates));

        Assert.Equal(40, count);
        Assert.Equal(8, result.Count);
        Assert.Equal([null, null, null, null, 40, 1, null, null], result.Select(t => t.Page).ToList());
        Assert.Equal([null, null, null, null, 40, 1, null, null], result.Select(t => t.Steps[0].Page).ToList());
        Assert.All(result, t => Assert.Equal(2, t.Steps.Count));            // a bad page costs only the page

        // A page count outside 1..600 (or no number) is none: then every page is unknown, even one that looks right.
        foreach (var bad in new object?[] { 0, 700, -1, null, 12.5, "40" })
        {
            var (badCount, unknown) = ManualReading.Validate(AnswerOf(bad, TemplateJson("Fine", 12, stepPage: 12)));
            Assert.Null(badCount);
            Assert.Null(unknown.Single().Page);
            Assert.All(unknown.Single().Steps, s => Assert.Null(s.Page));
        }
        Assert.Equal(600, ManualReading.Validate(AnswerOf(600, TemplateJson("Fine", 600))).PageCount);
        Assert.Equal(1, ManualReading.Validate(AnswerOf(1, TemplateJson("Fine", 1))).PageCount);
    }

    [Fact]
    public void Step_types_and_limits()
    {
        var (_, typed) = ManualReading.Validate(AnswerOf(10, TemplateJson("Types", 1, steps: 1, stepType: "photo")));
        Assert.Equal(StepType.Check, typed.Single().Steps.Single().Type);
        var numbers = TemplateJson("Numbers", 1, steps: 1, stepType: "NUMBER");
        numbers["steps"]![0]!["unit"] = new string('u', 40);
        var (_, kept) = ManualReading.Validate(AnswerOf(10, numbers, TemplateJson("Notes", 1, steps: 1, stepType: "text")));
        Assert.Equal(StepType.Number, kept[0].Steps[0].Type);
        Assert.Equal(20, kept[0].Steps[0].Unit!.Length);
        Assert.Equal(StepType.Text, kept[1].Steps[0].Type);

        var (_, many) = ManualReading.Validate(AnswerOf(10, Enumerable.Range(1, 18).Select(n => TemplateJson($"Template {n}", 1, steps: 30)).ToArray()));
        Assert.Equal(15, many.Count);
        Assert.All(many, t => Assert.Equal(25, t.Steps.Count));
        Assert.Equal("Template 15", many[^1].Name);
        Assert.Equal("Step 25", many[0].Steps[^1].Text);
    }

    [Fact]
    public void Texts_are_clipped_and_unusable_templates_dropped()
    {
        var long1 = TemplateJson(new string('n', 250), 1);
        long1["quote"] = new string('q', 400);
        long1["steps"]![0]!["text"] = new string('s', 600);
        var odd = TemplateJson("Odd interval", 1);
        odd["frequency"] = 0;
        odd["unit"] = "fortnight";
        var fractional = TemplateJson("Fractional interval", 1);
        fractional["frequency"] = 1.5;
        var (_, result) = ManualReading.Validate(AnswerOf(10, TemplateJson("   ", 1), long1, odd, fractional, TemplateJson("Kept", 1)));

        Assert.Equal([new string('n', 200), "Odd interval", "Fractional interval", "Kept"], result.Select(t => t.Name).ToList());     // the blank name is dropped
        Assert.Equal((200, 300, 500), (result[0].Name.Length, result[0].Quote!.Length, result[0].Steps[0].Text.Length));
        Assert.Equal((null, null), (result[1].Frequency, result[1].Unit));
        Assert.Null(result[2].Frequency);
        Assert.Equal((1, FrequencyUnit.Month, "Mechanical", 1.5m), (result[3].Frequency, result[3].Unit, result[3].Trade, result[3].EstimatedHours));

        // An answer that is not an object with a templates array is no answer.
        foreach (var junk in new[] { "not json", "{}", "[]", "null", "{\"templates\": \"x\"}", "{\"templates\": {}}" })
            Assert.Empty(ManualReading.Validate(junk).Templates);
    }

    [Fact]
    public void A_wrong_typed_field_drops_only_that_field()
    {
        var bad = TemplateJson("Monthly check", 12, stepPage: 12);
        bad["frequency"] = "monthly";
        bad["estimatedHours"] = JsonNode.Parse("1e40");
        bad["trade"] = 7;
        bad["steps"]![0]!["type"] = 5;
        bad["steps"]![1]!["text"] = new JsonObject();
        bad["steps"]![1]!["page"] = "second";
        var (count, result) = ManualReading.Validate(AnswerOf(40, bad, TemplateJson("Other", 14)));

        Assert.Equal(40, count);
        Assert.Equal(["Monthly check", "Other"], result.Select(t => t.Name).ToList());
        var first = result[0];
        Assert.Null(first.Frequency);
        Assert.Null(first.EstimatedHours);
        Assert.Null(first.Trade);
        Assert.Equal((FrequencyUnit.Month, 12, "Oil level"), (first.Unit, first.Page, first.Quote));
        var step = Assert.Single(first.Steps);                       // the step with no usable text is dropped, the other keeps its text and loses only its type
        Assert.Equal(("Step 1", StepType.Check, 12), (step.Text, step.Type, step.Page));
        Assert.Equal((1, 1.5m), (result[1].Frequency, result[1].EstimatedHours));
    }

    // ---------------- Failures ----------------

    private static AiProblem Problem(int status, string message = "x", bool cutOff = false, bool refused = false, int? apiStatus = null, string? apiMessage = null) =>
        new(status, message) { CutOff = cutOff, RequestRefused = refused, ApiStatus = apiStatus, ApiMessage = apiMessage };

    [Fact]
    public void Failures_are_classified()
    {
        var manual = FmeaProposalKind.Manual;
        var cases = new (Exception E, FmeaProposalKind Kind, string Key, bool Retry)[]
        {
            (Problem(502, refused: true, apiStatus: 413, apiMessage: "Request too large"), manual, FmeaFailures.TooLong, false),
            (Problem(502, refused: true, apiStatus: 400, apiMessage: "prompt is too long: 250000 tokens > 200000 maximum"), manual, FmeaFailures.TooLong, false),
            (Problem(502, refused: true, apiStatus: 400, apiMessage: "A maximum of 600 PDF pages may be provided."), manual, FmeaFailures.TooLong, false),
            (Problem(502, refused: true, apiStatus: 400, apiMessage: "Too many pages in the document"), manual, FmeaFailures.TooLong, false),
            (Problem(502, refused: true, apiStatus: 400, apiMessage: "The PDF specified was not valid."), manual, FmeaFailures.Unreadable, false),
            (Problem(502, refused: true, apiStatus: 401, apiMessage: "invalid x-api-key"), manual, FmeaFailures.Unreadable, false),
            (Problem(502, refused: true, apiStatus: 400, apiMessage: null), manual, FmeaFailures.Unreadable, false),
            (Problem(502, refused: true), manual, FmeaFailures.Unreadable, false),
            (Problem(502, refused: true, apiStatus: 400, apiMessage: "prompt is too long"), FmeaProposalKind.Draft, FmeaFailures.NoAnswer, false),
            (Problem(502, AiService.CutOffText, cutOff: true), manual, FmeaFailures.CutOff, false),
            (Problem(502, AiService.CutOffText, cutOff: true), FmeaProposalKind.Draft, FmeaFailures.CutOff, false),
            (Problem(429, "used up"), manual, FmeaFailures.UsedUp, false),
            (Problem(409, AiService.NotSetUp), manual, FmeaFailures.NotSetUp, false),
            (Problem(409, AiService.SwitchedOff), manual, FmeaFailures.Off, false),
            (Problem(409, AiService.ManualsOff), manual, FmeaFailures.Off, false),
            (Problem(502, AiService.NoAnswer), manual, FmeaFailures.NoAnswer, true),
            (Problem(500), FmeaProposalKind.Draft, FmeaFailures.NoAnswer, true),
            (new AiUnavailableException("Claude didn't answer."), manual, FmeaFailures.NoAnswer, true),
            (new TimeoutException(), manual, FmeaFailures.NoAnswer, true),
            (new FmeaFailedException(FmeaFailures.FileMissing), manual, FmeaFailures.FileMissing, false),
            (new FmeaFailedException(FmeaFailures.Refused), FmeaProposalKind.Draft, FmeaFailures.Refused, false),
        };
        foreach (var (e, kind, key, retry) in cases)
            Assert.True(ManualReading.Classify(e, kind) == new FmeaFailure(key, retry), $"{e.GetType().Name} {(e as AiProblem)?.Status} {(e as AiProblem)?.ApiMessage}: {ManualReading.Classify(e, kind)}");
    }

    // ---------------- Read ----------------

    private async Task<FmeaReadResult> ReadAsync(Loop.Org o, Guid category, Guid? attachment)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(o.Tenant, null, "Reader");
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
        var ai = new AiService(db, ctx, fx.Ai, scope.ServiceProvider.GetRequiredService<IOptions<AiOptions>>(), NullLogger<AiService>.Instance);
        var p = new FmeaProposal { TenantId = o.Tenant, AssetCategoryId = category, Kind = FmeaProposalKind.Manual, Status = FmeaProposalStatus.Reading, AttachmentId = attachment, RequestedByName = "Reader" };
        return await ManualReading.ReadAsync(p, new FmeaReadContext(db, ai, scope.ServiceProvider.GetRequiredService<IFileStorage>()), CancellationToken.None);
    }

    [SkippableFact]
    public async Task Read_stores_template_items_and_reads_the_manual_the_proposal_names()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant, "Pumps");
        var other = await CategoryAsync(o.Tenant, "Motors");
        byte[] first = [.. Pdf, 1], second = [.. Pdf, 2, 2];
        await ManualAsync(o.Tenant, category, "first.pdf", first);
        var named = await ManualAsync(o.Tenant, category, "second.pdf", second);
        await ManualAsync(o.Tenant, other, "motor.pdf", [.. Pdf, 9]);
        // A template the category already uses (through a failure mode's task) is named in the prompt.
        var mode = await ModeAsync(o.Tenant, category, "Seal leak");
        var existing = await InTenantAsync(o.Tenant, async db =>
        {
            var t = new PmTask { TenantId = o.Tenant, Code = "EXIST-1", Name = "Quarterly seal check" };
            db.PmTasks.Add(t);
            db.FailureModeTasks.Add(new FailureModeTask { FailureModeId = mode, Sequence = 1, Description = "Seal check", Strategy = FmeaStrategy.Inspect, PmTaskId = t.Id });
            await db.SaveChangesAsync();
            return t.Id;
        });
        Assert.NotEqual(Guid.Empty, existing);
        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer(AnswerOf(40, TemplateJson("Monthly inspection", 12, stepPage: 12), TemplateJson("Yearly overhaul", 99, stepPage: 14))));

        var read = await ReadAsync(o, category, named);

        Assert.Equal(40, read.PageCount);
        Assert.Equal(2, read.Items.Count);
        Assert.All(read.Items, i => Assert.Equal((FmeaItemKind.Template, FmeaItemState.Open), (i.Kind, i.State)));
        Assert.Equal([1, 2], read.Items.Select(i => i.Sequence).ToList());
        var firstItem = JsonSerializer.Deserialize<ManualTemplateDraft>(read.Items[0].PayloadJson, Json)!;
        Assert.Equal(("Monthly inspection", 12, 1, FrequencyUnit.Month), (firstItem.Name, firstItem.Page, firstItem.Frequency, firstItem.Unit));
        Assert.Contains("\"unit\":\"Month\"", read.Items[0].PayloadJson);               // enums as the API writes them
        Assert.Equal(["Step 1", "Step 2"], firstItem.Steps.Select(s => s.Text).ToList());
        Assert.Null(JsonSerializer.Deserialize<ManualTemplateDraft>(read.Items[1].PayloadJson, Json)!.Page);   // page 99 of 40
        Assert.Contains("Monthly inspection", read.AnswerJson);
        var call = await DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().SingleAsync(c => c.Id == read.AiCallId));
        Assert.Equal((AiFeature.ManualReading, category, AiResult.Answered), (call.Feature, call.AssetCategoryId, call.Result));
        var ask = Assert.Single(fx.Ai.Asks);
        Assert.Equal(second, Assert.Single(ask.Documents!).Data);                        // the proposal's own manual, not the category's first
        Assert.Equal(TimeSpan.FromSeconds(600), ask.Timeout);
        Assert.Contains("Pumps", ask.Prompt);
        Assert.Contains("Quarterly seal check", ask.Prompt);
    }

    [SkippableFact]
    public async Task A_deleted_file_fails_cleanly()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var other = await CategoryAsync(o.Tenant, "Motors");
        var noFile = await ManualAsync(o.Tenant, category, "gone.pdf", Pdf, stored: false);
        var elsewhere = await ManualAsync(o.Tenant, other, "motor.pdf", Pdf);
        var deleted = await ManualAsync(o.Tenant, category, "deleted.pdf", Pdf);
        await InTenantAsync(o.Tenant, db => db.Attachments.Where(a => a.Id == deleted).ExecuteDeleteAsync());

        foreach (var id in new Guid?[] { noFile, deleted, elsewhere, Guid.NewGuid(), null })
            Assert.Equal(FmeaFailures.FileMissing, (await Assert.ThrowsAsync<FmeaFailedException>(() => ReadAsync(o, category, id))).Key);
        Assert.Empty(fx.Ai.Asks);                                                        // Claude was never asked
    }

    [SkippableFact]
    public async Task A_manual_over_20_mb_fails_as_too_long_without_asking()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var big = await ManualAsync(o.Tenant, category, "big.pdf", Pdf, size: ManualReading.MaxSize + 1);

        Assert.Equal(FmeaFailures.TooLong, (await Assert.ThrowsAsync<FmeaFailedException>(() => ReadAsync(o, category, big))).Key);
        Assert.Empty(fx.Ai.Asks);
    }

    [SkippableFact]
    public async Task An_answer_with_no_usable_templates_is_a_clean_failure()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);

        fx.Ai.Responder = _ => Task.FromResult(new AiReply(true, null, "claude-opus-5-5", 100, 0, 0, 0));
        Assert.Equal(FmeaFailures.Refused, (await Assert.ThrowsAsync<FmeaFailedException>(() => ReadAsync(o, category, manual))).Key);
        foreach (var answer in new[] { "this is not json", "{\"other\": []}", "{\"pageCount\": 10, \"templates\": []}", AnswerOf(10, TemplateJson("  ", 1)) })
        {
            fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer(answer));
            Assert.Equal(FmeaFailures.Refused, (await Assert.ThrowsAsync<FmeaFailedException>(() => ReadAsync(o, category, manual))).Key);
        }
    }

    [SkippableFact]
    public async Task A_cut_off_answer_is_left_to_the_caller()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);
        fx.Ai.Responder = _ => Task.FromResult(new AiReply(false, null, "claude-opus-5-5", 2000, 32000, 0, 0, CutOff: true));

        var problem = await Assert.ThrowsAsync<AiProblem>(() => ReadAsync(o, category, manual));

        Assert.True(problem.CutOff);
        Assert.Equal(new FmeaFailure(FmeaFailures.CutOff, false), ManualReading.Classify(problem, FmeaProposalKind.Manual));
    }

    // ---------------- Add ticked ----------------

    [SkippableFact]
    public async Task Add_ticked_creates_templates_with_page_numbers_and_links_a_mode()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);
        var trade = await InTenantAsync(o.Tenant, async db =>
        {
            var t = new Trade { TenantId = o.Tenant, Code = "MEC9", Name = "Mechanical fitter" };
            db.Trades.Add(t);
            await db.SaveChangesAsync();
            return t.Id;
        });
        var mode = await ModeAsync(o.Tenant, category, "Seal leak", tasks: 1);
        var (proposal, items) = await ProposalAsync(o.Tenant, category, manual, Tpl("Monthly inspection", 12, trade: "mec9"), Tpl("Yearly overhaul", 20, 1, FrequencyUnit.Year, "Mechanical fitter"),
            Tpl("Left alone", 30));

        var result = await AddAsync(o.Tenant, proposal, new ManualAddRow(items[0], "PUMP-M01", "Monthly pump inspection", mode, PageNumbers: true),
            new ManualAddRow(items[1], "PUMP-M02", "Yearly pump overhaul", null, PageNumbers: false));

        Assert.Equal(200, result.Status);
        var created = result.Body.GetProperty("created").EnumerateArray().Select(x => x.GetGuid()).ToList();
        var templates = await TemplatesAsync(o.Tenant, "PUMP-M01", "PUMP-M02");
        Assert.Equal(created, templates.Select(t => t.Id).ToList());
        var (a, b) = (templates[0], templates[1]);
        Assert.Equal(("Monthly pump inspection", WorkType.Preventive, trade, 1.5m), (a.Name, a.WorkType, a.TradeId, a.EstimatedHours));
        Assert.Equal("From the manual “pump.pdf”, pages 12, 14.", a.Description);
        Assert.Equal("From the manual “pump.pdf”, pages 12, 14, 20.", b.Description);
        Assert.Equal(["Check oil (p. 12)", "Read pressure (p. 14)"], a.Steps.OrderBy(s => s.Sequence).Select(s => s.Description).ToList());
        Assert.Equal(["Check oil", "Read pressure"], b.Steps.OrderBy(s => s.Sequence).Select(s => s.Description).ToList());          // no page numbers asked for
        Assert.Equal((StepType.Number, "bar"), (a.Steps.OrderBy(s => s.Sequence).Last().Type, a.Steps.OrderBy(s => s.Sequence).Last().Unit));
        Assert.Equal(trade, b.TradeId);                                                                                              // matched by name too

        var tasks = await ModeTasksAsync(o.Tenant, mode);
        Assert.Equal(2, tasks.Count);
        var linked = tasks[1];
        Assert.Equal(("Monthly pump inspection", FmeaStrategy.Service, 1, FrequencyUnit.Month, a.Id, 2), (linked.Description, linked.Strategy, linked.Frequency, linked.Unit, linked.PmTaskId, linked.Sequence));

        var done = await LoadAsync(o.Tenant, proposal);
        Assert.Equal(FmeaProposalStatus.Ready, done.Status);                                                                         // the third is still Open
        var byId = done.Items.ToDictionary(i => i.Id);
        Assert.Equal((FmeaItemState.Added, a.Id), (byId[items[0]].State, byId[items[0]].CreatedId));
        Assert.Equal((FmeaItemState.Added, b.Id), (byId[items[1]].State, byId[items[1]].CreatedId));
        Assert.Equal((FmeaItemState.Open, null), (byId[items[2]].State, byId[items[2]].CreatedId));

        // The last one closes it; an item added already can't be added again.
        Assert.Equal(400, (await AddAsync(o.Tenant, proposal, new ManualAddRow(items[0], "PUMP-M03", "Again", null))).Status);
        Assert.Equal(200, (await AddAsync(o.Tenant, proposal, new ManualAddRow(items[2], "PUMP-M03", "Left alone now", null))).Status);
        Assert.Equal(FmeaProposalStatus.Closed, (await LoadAsync(o.Tenant, proposal)).Status);
        var late = await AddAsync(o.Tenant, proposal, new ManualAddRow(items[2], "PUMP-M04", "Too late", null));
        Assert.Equal((409, FmeaProposalEndpoints.AlreadyHandled), (late.Status, late.Body.GetProperty("title").GetString()));
    }

    [SkippableFact]
    public async Task A_step_with_an_unknown_page_gets_no_page_number()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);
        var (proposal, items) = await ProposalAsync(o.Tenant, category, manual, Tpl("Mixed", 12, steps: [("Known page", 12), ("Unknown page", null)]), Tpl("Nothing known", null, steps: [("Only step", null)]));

        Assert.Equal(200, (await AddAsync(o.Tenant, proposal, new ManualAddRow(items[0], "MIX-1", "Mixed", null, PageNumbers: true), new ManualAddRow(items[1], "MIX-2", "Nothing known", null, PageNumbers: true))).Status);

        var templates = await TemplatesAsync(o.Tenant, "MIX-1", "MIX-2");
        Assert.Equal(["Known page (p. 12)", "Unknown page"], templates[0].Steps.OrderBy(s => s.Sequence).Select(s => s.Description).ToList());
        Assert.Equal("From the manual “pump.pdf”, pages 12.", templates[0].Description);
        Assert.Equal(["Only step"], templates[1].Steps.Select(s => s.Description).ToList());
        Assert.Equal("From the manual “pump.pdf”.", templates[1].Description);
    }

    [SkippableFact]
    public async Task Six_templates_for_one_mode_in_one_add_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);
        var mode = await ModeAsync(o.Tenant, category, "Seal leak", tasks: 3);
        var (proposal, items) = await ProposalAsync(o.Tenant, category, manual, Tpl("One"), Tpl("Two"), Tpl("Three"));

        var refused = await AddAsync(o.Tenant, proposal, items.Select((id, n) => new ManualAddRow(id, $"SIX-{n}", $"Template {n}", mode)).ToArray());

        Assert.Equal(400, refused.Status);
        Assert.Contains("A failure mode can have at most 5 tasks.", Messages(refused.Body));
        Assert.Empty(await TemplatesAsync(o.Tenant, "SIX-0", "SIX-1", "SIX-2"));                 // nothing created
        Assert.Equal(3, (await ModeTasksAsync(o.Tenant, mode)).Count);
        Assert.All((await LoadAsync(o.Tenant, proposal)).Items, i => Assert.Equal(FmeaItemState.Open, i.State));

        // Two fit: the mode's 4th and 5th tasks, numbered after its own.
        Assert.Equal(200, (await AddAsync(o.Tenant, proposal, items.Take(2).Select((id, n) => new ManualAddRow(id, $"SIX-{n}", $"Template {n}", mode)).ToArray())).Status);
        Assert.Equal([1, 2, 3, 4, 5], (await ModeTasksAsync(o.Tenant, mode)).Select(t => t.Sequence).ToList());
    }

    [SkippableFact]
    public async Task A_mode_of_another_category_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var other = await CategoryAsync(o.Tenant, "Motors");
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);
        var foreign = await ModeAsync(o.Tenant, other, "Winding fault");
        var (proposal, items) = await ProposalAsync(o.Tenant, category, manual, Tpl("One"));

        foreach (var mode in new[] { foreign, Guid.NewGuid() })
        {
            var refused = await AddAsync(o.Tenant, proposal, new ManualAddRow(items[0], "MODE-1", "One", mode));
            Assert.Equal(400, refused.Status);
            Assert.Contains("Choose a failure mode of this category.", Messages(refused.Body));
        }
        Assert.Empty(await TemplatesAsync(o.Tenant, "MODE-1"));
    }

    [SkippableFact]
    public async Task Duplicate_codes_in_one_add_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);
        var (proposal, items) = await ProposalAsync(o.Tenant, category, manual, Tpl("One"), Tpl("Two"));

        var refused = await AddAsync(o.Tenant, proposal, new ManualAddRow(items[0], "PUMP-M01", "One", null), new ManualAddRow(items[1], "pump-m01", "Two", null));

        Assert.Equal(400, refused.Status);
        Assert.Contains("Two templates have the code PUMP-M01.", Messages(refused.Body));
        Assert.Empty(await TemplatesAsync(o.Tenant, "PUMP-M01", "pump-m01"));
        Assert.All((await LoadAsync(o.Tenant, proposal)).Items, i => Assert.Equal(FmeaItemState.Open, i.State));
    }

    [SkippableFact]
    public async Task Add_ticked_refuses_an_invalid_row_and_adds_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var manual = await ManualAsync(o.Tenant, category, "pump.pdf", Pdf);
        await InTenantAsync(o.Tenant, db =>
        {
            db.PmTasks.Add(new PmTask { TenantId = o.Tenant, Code = "TAKEN-1", Name = "Already there" });
            return db.SaveChangesAsync();
        });
        var (proposal, items) = await ProposalAsync(o.Tenant, category, manual, Tpl("One"), Tpl("Two"));
        var (foreign, foreignItems) = await ProposalAsync(o.Tenant, await CategoryAsync(o.Tenant, "Motors"), null, Tpl("Elsewhere"));

        var refused = await AddAsync(o.Tenant, proposal, new ManualAddRow(items[0], "FINE-1", "One", null), new ManualAddRow(items[1], "TAKEN-1", "Two", null));
        Assert.Equal(400, refused.Status);
        Assert.Empty(await TemplatesAsync(o.Tenant, "FINE-1"));
        Assert.All((await LoadAsync(o.Tenant, proposal)).Items, i => Assert.Equal(FmeaItemState.Open, i.State));

        Assert.Equal(400, (await AddAsync(o.Tenant, proposal, new ManualAddRow(items[0], "  ", "One", null))).Status);              // a code is needed
        Assert.Equal(400, (await AddAsync(o.Tenant, proposal, new ManualAddRow(items[0], "FINE-1", " ", null))).Status);             // and a name
        // An item of another proposal, an unknown item and an empty list add nothing.
        Assert.Equal(400, (await AddAsync(o.Tenant, proposal, new ManualAddRow(foreignItems[0], "FINE-2", "Elsewhere", null), new ManualAddRow(Guid.NewGuid(), "FINE-3", "None", null))).Status);
        Assert.Equal(400, (await AddAsync(o.Tenant, proposal)).Status);
        Assert.Empty(await TemplatesAsync(o.Tenant, "FINE-1", "FINE-2", "FINE-3"));
        Assert.Equal(FmeaProposalStatus.Ready, (await LoadAsync(o.Tenant, foreign)).Status);
    }
}

internal static class JsonObjectExtensions
{
    /// <summary>Sets <paramref name="name"/> when <paramref name="when"/> (a test answer that leaves a field out altogether).</summary>
    public static JsonObject With(this JsonObject o, bool when, string name, object? value)
    {
        if (when) o[name] = JsonValue.Create(value);
        return o;
    }
}
