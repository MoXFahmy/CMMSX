using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.32.0 saving a nameplate reading: only the ticked values reach the asset (brand and model through the brand rules, serial, specification
/// values, "Also on the plate"), the reading's photos become the asset's nameplate photos and the reading closes, all in one audited change.
/// No worker runs here: a reading is made Ready straight in the database.
/// </summary>
public class NameplateSaveTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string AlreadyClosed = "This reading was already saved or discarded.";

    // ---------- setup ----------

    private async Task<Loop.Org> SetupAsync()
    {
        fx.Ai.Reset();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await AiSettingsTests.PutSettingsAsync(org.Admin, s => { s["aiEnabled"] = true; s["aiNameplateLimit"] = null; }));
        return org;
    }

    private static async Task<Guid> CategoryAsync(Loop.Org org, string code) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code, name = code, isActive = true })));

    private static async Task<Guid> FieldAsync(Loop.Org org, string key, string type, bool spec, string? unit = null, Guid[]? categories = null, string[]? options = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/custom-fields", new
        {
            entityType = "Asset", key, label = key, dataType = type, isRequired = false, sortOrder = 1, showInList = false,
            isSpecification = spec, unit, categoryIds = categories ?? [], options,
        })));

    private static async Task<Guid> AssetAsync(Loop.Org org, string name = "Pump motor", Guid? category = null, string? maker = null, string? model = null, string? serial = null,
        Dictionary<string, string?>? custom = null, Guid? site = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            name, siteId = site ?? org.Site, status = "Active", criticality = "Medium", warrantyType = "None", categoryId = category,
            manufacturer = maker, model, serialNumber = serial, customFields = custom,
        })));

    private static byte[] Jpeg() => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0, 0, 0, 0, 0];

    /// <summary>A Ready reading with two photos (named <paramref name="tag"/>-1.jpg and -2.jpg) made by the given person.</summary>
    private async Task<Guid> ReadyAsync(HttpClient c, Guid asset, string tag = "plate")
    {
        using var form = new MultipartFormDataContent();
        foreach (var n in new[] { 1, 2 })
        {
            var file = new ByteArrayContent(Jpeg());
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "photos", $"{tag}-{n}.jpg");
        }
        var r = await c.PostAsync($"/api/assets/{asset}/nameplate-readings", form);
        var id = Id(await Ok(r));
        await SetAsync(id, NameplateStatus.Ready);
        return id;
    }

    private Task SetAsync(Guid id, NameplateStatus status, string? proposalJson = null) =>
        DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().Where(r => r.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status).SetProperty(r => r.ProposalJson, proposalJson)));

    private static object V(string field, string? value, Guid? matchedId = null) => new { field, value, matchedId };

    private static Task<HttpResponseMessage> SaveAsync(HttpClient c, Guid reading, object[] values, string? alsoOnPlate = null, bool sendAlso = false)
    {
        var body = new Dictionary<string, object?> { ["values"] = values };
        if (sendAlso) body["alsoOnPlate"] = alsoOnPlate;
        return c.PostAsJsonAsync($"/api/nameplate-readings/{reading}/save", body);
    }

    private Task<Asset> RowAsync(Guid id) => DbAsync(fx, db => db.Assets.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == id));

    private Task<NameplateReading> ReadingAsync(Guid id) => DbAsync(fx, db => db.NameplateReadings.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id));

    private Task<List<Attachment>> PhotosAsync(Guid readingId) =>
        DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.NameplateReadingId == readingId).OrderBy(a => a.CreatedAt).ToListAsync());

    private Task<List<Brand>> BrandsAsync(Loop.Org org) =>
        DbAsync(fx, db => db.Brands.IgnoreQueryFilters().AsNoTracking().Where(b => b.TenantId == org.Tenant).OrderBy(b => b.Name).ToListAsync());

    private Task<List<BrandModel>> ModelsAsync(Loop.Org org) =>
        DbAsync(fx, db => db.BrandModels.IgnoreQueryFilters().AsNoTracking().Where(b => b.TenantId == org.Tenant).OrderBy(b => b.Name).ToListAsync());

    private static async Task<(int Status, string Title)> RefusedAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.False(r.IsSuccessStatusCode, $"expected a refusal, got {(int)r.StatusCode}: {body}");
        return ((int)r.StatusCode, JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!);
    }

    private static async Task RoleAsync(Loop.Org org, string name, string[] permissions) =>
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name, description = "", permissions }));

    // ---------- tests ----------

    [SkippableFact]
    public async Task Save_writes_only_ticked_values()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var cat = await CategoryAsync(org, "MOT");
        await FieldAsync(org, "volts", "Number", spec: true, unit: "V", categories: [cat]);
        await FieldAsync(org, "power_kw", "Number", spec: true, unit: "kW", categories: [cat]);
        await FieldAsync(org, "note", "Text", spec: true);
        var asset = await AssetAsync(org, category: cat, maker: "Old Maker", model: "Old Model", serial: "S-OLD", custom: new() { ["volts"] = "230", ["note"] = "keep" });
        var reading = await ReadyAsync(org.Admin, asset);
        var before = await RowAsync(asset);

        await Ok(await SaveAsync(org.Admin, reading, [V("serial", "S-NEW"), V("power_kw", "15"), V("note", "")]));

        var after = await RowAsync(asset);
        Assert.Equal("S-NEW", after.SerialNumber);
        Assert.Equal("15", after.CustomFields["power_kw"]);
        Assert.False(after.CustomFields.ContainsKey("note")); // a blank value clears
        Assert.Equal("230", after.CustomFields["volts"]);     // not sent: untouched
        Assert.Equal(("Old Maker", "Old Model", before.NameplateText, before.Name), (after.Manufacturer, after.Model, after.NameplateText, after.Name));
        Assert.Equal(before.BrandId, after.BrandId);
    }

    [SkippableFact]
    public async Task Also_on_the_plate_replaces_or_clears_and_is_kept_when_left_out()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);

        await Ok(await SaveAsync(org.Admin, await ReadyAsync(org.Admin, asset), [], "IP55\nIns. class F", sendAlso: true));
        Assert.Equal("IP55\nIns. class F", (await RowAsync(asset)).NameplateText);

        await Ok(await SaveAsync(org.Admin, await ReadyAsync(org.Admin, asset), [V("serial", "S1")]));
        Assert.Equal("IP55\nIns. class F", (await RowAsync(asset)).NameplateText);

        await Ok(await SaveAsync(org.Admin, await ReadyAsync(org.Admin, asset), [], "", sendAlso: true));
        Assert.Null((await RowAsync(asset)).NameplateText);
    }

    [SkippableFact]
    public async Task Save_marks_the_photos_and_closes_the_reading()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var first = await ReadyAsync(org.Admin, asset, "first");
        var firstPhotos = await PhotosAsync(first);

        // Before saving the photos are hidden.
        var hidden = await Ok(await org.Admin.GetAsync($"/api/attachments?entityType=Asset&entityId={asset}"));
        Assert.Empty(hidden.EnumerateArray());

        var before = DateTimeOffset.UtcNow;
        await Ok(await SaveAsync(org.Admin, first, [V("serial", "S1")]));

        var saved = await ReadingAsync(first);
        Assert.Equal(NameplateStatus.Saved, saved.Status);
        Assert.Equal(org.AdminId, saved.ClosedById);
        Assert.True(saved.ClosedAt >= before.AddSeconds(-1));
        Assert.All(await PhotosAsync(first), p => Assert.True(p.IsNameplate));
        var files = await Ok(await org.Admin.GetAsync($"/api/attachments?entityType=Asset&entityId={asset}"));
        Assert.Equal(["first-1.jpg", "first-2.jpg"], files.EnumerateArray().Select(f => f.GetProperty("fileName").GetString()).Order());
        Assert.Equal(firstPhotos[0].Id, (await Ok(await org.Admin.GetAsync($"/api/assets/{asset}"))).GetProperty("nameplatePhotoId").GetGuid());

        // A later reading: the detail shows its first photo (the latest saved reading's first, not the newest photo).
        var second = await ReadyAsync(org.Admin, asset, "second");
        var secondPhotos = await PhotosAsync(second);
        await Ok(await SaveAsync(org.Admin, second, [V("serial", "S2")]));
        var detail = await Ok(await org.Admin.GetAsync($"/api/assets/{asset}"));
        Assert.Equal(secondPhotos[0].Id, detail.GetProperty("nameplatePhotoId").GetGuid());
        Assert.NotEqual(secondPhotos[1].Id, detail.GetProperty("nameplatePhotoId").GetGuid());
    }

    [SkippableFact]
    public async Task New_brand_is_added_and_linked_for_a_technician()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await RoleAsync(org, "Plate recorder", ["assets.nameplate"]);
        var recorder = await UserAsync(fx, org.Admin, "Plate recorder");
        var asset = await AssetAsync(org);
        var reading = await ReadyAsync(recorder.Client, asset);

        await Ok(await SaveAsync(recorder.Client, reading, [V("brand", "WEG"), V("model", "W22 Magnet")]));

        var row = await RowAsync(asset);
        var brand = Assert.Single(await BrandsAsync(org));
        var model = Assert.Single(await ModelsAsync(org));
        Assert.Equal("WEG", brand.Name);
        Assert.Equal((brand.Id, "WEG", model.Id, "W22 Magnet"), (row.BrandId, row.Manufacturer, row.ModelId, row.Model));
        Assert.Equal(brand.Id, model.BrandId);
        Assert.Equal(recorder.Id, (await ReadingAsync(reading)).ClosedById);
    }

    [SkippableFact]
    public async Task Brand_and_model_by_name_find_existing_entries_ignoring_endings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var other = await AssetAsync(org, "Other", maker: "Siemens AG", model: "1LE1");
        await DbAsync(fx, db => ReferenceLists.ReconcileAsync(db, org.Tenant, CancellationToken.None));
        var asset = await AssetAsync(org);

        await Ok(await SaveAsync(org.Admin, await ReadyAsync(org.Admin, asset), [V("brand", "SIEMENS"), V("model", "1le1 ")]));

        var brand = Assert.Single(await BrandsAsync(org));
        var model = Assert.Single(await ModelsAsync(org));
        var row = await RowAsync(asset);
        Assert.Equal(("Siemens AG", "1LE1", brand.Id, model.Id), (row.Manufacturer, row.Model, row.BrandId, row.ModelId));
        Assert.Equal(brand.Id, (await RowAsync(other)).BrandId);
    }

    [SkippableFact]
    public async Task Matched_ids_are_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await AssetAsync(org, "A", maker: "ABB", model: "M1");
        await AssetAsync(org, "B", maker: "Weg", model: "W1");
        await DbAsync(fx, db => ReferenceLists.ReconcileAsync(db, org.Tenant, CancellationToken.None));
        var abb = (await BrandsAsync(org)).Single(b => b.Name == "ABB");
        var weg = (await BrandsAsync(org)).Single(b => b.Name == "Weg");
        var m1 = (await ModelsAsync(org)).Single(m => m.Name == "M1");
        var asset = await AssetAsync(org);
        var reading = await ReadyAsync(org.Admin, asset);

        Assert.Contains("values.brand", await Bad(await SaveAsync(org.Admin, reading, [V("brand", "ABB", Guid.NewGuid())])));
        // ABB's model under Weg is refused.
        Assert.Contains("values.model", await Bad(await SaveAsync(org.Admin, reading, [V("brand", "Weg", weg.Id), V("model", "M1", m1.Id)])));
        Assert.Null((await RowAsync(asset)).BrandId);

        await Ok(await SaveAsync(org.Admin, reading, [V("brand", null, abb.Id), V("model", null, m1.Id)]));
        var row = await RowAsync(asset);
        Assert.Equal((abb.Id, "ABB", m1.Id, "M1"), (row.BrandId, row.Manufacturer, row.ModelId, row.Model));
    }

    [SkippableFact]
    public async Task A_model_alone_uses_the_assets_brand_or_its_maker_text()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();

        // Linked brand: the model goes under it.
        var linked = await AssetAsync(org, "Linked", maker: "Grundfos");
        await DbAsync(fx, db => ReferenceLists.ReconcileAsync(db, org.Tenant, CancellationToken.None));
        await Ok(await SaveAsync(org.Admin, await ReadyAsync(org.Admin, linked), [V("model", "CR 10")]));
        var grundfos = (await BrandsAsync(org)).Single();
        Assert.Equal(grundfos.Id, (await ModelsAsync(org)).Single().BrandId);

        // Maker text only (not linked yet): the brand is found or made from it first.
        var texted = await AssetAsync(org, "Texted", maker: "Lowara");
        await Ok(await SaveAsync(org.Admin, await ReadyAsync(org.Admin, texted), [V("model", "e-SV")]));
        var row = await RowAsync(texted);
        var lowara = (await BrandsAsync(org)).Single(b => b.Name == "Lowara");
        Assert.Equal((lowara.Id, "Lowara", "e-SV"), (row.BrandId, row.Manufacturer, row.Model));
        Assert.Equal(lowara.Id, (await ModelsAsync(org)).Single(m => m.Name == "e-SV").BrandId);

        // No brand at all: refused.
        var bare = await AssetAsync(org, "Bare");
        var reading = await ReadyAsync(org.Admin, bare);
        var problem = await Bad(await SaveAsync(org.Admin, reading, [V("model", "X1")]));
        Assert.Contains("values.model", problem);
        Assert.Contains("Choose a brand for this model.", problem);
        Assert.Equal(2, (await BrandsAsync(org)).Count);
    }

    [SkippableFact]
    public async Task Reconcile_after_save_changes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        await Ok(await SaveAsync(org.Admin, await ReadyAsync(org.Admin, asset), [V("brand", "Atlas Copco Ltd"), V("model", "GA 30")]));
        var before = await RowAsync(asset);
        var brands = (await BrandsAsync(org)).Count;
        var models = (await ModelsAsync(org)).Count;

        var made = await DbAsync(fx, db => ReferenceLists.ReconcileAsync(db, org.Tenant, CancellationToken.None));

        Assert.Equal((0, 0), (made.Brands, made.Models));
        Assert.Equal((brands, models), ((await BrandsAsync(org)).Count, (await ModelsAsync(org)).Count));
        var after = await RowAsync(asset);
        Assert.Equal((before.BrandId, before.ModelId, before.Manufacturer, before.Model), (after.BrandId, after.ModelId, after.Manufacturer, after.Model));
        Assert.Equal("Atlas Copco Ltd", after.Manufacturer);
    }

    [SkippableFact]
    public async Task Technician_cannot_touch_other_asset_fields()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await FieldAsync(org, "colour", "Text", spec: false); // an ordinary custom field
        var asset = await AssetAsync(org, serial: "S-OLD", custom: new() { ["colour"] = "red" });
        await RoleAsync(org, "Plate recorder", ["assets.nameplate"]);
        var recorder = await UserAsync(fx, org.Admin, "Plate recorder");
        var reading = await ReadyAsync(recorder.Client, asset);

        Assert.Contains("values.name", await Bad(await SaveAsync(recorder.Client, reading, [V("serial", "S-NEW"), V("name", "Hacked")])));
        Assert.Contains("values.colour", await Bad(await SaveAsync(recorder.Client, reading, [V("serial", "S-NEW"), V("colour", "blue")])));
        Assert.Contains("values.status", await Bad(await SaveAsync(org.Admin, reading, [V("status", "Retired")]))); // "Edit assets" doesn't widen it
        var row = await RowAsync(asset);
        Assert.Equal(("Pump motor", "S-OLD", "red"), (row.Name, row.SerialNumber, row.CustomFields["colour"]));
        Assert.Equal(NameplateStatus.Ready, (await ReadingAsync(reading)).Status);
    }

    [SkippableFact]
    public async Task Save_refuses_fields_that_no_longer_apply()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var motors = await CategoryAsync(org, "MOT");
        var fans = await CategoryAsync(org, "FAN");
        await FieldAsync(org, "power_kw", "Number", spec: true, unit: "kW", categories: [motors]);
        await FieldAsync(org, "airflow", "Number", spec: true, categories: [fans]);
        await FieldAsync(org, "volts", "Number", spec: true, unit: "V"); // every category
        var asset = await AssetAsync(org, category: motors, serial: "S-OLD");
        var reading = await ReadyAsync(org.Admin, asset);

        await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.Id == asset).ExecuteUpdateAsync(s => s.SetProperty(a => a.CategoryId, fans)));

        var problem = await Bad(await SaveAsync(org.Admin, reading, [V("serial", "S-NEW"), V("power_kw", "15")]));
        Assert.Contains("values.power_kw", problem);
        var row = await RowAsync(asset);
        Assert.Equal("S-OLD", row.SerialNumber);
        Assert.False(row.CustomFields.ContainsKey("power_kw"));
        Assert.Equal(NameplateStatus.Ready, (await ReadingAsync(reading)).Status);

        // The new category's field and the all-category field are fine.
        await Ok(await SaveAsync(org.Admin, reading, [V("airflow", "1200"), V("volts", "400/690")]));
        Assert.Equal(("1200", "400/690"), ((await RowAsync(asset)).CustomFields["airflow"], (await RowAsync(asset)).CustomFields["volts"]));
    }

    [SkippableFact]
    public async Task Second_save_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var reading = await ReadyAsync(org.Admin, asset);
        await Ok(await SaveAsync(org.Admin, reading, [V("serial", "S1")]));

        Assert.Equal((409, AlreadyClosed), await RefusedAsync(await SaveAsync(org.Admin, reading, [V("serial", "S2")])));
        Assert.Equal("S1", (await RowAsync(asset)).SerialNumber);

        var discarded = await ReadyAsync(org.Admin, asset);
        await Ok(await org.Admin.PostAsync($"/api/nameplate-readings/{discarded}/discard", null));
        Assert.Equal((409, AlreadyClosed), await RefusedAsync(await SaveAsync(org.Admin, discarded, [V("serial", "S3")])));
    }

    [SkippableFact]
    public async Task A_reading_that_is_not_ready_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var reading = await ReadyAsync(org.Admin, asset);
        foreach (var status in new[] { NameplateStatus.Queued, NameplateStatus.Reading, NameplateStatus.Failed })
        {
            await SetAsync(reading, status);
            var (code, title) = await RefusedAsync(await SaveAsync(org.Admin, reading, [V("serial", "S1")]));
            Assert.Equal(409, code);
            Assert.Equal("This reading isn't ready to save.", title);
        }
        Assert.Null((await RowAsync(asset)).SerialNumber);
    }

    [SkippableFact]
    public async Task Two_saves_at_once_end_in_one_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        var reading = await ReadyAsync(org.Admin, asset);

        var both = await Task.WhenAll(SaveAsync(org.Admin, reading, [V("serial", "S-A")]), SaveAsync(org.Admin, reading, [V("serial", "S-B")]));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], both.Select(r => r.StatusCode).Order());
        var loser = both.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(AlreadyClosed, (await RefusedAsync(loser)).Title);
        Assert.Contains((await RowAsync(asset)).SerialNumber, new[] { "S-A", "S-B" });
    }

    [SkippableFact]
    public async Task Bad_values_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await FieldAsync(org, "power_kw", "Number", spec: true, unit: "kW");
        await FieldAsync(org, "phase", "Select", spec: true, options: ["Single", "Three"]);
        await FieldAsync(org, "since", "Date", spec: true);
        await FieldAsync(org, "ex", "Boolean", spec: true);
        var asset = await AssetAsync(org, serial: "S-OLD");
        var reading = await ReadyAsync(org.Admin, asset);

        Assert.Contains("values.power_kw", await Bad(await SaveAsync(org.Admin, reading, [V("serial", "S-NEW"), V("power_kw", "lots")])));
        Assert.Contains("values.phase", await Bad(await SaveAsync(org.Admin, reading, [V("phase", "Double")])));
        Assert.Contains("values.since", await Bad(await SaveAsync(org.Admin, reading, [V("since", "last year")])));
        Assert.Contains("values.ex", await Bad(await SaveAsync(org.Admin, reading, [V("ex", "maybe")])));
        Assert.Contains("values.serial", await Bad(await SaveAsync(org.Admin, reading, [V("serial", new string('x', 201))])));
        Assert.Contains("values.brand", await Bad(await SaveAsync(org.Admin, reading, [V("brand", "  ")])));
        Assert.Contains("values.model", await Bad(await SaveAsync(org.Admin, reading, [V("brand", "ABB"), V("model", "")])));
        Assert.Contains("values.serial", await Bad(await SaveAsync(org.Admin, reading, [V("serial", "a"), V("serial", "b")])));
        Assert.Contains("alsoOnPlate", await Bad(await SaveAsync(org.Admin, reading, [], new string('y', 4001), sendAlso: true)));
        Assert.Equal("S-OLD", (await RowAsync(asset)).SerialNumber);
        Assert.Empty(await BrandsAsync(org));
        Assert.Equal(NameplateStatus.Ready, (await ReadingAsync(reading)).Status);
    }

    [SkippableFact]
    public async Task Values_are_stored_as_ratings_and_options()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await FieldAsync(org, "volts", "Number", spec: true, unit: "V");
        await FieldAsync(org, "band", "Number", spec: true, unit: "V");
        await FieldAsync(org, "phase", "Select", spec: true, options: ["Single", "Three"]);
        await FieldAsync(org, "since", "Date", spec: true);
        await FieldAsync(org, "ex", "Boolean", spec: true);
        var asset = await AssetAsync(org);

        await Ok(await SaveAsync(org.Admin, await ReadyAsync(org.Admin, asset),
            [V("volts", "400/690"), V("band", "380-415"), V("phase", "three"), V("since", "2020-05-01"), V("ex", "true")]));

        var fields = (await RowAsync(asset)).CustomFields;
        Assert.Equal(("400/690", "380..415", "Three", "2020-05-01", "true"), (fields["volts"], fields["band"], fields["phase"], fields["since"], fields["ex"]));
    }

    [SkippableFact]
    public async Task Save_needs_the_permission_and_a_visible_asset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var elsewhere = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var asset = await AssetAsync(org, site: elsewhere);
        var reading = await ReadyAsync(org.Admin, asset);

        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(viewer.Client, reading, [V("serial", "S1")])).StatusCode);

        var tech = await UserAsync(fx, org.Admin, "Technician", [org.Site]);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(tech.Client, reading, [V("serial", "S1")])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(org.Admin, Guid.NewGuid(), [V("serial", "S1")])).StatusCode);
        Assert.Null((await RowAsync(asset)).SerialNumber);
        Assert.Equal(NameplateStatus.Ready, (await ReadingAsync(reading)).Status);
    }

    [SkippableFact]
    public async Task Save_is_one_audited_change()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await FieldAsync(org, "power_kw", "Number", spec: true, unit: "kW");
        var asset = await AssetAsync(org, serial: "S-OLD");
        var reading = await ReadyAsync(org.Admin, asset);
        var before = DateTimeOffset.UtcNow;

        await Ok(await SaveAsync(org.Admin, reading, [V("brand", "WEG"), V("model", "W22"), V("serial", "S-NEW"), V("power_kw", "15")], "IP55", sendAlso: true));

        var entries = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant && a.Timestamp >= before).ToListAsync());
        Assert.Single(entries.Select(e => e.ChangeId).Distinct());
        Assert.Contains(entries, e => e.EntityType == "Asset" && e.EntityId == asset && e.Action == "Updated" && e.Changes!.Contains("S-NEW"));
        Assert.Contains(entries, e => e.EntityType == "Brand" && e.Action == "Created");
        Assert.Contains(entries, e => e.EntityType == "NameplateReading" && e.EntityId == reading);
    }

    /// <summary>A serialised-part unit (0.24.0) made straight in the database: its serial number is its own within the part.</summary>
    private async Task<Guid> UnitAsync(Loop.Org org, Guid part, string? serial) => await DbAsync(fx, async db =>
    {
        var a = new Asset { TenantId = org.Tenant, AssetNumber = $"U-{Guid.NewGuid():N}"[..14], Name = "Unit", SiteId = org.Site, PartId = part, SerialNumber = serial };
        db.Assets.Add(a);
        await db.SaveChangesAsync();
        return a.Id;
    });

    [SkippableFact]
    public async Task A_unit_keeps_its_own_serial_number()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var part = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/parts", new
        {
            partNumber = "P-UNIT", name = "Motor", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false, levels = Array.Empty<object>(),
        })));
        var first = await UnitAsync(org, part, "SN-1");
        var second = await UnitAsync(org, part, "SN-2");
        var reading = await ReadyAsync(org.Admin, second);

        // Blank clears nothing on a unit, and a serial of another unit of the same part is refused; nothing changes.
        Assert.Contains("A unit needs a serial number.", await Bad(await SaveAsync(org.Admin, reading, [V("serial", " ")])));
        Assert.Contains("Serial number SN-1 is already used by a unit of this part.", await Bad(await SaveAsync(org.Admin, reading, [V("serial", "SN-1")])));
        Assert.Equal("SN-2", (await RowAsync(second)).SerialNumber);
        Assert.Equal(NameplateStatus.Ready, (await ReadingAsync(reading)).Status);

        await Ok(await SaveAsync(org.Admin, reading, [V("serial", "SN-3")]));
        Assert.Equal(("SN-3", "SN-1"), ((await RowAsync(second)).SerialNumber, (await RowAsync(first)).SerialNumber));
    }

    // ---------- R32: a reading can wait for days; the asset may have changed since ----------

    private static ProposalRow Row(string field, string? current) =>
        new(field, field, current, "x", "x", null, current is null ? RowState.New : RowState.Differs, false, false, false, null, false);

    private Task StoreProposalAsync(Guid reading, string alsoOnPlate, params ProposalRow[] rows) =>
        SetAsync(reading, NameplateStatus.Ready, NameplateProposalJson.Serialize(new Proposal(rows, alsoOnPlate)));

    private Task ChangeAsync(Guid asset, Action<Asset> change) => DbAsync(fx, async db =>
    {
        var a = await db.Assets.IgnoreQueryFilters().SingleAsync(x => x.Id == asset);
        change(a);
        await db.SaveChangesAsync();
        return 0;
    });

    [SkippableFact]
    public async Task Values_changed_since_the_reading_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await FieldAsync(org, "power_kw", "Number", spec: true, unit: "kW");
        await FieldAsync(org, "volts", "Number", spec: true, unit: "V");
        var asset = await AssetAsync(org, serial: "S-A", custom: new() { ["power_kw"] = "10" });
        var reading = await ReadyAsync(org.Admin, asset);
        await StoreProposalAsync(reading, "", Row("serial", "S-A"), Row("power_kw", "10"), Row("volts", null));

        await ChangeAsync(asset, a => { a.SerialNumber = "S-B"; a.CustomFields = new() { ["power_kw"] = "12", ["volts"] = "230" }; });

        var problem = await Bad(await SaveAsync(org.Admin, reading, [V("serial", "S-C"), V("power_kw", "15"), V("volts", "400")]));
        Assert.Contains("values.serial", problem);
        Assert.Contains("Changed since the reading: now S-B.", problem);
        Assert.Contains("values.power_kw", problem);
        Assert.Contains("now 12.", problem);
        Assert.Contains("values.volts", problem); // filled in meanwhile (the row was New)
        Assert.Contains("now 230.", problem);
        var row = await RowAsync(asset);
        Assert.Equal(("S-B", "12", "230"), (row.SerialNumber, row.CustomFields["power_kw"], row.CustomFields["volts"]));
        Assert.Equal(NameplateStatus.Ready, (await ReadingAsync(reading)).Status);

        // A value emptied meanwhile is shown as a dash; a field with no row in the proposal has nothing to compare.
        await ChangeAsync(asset, a => a.SerialNumber = null);
        Assert.Contains("now -.", await Bad(await SaveAsync(org.Admin, reading, [V("serial", "S-C")])));
    }

    [SkippableFact]
    public async Task An_untouched_asset_saves_with_a_stored_proposal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        await FieldAsync(org, "power_kw", "Number", spec: true, unit: "kW");
        await FieldAsync(org, "added_later", "Text", spec: true);
        var asset = await AssetAsync(org, maker: "Old", serial: "S-A", custom: new() { ["power_kw"] = "10" });
        var reading = await ReadyAsync(org.Admin, asset);
        await StoreProposalAsync(reading, "", Row("brand", "Old"), Row("model", null), Row("serial", "S-A"), Row("power_kw", "10"));

        await Ok(await SaveAsync(org.Admin, reading, [V("serial", "S-N"), V("power_kw", "15"), V("added_later", "x")]));

        Assert.Equal(("S-N", "15", "x"), ((await RowAsync(asset)).SerialNumber, (await RowAsync(asset)).CustomFields["power_kw"], (await RowAsync(asset)).CustomFields["added_later"]));
    }

    [SkippableFact]
    public async Task Also_on_the_plate_refuses_a_line_nobody_saw()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        await ChangeAsync(asset, a => a.NameplateText = "IP55\nClass F");

        // The proposal saw "IP55" and "Class F" and added "Made in Brazil".
        var reading = await ReadyAsync(org.Admin, asset);
        await StoreProposalAsync(reading, "IP55\nClass F\nMade in Brazil");
        await ChangeAsync(asset, a => a.NameplateText = "IP55\nClass F\nSee manual p.4");

        Assert.Contains("alsoOnPlate", await Bad(await SaveAsync(org.Admin, reading, [], "IP55\nClass F\nMade in Brazil", sendAlso: true)));
        Assert.Equal("IP55\nClass F\nSee manual p.4", (await RowAsync(asset)).NameplateText);
        Assert.Equal(NameplateStatus.Ready, (await ReadingAsync(reading)).Status);

        // Not sending the text skips the check.
        await Ok(await SaveAsync(org.Admin, reading, [V("serial", "S1")]));
        Assert.Equal("IP55\nClass F\nSee manual p.4", (await RowAsync(asset)).NameplateText);
    }

    [SkippableFact]
    public async Task Also_on_the_plate_allows_deleting_a_proposal_line()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await SetupAsync();
        var asset = await AssetAsync(org);
        await ChangeAsync(asset, a => a.NameplateText = "IP55\nClass F");
        var reading = await ReadyAsync(org.Admin, asset);
        await StoreProposalAsync(reading, "IP55\nClass F\nMade in Brazil");

        // "Class F" was in the proposal and the person deleted it.
        await Ok(await SaveAsync(org.Admin, reading, [], "IP55\nMade in Brazil", sendAlso: true));
        Assert.Equal("IP55\nMade in Brazil", (await RowAsync(asset)).NameplateText);
    }
}
