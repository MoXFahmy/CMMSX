using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Files;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.32.0 nameplate readings from the phone: the photos sent to /tech/files (kind=nameplate), the actions nameplate.read and nameplate.save,
/// the phone's list of its own waiting readings and the bundle's switch. No worker runs here and nothing calls Claude.
/// </summary>
public class TechNameplateTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string OneToThree = "A reading takes 1 to 3 photos.";
    private const string AlreadyClosed = "This reading was already saved or discarded.";
    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x02, 0x03];

    private async Task<Loop.Org> SetupAsync(bool aiEnabled = true)
    {
        fx.Ai.Reset();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => { s["aiEnabled"] = aiEnabled; s["aiNameplateLimit"] = null; }));
        return org;
    }

    private static async Task<Guid> AssetAsync(Loop.Org org, Guid? site = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            name = "Pump motor", siteId = site ?? org.Site, status = "Active", criticality = "Medium", warrantyType = "None",
        })));

    /// <summary>One photo sent as the phone sends it: a file clientId of its own, the reading's clientId, the asset.</summary>
    private static async Task<JsonElement> PhotoAsync(HttpClient c, Guid asset, Guid reading, Guid? fileId = null, byte[]? bytes = null, string name = "plate.jpg")
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent((fileId ?? Guid.NewGuid()).ToString()), "clientId" }, { new StringContent(DateTimeOffset.UtcNow.ToString("O")), "at" },
            { new StringContent("nameplate"), "kind" }, { new StringContent(asset.ToString()), "assetId" }, { new StringContent(reading.ToString()), "readingClientId" },
        };
        var file = new ByteArrayContent(bytes ?? JpegBytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", name);
        return await Ok(await c.PostAsync("/api/tech/files", form));
    }

    private Task<NameplateReading?> RowByClientAsync(Guid readingClientId) =>
        DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(r => r.ClientId == readingClientId));

    private Task<List<Attachment>> PhotosAsync(Guid readingId) =>
        DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.NameplateReadingId == readingId).OrderBy(a => a.CreatedAt).ToListAsync());

    private Task SetStatusAsync(Guid id, NameplateStatus status) =>
        DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status)));

    [SkippableFact]
    public async Task Photos_then_read_queue_one_reading()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var press = Guid.NewGuid();

        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press)));
        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press)));
        var draft = (await RowByClientAsync(press))!;
        Assert.Equal((NameplateStatus.Draft, asset, org.AdminId), (draft.Status, draft.AssetId, draft.RequestedById));
        Assert.False(string.IsNullOrWhiteSpace(draft.RequestedByName));
        var photos = await PhotosAsync(draft.Id);
        Assert.Equal(2, photos.Count);
        Assert.All(photos, p => Assert.Equal(("Asset", asset, "image/jpeg"), (p.EntityType, p.EntityId, p.ContentType)));

        var read = Guid.NewGuid();
        Assert.Equal("done", Status(await ActAsync(org.Admin, "nameplate.read", new { readingClientId = press }, clientId: read)));
        var queued = (await RowByClientAsync(press))!;
        Assert.Equal((NameplateStatus.Queued, 0, null), (queued.Status, queued.Tries, queued.NextTryAt));

        // The same send twice, and a second press of an already queued reading, change nothing (ruling R20).
        Assert.Equal("done", Status(await ActAsync(org.Admin, "nameplate.read", new { readingClientId = press }, clientId: read)));
        Assert.Equal("done", Status(await ActAsync(org.Admin, "nameplate.read", new { readingClientId = press })));
        Assert.Equal(NameplateStatus.Queued, (await RowByClientAsync(press))!.Status);
        Assert.Equal(1, await DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().CountAsync(r => r.AssetId == asset)));

        // Saved or discarded: rejected.
        await SetStatusAsync(queued.Id, NameplateStatus.Discarded);
        var closed = await ActAsync(org.Admin, "nameplate.read", new { readingClientId = press });
        Assert.Equal(("rejected", AlreadyClosed), (Status(closed), Message(closed)));
    }

    [SkippableFact]
    public async Task Read_without_photos_is_rejected()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var answer = await ActAsync(org.Admin, "nameplate.read", new { readingClientId = Guid.NewGuid() });
        Assert.Equal(("rejected", OneToThree), (Status(answer), Message(answer)));

        // A draft whose photos are gone is the same refusal and stays a draft.
        var asset = await AssetAsync(org);
        var press = Guid.NewGuid();
        await PhotoAsync(org.Admin, asset, press);
        var draft = (await RowByClientAsync(press))!;
        await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().Where(a => a.NameplateReadingId == draft.Id).ExecuteDeleteAsync());
        answer = await ActAsync(org.Admin, "nameplate.read", new { readingClientId = press });
        Assert.Equal(("rejected", OneToThree), (Status(answer), Message(answer)));
        Assert.Equal(NameplateStatus.Draft, (await RowByClientAsync(press))!.Status);
    }

    [SkippableFact]
    public async Task Read_follows_the_readings_switch_but_photos_do_not()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync(aiEnabled: false);
        var asset = await AssetAsync(org);
        var press = Guid.NewGuid();
        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press))); // ruling R19: photos are kept while offline
        var answer = await ActAsync(org.Admin, "nameplate.read", new { readingClientId = press });
        Assert.Equal(("rejected", "Nameplate readings are off for this organization."), (Status(answer), Message(answer)));
        Assert.Equal(NameplateStatus.Draft, (await RowByClientAsync(press))!.Status);

        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = true));
        Assert.Equal("done", Status(await ActAsync(org.Admin, "nameplate.read", new { readingClientId = press })));
        Assert.Equal(NameplateStatus.Queued, (await RowByClientAsync(press))!.Status);
    }

    [SkippableFact]
    public async Task Fourth_photo_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var press = Guid.NewGuid();
        for (var i = 0; i < 3; i++) Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press)));
        var fourth = await PhotoAsync(org.Admin, asset, press);
        Assert.Equal(("rejected", OneToThree), (Status(fourth), Message(fourth)));
        Assert.Equal(3, (await PhotosAsync((await RowByClientAsync(press))!.Id)).Count);
    }

    [SkippableFact]
    public async Task Same_file_sent_twice_attaches_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var press = Guid.NewGuid();
        var file = Guid.NewGuid();
        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press, file)));
        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press, file)));
        var reading = (await RowByClientAsync(press))!;
        Assert.Single(await PhotosAsync(reading.Id));

        // A repeat of a photo sent while the reading is full is the stored answer, not a fourth photo.
        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press)));
        var last = Guid.NewGuid();
        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press, last)));
        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press, last)));
        Assert.Equal(3, (await PhotosAsync(reading.Id)).Count);
    }

    [SkippableFact]
    public async Task Photo_refusals_leave_nothing_behind()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var press = Guid.NewGuid();

        var notPhoto = await PhotoAsync(org.Admin, asset, press, bytes: "hello, not a photo"u8.ToArray(), name: "plate.jpg"); // by its bytes, whatever its name says
        Assert.Equal("rejected", Status(notPhoto));
        Assert.Null(await RowByClientAsync(press));

        // Another asset's reading, and an asset the person can't see.
        Assert.Equal("done", Status(await PhotoAsync(org.Admin, asset, press)));
        var other = await AssetAsync(org);
        Assert.Equal("rejected", Status(await PhotoAsync(org.Admin, other, press)));
        Assert.Equal(1, await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().CountAsync(a => a.EntityType == "Asset" && (a.EntityId == asset || a.EntityId == other))));
        Assert.Equal("rejected", Status(await PhotoAsync(org.Admin, Guid.NewGuid(), Guid.NewGuid())));

        // A person without the permission.
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var denied = await PhotoAsync(viewer.Client, asset, Guid.NewGuid());
        Assert.Equal("rejected", Status(denied));
        Assert.Equal("rejected", Status(await ActAsync(viewer.Client, "nameplate.read", new { readingClientId = press })));
    }

    [SkippableFact]
    public async Task Queued_save_after_web_save_is_rejected()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var press = Guid.NewGuid();
        await PhotoAsync(org.Admin, asset, press);
        var reading = (await RowByClientAsync(press))!.Id;

        // Not ready yet.
        var early = await ActAsync(org.Admin, "nameplate.save", new { readingId = reading, values = new[] { new { field = "serial", value = "S-1" } } });
        Assert.Equal(("rejected", "This reading isn't ready to save."), (Status(early), Message(early)));

        await SetStatusAsync(reading, NameplateStatus.Ready);
        var bad = await ActAsync(org.Admin, "nameplate.save", new { readingId = reading, values = new[] { new { field = "serial", value = new string('x', 201) } } });
        Assert.Equal("rejected", Status(bad));
        Assert.False(string.IsNullOrWhiteSpace(Message(bad)));
        Assert.Equal(NameplateStatus.Ready, (await RowByClientAsync(press))!.Status);

        // Saved on the phone: the asset has the serial number and the photos are the asset's nameplate photos.
        Assert.Equal("done", Status(await ActAsync(org.Admin, "nameplate.save", new { readingId = reading, values = new[] { new { field = "serial", value = "S-1" } }, alsoOnPlate = "IP55" })));
        var saved = await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == asset));
        Assert.Equal(("S-1", "IP55"), (saved.SerialNumber, saved.NameplateText));
        Assert.All(await PhotosAsync(reading), p => Assert.True(p.IsNameplate));

        // Saved on the web first: the queued save is rejected with the web's words, and changes nothing.
        var press2 = Guid.NewGuid();
        await PhotoAsync(org.Admin, asset, press2);
        var second = (await RowByClientAsync(press2))!.Id;
        await SetStatusAsync(second, NameplateStatus.Ready);
        await Ok(await org.Admin.PostAsJsonAsync($"/api/nameplate-readings/{second}/save", new { values = new[] { new { field = "serial", value = "WEB-1" } } }));
        var late = await ActAsync(org.Admin, "nameplate.save", new { readingId = second, values = new[] { new { field = "serial", value = "PHONE-1" } } });
        Assert.Equal(("rejected", AlreadyClosed), (Status(late), Message(late)));
        Assert.Equal("WEB-1", (await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == asset))).SerialNumber);

        // A reading that isn't there, and no permission.
        Assert.Equal("rejected", Status(await ActAsync(org.Admin, "nameplate.save", new { readingId = Guid.NewGuid(), values = Array.Empty<object>() })));
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        Assert.Equal("rejected", Status(await ActAsync(viewer.Client, "nameplate.save", new { readingId = reading, values = Array.Empty<object>() })));
    }

    [SkippableFact]
    public async Task Phone_readings_list_is_own_and_visible_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var siteB = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var tech = await UserAsync(fx, org.Admin, "Technician", siteIds: [org.Site]);
        var visible = await AssetAsync(org);
        var hidden = await AssetAsync(org, siteB);

        async Task<Guid> RowAsync(Guid asset, Guid by, NameplateStatus status) => await DbAsync(fx, async db =>
        {
            var r = new NameplateReading { TenantId = org.Tenant, AssetId = asset, Status = status, RequestedById = by, RequestedByName = "Someone", ClientId = Guid.NewGuid() };
            db.NameplateReadings.Add(r);
            await db.SaveChangesAsync();
            return r.Id;
        });

        var mine = new[] { await RowAsync(visible, tech.Id, NameplateStatus.Queued), await RowAsync(visible, tech.Id, NameplateStatus.Reading),
            await RowAsync(visible, tech.Id, NameplateStatus.Ready), await RowAsync(visible, tech.Id, NameplateStatus.Failed) };
        await RowAsync(visible, tech.Id, NameplateStatus.Draft);
        await RowAsync(visible, tech.Id, NameplateStatus.Saved);
        await RowAsync(visible, tech.Id, NameplateStatus.Discarded);
        await RowAsync(hidden, tech.Id, NameplateStatus.Queued);
        await RowAsync(visible, org.AdminId, NameplateStatus.Queued);

        var list = (await Ok(await tech.Client.GetAsync("/api/tech/nameplate-readings"))).EnumerateArray().ToList();
        Assert.Equal(mine.OrderBy(x => x), list.Select(r => r.GetProperty("id").GetGuid()).OrderBy(x => x));
        Assert.All(list, r => Assert.Equal(visible, r.GetProperty("assetId").GetGuid()));
        Assert.True(list[0].TryGetProperty("photoIds", out _));
        // Each carries the phone's press id, so the phone can match it to its own press.
        var presses = await DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().AsNoTracking().Where(r => mine.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.ClientId));
        Assert.All(list, r => Assert.Equal(presses[r.GetProperty("id").GetGuid()], r.GetProperty("clientId").GetGuid()));

        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await viewer.Client.GetAsync("/api/tech/nameplate-readings")).StatusCode);
    }

    [SkippableFact]
    public async Task Bundle_flag_follows_allowance_and_permission()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await EmployeeAsync(org.Admin, "ME", userId: org.AdminId);
        async Task<bool> EnabledAsync(HttpClient c) => (await Ok(await c.GetAsync("/api/tech/bundle"))).GetProperty("nameplate").GetProperty("enabled").GetBoolean();

        Assert.True(await EnabledAsync(org.Admin));

        // A person who may view work but not record nameplates.
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Look only", description = "", permissions = new[] { "workorders.view" } }));
        var looker = await UserAsync(fx, org.Admin, "Look only");
        await EmployeeAsync(org.Admin, "LK", userId: looker.Id);
        Assert.False(await EnabledAsync(looker.Client));
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Plate only", description = "", permissions = new[] { "workorders.view", "assets.nameplate" } }));
        var recorder = await UserAsync(fx, org.Admin, "Plate only");
        await EmployeeAsync(org.Admin, "PL", userId: recorder.Id);
        Assert.True(await EnabledAsync(recorder.Client));

        // Off for the organization (limit 0) or AI off: no button. Back on: the button.
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiNameplateLimit"] = 0));
        Assert.False(await EnabledAsync(org.Admin));
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => { s["aiNameplateLimit"] = null; s["aiEnabled"] = false; }));
        Assert.False(await EnabledAsync(org.Admin));
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => s["aiEnabled"] = true));
        Assert.True(await EnabledAsync(org.Admin));
        fx.Ai.Configured = false;
        Assert.False(await EnabledAsync(org.Admin));
        fx.Ai.Reset();
    }
}
