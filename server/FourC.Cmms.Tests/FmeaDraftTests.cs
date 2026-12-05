using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Features.Fmea;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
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
/// 0.39.0 Task 6: the AI draft of a category's failure modes: the facts it asks with, the ask, the check of the answer, the stored items and
/// "Add ticked". Claude never answers for real (<c>fx.Ai</c> is the fake).
/// </summary>
public class FmeaDraftTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string LimitText = "A category can have at most 50 failure modes.";
    private static readonly JsonSerializerOptions Json = FmeaProposals.PayloadJson;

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

    private Task<Guid> CategoryAsync(Guid tenant, string name = "Motors", string? description = null) => InTenantAsync(tenant, async db =>
    {
        var c = new AssetCategory { TenantId = tenant, Code = $"FD{Guid.NewGuid():N}"[..10], Name = name, Description = description };
        db.AssetCategories.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    });

    private Task<Guid> CodeAsync(Guid tenant, string code, string name, bool active = true, bool catchAll = false) => InTenantAsync(tenant, async db =>
    {
        var c = new FailureCode { TenantId = tenant, Code = code, Name = name, IsActive = active, IsCatchAll = catchAll };
        db.FailureCodes.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    });

    private static CustomFieldDefinition Field(Guid tenant, string key, string label, string? unit, bool spec, params Guid[] categories) => new()
    {
        TenantId = tenant, EntityType = "Asset", Key = key, Label = label, Unit = unit, IsSpecification = spec, DataType = CustomFieldType.Number, CategoryIds = categories.ToList(),
    };

    private static FmeaModeDraft Draft(string name, int s = 8, int o = 5, int d = 4, List<Guid>? codes = null, bool repeat = false) =>
        new(name, "Pump stops", "Wear", "Vibration checks", s, o, d, "History says so", codes ?? [],
            [new FmeaTaskDraft("Check bearing noise", FmeaStrategy.Inspect, 1, FrequencyUnit.Month, 0.5m,
                [new FmeaStep("Listen", null, StepType.Check, null), new FmeaStep("Read temperature", null, StepType.Number, "C")])], repeat);

    /// <summary>A proposal with one Open Mode item per draft, Ready; answers the proposal and its item ids in order.</summary>
    private Task<(Guid Proposal, List<Guid> Items)> ProposalAsync(Guid tenant, Guid category, params FmeaModeDraft[] drafts) => InTenantAsync(tenant, async db =>
    {
        var p = new FmeaProposal { TenantId = tenant, AssetCategoryId = category, Kind = FmeaProposalKind.Draft, Status = FmeaProposalStatus.Ready, RequestedByName = "Reader" };
        var n = 0;
        foreach (var d in drafts)
            p.Items.Add(new FmeaProposalItem { Sequence = ++n, Kind = FmeaItemKind.Mode, State = FmeaItemState.Open, PayloadJson = JsonSerializer.Serialize(d, Json) });
        db.FmeaProposals.Add(p);
        await db.SaveChangesAsync();
        return (p.Id, p.Items.OrderBy(i => i.Sequence).Select(i => i.Id).ToList());
    });

    /// <summary>Runs Add ticked as the draft's organization and answers the HTTP status and body it would send.</summary>
    private async Task<(int Status, JsonElement Body)> AddAsync(Guid tenant, Guid proposal, params Guid[] ticked)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        var p = await db.FmeaProposals.Include(x => x.Items).SingleAsync(x => x.Id == proposal);
        var result = await FmeaDraft.AddAsync(p, ticked, db, CancellationToken.None);
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Response.Body = new MemoryStream();
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        var text = await new StreamReader(http.Response.Body).ReadToEndAsync();
        return (http.Response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private Task<List<FailureMode>> ModesAsync(Guid tenant, Guid category) => InTenantAsync(tenant, db =>
        db.FailureModes.AsNoTracking().Include(m => m.Codes).Include(m => m.Tasks).AsSplitQuery().Where(m => m.AssetCategoryId == category).OrderBy(m => m.Sequence).ToListAsync());

    private Task<FmeaProposal> LoadAsync(Guid tenant, Guid proposal) =>
        InTenantAsync(tenant, db => db.FmeaProposals.AsNoTracking().Include(p => p.Items).SingleAsync(p => p.Id == proposal));

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    // ---------------- Facts ----------------

    [SkippableFact]
    public async Task Facts_cover_specs_models_history_and_codes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant, "Motors", "Electric motors");
        var other = await CategoryAsync(o.Tenant, "Pumps");
        var (bearing, lube) = (await CodeAsync(o.Tenant, "BRG", "Bearing wear"), await CodeAsync(o.Tenant, "LUB", "Lube failure"));
        await CodeAsync(o.Tenant, "GEN", "General fault", catchAll: true);
        await CodeAsync(o.Tenant, "OLD", "Retired cause", active: false);
        await InTenantAsync(o.Tenant, async db =>
        {
            db.CustomFields.AddRange(Field(o.Tenant, "spec_power", "Power", "kW", true, category), Field(o.Tenant, "spec_speed", "Speed", "rpm", true, category),
                Field(o.Tenant, "spec_volt", "Voltage", "V", true), Field(o.Tenant, "spec_flow", "Flow", "m3/h", true, other), Field(o.Tenant, "notes_x", "Notes", null, false, category));
            var noise = new Symptom { TenantId = o.Tenant, Code = "NOI", Name = "Noise" };
            var vibration = new Symptom { TenantId = o.Tenant, Code = "VIB", Name = "Vibration" };
            var replace = new Remedy { TenantId = o.Tenant, Code = "RPL", Name = "Replace bearing" };
            db.AddRange(noise, vibration, replace);
            Asset A(string n, string? make, string? model, AssetStatus status = AssetStatus.Active) => new()
            {
                TenantId = o.Tenant, AssetNumber = n, Name = n, SiteId = o.Site, CategoryId = category, Manufacturer = make, Model = model, Status = status,
            };
            var assets = new[] { A("M-1", "ABB", "M1"), A("M-2", "ABB", "M1"), A("M-3", "ABB", "M1"), A("M-4", "Siemens", "M2"), A("M-5", "Siemens", "M2"), A("M-6", "Siemens", "M2", AssetStatus.Disposed) };
            db.Assets.AddRange(assets);
            WorkOrder W(Asset a, int daysAgo, Symptom? s, Remedy? r, decimal? down, WorkType type = WorkType.Breakdown) => new()
            {
                TenantId = o.Tenant, Number = $"WO-{Guid.NewGuid():N}"[..14], Title = "Stopped", SiteId = o.Site, AssetId = a.Id, Type = type, Status = WorkOrderStatus.Completed,
                SymptomId = s?.Id, FailureCodeId = bearing, RemedyId = r?.Id, DowntimeHours = down, CreatedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo),
            };
            db.WorkOrders.AddRange(
                W(assets[0], 30, noise, replace, 4), W(assets[1], 90, noise, replace, 6), W(assets[2], 400, vibration, null, 2),
                W(assets[3], 4 * 365, noise, replace, 9),                      // four years old: left out
                W(assets[4], 20, noise, replace, 1, WorkType.Preventive));     // not a breakdown: left out
            db.FailureModes.Add(new FailureMode { TenantId = o.Tenant, AssetCategoryId = category, Name = "Bearing seizure", Severity = 8, Occurrence = 5, Detection = 5, Sequence = 1 });
            db.FailureModes.Add(new FailureMode { TenantId = o.Tenant, AssetCategoryId = category, Name = "Overheating", Severity = 6, Occurrence = 4, Detection = 4, Sequence = 2, IsActive = false });
            db.FailureModes.Add(new FailureMode { TenantId = o.Tenant, AssetCategoryId = other, Name = "Seal leak", Severity = 6, Occurrence = 4, Detection = 4, Sequence = 1 });
            return await db.SaveChangesAsync();
        });

        var facts = await InTenantAsync(o.Tenant, db => FmeaDraft.FactsAsync(db, category, Today, TimeZoneInfo.Utc, CancellationToken.None));

        Assert.Equal(("Motors", "Electric motors"), (facts.CategoryName, facts.Description));
        Assert.Equal(["Power", "Speed", "Voltage"], facts.Specs.Select(s => s.Name).Order().ToList());
        Assert.Equal("kW", facts.Specs.Single(s => s.Name == "Power").Unit);
        Assert.Equal(5, facts.AssetCount);
        Assert.Equal([("ABB", "M1", 3), ("Siemens", "M2", 2)], facts.Models.Select(m => (m.Manufacturer, m.Model, m.Count)).ToList());
        // Three years of breakdowns on counted assets: two "Noise / Replace bearing" (10 hours) and one "Vibration" with no remedy; the old one and the PM are out.
        Assert.Equal(3, facts.History.Sum(h => h.Count));
        var top = facts.History[0];
        Assert.Equal(("Noise", "Bearing wear", "Replace bearing", 2, 10m), (top.Symptom, top.Cause, top.Remedy, top.Count, top.DowntimeHours));
        Assert.Equal(("Vibration", "Bearing wear", null, 1), (facts.History[1].Symptom, facts.History[1].Cause, facts.History[1].Remedy, facts.History[1].Count));
        // A new organization starts with its own cause codes: keys c1, c2… follow the code order; the catch-all and the inactive ones are left out.
        Assert.Equal(Enumerable.Range(1, facts.Codes.Count).Select(n => $"c{n}").ToList(), facts.Codes.Select(c => c.Key).ToList());
        Assert.Equal(facts.Codes.Select(c => c.Code).Order(StringComparer.Ordinal).ToList(), facts.Codes.Select(c => c.Code).ToList());
        Assert.Contains(facts.Codes, c => c == (c.Key, bearing, "BRG", "Bearing wear"));
        Assert.Contains(facts.Codes, c => c == (c.Key, lube, "LUB", "Lube failure"));
        Assert.DoesNotContain(facts.Codes, c => c.Code is "GEN" or "OLD");
        var usable = await InTenantAsync(o.Tenant, db => db.FailureCodes.Where(c => c.IsActive && !c.IsCatchAll).Select(c => c.Id).ToListAsync());
        Assert.Equal(usable.Order().ToList(), facts.Codes.Select(c => c.Id).Order().ToList());
        Assert.Equal(["Bearing seizure", "Overheating"], facts.ExistingModes.Order().ToList());
    }

    [SkippableFact]
    public async Task Facts_count_assets_of_every_site_for_a_site_limited_reader()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Alex", isActive = true })));
        await InTenantAsync(o.Tenant, async db =>
        {
            db.Assets.Add(new Asset { TenantId = o.Tenant, AssetNumber = "A-1", Name = "A-1", SiteId = o.Site, CategoryId = category, Status = AssetStatus.Active });
            db.Assets.Add(new Asset { TenantId = o.Tenant, AssetNumber = "B-1", Name = "B-1", SiteId = siteB, CategoryId = category, Status = AssetStatus.Active });
            return await db.SaveChangesAsync();
        });
        using var scope = fx.Factory!.Services.CreateScope();
        await using var limited = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(),
            new FixedTenantContext(o.Tenant, null, "Reader", siteIds: [o.Site]));
        Assert.Equal(1, await limited.Assets.CountAsync(a => a.CategoryId == category));
        var facts = await FmeaDraft.FactsAsync(limited, category, Today, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.Equal(2, facts.AssetCount);
    }

    // ---------------- The ask ----------------

    [Fact]
    public void Ask_is_long_streamed_and_english()
    {
        var facts = new FmeaDraft.DraftFacts("Motors", "Electric motors", [("Power", "kW")], 5, [("ABB", "M1", 3)], [new FmeaDraft.HistoryLine("Noise", "Bearing wear", "Replace", 2, 10m)],
            [("c1", Guid.NewGuid(), "BRG", "Bearing wear")], ["Bearing seizure"]);
        var ask = FmeaDraft.BuildAsk(facts);

        Assert.Equal(AiFeature.FmeaDraft, ask.Feature);
        Assert.Equal(AiEffort.Medium, ask.Effort);
        Assert.Equal(32000, ask.MaxTokens);
        Assert.Equal(TimeSpan.FromSeconds(600), ask.Timeout);
        Assert.Equal(32000, FmeaDraft.MaxTokens);
        Assert.Equal(TimeSpan.FromSeconds(600), FmeaDraft.Timeout);
        var schema = ask.Schema.ToJsonString();
        Assert.DoesNotContain("maxItems", schema);
        Assert.DoesNotContain("minimum", schema);
        Assert.Contains("runToFailure", schema);
        Assert.Contains("conditionCheck", schema);
        Assert.Contains("failureCodeIds", schema);
        Assert.Contains("English", ask.Instructions + ask.SharedContext);
        // The facts are in this call's own prompt, the rules and scales in the cached part.
        Assert.Contains("Motors", ask.Prompt);
        Assert.Contains("c1", ask.Prompt);
        Assert.Contains("Bearing seizure", ask.Prompt);
        Assert.DoesNotContain("Bearing seizure", ask.SharedContext);
        Assert.Contains("Hazardous without warning", ask.SharedContext);
        Assert.Contains("at most 12 failure modes", ask.SharedContext);
        // A new schema each time: a JSON node belongs to one request only.
        Assert.NotSame(ask.Schema, FmeaDraft.BuildAsk(facts).Schema);
    }

    // ---------------- Validation ----------------

    private static JsonObject ModeJson(string name, object? severity = null, object? occurrence = null, string? effect = null, string[]? codes = null, int tasks = 1, int steps = 1,
        string strategy = "inspect") => new()
    {
        ["name"] = name, ["effect"] = effect ?? "Stops", ["causes"] = "Wear", ["controls"] = "Checks", ["severity"] = JsonValue.Create(severity ?? 7), ["occurrence"] = JsonValue.Create(occurrence ?? 5),
        ["detection"] = 4, ["ratingReason"] = "Because", ["failureCodeIds"] = new JsonArray((codes ?? []).Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
        ["tasks"] = new JsonArray(Enumerable.Range(1, tasks).Select(t => (JsonNode)new JsonObject
        {
            ["description"] = $"Task {t}", ["strategy"] = strategy, ["frequency"] = 2, ["unit"] = "month", ["estimatedHours"] = 1.5,
            ["steps"] = new JsonArray(Enumerable.Range(1, steps).Select(s => (JsonNode)new JsonObject { ["text"] = $"Step {s}", ["type"] = "check", ["unit"] = null }).ToArray()),
        }).ToArray()),
    };

    private static string Answer(params JsonObject[] modes) => new JsonObject { ["modes"] = new JsonArray(modes.Select(m => (JsonNode)m).ToArray()) }.ToJsonString();

    [Fact]
    public void Validation_drops_unknown_codes_clamps_ratings_and_cuts_limits()
    {
        var c1 = Guid.NewGuid();
        var keys = new Dictionary<string, Guid> { ["c1"] = c1 };
        var modes = Enumerable.Range(1, 14).Select(n => ModeJson($"Mode {n}")).ToList();
        modes[0] = ModeJson("Mode 1", severity: 0, occurrence: 12, effect: new string('e', 400), codes: ["c1", "c99", "c1"], tasks: 4, steps: 12);
        modes[1] = ModeJson("Mode 2", strategy: "runToFailure");

        var result = FmeaDraft.Validate(Answer(modes.ToArray()), keys, []);

        Assert.Equal(12, result.Count);
        Assert.Equal(Enumerable.Range(1, 12).Select(n => $"Mode {n}").ToList(), result.Select(m => m.Name).ToList());
        var first = result[0];
        Assert.Equal((1, 10), (first.Severity, first.Occurrence));
        Assert.Equal([c1], first.FailureCodeIds);
        Assert.Equal(3, first.Tasks.Count);
        Assert.Equal(10, first.Tasks[0].Steps.Count);
        Assert.Equal(300, first.Effect!.Length);
        Assert.Equal((2, FrequencyUnit.Month), (first.Tasks[0].Frequency, first.Tasks[0].Unit));
        // Run to failure has no interval, whatever the answer said.
        var run = result[1].Tasks.Single();
        Assert.Equal((FmeaStrategy.RunToFailure, null, null), (run.Strategy, run.Frequency, run.Unit));
    }

    [Fact]
    public void Validation_drops_blank_names_repeats_in_the_answer_and_unusable_tasks()
    {
        var modes = new[] { ModeJson("  "), ModeJson("Seal leak"), ModeJson("SEAL LEAK "), ModeJson("Bearing seizure", strategy: "dance") };
        var result = FmeaDraft.Validate(Answer(modes), new Dictionary<string, Guid>(), []);

        Assert.Equal(["Seal leak", "Bearing seizure"], result.Select(m => m.Name).ToList());
        Assert.Empty(result[1].Tasks);                                  // a strategy that isn't one drops its task
        Assert.Empty(FmeaDraft.Validate("not json", new Dictionary<string, Guid>(), []));
        Assert.Empty(FmeaDraft.Validate("{}", new Dictionary<string, Guid>(), []));
    }

    [Fact]
    public void A_repeat_of_an_existing_mode_is_marked()
    {
        var result = FmeaDraft.Validate(Answer(ModeJson("bearing seizure "), ModeJson("Overheating")), new Dictionary<string, Guid>(), ["Bearing seizure"]);

        Assert.True(result.Single(m => m.Name == "bearing seizure").AlreadyInFmea);
        Assert.False(result.Single(m => m.Name == "Overheating").AlreadyInFmea);
    }

    // ---------------- Read ----------------

    private async Task<FmeaReadResult> ReadAsync(Loop.Org o, Guid category)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(o.Tenant, null, "Reader");
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
        var ai = new AiService(db, ctx, fx.Ai, scope.ServiceProvider.GetRequiredService<IOptions<AiOptions>>(), NullLogger<AiService>.Instance);
        var p = new FmeaProposal { TenantId = o.Tenant, AssetCategoryId = category, Kind = FmeaProposalKind.Draft, Status = FmeaProposalStatus.Reading, RequestedByName = "Reader" };
        return await FmeaDraft.ReadAsync(p, new FmeaReadContext(db, ai, scope.ServiceProvider.GetRequiredService<IFileStorage>()), CancellationToken.None);
    }

    [SkippableFact]
    public async Task Read_stores_mode_items()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        // The organization's own cause codes come first by code: "c1" is the first usable one.
        var code = await InTenantAsync(o.Tenant, db => db.FailureCodes.Where(c => c.IsActive && !c.IsCatchAll).OrderBy(c => c.Code).Select(c => c.Id).FirstAsync());
        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer(Answer(ModeJson("Bearing seizure", codes: ["c1"], tasks: 2), ModeJson("Overheating"))));

        var read = await ReadAsync(o, category);

        Assert.Equal(2, read.Items.Count);
        Assert.All(read.Items, i => Assert.Equal((FmeaItemKind.Mode, FmeaItemState.Open), (i.Kind, i.State)));
        Assert.Equal([1, 2], read.Items.Select(i => i.Sequence).ToList());
        var first = JsonSerializer.Deserialize<FmeaModeDraft>(read.Items[0].PayloadJson, Json)!;
        Assert.Equal(("Bearing seizure", 7, 5, 4), (first.Name, first.Severity, first.Occurrence, first.Detection));
        Assert.Equal([code], first.FailureCodeIds);
        Assert.Equal(2, first.Tasks.Count);
        Assert.Equal(FmeaStrategy.Inspect, first.Tasks[0].Strategy);
        Assert.Contains("\"strategy\":\"Inspect\"", read.Items[0].PayloadJson);   // enums as the API writes them
        Assert.Contains("\"name\":\"Bearing seizure\"", read.Items[0].PayloadJson);
        Assert.Null(read.PageCount);
        Assert.Contains("Bearing seizure", read.AnswerJson);
        var call = await DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().SingleAsync(c => c.Id == read.AiCallId));
        Assert.Equal((AiFeature.FmeaDraft, category, AiResult.Answered), (call.Feature, call.AssetCategoryId, call.Result));
        var ask = Assert.Single(fx.Ai.Asks);
        Assert.Contains("c1 ", ask.Prompt);
        Assert.Equal(TimeSpan.FromSeconds(600), ask.Timeout);
    }

    [SkippableFact]
    public async Task A_refusal_is_a_clean_failure()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);

        fx.Ai.Responder = _ => Task.FromResult(new AiReply(true, null, "claude-opus-5-5", 100, 0, 0, 0));
        var refused = await Assert.ThrowsAsync<FmeaFailedException>(() => ReadAsync(o, category));
        Assert.Equal(FmeaFailures.Refused, refused.Key);

        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer("this is not json"));
        var junk = await Assert.ThrowsAsync<FmeaFailedException>(() => ReadAsync(o, category));
        Assert.Equal(FmeaFailures.Refused, junk.Key);
    }

    [Fact]
    public void A_wrong_typed_field_drops_only_that_field()
    {
        var bad = ModeJson("Bearing seizure", severity: "high");
        bad["tasks"]![0]!["estimatedHours"] = JsonNode.Parse("1e40");
        var result = FmeaDraft.Validate(Answer(bad, ModeJson("Overheating", severity: 9)), new Dictionary<string, Guid>(), []);

        Assert.Equal(["Bearing seizure", "Overheating"], result.Select(m => m.Name).ToList());
        Assert.Equal(5, result[0].Severity);
        Assert.Null(result[0].Tasks.Single().EstimatedHours);
        Assert.Equal("Task 1", result[0].Tasks.Single().Description);
        Assert.Equal((9, 1.5m), (result[1].Severity, result[1].Tasks.Single().EstimatedHours));
    }

    [SkippableFact]
    public async Task An_answer_with_no_usable_modes_is_a_clean_failure()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer(Answer(ModeJson("  "))));

        var failed = await Assert.ThrowsAsync<FmeaFailedException>(() => ReadAsync(o, category));
        Assert.Equal(FmeaFailures.Refused, failed.Key);

        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer("{\"other\": []}"));
        Assert.Equal(FmeaFailures.Refused, (await Assert.ThrowsAsync<FmeaFailedException>(() => ReadAsync(o, category))).Key);
    }

    [SkippableFact]
    public async Task A_cut_off_answer_is_left_to_the_caller()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        fx.Ai.Responder = _ => Task.FromResult(new AiReply(false, null, "claude-opus-5-5", 2000, 32000, 0, 0, CutOff: true));

        var problem = await Assert.ThrowsAsync<AiProblem>(() => ReadAsync(o, category));

        Assert.True(problem.CutOff);
    }

    // ---------------- Add ticked ----------------

    [SkippableFact]
    public async Task Add_ticked_creates_modes_with_their_tasks_and_closes_the_proposal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var code = await CodeAsync(o.Tenant, "BRG", "Bearing wear");
        var (proposal, items) = await ProposalAsync(o.Tenant, category, Draft("Bearing seizure", 9, 6, 4, [code]), Draft("Overheating"), Draft("Seal leak"));

        var first = await AddAsync(o.Tenant, proposal, items[0]);

        Assert.Equal(200, first.Status);
        var createdFirst = first.Body.GetProperty("created").EnumerateArray().Select(x => x.GetGuid()).ToList();
        Assert.Single(createdFirst);
        Assert.Equal(FmeaProposalStatus.Ready, (await LoadAsync(o.Tenant, proposal)).Status);       // two items still Open

        await InTenantAsync(o.Tenant, db => db.FmeaProposalItems.Where(i => i.Id == items[2]).ExecuteUpdateAsync(s => s.SetProperty(i => i.State, FmeaItemState.Dismissed)));
        var second = await AddAsync(o.Tenant, proposal, items[1]);

        Assert.Equal(200, second.Status);
        var createdSecond = second.Body.GetProperty("created").EnumerateArray().Select(x => x.GetGuid()).ToList();
        var modes = await ModesAsync(o.Tenant, category);
        Assert.Equal(2, modes.Count);
        Assert.Equal([createdFirst[0], createdSecond[0]], modes.Select(m => m.Id).ToList());
        Assert.Equal([1, 2], modes.Select(m => m.Sequence).ToList());
        Assert.All(modes, m => Assert.Equal(FailureModeSource.AiDraft, m.Source));
        var seizure = modes[0];
        Assert.Equal(("Bearing seizure", 9, 6, 4, 216, true), (seizure.Name, seizure.Severity, seizure.Occurrence, seizure.Detection, seizure.Rpn, seizure.IsActive));
        Assert.Equal([code], seizure.Codes.Select(c => c.FailureCodeId).ToList());
        var task = Assert.Single(seizure.Tasks);
        Assert.Equal(("Check bearing noise", FmeaStrategy.Inspect, 1, FrequencyUnit.Month, 0.5m), (task.Description, task.Strategy, task.Frequency, task.Unit, task.EstimatedHours));
        Assert.Equal(["Listen", "Read temperature"], FmeaSteps.Read(task.StepsJson).Select(s => s.Description).ToList());
        Assert.Equal(StepType.Number, FmeaSteps.Read(task.StepsJson)[1].Type);

        var done = await LoadAsync(o.Tenant, proposal);
        Assert.Equal(FmeaProposalStatus.Closed, done.Status);
        var byId = done.Items.ToDictionary(i => i.Id);
        Assert.Equal((FmeaItemState.Added, createdFirst[0]), (byId[items[0]].State, byId[items[0]].CreatedId));
        Assert.Equal((FmeaItemState.Added, createdSecond[0]), (byId[items[1]].State, byId[items[1]].CreatedId));
        Assert.Equal((FmeaItemState.Dismissed, null), (byId[items[2]].State, byId[items[2]].CreatedId));
    }

    [SkippableFact]
    public async Task Add_ticked_numbers_the_modes_of_one_batch_after_the_category_s_last()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        await InTenantAsync(o.Tenant, db =>
        {
            db.FailureModes.Add(new FailureMode { TenantId = o.Tenant, AssetCategoryId = category, Name = "Old", Severity = 5, Occurrence = 5, Detection = 5, Sequence = 7 });
            return db.SaveChangesAsync();
        });
        var (proposal, items) = await ProposalAsync(o.Tenant, category, Draft("One"), Draft("Two"), Draft("Three"));

        Assert.Equal(200, (await AddAsync(o.Tenant, proposal, items.ToArray())).Status);

        var modes = await ModesAsync(o.Tenant, category);
        Assert.Equal([7, 8, 9, 10], modes.Select(m => m.Sequence).ToList());
        Assert.Equal(["Old", "One", "Two", "Three"], modes.Select(m => m.Name).ToList());
    }

    [SkippableFact]
    public async Task Add_ticked_refuses_past_the_category_limit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        await InTenantAsync(o.Tenant, db =>
        {
            db.FailureModes.AddRange(Enumerable.Range(1, 49).Select(n => new FailureMode
            {
                TenantId = o.Tenant, AssetCategoryId = category, Name = $"Existing {n}", Severity = 5, Occurrence = 5, Detection = 5, Sequence = n,
            }));
            return db.SaveChangesAsync();
        });
        var (proposal, items) = await ProposalAsync(o.Tenant, category, Draft("One"), Draft("Two"));

        var refused = await AddAsync(o.Tenant, proposal, items.ToArray());

        Assert.Equal(400, refused.Status);
        var messages = refused.Body.GetProperty("errors").EnumerateObject().SelectMany(p => p.Value.EnumerateArray().Select(m => m.GetString())).ToList();
        Assert.Contains(LimitText, messages);
        Assert.Equal(49, (await ModesAsync(o.Tenant, category)).Count);                // nothing created, not even the first
        var after = await LoadAsync(o.Tenant, proposal);
        Assert.Equal(FmeaProposalStatus.Ready, after.Status);
        Assert.All(after.Items, i => Assert.Equal((FmeaItemState.Open, null), (i.State, i.CreatedId)));

        // One fits: the 50th.
        Assert.Equal(200, (await AddAsync(o.Tenant, proposal, items[0])).Status);
        Assert.Equal(50, (await ModesAsync(o.Tenant, category)).Count);
    }

    [SkippableFact]
    public async Task Add_ticked_refuses_when_any_ticked_mode_is_invalid_and_adds_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var retired = await CodeAsync(o.Tenant, "OLD", "Retired", active: false);
        var (proposal, items) = await ProposalAsync(o.Tenant, category, Draft("Fine"), Draft("Linked to a retired code", codes: [retired]));

        var refused = await AddAsync(o.Tenant, proposal, items.ToArray());

        Assert.Equal(400, refused.Status);
        Assert.Empty(await ModesAsync(o.Tenant, category));
        Assert.All((await LoadAsync(o.Tenant, proposal)).Items, i => Assert.Equal(FmeaItemState.Open, i.State));
    }

    [SkippableFact]
    public async Task Add_ticked_adds_only_open_items_of_a_ready_proposal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await SetupAsync();
        var category = await CategoryAsync(o.Tenant);
        var other = await CategoryAsync(o.Tenant, "Pumps");
        var (proposal, items) = await ProposalAsync(o.Tenant, category, Draft("One"), Draft("Two"));
        var (foreign, foreignItems) = await ProposalAsync(o.Tenant, other, Draft("Elsewhere"));

        Assert.Equal(200, (await AddAsync(o.Tenant, proposal, items[0])).Status);
        // The same item again, an item of another proposal and an unknown id add nothing: nothing ticked is left.
        var again = await AddAsync(o.Tenant, proposal, items[0], foreignItems[0], Guid.NewGuid());
        Assert.Equal(400, again.Status);
        Assert.Single(await ModesAsync(o.Tenant, category));
        Assert.Empty(await ModesAsync(o.Tenant, other));

        // A proposal that is not Ready (failed, closed) takes no more.
        await InTenantAsync(o.Tenant, db => db.FmeaProposals.Where(p => p.Id == foreign).ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, FmeaProposalStatus.Closed)));
        Assert.Equal(409, (await AddAsync(o.Tenant, foreign, foreignItems[0])).Status);
        Assert.Empty(await ModesAsync(o.Tenant, other));
    }
}
