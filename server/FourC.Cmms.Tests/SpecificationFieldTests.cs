using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Files;
using static FourC.Cmms.Tests.ImportFiles;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.32.0: specification fields (pairs and ranges), "Also on the plate" and the nameplate photo on an asset.</summary>
public class SpecificationFieldTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static Task<HttpResponseMessage> FieldAsync(HttpClient c, string key, string type, bool spec, string? unit = null, decimal? min = null, decimal? max = null) =>
        c.PostAsJsonAsync("/api/custom-fields", new { entityType = "Asset", key, label = key, dataType = type, isRequired = false, sortOrder = 1, showInList = false,
            isSpecification = spec, unit, min, max, labelAr = spec ? "حقل" : null });

    /// <summary>An asset body; <paramref name="nameplateText"/> is sent only when <paramref name="sendText"/> is true (null alone means "left out").</summary>
    private static Dictionary<string, object?> AssetBody(Loop.Org org, string name, string? number = null, Dictionary<string, string?>? custom = null, string? nameplateText = null, bool sendText = false)
    {
        var body = new Dictionary<string, object?>
        {
            ["assetNumber"] = number, ["name"] = name, ["siteId"] = org.Site, ["status"] = "Active", ["criticality"] = "Medium", ["warrantyType"] = "None", ["customFields"] = custom,
        };
        if (sendText) body["nameplateText"] = nameplateText;
        return body;
    }

    private static async Task<(Guid Id, string Number)> NewAssetAsync(Loop.Org org, string name = "Pump motor", string? text = null, bool sendText = false)
    {
        var made = await Ok(await org.Admin.PostAsJsonAsync("/api/assets", AssetBody(org, name, nameplateText: text, sendText: sendText)));
        return (Id(made), made.GetProperty("assetNumber").GetString()!);
    }

    private static async Task<JsonElement> DetailAsync(Loop.Org org, Guid id) => await Ok(await org.Admin.GetAsync($"/api/assets/{id}"));

    private static async Task<JsonElement> FieldNamedAsync(Loop.Org org, string key) =>
        (await Ok(await org.Admin.GetAsync("/api/custom-fields?entityType=Asset"))).EnumerateArray().Single(f => f.GetProperty("key").GetString() == key);

    [SkippableFact]
    public async Task Spec_number_field_accepts_pairs_and_ranges()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await Ok(await FieldAsync(org.Admin, "volts", "Number", spec: true, unit: "V"));
        await Ok(await FieldAsync(org.Admin, "band", "Number", spec: true, unit: "V"));
        var (id, number) = await NewAssetAsync(org);

        await Ok(await org.Admin.PutAsJsonAsync($"/api/assets/{id}", AssetBody(org, "Pump motor", number, new() { ["volts"] = "400/690", ["band"] = "380-415" })));
        var fields = (await DetailAsync(org, id)).GetProperty("customFields");
        Assert.Equal("400/690", fields.GetProperty("volts").GetString());
        Assert.Equal("380..415", fields.GetProperty("band").GetString());
    }

    [SkippableFact]
    public async Task Plain_number_field_still_rejects_pairs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await Ok(await FieldAsync(org.Admin, "weight", "Number", spec: false));
        var problem = await Bad(await org.Admin.PostAsJsonAsync("/api/assets", AssetBody(org, "Heavy", custom: new() { ["weight"] = "400/690" })));
        Assert.Contains("customFields.weight", problem);
    }

    [SkippableFact]
    public async Task Unit_and_range_only_on_numbers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        Assert.Contains("Units and ranges are for number fields.", await Bad(await FieldAsync(org.Admin, "colour", "Text", spec: false, unit: "kW")));
        Assert.Contains("Units and ranges are for number fields.", await Bad(await FieldAsync(org.Admin, "colour2", "Text", spec: false, min: 1m)));
        Assert.Contains("highest", await Bad(await FieldAsync(org.Admin, "power", "Number", spec: true, unit: "kW", min: 20m, max: 10m)));

        // Good ones: a known unit is stored as its symbol, an unknown one as typed; the list returns the new columns.
        await Ok(await FieldAsync(org.Admin, "power", "Number", spec: true, unit: "KW", min: 1m, max: 10m));
        await Ok(await FieldAsync(org.Admin, "odd", "Number", spec: false, unit: "  widgets "));
        var power = await FieldNamedAsync(org, "power");
        Assert.Equal("kW", power.GetProperty("unit").GetString());
        Assert.Equal(1m, power.GetProperty("min").GetDecimal());
        Assert.Equal(10m, power.GetProperty("max").GetDecimal());
        Assert.True(power.GetProperty("isSpecification").GetBoolean());
        Assert.Equal("حقل", power.GetProperty("labelAr").GetString());
        Assert.Equal(JsonValueKind.Null, power.GetProperty("starterKey").ValueKind);
        Assert.Equal("widgets", (await FieldNamedAsync(org, "odd")).GetProperty("unit").GetString());
    }

    [SkippableFact]
    public async Task Specification_tick_is_kept_on_any_field_type()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var made = await Ok(await FieldAsync(org.Admin, "ip_rating", "Text", spec: true));
        Assert.True((await FieldNamedAsync(org, "ip_rating")).GetProperty("isSpecification").GetBoolean());

        // An edit that keeps the tick keeps it; a unit on the text field is still refused.
        var put = new { entityType = "Asset", key = "ip_rating", label = "IP rating", dataType = "Text", isRequired = false, sortOrder = 2, showInList = false, isSpecification = true };
        await Ok(await org.Admin.PutAsJsonAsync($"/api/custom-fields/{Id(made)}", put));
        Assert.True((await FieldNamedAsync(org, "ip_rating")).GetProperty("isSpecification").GetBoolean());
        Assert.Contains("Units and ranges are for number fields.", await Bad(await org.Admin.PutAsJsonAsync($"/api/custom-fields/{Id(made)}", new { put.entityType, put.key, put.label, put.dataType, put.isRequired, put.sortOrder, put.showInList, isSpecification = true, unit = "kW" })));
    }

    [SkippableFact]
    public async Task Field_update_that_leaves_out_the_new_properties_keeps_them()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var id = Id(await Ok(await FieldAsync(org.Admin, "power", "Number", spec: true, unit: "kW", min: 0.37m, max: 315m)));
        async Task<(bool Spec, string? Unit, decimal? Min, decimal? Max, string? LabelAr)> SpecOf()
        {
            var f = await FieldNamedAsync(org, "power");
            decimal? Number(string name) => f.GetProperty(name).ValueKind == JsonValueKind.Null ? null : f.GetProperty(name).GetDecimal();
            return (f.GetProperty("isSpecification").GetBoolean(), f.GetProperty("unit").GetString(), Number("min"), Number("max"), f.GetProperty("labelAr").GetString());
        }
        Task<HttpResponseMessage> Put(Dictionary<string, object?> body) => org.Admin.PutAsJsonAsync($"/api/custom-fields/{id}", body);

        // A caller written before 0.32.0 renames the field and sends only what it knew: the specification mark, unit, range and Arabic label stay.
        var before032 = new Dictionary<string, object?>
        {
            ["entityType"] = "Asset", ["key"] = "power", ["label"] = "Rated power", ["dataType"] = "Number", ["isRequired"] = false, ["sortOrder"] = 3, ["showInList"] = true,
        };
        await Ok(await Put(before032));
        var renamed = await FieldNamedAsync(org, "power");
        Assert.Equal(("Rated power", 3), (renamed.GetProperty("label").GetString(), renamed.GetProperty("sortOrder").GetInt32()));
        Assert.Equal((true, "kW", 0.37m, 315m, "حقل"), await SpecOf());

        // The web sends them all, as specFieldBody makes them: a change changes them...
        Dictionary<string, object?> Web(bool spec, string unit, decimal? min, decimal? max, string labelAr) => new(before032)
        {
            ["isSpecification"] = spec, ["unit"] = unit, ["min"] = min, ["max"] = max, ["labelAr"] = labelAr,
        };
        await Ok(await Put(Web(true, "hp", 1m, 400m, "القدرة")));
        Assert.Equal((true, "hp", 1m, 400m, "القدرة"), await SpecOf());
        // ...and clearing clears: an empty unit or label, a null min or max, the tick off.
        await Ok(await Put(Web(false, "", null, null, "")));
        Assert.Equal((false, null, null, null, null), await SpecOf());

        // A range sent by halves is checked against the stored other end.
        await Ok(await Put(Web(true, "kW", 1m, 400m, "القدرة")));
        Assert.Contains("highest", await Bad(await Put(new Dictionary<string, object?>(before032) { ["min"] = 500m })));
        await Ok(await Put(new Dictionary<string, object?>(before032) { ["max"] = 500m }));
        Assert.Equal((true, "kW", 1m, 500m, "القدرة"), await SpecOf());

        // Turned into a text field, its unit and range go even when left out; the tick and the Arabic label stay.
        await Ok(await Put(new Dictionary<string, object?>(before032) { ["dataType"] = "Text" }));
        Assert.Equal((true, null, null, null, "القدرة"), await SpecOf());
    }

    [SkippableFact]
    public async Task Nameplate_text_null_leaves_empty_clears()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (id, number) = await NewAssetAsync(org, text: "IP55 Class F Made in Italy", sendText: true);
        Assert.Equal("IP55 Class F Made in Italy", (await DetailAsync(org, id)).GetProperty("nameplateText").GetString());

        // Left out (null): kept.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/assets/{id}", AssetBody(org, "Renamed", number)));
        Assert.Equal("IP55 Class F Made in Italy", (await DetailAsync(org, id)).GetProperty("nameplateText").GetString());

        // Empty text: cleared.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/assets/{id}", AssetBody(org, "Renamed", number, nameplateText: "", sendText: true)));
        Assert.Equal(JsonValueKind.Null, (await DetailAsync(org, id)).GetProperty("nameplateText").ValueKind);
    }

    [SkippableFact]
    public async Task Asset_import_leaves_nameplate_text()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (id, number) = await NewAssetAsync(org, text: "Service factor 1.15", sendText: true);

        var result = await RunAsync(org.Admin, Book(new Sheet("Assets", ["Asset number", "Name", "Site code"], [number, "Pump motor (imported)", "S1"])));
        Assert.Equal(1, Count(SheetOf(result, "Assets"), "changed"));
        var detail = await DetailAsync(org, id);
        Assert.Equal("Pump motor (imported)", detail.GetProperty("name").GetString());
        Assert.Equal("Service factor 1.15", detail.GetProperty("nameplateText").GetString());
    }

    [SkippableFact]
    public async Task Detail_has_the_first_photo_of_the_latest_saved_reading()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (id, _) = await NewAssetAsync(org);
        Assert.Equal(JsonValueKind.Null, (await DetailAsync(org, id)).GetProperty("nameplatePhotoId").ValueKind);
        var now = DateTimeOffset.UtcNow;

        Task<Guid> Reading(NameplateStatus status, DateTimeOffset? closed) => DbAsync(fx, async db =>
        {
            var r = new NameplateReading { TenantId = org.Tenant, AssetId = id, Status = status, ClosedAt = closed };
            db.NameplateReadings.Add(r);
            await db.SaveChangesAsync();
            return r.Id;
        });
        Task<Guid> Add(string name, bool plate, Guid? reading, int seconds) => DbAsync(fx, async db =>
        {
            var a = new Attachment { TenantId = org.Tenant, EntityType = "Asset", EntityId = id, FileName = name, ContentType = "image/jpeg", StorageKey = $"{org.Tenant}/{name}",
                IsNameplate = plate, NameplateReadingId = reading, CreatedAt = now.AddSeconds(seconds) };
            db.Attachments.Add(a);
            await db.SaveChangesAsync();
            return a.Id;
        });

        // A flagged photo that belongs to no reading is not it.
        await Add("loose.jpg", true, null, 0);
        Assert.Equal(JsonValueKind.Null, (await DetailAsync(org, id)).GetProperty("nameplatePhotoId").ValueKind);

        var older = await Reading(NameplateStatus.Saved, now.AddMinutes(-10));
        var olderFirst = await Add("old-1.jpg", true, older, 1);
        await Add("old-2.jpg", true, older, 2);
        Assert.Equal(olderFirst, (await DetailAsync(org, id)).GetProperty("nameplatePhotoId").GetGuid());

        var newer = await Reading(NameplateStatus.Saved, now.AddMinutes(-5));
        var newerFirst = await Add("new-1.jpg", true, newer, 11);
        await Add("new-2.jpg", true, newer, 12);
        // A discarded reading closed later, and an unflagged photo of the newer reading, don't count.
        var discarded = await Reading(NameplateStatus.Discarded, now);
        await Add("gone-1.jpg", true, discarded, -5);
        await Add("ordinary.jpg", false, newer, -9);

        var got = (await DetailAsync(org, id)).GetProperty("nameplatePhotoId").GetGuid();
        Assert.Equal(newerFirst, got);
        Assert.NotEqual(olderFirst, got);
    }
}
