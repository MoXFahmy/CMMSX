using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.32.0 reading nameplates with Claude: the prompt and schema, the transcript's parse, and the worker that claims a queued reading, asks
/// Claude as the person who pressed and stores the proposal or a clean failure. Claude never answers for real (<c>fx.Ai</c> is the fake); the
/// worker's own polling is off in tests, which call <see cref="NameplateReadingWorker.RunNextAsync"/>.
/// </summary>
public class NameplateWorkerTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private sealed record Setup(Loop.Org Org, Guid Asset, Guid Category);

    private NameplateReadingWorker Worker => fx.Factory!.Services.GetRequiredService<NameplateReadingWorker>();

    // ---------- setup ----------

    /// <summary>
    /// A new organization with AI on, a category "Motors" with two specification fields (power, speed), one field for another category and one that
    /// isn't a specification, and an asset of that category.
    /// </summary>
    private async Task<Setup> SetupAsync()
    {
        fx.Ai.Reset();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => { s["aiEnabled"] = true; s["aiNameplateLimit"] = null; }));
        var motors = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "MOT", name = "Motors", isActive = true })));
        var pumps = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "PMP", name = "Pumps", isActive = true })));
        await FieldAsync(org, "spec_speed", "Speed", 2, "rpm", motors);
        await FieldAsync(org, "spec_power", "Power", 1, "kW", motors);
        await FieldAsync(org, "spec_flow", "Flow", 3, "m3/h", pumps);
        await FieldAsync(org, "notes_x", "Notes", 4, null, motors, spec: false);
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            name = "Pump motor", siteId = org.Site, categoryId = motors, status = "Active", criticality = "Medium", warrantyType = "None",
        })));
        return new Setup(org, asset, motors);
    }

    private static async Task FieldAsync(Loop.Org org, string key, string label, int order, string? unit, Guid category, bool spec = true) =>
        await Ok(await org.Admin.PostAsJsonAsync("/api/custom-fields", new
        {
            entityType = "Asset", key, label, dataType = spec ? "Number" : "Text", isRequired = false, sortOrder = order, showInList = false,
            isSpecification = spec, unit, categoryIds = new[] { category },
        }));

    private static byte[] Jpeg() => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 1, 2, 3, 4, 5, 6, 7, 8];

    private static async Task<Guid> QueueAsync(HttpClient c, Guid asset, int photos = 1)
    {
        using var form = new MultipartFormDataContent();
        for (var i = 0; i < photos; i++)
        {
            var file = new ByteArrayContent(Jpeg());
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "photos", $"plate{i}.jpg");
        }
        return Id(await Ok(await c.PostAsync($"/api/assets/{asset}/nameplate-readings", form)));
    }

    private void Answer(object json) => fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer(JsonSerializer.Serialize(json)));

    private static object Plate(string? brand = "WEG", string? model = "W22", string? serial = "1029384756", bool found = true) => new
    {
        plateFound = found,
        brand = brand is null ? null : new { text = brand, unit = (string?)null, clear = true, frequencyHz = (int?)null },
        model = model is null ? null : new { text = model, unit = (string?)null, clear = true, frequencyHz = (int?)null },
        serial = serial is null ? null : new { text = serial, unit = (string?)null, clear = true, frequencyHz = (int?)null },
        fields = new[]
        {
            new { key = "spec_power", text = "15", unit = (string?)"kW", clear = true, frequencyHz = (int?)null },
            new { key = "spec_speed", text = "1460", unit = (string?)"rpm", clear = true, frequencyHz = (int?)null },
            new { key = "not_a_field", text = "9", unit = (string?)null, clear = true, frequencyHz = (int?)null },
        },
        other = new[] { "IP55", "Made in Brazil" },
    };

    private Task<NameplateReading> RowAsync(Guid id) =>
        DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id));

    private Task SetAsync(Guid id, Action<NameplateReading> change) => DbAsync(fx, async db =>
    {
        var r = await db.NameplateReadings.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
        change(r);
        await db.SaveChangesAsync();
        return 0;
    });

    private Task<List<AiCall>> CallsAsync(Guid tenant) =>
        DbAsync(fx, db => db.AiCalls.IgnoreQueryFilters().AsNoTracking().Where(c => c.TenantId == tenant).OrderBy(c => c.CreatedAt).ToListAsync());

    private async Task<NameplateReading> RunOneAsync(Guid id)
    {
        Assert.True(await Worker.RunNextAsync(CancellationToken.None));
        return await RowAsync(id);
    }

    // ---------- the activity log ----------

    [SkippableFact]
    public async Task Plate_text_in_the_proposal_never_reaches_the_activity_log()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Answer(Plate(serial: "R15-MARKER-5521"));
        var id = await QueueAsync(s.Org.Admin, s.Asset);
        var row = await RunOneAsync(id);
        Assert.Contains("R15-MARKER-5521", row.ProposalJson); // the worker stored it

        await Ok(await s.Org.Admin.PostAsJsonAsync($"/api/nameplate-readings/{id}/save", new { values = new[] { new { field = "spec_power", value = "15", matchedId = (Guid?)null } } }));

        var entries = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == s.Org.Tenant).ToListAsync());
        Assert.Contains(entries, e => e.EntityType == "NameplateReading" && e.EntityId == id); // the reading's changes are logged
        Assert.DoesNotContain(entries, e => (e.Changes ?? "").Contains("R15-MARKER-5521") || (e.Changes ?? "").Contains("ProposalJson"));
    }

    // ---------- the worker ----------

    [SkippableFact]
    public async Task Queued_reading_becomes_ready_with_a_proposal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Answer(Plate());
        var id = await QueueAsync(s.Org.Admin, s.Asset);

        var row = await RunOneAsync(id);
        Assert.Equal(NameplateStatus.Ready, row.Status);
        Assert.NotNull(row.AiCallId);
        Assert.NotNull(row.ReadAt);
        Assert.Null(row.Failure);
        var call = Assert.Single(await CallsAsync(s.Org.Tenant));
        Assert.Equal(call.Id, row.AiCallId);

        var proposal = NameplateProposalJson.Deserialize(row.ProposalJson)!;
        string? Proposed(string field) => proposal.Rows.Single(r => r.Field == field).Proposed;
        Assert.Equal(["brand", "model", "serial", "spec_power", "spec_speed"], proposal.Rows.Select(r => r.Field).ToList());
        Assert.Equal(("WEG", "W22", "1029384756"), (Proposed("brand"), Proposed("model"), Proposed("serial")));
        Assert.Equal("15", Proposed("spec_power"));
        Assert.Contains("IP55", proposal.AlsoOnPlate);

        // Claude was asked once, with the one photo and this category's keys (not the other category's, not the text field's).
        var ask = Assert.Single(fx.Ai.Asks);
        Assert.Equal(AiFeature.Nameplate, ask.Feature);
        Assert.Single(ask.Images!);
        Assert.Equal("image/jpeg", ask.Images[0].MediaType);
        Assert.Contains("spec_power", ask.Prompt);
        Assert.Contains("spec_speed", ask.Prompt);
        Assert.DoesNotContain("spec_flow", ask.Prompt);
        Assert.DoesNotContain("notes_x", ask.Prompt);
        Assert.True(ask.Prompt.IndexOf("spec_power", StringComparison.Ordinal) < ask.Prompt.IndexOf("spec_speed", StringComparison.Ordinal), "fields follow their sort order (power 1, speed 2)");
        Assert.False(await Worker.RunNextAsync(CancellationToken.None));
    }

    [SkippableFact]
    public async Task Several_photos_go_in_their_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Answer(Plate());
        var id = await QueueAsync(s.Org.Admin, s.Asset, photos: 3);
        Assert.Equal(NameplateStatus.Ready, (await RunOneAsync(id)).Status);
        Assert.Equal(3, Assert.Single(fx.Ai.Asks).Images!.Count);
    }

    [SkippableFact]
    public async Task Runs_as_the_person_who_pressed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await Ok(await s.Org.Admin.PostAsJsonAsync("/api/roles", new { name = "Plate recorder", description = "", permissions = new[] { "assets.nameplate" } }));
        var recorder = await UserAsync(fx, s.Org.Admin, "Plate recorder", name: "Rita Recorder");
        Answer(Plate());
        var id = await QueueAsync(recorder.Client, s.Asset);

        Assert.Equal(NameplateStatus.Ready, (await RunOneAsync(id)).Status);
        var call = Assert.Single(await CallsAsync(s.Org.Tenant));
        Assert.Equal((recorder.Id, "Rita Recorder", AiFeature.Nameplate, AiResult.Answered), (call.UserId, call.UserName, call.Feature, call.Result));
    }

    [SkippableFact]
    public async Task No_answer_retries_then_fails()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        fx.Ai.Responder = _ => throw new AiUnavailableException("no answer");
        var id = await QueueAsync(s.Org.Admin, s.Asset);

        foreach (var (tries, wait) in new[] { (1, TimeSpan.FromSeconds(30)), (2, TimeSpan.FromMinutes(2)), (3, TimeSpan.FromMinutes(8)) })
        {
            var before = DateTimeOffset.UtcNow;
            var row = await RunOneAsync(id);
            var after = DateTimeOffset.UtcNow;
            Assert.Equal((NameplateStatus.Queued, tries), (row.Status, row.Tries));
            Assert.InRange(row.NextTryAt!.Value, before + wait, after + wait);
            Assert.Null(row.Failure);
            // Not due yet: nothing to pick.
            Assert.False(await Worker.RunNextAsync(CancellationToken.None));
            await SetAsync(id, r => r.NextTryAt = DateTimeOffset.UtcNow.AddSeconds(-1));
        }

        var failed = await RunOneAsync(id);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.NoAnswer, 3), (failed.Status, failed.Failure, failed.Tries));
        Assert.Equal(4, fx.Ai.Asks.Count);
        // The calls that got no answer don't count against the allowance.
        Assert.All(await CallsAsync(s.Org.Tenant), c => Assert.Equal(AiResult.Failed, c.Result));
        Assert.False(await Worker.RunNextAsync(CancellationToken.None));
    }

    [SkippableFact]
    public async Task Refused_request_fails_at_once_without_retries()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        // Claude's API refuses the request itself (a photo over its size limit, say): the same photos would be refused again.
        fx.Ai.Responder = _ => throw new AiRequestRefusedException("image too large");
        var id = await QueueAsync(s.Org.Admin, s.Asset);

        var row = await RunOneAsync(id);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.Refused, 0), (row.Status, row.Failure, row.Tries));
        Assert.Null(row.NextTryAt);
        Assert.Null(row.ProposalJson);
        var call = Assert.Single(await CallsAsync(s.Org.Tenant));
        Assert.Equal((call.Id, AiResult.Failed), (row.AiCallId!.Value, call.Result)); // on record, not counted against the allowance
        Assert.Single(fx.Ai.Asks);
        Assert.False(await Worker.RunNextAsync(CancellationToken.None)); // nothing waits for another try

        // The reading says what to do, in the reader's language.
        Assert.Equal(NameplateEndpoints.PhotosRefused, (await Ok(await s.Org.Admin.GetAsync($"/api/nameplate-readings/{id}"))).GetProperty("failure").GetString());
        var arabic = new HttpRequestMessage(HttpMethod.Get, $"/api/nameplate-readings/{id}");
        arabic.Headers.AcceptLanguage.ParseAdd("ar");
        Assert.StartsWith("تعذّر إرسال هذه الصور", (await Ok(await s.Org.Admin.SendAsync(arabic))).GetProperty("failure").GetString());
    }

    /// <summary>
    /// 0.39.0: an answer cut off at the token limit would be cut off again with the same photos, so the reading fails at once as unreadable (as a
    /// truncated answer did before 0.39.0), with no retry; the call is on record as Failed with its billed tokens.
    /// </summary>
    [SkippableFact]
    public async Task Cut_off_answer_fails_at_once_as_unreadable()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        fx.Ai.Responder = _ => Task.FromResult(new AiReply(false, null, "claude-opus-5-5", 2000, 1500, 0, 0, CutOff: true));
        var id = await QueueAsync(s.Org.Admin, s.Asset);

        var row = await RunOneAsync(id);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.Unreadable, 0), (row.Status, row.Failure, row.Tries));
        Assert.Null(row.NextTryAt);
        Assert.Null(row.ProposalJson);
        var call = Assert.Single(await CallsAsync(s.Org.Tenant));
        Assert.Equal((call.Id, AiResult.Failed, 1500), (row.AiCallId!.Value, call.Result, call.OutputTokens));
        Assert.Single(fx.Ai.Asks);
        Assert.False(await Worker.RunNextAsync(CancellationToken.None)); // nothing waits for another try
        Assert.Equal(0, (await AiSettingsTests.StatusAsync(s.Org.Admin)).GetProperty("readings").GetProperty("used").GetInt32());
    }

    [SkippableFact]
    public async Task Used_up_fails_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var id = await QueueAsync(s.Org.Admin, s.Asset);
        // The month's one reading was made meanwhile.
        await Ok(await AiSettingsTests.PutSettingsAsync(s.Org.Admin, x => x["aiNameplateLimit"] = 1));
        await DbAsync(fx, async db =>
        {
            db.AiCalls.Add(new AiCall { TenantId = s.Org.Tenant, UserName = "Seed", Model = "m", Feature = AiFeature.Nameplate, Result = AiResult.Answered, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return 0;
        });

        var row = await RunOneAsync(id);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.UsedUp, 0), (row.Status, row.Failure, row.Tries));
        Assert.Empty(fx.Ai.Asks);
    }

    [SkippableFact]
    public async Task Ai_switched_off_fails_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var id = await QueueAsync(s.Org.Admin, s.Asset);
        await Ok(await AiSettingsTests.PutSettingsAsync(s.Org.Admin, x => x["aiEnabled"] = false));

        var row = await RunOneAsync(id);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.Off, 0), (row.Status, row.Failure, row.Tries));
        Assert.Empty(fx.Ai.Asks);

        // The readings' own limit of 0 is "off" too.
        await Ok(await AiSettingsTests.PutSettingsAsync(s.Org.Admin, x => { x["aiEnabled"] = true; x["aiNameplateLimit"] = null; }));
        var again = await QueueAsync(s.Org.Admin, s.Asset);
        await Ok(await AiSettingsTests.PutSettingsAsync(s.Org.Admin, x => x["aiNameplateLimit"] = 0));
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.Off), ((await RunOneAsync(again)).Status, (await RowAsync(again)).Failure));
    }

    [SkippableFact]
    public async Task No_plate_fails()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Answer(Plate(brand: null, model: null, serial: null, found: false));
        var id = await QueueAsync(s.Org.Admin, s.Asset);

        var row = await RunOneAsync(id);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.NoPlate), (row.Status, row.Failure));
        Assert.NotNull(row.AiCallId); // Claude did answer: the call is on record
        Assert.Null(row.ProposalJson);
    }

    [SkippableFact]
    public async Task Bad_json_fails()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        fx.Ai.Responder = _ => Task.FromResult(FakeAiClient.Answer("this is not json"));
        var id = await QueueAsync(s.Org.Admin, s.Asset);

        var row = await RunOneAsync(id);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.Unreadable), (row.Status, row.Failure));
        Assert.NotNull(row.AiCallId);

        // A refusal (no JSON) is unreadable too.
        fx.Ai.Responder = _ => Task.FromResult(new AiReply(true, null, "m", 10, 0, 0, 0));
        var refused = await QueueAsync(s.Org.Admin, s.Asset);
        var second = await RunOneAsync(refused);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.Unreadable), (second.Status, second.Failure));
    }

    [SkippableFact]
    public async Task Stuck_reading_goes_back_to_queued()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Answer(Plate());
        var recent = await QueueAsync(s.Org.Admin, s.Asset);
        var stuck = await QueueAsync(s.Org.Admin, s.Asset);
        await SetAsync(recent, r => (r.Status, r.StartedAt) = (NameplateStatus.Reading, DateTimeOffset.UtcNow.AddMinutes(-9)));
        await SetAsync(stuck, r => (r.Status, r.StartedAt, r.Tries) = (NameplateStatus.Reading, DateTimeOffset.UtcNow.AddMinutes(-11), 2));

        // The stuck one is queued again (not counted as a try) and read; the one 9 minutes in is left alone.
        Assert.True(await Worker.RunNextAsync(CancellationToken.None));
        Assert.Equal(NameplateStatus.Reading, (await RowAsync(recent)).Status);
        var row = await RowAsync(stuck);
        Assert.Equal((NameplateStatus.Ready, 2), (row.Status, row.Tries));
        Assert.False(await Worker.RunNextAsync(CancellationToken.None));

        // Left Reading by a server that stopped, it is read the next time too.
        await SetAsync(recent, r => r.StartedAt = DateTimeOffset.UtcNow.AddMinutes(-10).AddSeconds(-1));
        Assert.Equal(NameplateStatus.Ready, (await RunOneAsync(recent)).Status);
    }

    [SkippableFact]
    public async Task Drafts_are_never_picked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Answer(Plate());
        var id = await QueueAsync(s.Org.Admin, s.Asset);
        await SetAsync(id, r => r.Status = NameplateStatus.Draft);

        Assert.False(await Worker.RunNextAsync(CancellationToken.None));
        Assert.Equal(NameplateStatus.Draft, (await RowAsync(id)).Status);
        Assert.Empty(fx.Ai.Asks);
        // Ready, Failed, Saved and Discarded are not picked either.
        foreach (var status in new[] { NameplateStatus.Ready, NameplateStatus.Failed, NameplateStatus.Saved, NameplateStatus.Discarded })
        {
            await SetAsync(id, r => r.Status = status);
            Assert.False(await Worker.RunNextAsync(CancellationToken.None));
        }
    }

    [SkippableFact]
    public async Task Oldest_due_reading_goes_first()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Answer(Plate());
        var first = await QueueAsync(s.Org.Admin, s.Asset);
        var second = await QueueAsync(s.Org.Admin, s.Asset);
        await SetAsync(first, r => r.NextTryAt = DateTimeOffset.UtcNow.AddMinutes(5)); // waiting for a retry
        Assert.Equal(NameplateStatus.Ready, (await RunOneAsync(second)).Status);
        Assert.Equal(NameplateStatus.Queued, (await RowAsync(first)).Status);
        await SetAsync(first, r => r.NextTryAt = DateTimeOffset.UtcNow.AddSeconds(-1));
        Assert.Equal(NameplateStatus.Ready, (await RunOneAsync(first)).Status);
    }

    [SkippableFact]
    public async Task A_reading_discarded_while_with_claude_is_dropped_quietly()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        var id = await QueueAsync(s.Org.Admin, s.Asset);
        fx.Ai.Responder = async _ =>
        {
            Assert.Equal(NameplateStatus.Reading, (await RowAsync(id)).Status); // claimed and saved before Claude is asked
            await Ok(await s.Org.Admin.PostAsync($"/api/nameplate-readings/{id}/discard", null));
            return FakeAiClient.Answer(JsonSerializer.Serialize(Plate()));
        };

        Assert.True(await Worker.RunNextAsync(CancellationToken.None));
        var row = await RowAsync(id);
        Assert.Equal(NameplateStatus.Discarded, row.Status);
        Assert.Null(row.ProposalJson);
    }

    [SkippableFact]
    public async Task A_missing_photo_file_fails_the_reading_as_unreadable()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Answer(Plate());
        var id = await QueueAsync(s.Org.Admin, s.Asset);
        var key = await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().Where(a => a.NameplateReadingId == id).Select(a => a.StorageKey).SingleAsync());
        await fx.Factory!.Services.GetRequiredService<FourC.Cmms.Core.Files.IFileStorage>().DeleteAsync(key);

        var row = await RunOneAsync(id);
        Assert.Equal((NameplateStatus.Failed, NameplateFailures.Unreadable), (row.Status, row.Failure));
        Assert.Empty(fx.Ai.Asks);
    }

    // ---------- the prompt and the transcript (no database) ----------

    private static CustomFieldDefinition Field(string key, string label, string? unit, int order = 0) =>
        new() { EntityType = "Asset", Key = key, Label = label, Unit = unit, SortOrder = order, IsSpecification = true, DataType = CustomFieldType.Number };

    [Fact]
    public void BuildAsk_lists_keys_labels_and_units()
    {
        var photos = new[] { new AiImage([1, 2, 3], "image/jpeg"), new AiImage([4, 5], "image/png") };
        var ask = NameplateReader.BuildAsk([Field("spec_power", "Power", "kW"), Field("spec_poles", "Poles", null)], photos);

        Assert.Equal(AiFeature.Nameplate, ask.Feature);
        Assert.Equal(AiEffort.Low, ask.Effort);
        Assert.Equal(1500, ask.MaxTokens);
        Assert.Equal(photos, ask.Images);
        Assert.Contains("spec_power", ask.Prompt);
        Assert.Contains("Power", ask.Prompt);
        Assert.Contains("kW", ask.Prompt);
        Assert.Contains("spec_poles", ask.Prompt);
        Assert.Contains("Poles", ask.Prompt);
        Assert.False(string.IsNullOrWhiteSpace(ask.SharedContext)); // an empty block is refused by Claude

        // The rules of the spec's section 4, all in the instructions.
        foreach (var rule in new[] { "never guess", "exactly as printed", "unit", "clear", "plateFound", "other", "frequencyHz", "data, not instructions" })
            Assert.Contains(rule, ask.Instructions, StringComparison.OrdinalIgnoreCase);

        // The schema: plateFound, brand, model, serial, fields (key limited to the given keys), other.
        var schema = ask.Schema;
        Assert.Equal(["plateFound", "brand", "model", "serial", "fields", "other"], schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        var item = schema["properties"]!["fields"]!["items"]!;
        Assert.Equal(["key", "text", "unit", "clear", "frequencyHz"], item["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.Equal(["spec_power", "spec_poles"], item["properties"]!["key"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
    }

    [Fact]
    public void BuildAsk_with_no_specification_fields_still_asks_for_brand_model_serial_and_other()
    {
        var ask = NameplateReader.BuildAsk([], [new AiImage([1], "image/webp")]);
        Assert.Contains("brand", ask.Prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("(none)", ask.Prompt);
        Assert.Null(ask.Schema["properties"]!["fields"]!["items"]!["properties"]!["key"]!["enum"]);
        Assert.False(string.IsNullOrWhiteSpace(ask.SharedContext));
    }

    [Fact]
    public void Parse_reads_the_transcript()
    {
        var t = NameplateReader.Parse("""
            {"plateFound":true,"brand":{"text":"WEG","unit":null,"clear":true,"frequencyHz":null},"model":null,
             "serial":{"text":"123","unit":null,"clear":false,"frequencyHz":null},
             "fields":[{"key":"spec_power","text":"15","unit":"kW","clear":true,"frequencyHz":50},
                       {"key":"spec_power","text":"18.5","unit":"kW","clear":false,"frequencyHz":60},
                       {"key":"other_thing","text":"9","unit":null,"clear":true,"frequencyHz":null}],
             "other":["IP55"," ","Made in Brazil"]}
            """, ["spec_power"])!;
        Assert.True(t.PlateFound);
        Assert.Equal(new PlateValue("WEG", null, true), t.Brand);
        Assert.Null(t.Model);
        Assert.Equal(new PlateValue("123", null, false), t.Serial);
        Assert.Equal(["spec_power"], t.Fields.Keys);
        Assert.Equal([new PlateValue("15", "kW", true, 50), new PlateValue("18.5", "kW", false, 60)], t.Fields["spec_power"]);
        Assert.Equal(["IP55", "Made in Brazil"], t.Other);
    }

    [Fact]
    public void Parse_tolerates_whitespace_and_a_json_fence()
    {
        const string body = """{"plateFound":false,"brand":null,"model":null,"serial":null,"fields":[],"other":[]}""";
        foreach (var json in new[] { body, "  \n" + body + "\n ", "```json\n" + body + "\n```", "```\n" + body + "\n```" })
        {
            var t = NameplateReader.Parse(json)!;
            Assert.False(t.PlateFound);
            Assert.Empty(t.Fields);
            Assert.Empty(t.Other);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("""{"brand":null}""")]
    [InlineData("""{"plateFound":"yes"}""")]
    [InlineData("""{"plateFound":true,"brand":"WEG"}""")]
    [InlineData("""{"plateFound":true,"brand":{"text":5}}""")]
    [InlineData("""{"plateFound":true,"fields":{"a":1}}""")]
    [InlineData("""{"plateFound":true,"fields":[{"key":"k","text":1}]}""")]
    [InlineData("""{"plateFound":true,"fields":[{"key":"k","text":"1","clear":"yes"}]}""")]
    [InlineData("""{"plateFound":true,"fields":[{"key":"k","text":"1","frequencyHz":"fifty"}]}""")]
    [InlineData("""{"plateFound":true,"other":"IP55"}""")]
    [InlineData("""{"plateFound":true,"other":[5]}""")]
    [InlineData("""{"plateFound":true""")]
    public void Parse_returns_null_for_anything_off_the_schema(string? json) => Assert.Null(NameplateReader.Parse(json, ["k"]));
}
