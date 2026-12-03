using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Core.Assets;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.32.0: the eight starter templates and attaching one to asset categories (each ticked rating becomes a specification field).</summary>
public class SpecStarterTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> CategoryAsync(Loop.Org org, string code) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code, name = code, isActive = true })));

    private static Task<HttpResponseMessage> AttachAsync(Loop.Org org, string starter, Guid[] categories, string[]? ratings = null) =>
        org.Admin.PostAsJsonAsync($"/api/specifications/starters/{starter}/attach",
            new { categoryIds = categories, ratingKeys = ratings ?? SpecStarters.Find(starter)!.Ratings.Select(r => r.Key).ToArray() });

    private static async Task<List<JsonElement>> FieldsAsync(Loop.Org org) =>
        (await Ok(await org.Admin.GetAsync("/api/custom-fields?entityType=Asset"))).EnumerateArray().ToList();

    private static JsonElement Field(List<JsonElement> fields, string key) => fields.Single(f => f.GetProperty("key").GetString() == key);

    private static Guid[] Categories(JsonElement field) => field.GetProperty("categoryIds").EnumerateArray().Select(c => c.GetGuid()).ToArray();

    [SkippableFact]
    public async Task Attach_creates_fields_with_unit_label_and_category()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var a = await CategoryAsync(org, "LVM");

        var result = await Ok(await AttachAsync(org, "motor", [a]));
        Assert.Equal(8, result.GetProperty("created").GetInt32());
        Assert.Equal(0, result.GetProperty("reused").GetInt32());

        var fields = (await FieldsAsync(org)).Where(f => f.GetProperty("starterKey").ValueKind != JsonValueKind.Null).ToList();
        Assert.Equal(8, fields.Count);
        Assert.All(fields, f =>
        {
            Assert.True(f.GetProperty("isSpecification").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(f.GetProperty("labelAr").GetString()));
            Assert.Equal([a], Categories(f));
            Assert.False(f.GetProperty("showInList").GetBoolean());
            Assert.False(f.GetProperty("isRequired").GetBoolean());
            Assert.Equal(JsonValueKind.Null, f.GetProperty("min").ValueKind);
            Assert.Equal(JsonValueKind.Null, f.GetProperty("max").ValueKind);
        });
        var power = Field(fields, "spec_power_kw");
        Assert.Equal("power_kw", power.GetProperty("starterKey").GetString());
        Assert.Equal("kW", power.GetProperty("unit").GetString());
        Assert.Equal("Number", power.GetProperty("dataType").GetString());
        var insulation = Field(fields, "spec_insulation_class");
        Assert.Equal("Select", insulation.GetProperty("dataType").GetString());
        Assert.Equal(["A", "B", "E", "F", "H"], insulation.GetProperty("options").EnumerateArray().Select(o => o.GetString()!).ToArray());
        Assert.Equal("Text", Field(fields, "spec_ip_rating").GetProperty("dataType").GetString());

        // In the starter's rating order, one after another.
        var orders = SpecStarters.Find("motor")!.Ratings.Select(r => Field(fields, "spec_" + r.Key).GetProperty("sortOrder").GetInt32()).ToArray();
        Assert.Equal(orders.OrderBy(o => o), orders);
        Assert.Equal(8, orders.Distinct().Count());
    }

    [SkippableFact]
    public async Task Unticked_ratings_are_left_out()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var a = await CategoryAsync(org, "LVM");

        var result = await Ok(await AttachAsync(org, "motor", [a], ["power_kw", "voltage_v"]));
        Assert.Equal(2, result.GetProperty("created").GetInt32());
        var keys = (await FieldsAsync(org)).Select(f => f.GetProperty("key").GetString()!).OrderBy(k => k).ToArray();
        Assert.Equal(["spec_power_kw", "spec_voltage_v"], keys);
    }

    [SkippableFact]
    public async Task Shared_rating_reuses_one_field()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var a = await CategoryAsync(org, "MOT");
        var b = await CategoryAsync(org, "PMP");
        await Ok(await AttachAsync(org, "motor", [a]));

        var result = await Ok(await AttachAsync(org, "centrifugal_pump", [b]));
        // The pump shares speed_rpm and power_kw with the motor; its other six are new.
        Assert.Equal(2, result.GetProperty("reused").GetInt32());
        Assert.Equal(6, result.GetProperty("created").GetInt32());

        var fields = await FieldsAsync(org);
        Assert.Single(fields, f => f.GetProperty("starterKey").GetString() == "power_kw");
        Assert.Equal(new[] { a, b }.OrderBy(x => x), Categories(Field(fields, "spec_power_kw")).OrderBy(x => x));
        Assert.Equal([b], Categories(Field(fields, "spec_head_m")));
    }

    [SkippableFact]
    public async Task Same_starter_on_a_second_category_adds_the_category()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var lv = await CategoryAsync(org, "LVM");
        var hv = await CategoryAsync(org, "HVM");
        await Ok(await AttachAsync(org, "motor", [lv]));

        var result = await Ok(await AttachAsync(org, "motor", [hv]));
        Assert.Equal(0, result.GetProperty("created").GetInt32());
        Assert.Equal(8, result.GetProperty("reused").GetInt32());
        var fields = await FieldsAsync(org);
        Assert.Equal(8, fields.Count);
        Assert.All(fields, f => Assert.Equal(new[] { lv, hv }.OrderBy(x => x), Categories(f).OrderBy(x => x)));

        // Attaching the same category again changes nothing (no duplicate ids).
        await Ok(await AttachAsync(org, "motor", [hv]));
        Assert.All(await FieldsAsync(org), f => Assert.Equal(2, Categories(f).Length));
    }

    [SkippableFact]
    public async Task Key_collision_gets_a_suffix()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var a = await CategoryAsync(org, "LVM");
        await Ok(await org.Admin.PostAsJsonAsync("/api/custom-fields", new { entityType = "Asset", key = "spec_power_kw", label = "My own power", dataType = "Number", isRequired = false, sortOrder = 5, showInList = false }));

        var first = await Ok(await AttachAsync(org, "motor", [a], ["power_kw"]));
        Assert.Equal(1, first.GetProperty("created").GetInt32());
        var fields = await FieldsAsync(org);
        Assert.Equal(JsonValueKind.Null, Field(fields, "spec_power_kw").GetProperty("starterKey").ValueKind);
        var copy = Field(fields, "spec_power_kw_2");
        Assert.Equal("power_kw", copy.GetProperty("starterKey").GetString());
        Assert.True(copy.GetProperty("sortOrder").GetInt32() > 5);

        // The copy is the starter's field now: attaching again reuses it rather than making a _3.
        var again = await Ok(await AttachAsync(org, "motor", [a], ["power_kw"]));
        Assert.Equal(1, again.GetProperty("reused").GetInt32());
        Assert.Equal(2, (await FieldsAsync(org)).Count);
    }

    [SkippableFact]
    public async Task Editing_the_copy_keeps_the_starter()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var a = await CategoryAsync(org, "LVM");
        var b = await CategoryAsync(org, "HVM");
        await Ok(await AttachAsync(org, "motor", [a], ["power_kw"]));
        var power = Field(await FieldsAsync(org), "spec_power_kw");

        await Ok(await org.Admin.PutAsJsonAsync($"/api/custom-fields/{Id(power)}", new
        {
            entityType = "Asset", key = "spec_power_kw", label = "Motor output", dataType = "Number", isRequired = false, sortOrder = 1, showInList = true,
            categoryIds = new[] { a }, isSpecification = true, unit = "kW", labelAr = "قدرة المحرك",
        }));

        Assert.Equal("Power", SpecStarters.Find("motor")!.Ratings.Single(r => r.Key == "power_kw").Label);
        var result = await Ok(await AttachAsync(org, "motor", [b], ["power_kw"]));
        Assert.Equal(1, result.GetProperty("reused").GetInt32());
        var after = Field(await FieldsAsync(org), "spec_power_kw");
        Assert.Equal("Motor output", after.GetProperty("label").GetString());
        Assert.Equal("قدرة المحرك", after.GetProperty("labelAr").GetString());
        Assert.Equal("power_kw", after.GetProperty("starterKey").GetString());
        Assert.Equal(new[] { a, b }.OrderBy(x => x), Categories(after).OrderBy(x => x));
    }

    [SkippableFact]
    public async Task Starter_field_needs_a_category()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var a = await CategoryAsync(org, "LVM");
        await Ok(await AttachAsync(org, "motor", [a], ["power_kw"]));
        var power = Field(await FieldsAsync(org), "spec_power_kw");

        var put = (Guid[]? cats) => org.Admin.PutAsJsonAsync($"/api/custom-fields/{Id(power)}", new
        {
            entityType = "Asset", key = "spec_power_kw", label = "Power", dataType = "Number", isRequired = false, sortOrder = 1, showInList = false,
            categoryIds = cats, isSpecification = true, unit = "kW",
        });
        Assert.Contains("Pick at least one category, or delete the field.", await Bad(await put([])));
        Assert.Contains("Pick at least one category, or delete the field.", await Bad(await put(null)));
        await Ok(await put([a]));

        // A field of the user's own, with no starter, can still serve every category.
        await Ok(await org.Admin.PostAsJsonAsync("/api/custom-fields", new { entityType = "Asset", key = "free", label = "Free", dataType = "Text", isRequired = false, sortOrder = 1, showInList = false }));
    }

    [SkippableFact]
    public async Task Attach_refuses_bad_input()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var a = await CategoryAsync(org, "LVM");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await AttachAsync(org, "toaster", [a], ["power_kw"])).StatusCode);
        await Bad(await AttachAsync(org, "motor", [], ["power_kw"]));
        await Bad(await AttachAsync(org, "motor", [a], []));
        await Bad(await AttachAsync(org, "motor", [a], ["head_m"]));
        await Bad(await AttachAsync(org, "motor", [Guid.NewGuid()], ["power_kw"]));
        Assert.Empty(await FieldsAsync(org));

        // The list is open to any signed-in reader and speaks the reader's language.
        var list = await Ok(await org.Admin.GetAsync("/api/specifications/starters"));
        Assert.Equal(8, list.GetArrayLength());
        var motor = list.EnumerateArray().Single(s => s.GetProperty("key").GetString() == "motor");
        Assert.Equal("Electric motor", motor.GetProperty("name").GetString());
        Assert.Equal(8, motor.GetProperty("ratings").GetArrayLength());
    }

    [Fact]
    public void Every_starter_has_Arabic_and_known_units()
    {
        Assert.Equal(["motor", "centrifugal_pump", "air_compressor", "fan", "gearbox", "generator", "transformer", "conveyor"], SpecStarters.All.Select(s => s.Key).ToArray());
        Assert.All(SpecStarters.All, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Name));
            Assert.False(string.IsNullOrWhiteSpace(s.NameAr));
            Assert.Equal(s.Ratings.Count, s.Ratings.Select(r => r.Key).Distinct().Count());
            Assert.All(s.Ratings, r =>
            {
                Assert.False(string.IsNullOrWhiteSpace(r.Label), $"{s.Key}/{r.Key} label");
                Assert.False(string.IsNullOrWhiteSpace(r.LabelAr), $"{s.Key}/{r.Key} Arabic label");
                if (r.Unit is not null)
                {
                    Assert.Equal(CustomFieldType.Number, r.Type);
                    Assert.Equal(r.Unit, Units.Normalize(r.Unit));
                }
                Assert.Equal(r.Type == CustomFieldType.Select, r.Options is { Length: > 0 });
            });
        });
        Assert.Equal(8, SpecStarters.Find("motor")!.Ratings.Count);
        Assert.Null(SpecStarters.Find("toaster"));

        // A rating that appears in several starters means the same thing in each (same unit and type).
        foreach (var group in SpecStarters.All.SelectMany(s => s.Ratings).GroupBy(r => r.Key))
        {
            Assert.Single(group.Select(r => (r.Unit, r.Type)).Distinct());
        }
    }
}
