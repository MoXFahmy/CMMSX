using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.32.0 nameplate readings: the upload that queues one, its view, the waiting list, retry, discard and the 30-day clean-up. No worker
/// runs here (nothing reads the plates); a reading's later states are set straight in the database.
/// </summary>
public class NameplateReadingTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string OneToThree = "A reading takes 1 to 3 photos.";
    private const string AlreadyClosed = "This reading was already saved or discarded.";

    // ---------- setup ----------

    /// <summary>A new organization with AI on and the readings' limit as given (empty = the ceiling).</summary>
    private async Task<Loop.Org> SetupAsync(int? readingsLimit = null, bool aiEnabled = true)
    {
        fx.Ai.Reset();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => { s["aiEnabled"] = aiEnabled; s["aiNameplateLimit"] = readingsLimit; }));
        return org;
    }

    private static async Task<Guid> AssetAsync(Loop.Org org, Guid? siteId = null, string name = "Pump motor") =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            name, siteId = siteId ?? org.Site, status = "Active", criticality = "Medium", warrantyType = "None",
        })));

    /// <summary>File contents that start like the given kind ("jpeg", "png", "webp", "gif", anything else is plain text).</summary>
    private static byte[] Bytes(string kind, int size = 256)
    {
        byte[] head = kind switch
        {
            "jpeg" => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00],
            "png" => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D],
            "webp" => [.. "RIFF"u8, 0x24, 0x00, 0x00, 0x00, .. "WEBPVP8 "u8],
            "gif" => [.. "GIF89a"u8],
            _ => [.. Encoding.ASCII.GetBytes("hello, not a photo")],
        };
        var all = new byte[Math.Max(size, head.Length)];
        head.CopyTo(all, 0);
        return all;
    }

    private sealed record Photo(string Name, byte[] Content, string Type = "image/jpeg");

    private static Photo Jpeg(string name = "plate.jpg") => new(name, Bytes("jpeg"));

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient c, Guid assetId, params Photo[] photos)
    {
        using var form = new MultipartFormDataContent();
        foreach (var p in photos)
        {
            var file = new ByteArrayContent(p.Content);
            file.Headers.ContentType = new MediaTypeHeaderValue(p.Type);
            form.Add(file, "photos", p.Name);
        }
        return await c.PostAsync($"/api/assets/{assetId}/nameplate-readings", form);
    }

    private static async Task<Guid> ReadingAsync(HttpClient c, Guid assetId, params Photo[] photos)
    {
        var r = await UploadAsync(c, assetId, photos.Length == 0 ? [Jpeg()] : photos);
        var body = await Ok(r);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return Id(body);
    }

    private static Task<HttpResponseMessage> GetAsync(HttpClient c, string url, string? language = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (language is not null) request.Headers.AcceptLanguage.ParseAdd(language);
        return c.SendAsync(request);
    }

    private static async Task<JsonElement> ViewAsync(HttpClient c, Guid id, string? language = null) =>
        await Ok(await GetAsync(c, $"/api/nameplate-readings/{id}", language));

    private static Task<HttpResponseMessage> DiscardAsync(HttpClient c, Guid id) => c.PostAsync($"/api/nameplate-readings/{id}/discard", null);

    private static Task<HttpResponseMessage> RetryAsync(HttpClient c, Guid id) => c.PostAsync($"/api/nameplate-readings/{id}/retry", null);

    /// <summary>A refusal's status and (translated) title.</summary>
    private static async Task<(int Status, string Title)> RefusedAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.False(r.IsSuccessStatusCode, $"expected a refusal, got {(int)r.StatusCode}: {body}");
        return ((int)r.StatusCode, JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!);
    }

    private Task<NameplateReading> RowAsync(Guid id) =>
        DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id));

    private Task<List<Attachment>> PhotosAsync(Guid readingId) =>
        DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.NameplateReadingId == readingId).OrderBy(a => a.CreatedAt).ToListAsync());

    private Task<int> CountOnAssetAsync(Guid assetId) =>
        DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().CountAsync(r => r.AssetId == assetId));

    /// <summary>Sets a reading's state straight in the database (no worker runs in these tests).</summary>
    private Task SetAsync(Guid id, NameplateStatus status, string? failure = null, string? proposalJson = null, int tries = 0, DateTimeOffset? createdAt = null) =>
        DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().Where(r => r.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Status, status).SetProperty(r => r.Failure, failure).SetProperty(r => r.ProposalJson, proposalJson)
            .SetProperty(r => r.Tries, tries).SetProperty(r => r.NextTryAt, tries > 0 ? DateTimeOffset.UtcNow.AddMinutes(8) : null)
            .SetProperty(r => r.CreatedAt, r => createdAt ?? r.CreatedAt)));

    private async Task<bool> StoredAsync(string key)
    {
        await using var s = await fx.Factory!.Services.GetRequiredService<IFileStorage>().OpenReadAsync(key);
        return s is not null;
    }

    /// <summary>A role of the organization's own with just these permissions (people are given it with <see cref="Loop.UserAsync"/>).</summary>
    private static async Task RoleAsync(Loop.Org org, string name, string[] permissions) =>
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name, description = "", permissions }));

    // ---------- tests ----------

    [SkippableFact]
    public async Task Upload_queues_a_reading_with_hidden_photos()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);

        // An ordinary photo on the asset, shown as before.
        using (var form = new MultipartFormDataContent { { new StringContent("Asset"), "entityType" }, { new StringContent(asset.ToString()), "entityId" } })
        {
            var file = new ByteArrayContent(Bytes("jpeg"));
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "files", "pump.jpg");
            await Ok(await org.Admin.PostAsync("/api/attachments", form));
        }

        // The second photo is a PNG sent as "plate-close.jpg": the stored type is what the file is.
        var id = await ReadingAsync(org.Admin, asset, Jpeg("plate-whole.jpg"), new Photo("plate-close.jpg", Bytes("png")));

        var row = await RowAsync(id);
        Assert.Equal((org.Tenant, asset, NameplateStatus.Queued), (row.TenantId, row.AssetId, row.Status));
        Assert.Equal((org.AdminId, "Admin"), (row.RequestedById, row.RequestedByName));
        Assert.Null(row.ClientId);
        Assert.Equal(0, row.Tries);
        Assert.Null(row.ProposalJson);

        var photos = await PhotosAsync(id);
        Assert.Equal(2, photos.Count);
        Assert.All(photos, p => Assert.Equal(("Asset", asset, false), (p.EntityType, p.EntityId, p.IsNameplate)));
        Assert.Equal(["plate-whole.jpg", "plate-close.jpg"], photos.Select(p => p.FileName));
        Assert.Equal(["image/jpeg", "image/png"], photos.Select(p => p.ContentType));

        // The asset's attachment list doesn't show them; the ordinary photo is still there.
        var files = await Ok(await org.Admin.GetAsync($"/api/attachments?entityType=Asset&entityId={asset}"));
        Assert.Equal(["pump.jpg"], files.EnumerateArray().Select(f => f.GetProperty("fileName").GetString()));

        var view = await ViewAsync(org.Admin, id);
        Assert.Equal("Queued", view.GetProperty("status").GetString());
        Assert.Equal(asset, view.GetProperty("assetId").GetGuid());
        Assert.Equal(photos.Select(p => p.Id), view.GetProperty("photoIds").EnumerateArray().Select(p => p.GetGuid()));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("proposal").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("failure").ValueKind);
        Assert.True(view.GetProperty("canDiscard").GetBoolean());
        Assert.Equal("Admin", view.GetProperty("requestedByName").GetString());

        var waiting = await Ok(await org.Admin.GetAsync($"/api/assets/{asset}/nameplate-readings"));
        Assert.Equal([id], waiting.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));

        // Nothing reached Claude, and nothing counted against the allowance.
        Assert.Empty(fx.Ai.Asks);
        Assert.Equal(0, (await AiSettingsTests.StatusAsync(org.Admin)).GetProperty("readings").GetProperty("used").GetInt32());
    }

    [SkippableFact]
    public async Task Upload_needs_the_permission()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);

        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(viewer.Client, asset, Jpeg())).StatusCode);
        Assert.Equal(0, await CountOnAssetAsync(asset));

        // "Record nameplates" alone is enough (no "Edit assets", not even "View assets").
        await RoleAsync(org, "Plate recorder", ["assets.nameplate"]);
        var recorder = await UserAsync(fx, org.Admin, "Plate recorder");
        var id = await ReadingAsync(recorder.Client, asset);
        Assert.Equal(recorder.Id, (await RowAsync(id)).RequestedById);
        Assert.Equal("Queued", (await ViewAsync(recorder.Client, id)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync($"/api/nameplate-readings/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync($"/api/assets/{asset}/nameplate-readings")).StatusCode);
    }

    [SkippableFact]
    public async Task Upload_refused_when_readings_are_off_or_used_up()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");

        // Limit 0: off.
        var off = await SetupAsync(readingsLimit: 0);
        var offAsset = await AssetAsync(off);
        Assert.Equal((409, AiService.ReadingsOff), await RefusedAsync(await UploadAsync(off.Admin, offAsset, Jpeg())));

        // AI switched off: off too.
        var switchedOff = await SetupAsync(aiEnabled: false);
        var switchedOffAsset = await AssetAsync(switchedOff);
        Assert.Equal((409, AiService.ReadingsOff), await RefusedAsync(await UploadAsync(switchedOff.Admin, switchedOffAsset, Jpeg())));

        // This month's one reading already used: 429 with the limit and the renewal date, in the reader's language.
        var full = await SetupAsync(readingsLimit: 1);
        var fullAsset = await AssetAsync(full);
        await DbAsync(fx, async db =>
        {
            db.AiCalls.Add(new AiCall { TenantId = full.Tenant, UserName = "Seed", Model = "m", Feature = AiFeature.Nameplate, Result = AiResult.Answered, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        var (status, title) = await RefusedAsync(await UploadAsync(full.Admin, fullAsset, Jpeg()));
        Assert.Equal(429, status);
        Assert.StartsWith("This month's nameplate readings (1) are used up. They renew on ", title);
        using (var form = new MultipartFormDataContent())
        {
            var file = new ByteArrayContent(Bytes("jpeg"));
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "photos", "plate.jpg");
            var arabic = new HttpRequestMessage(HttpMethod.Post, $"/api/assets/{fullAsset}/nameplate-readings") { Content = form };
            arabic.Headers.AcceptLanguage.ParseAdd("ar");
            var (arStatus, arTitle) = await RefusedAsync(await full.Admin.SendAsync(arabic));
            Assert.Equal(429, arStatus);
            Assert.StartsWith("نفد رصيد قراءات اللوحات التعريفية لهذا الشهر (1)", arTitle);
        }

        // Nothing was kept from the refused presses.
        Assert.Equal(0, await CountOnAssetAsync(offAsset) + await CountOnAssetAsync(switchedOffAsset) + await CountOnAssetAsync(fullAsset));
        Assert.Equal(0, await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().CountAsync(a => a.EntityId == offAsset || a.EntityId == switchedOffAsset || a.EntityId == fullAsset)));
        Assert.Empty(fx.Ai.Asks);
    }

    [SkippableFact]
    public async Task Photo_count_type_and_size_are_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);

        Assert.Equal((400, OneToThree), await RefusedAsync(await UploadAsync(org.Admin, asset)));
        Assert.Equal((400, OneToThree), await RefusedAsync(await UploadAsync(org.Admin, asset, Jpeg("1.jpg"), Jpeg("2.jpg"), Jpeg("3.jpg"), Jpeg("4.jpg"))));

        // The type is read from the file itself: a text file named .jpg, a GIF and an empty file aren't photos.
        Assert.Equal((400, "notes.jpg isn't a photo (JPEG, PNG or WebP)."), await RefusedAsync(await UploadAsync(org.Admin, asset, Jpeg(), new Photo("notes.jpg", Bytes("text")))));
        Assert.Equal((400, "spin.gif isn't a photo (JPEG, PNG or WebP)."), await RefusedAsync(await UploadAsync(org.Admin, asset, new Photo("spin.gif", Bytes("gif"), "image/gif"))));
        Assert.Equal((400, "empty.jpg isn't a photo (JPEG, PNG or WebP)."), await RefusedAsync(await UploadAsync(org.Admin, asset, new Photo("empty.jpg", []))));

        // 10 MB is the most a photo may be.
        Assert.Equal((400, "big.jpg is larger than 10 MB."), await RefusedAsync(await UploadAsync(org.Admin, asset, Jpeg(), new Photo("big.jpg", Bytes("jpeg", 10 * 1024 * 1024 + 1)))));

        // The refusals left nothing behind.
        Assert.Equal(0, await CountOnAssetAsync(asset));
        Assert.Equal(0, await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().CountAsync(a => a.EntityId == asset)));

        // JPEG, PNG and WebP together; WebP is kept as WebP.
        var id = await ReadingAsync(org.Admin, asset, Jpeg(), new Photo("close.png", Bytes("png"), "image/png"), new Photo("phone.webp", Bytes("webp"), "image/webp"));
        Assert.Equal(["image/jpeg", "image/png", "image/webp"], (await PhotosAsync(id)).Select(p => p.ContentType));
    }

    [SkippableFact]
    public async Task Readings_of_hidden_assets_are_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var away = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Away", isActive = true })));
        var hidden = await AssetAsync(org, away, "Away pump");
        var id = await ReadingAsync(org.Admin, hidden);
        await SetAsync(id, NameplateStatus.Failed, NameplateFailures.NoAnswer);

        var tech = await UserAsync(fx, org.Admin, "Technician", [org.Site]);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(tech.Client, hidden, Jpeg())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tech.Client.GetAsync($"/api/nameplate-readings/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tech.Client.GetAsync($"/api/assets/{hidden}/nameplate-readings")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DiscardAsync(tech.Client, id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RetryAsync(tech.Client, id)).StatusCode);
        Assert.Equal(1, await CountOnAssetAsync(hidden));
        Assert.Equal(NameplateStatus.Failed, (await RowAsync(id)).Status);

        // An asset that doesn't exist, and a reading that doesn't, aren't found either.
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(org.Admin, Guid.NewGuid(), Jpeg())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.GetAsync($"/api/nameplate-readings/{Guid.NewGuid()}")).StatusCode);

        // The technician still reads plates on the assets of their own site.
        await ReadingAsync(tech.Client, await AssetAsync(org));
    }

    [SkippableFact]
    public async Task Another_recorder_can_view_but_not_discard()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var presser = await UserAsync(fx, org.Admin, "Technician", name: "Tech One");
        var other = await UserAsync(fx, org.Admin, "Technician", name: "Tech Two");
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");

        var id = await ReadingAsync(presser.Client, asset);
        Assert.True((await ViewAsync(presser.Client, id)).GetProperty("canDiscard").GetBoolean());

        // The reading belongs to the asset: another recorder sees it and its waiting list has it, but can't discard it.
        var seen = await ViewAsync(other.Client, id);
        Assert.Equal("Tech One", seen.GetProperty("requestedByName").GetString());
        Assert.False(seen.GetProperty("canDiscard").GetBoolean());
        Assert.Equal([id], (await Ok(await other.Client.GetAsync($"/api/assets/{asset}/nameplate-readings"))).EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, (await DiscardAsync(other.Client, id)).StatusCode);
        Assert.Equal(NameplateStatus.Queued, (await RowAsync(id)).Status);

        // Someone who may edit assets can.
        Assert.True((await ViewAsync(manager.Client, id)).GetProperty("canDiscard").GetBoolean());
        await Ok(await DiscardAsync(manager.Client, id));
        var row = await RowAsync(id);
        Assert.Equal((NameplateStatus.Discarded, manager.Id), (row.Status, row.ClosedById));
        Assert.NotNull(row.ClosedAt);
        Assert.False((await ViewAsync(presser.Client, id)).GetProperty("canDiscard").GetBoolean());
    }

    [SkippableFact]
    public async Task Discard_deletes_the_photos()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var id = await ReadingAsync(org.Admin, asset, Jpeg("a.jpg"), Jpeg("b.jpg"));
        var keys = (await PhotosAsync(id)).Select(p => p.StorageKey).ToList();
        Assert.Equal(2, keys.Count);
        foreach (var key in keys) Assert.True(await StoredAsync(key));

        var view = await Ok(await DiscardAsync(org.Admin, id));
        Assert.Equal("Discarded", view.GetProperty("status").GetString());
        Assert.Empty(view.GetProperty("photoIds").EnumerateArray());

        Assert.Empty(await PhotosAsync(id));
        foreach (var key in keys) Assert.False(await StoredAsync(key));
        var row = await RowAsync(id); // the reading itself stays, as Discarded
        Assert.Equal(NameplateStatus.Discarded, row.Status);
        Assert.False(row.IsDeleted);
        Assert.Empty((await Ok(await org.Admin.GetAsync($"/api/assets/{asset}/nameplate-readings"))).EnumerateArray());

        // Once closed, it stays closed.
        Assert.Equal((409, AlreadyClosed), await RefusedAsync(await DiscardAsync(org.Admin, id)));
        Assert.Equal((409, AlreadyClosed), await RefusedAsync(await RetryAsync(org.Admin, id)));
        var saved = await ReadingAsync(org.Admin, asset);
        await SetAsync(saved, NameplateStatus.Saved);
        Assert.Equal((409, AlreadyClosed), await RefusedAsync(await DiscardAsync(org.Admin, saved)));
        Assert.Single(await PhotosAsync(saved));
    }

    [SkippableFact]
    public async Task Retry_requeues_a_failed_reading()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var id = await ReadingAsync(org.Admin, asset);

        // Only a failed reading goes back to the queue.
        var (status, _) = await RefusedAsync(await RetryAsync(org.Admin, id));
        Assert.Equal(409, status);

        await SetAsync(id, NameplateStatus.Failed, NameplateFailures.NoAnswer, tries: 3);
        var failed = await ViewAsync(org.Admin, id);
        Assert.Equal(("Failed", "The AI assistant didn't answer"), (failed.GetProperty("status").GetString(), failed.GetProperty("failure").GetString()));
        Assert.Equal("لم يُجب المساعد الذكي", (await ViewAsync(org.Admin, id, "ar")).GetProperty("failure").GetString());
        Assert.Equal([id], (await Ok(await org.Admin.GetAsync($"/api/assets/{asset}/nameplate-readings"))).EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));

        var view = await Ok(await RetryAsync(org.Admin, id));
        Assert.Equal("Queued", view.GetProperty("status").GetString());
        var row = await RowAsync(id);
        Assert.Equal((NameplateStatus.Queued, 0, (DateTimeOffset?)null, (string?)null), (row.Status, row.Tries, row.NextTryAt, row.Failure));

        // A retry is another press (ruling R13): the worker runs as the person who pressed last, so a reading started by someone else is theirs now.
        await RoleAsync(org, "Plate recorder", ["assets.nameplate"]);
        var recorder = await UserAsync(fx, org.Admin, "Plate recorder", name: "Rita Recorder");
        var others = await ReadingAsync(recorder.Client, asset);
        Assert.Equal((recorder.Id, "Rita Recorder"), ((await RowAsync(others)).RequestedById, (await RowAsync(others)).RequestedByName));
        await SetAsync(others, NameplateStatus.Failed, NameplateFailures.NoAnswer, tries: 3);
        await Ok(await RetryAsync(org.Admin, others));
        var retried = await RowAsync(others);
        Assert.Equal((NameplateStatus.Queued, org.AdminId, "Admin"), (retried.Status, retried.RequestedById, retried.RequestedByName));

        // The other failure messages.
        await SetAsync(id, NameplateStatus.Failed, NameplateFailures.NoPlate);
        Assert.Equal("No nameplate found in the photos", (await ViewAsync(org.Admin, id)).GetProperty("failure").GetString());
        await SetAsync(id, NameplateStatus.Failed, NameplateFailures.Unreadable);
        Assert.Equal("Couldn't read the plate", (await ViewAsync(org.Admin, id)).GetProperty("failure").GetString());
        await SetAsync(id, NameplateStatus.Failed, NameplateFailures.Off);
        Assert.Equal(AiService.ReadingsOff, (await ViewAsync(org.Admin, id)).GetProperty("failure").GetString());
        await SetAsync(id, NameplateStatus.Failed, NameplateFailures.UsedUp);
        Assert.StartsWith("This month's nameplate readings (2000) are used up. They renew on ", (await ViewAsync(org.Admin, id)).GetProperty("failure").GetString());

        // A retry is another press: refused while readings are off, and the reading stays Failed.
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiNameplateLimit"] = 0));
        Assert.Equal((409, AiService.ReadingsOff), await RefusedAsync(await RetryAsync(org.Admin, id)));
        Assert.Equal(NameplateStatus.Failed, (await RowAsync(id)).Status);
    }

    [SkippableFact]
    public async Task Cleanup_discards_after_30_days()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var now = DateTimeOffset.UtcNow;
        var day29 = await ReadingAsync(org.Admin, asset);
        var day31 = await ReadingAsync(org.Admin, asset, Jpeg("a.jpg"), Jpeg("b.jpg"));
        var saved = await ReadingAsync(org.Admin, asset);
        await SetAsync(day29, NameplateStatus.Ready, createdAt: now.AddDays(-29));
        await SetAsync(day31, NameplateStatus.Failed, NameplateFailures.NoAnswer, createdAt: now.AddDays(-31));
        await SetAsync(saved, NameplateStatus.Saved, createdAt: now.AddDays(-90));
        // A saved reading's photos are the asset's nameplate photos.
        await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().Where(a => a.NameplateReadingId == saved).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsNameplate, true)));
        var oldKeys = (await PhotosAsync(day31)).Select(p => p.StorageKey).ToList();

        int discarded;
        using (var scope = fx.Factory!.Services.CreateScope())
        {
            await using var root = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
            discarded = await NameplateCleanup.RunAsync(root, scope.ServiceProvider.GetRequiredService<IFileStorage>(), now, CancellationToken.None);
        }
        Assert.True(discarded >= 1);

        var old = await RowAsync(day31);
        Assert.Equal(NameplateStatus.Discarded, old.Status);
        Assert.NotNull(old.ClosedAt);
        Assert.Null(old.ClosedById);
        Assert.Empty(await PhotosAsync(day31));
        foreach (var key in oldKeys) Assert.False(await StoredAsync(key));

        Assert.Equal(NameplateStatus.Ready, (await RowAsync(day29)).Status);
        Assert.Single(await PhotosAsync(day29));
        Assert.Equal(NameplateStatus.Saved, (await RowAsync(saved)).Status);
        var kept = Assert.Single(await PhotosAsync(saved));
        Assert.True(await StoredAsync(kept.StorageKey));
    }

    [SkippableFact]
    public async Task View_labels_follow_the_readers_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var power = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/custom-fields", new
        {
            entityType = "Asset", key = "spec_power", label = "Power", dataType = "Number", isRequired = false, sortOrder = 1, showInList = false,
            isSpecification = true, unit = "kW", labelAr = "القدرة",
        })));
        await Ok(await org.Admin.PostAsJsonAsync("/api/custom-fields", new
        {
            entityType = "Asset", key = "speed", label = "Speed", dataType = "Number", isRequired = false, sortOrder = 2, showInList = false, isSpecification = true, unit = "rpm",
        }));

        // The reading was made by an Arabic reader with the old labels; a field was removed since.
        static ProposalRow Row(string field, string label, string value) =>
            new(field, label, null, value, value, value, RowState.New, true, false, false, null, false);
        var proposal = new Proposal(
        [
            Row("brand", "العلامة التجارية", "WEG"), Row("model", "الطراز", "W22"), Row("serial", "الرقم التسلسلي", "1029384756"),
            Row("spec_power", "القدرة", "15"), Row("speed", "Speed", "1460"), Row("gone", "Gone field", "IP55"),
        ], "Made in Brazil");
        var id = await ReadingAsync(org.Admin, asset);
        await SetAsync(id, NameplateStatus.Ready, proposalJson: NameplateProposalJson.Serialize(proposal));

        // The power field is renamed after the reading.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/custom-fields/{power}", new
        {
            entityType = "Asset", key = "spec_power", label = "Rated power", dataType = "Number", isRequired = false, sortOrder = 1, showInList = false,
            isSpecification = true, unit = "kW", labelAr = "القدرة المقننة",
        }));

        static List<string> Labels(JsonElement view) => view.GetProperty("proposal").GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("label").GetString()!).ToList();

        var english = await ViewAsync(org.Admin, id, "en");
        Assert.Equal(["Brand", "Model", "Serial number", "Rated power", "Speed", "Gone field"], Labels(english));
        var arabic = await ViewAsync(org.Admin, id, "ar");
        Assert.Equal(["العلامة التجارية", "الطراز", "الرقم التسلسلي", "القدرة المقننة", "Speed", "Gone field"], Labels(arabic));

        // Everything else in the proposal comes back as it was stored.
        var first = english.GetProperty("proposal").GetProperty("rows")[0];
        Assert.Equal(("brand", "WEG", "New", true), (first.GetProperty("field").GetString(), first.GetProperty("proposed").GetString(),
            first.GetProperty("state").GetString(), first.GetProperty("ticked").GetBoolean()));
        Assert.Equal("Made in Brazil", english.GetProperty("proposal").GetProperty("alsoOnPlate").GetString());
        Assert.Equal("Ready", english.GetProperty("status").GetString());
    }
}
