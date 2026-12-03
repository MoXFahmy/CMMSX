using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Core.Assets;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ImportFiles;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.32.0 (Task 13): the specification sheet, an Excel download per category that is filled in and uploaded through the import. Rows are
/// matched by asset number and the sheet never creates assets.
/// </summary>
public class SpecificationSheetTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly string[] Fixed = ["Asset number", "Asset name", "Brand", "Model", "Serial number", "Also on the plate"];

    private sealed record Setup(Loop.Org Org, Guid Motors, Guid Fans);

    private static async Task<Guid> CategoryAsync(Loop.Org org, string code) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code, name = code, isActive = true })));

    private static async Task FieldAsync(Loop.Org org, string key, string label, string type, string? unit = null, Guid[]? categories = null,
        string[]? options = null, decimal? min = null, decimal? max = null, string? labelAr = null) =>
        await Ok(await org.Admin.PostAsJsonAsync("/api/custom-fields", new
        {
            entityType = "Asset", key, label, dataType = type, isRequired = false, sortOrder = 1, showInList = false,
            isSpecification = true, unit, categoryIds = categories ?? [], options, min, max, labelAr,
        }));

    /// <summary>An organization with motors and fans, and specification fields: power (motors, 1 to 100 kW), voltage (all), poles (motors, no unit),
    /// insulation (motors, a list), frame (motors, text) and blades (fans).</summary>
    private async Task<Setup> SetupAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        var motors = await CategoryAsync(org, "MOT");
        var fans = await CategoryAsync(org, "FAN");
        await FieldAsync(org, "power_kw", "Power", "Number", "kW", [motors], min: 1, max: 100, labelAr: "القدرة");
        await FieldAsync(org, "volts", "Voltage", "Number", "V");
        await FieldAsync(org, "poles", "Poles", "Number", categories: [motors]);
        await FieldAsync(org, "insulation", "Insulation class", "Select", categories: [motors], options: ["F", "H", "B"]);
        await FieldAsync(org, "frame", "Frame size", "Text", categories: [motors]);
        await FieldAsync(org, "blades", "Blades", "Number", categories: [fans]);
        return new Setup(org, motors, fans);
    }

    private static async Task AssetAsync(Setup s, string number, Guid category, Dictionary<string, string?>? custom = null, string? maker = null, string? model = null, string? serial = null) =>
        await Ok(await s.Org.Admin.PostAsJsonAsync("/api/assets", new
        {
            assetNumber = number, name = "Unit " + number, siteId = s.Org.Site, status = "Active", criticality = "Medium", warrantyType = "None",
            categoryId = category, manufacturer = maker, model, serialNumber = serial, customFields = custom,
        }));

    private Task<Asset> RowAsync(Setup s, string number) =>
        DbAsync(fx, db => db.Assets.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.TenantId == s.Org.Tenant && a.AssetNumber == number));

    private static async Task<SpreadsheetSheet> DownloadAsync(Setup s, Guid category)
    {
        var r = await s.Org.Admin.GetAsync($"/api/import/specifications?categoryId={category}");
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        var bytes = await r.Content.ReadAsByteArrayAsync();
        return Assert.Single(SpreadsheetReader.Read(new MemoryStream(bytes), "specifications.xlsx").Sheets);
    }

    private static string? Cell(SpreadsheetSheet sheet, string number, string heading)
    {
        var column = sheet.Rows[0].ToList().FindIndex(h => (h as string) == heading);
        Assert.True(column >= 0, $"No column {heading}");
        var row = sheet.Rows.Skip(1).Single(r => (r[0] as string) == number);
        return ImportValues.Show(row.ElementAtOrDefault(column));
    }

    private static Sheet Upload(string[] headings, params object?[][] rows) => new("Specifications", headings, rows);

    private static Task<JsonElement> Send(Setup s, Sheet sheet) => ImportFiles.RunAsync(s.Org.Admin, Book(sheet));

    private static RowProblems Problems(JsonElement result)
    {
        var sheet = SheetOf(result, "Specifications");
        return new RowProblems(sheet.GetProperty("rows").EnumerateArray().Where(r => r.GetProperty("outcome").GetString() == "Problem")
            .ToDictionary(r => r.GetProperty("key").GetString()!, r => r.GetProperty("problems").EnumerateArray().Select(p => p.GetString()!).ToList()));
    }

    private sealed record RowProblems(Dictionary<string, List<string>> ByAsset);

    private static IEnumerable<string> Notes(JsonElement result) => result.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!);

    // ---------- the download ----------

    [SkippableFact]
    public async Task Download_has_the_category_assets_and_current_values()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors, new() { ["power_kw"] = "11", ["volts"] = "400/690", ["insulation"] = "F", ["frame"] = "132M" }, "Siemens", "1LE1", "SN-1");
        await AssetAsync(s, "M-2", s.Motors, new() { ["volts"] = "380..415" });
        await AssetAsync(s, "F-1", s.Fans, new() { ["blades"] = "5" });

        var sheet = await DownloadAsync(s, s.Motors);
        Assert.Equal("Specifications", sheet.Name);
        Assert.Equal([.. Fixed, "Frame size", "Insulation class", "Poles", "Power (kW)", "Voltage (V)"], sheet.Rows[0].Select(h => (string)h!).ToArray());
        Assert.Equal(["M-1", "M-2"], sheet.Rows.Skip(1).Select(r => (string)r[0]!).Order().ToArray());

        Assert.Equal("Siemens", Cell(sheet, "M-1", "Brand"));
        Assert.Equal("1LE1", Cell(sheet, "M-1", "Model"));
        Assert.Equal("SN-1", Cell(sheet, "M-1", "Serial number"));
        Assert.Equal("Unit M-1", Cell(sheet, "M-1", "Asset name"));
        Assert.Equal("11", Cell(sheet, "M-1", "Power (kW)"));
        Assert.Equal("400/690", Cell(sheet, "M-1", "Voltage (V)"));
        Assert.Equal("F", Cell(sheet, "M-1", "Insulation class"));
        Assert.Equal("132M", Cell(sheet, "M-1", "Frame size"));
        Assert.Equal("380..415", Cell(sheet, "M-2", "Voltage (V)"));
        Assert.Null(Cell(sheet, "M-2", "Power (kW)"));

        var fans = await DownloadAsync(s, s.Fans);
        Assert.Equal([.. Fixed, "Blades", "Voltage (V)"], fans.Rows[0].Select(h => (string)h!).ToArray());
        Assert.Equal(["F-1"], fans.Rows.Skip(1).Select(r => (string)r[0]!).ToArray());
    }

    [SkippableFact]
    public async Task Download_of_an_unknown_category_is_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await s.Org.Admin.GetAsync($"/api/import/specifications?categoryId={Guid.NewGuid()}")).StatusCode);
    }

    [SkippableFact]
    public async Task Full_template_has_no_specifications_sheet()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors);
        foreach (var path in new[] { "/api/import/template", "/api/import/current" })
        {
            var bytes = await (await s.Org.Admin.GetAsync(path)).Content.ReadAsByteArrayAsync();
            var names = SpreadsheetReader.Read(new MemoryStream(bytes), "t.xlsx").Sheets.Select(x => x.Name).ToList();
            Assert.Contains("Assets", names);
            Assert.DoesNotContain("Specifications", names);
        }
    }

    // ---------- the upload ----------

    [SkippableFact]
    public async Task Round_trip_updates_values()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors);
        await AssetAsync(s, "M-2", s.Motors);
        await AssetAsync(s, "M-3", s.Motors);
        await AssetAsync(s, "M-4", s.Motors);

        var result = await Send(s, Upload(["Asset number", "Power (kW)", "Voltage (V)", "Poles", "Insulation class", "Frame size"],
            ["M-1", "20 hp", "400/690", 4m, "h", "160L"],           // a number with a known unit is converted; a pair; a number; a list is matched to its option
            ["M-2", 15m, "380-415", null, null, null],               // a number is taken as the header's unit; a range with a hyphen
            ["M-3", "7.5 kW", "380–415", null, null, null],         // the same unit; a range with an en dash
            ["M-4", "0.01 MW", "0.4/0.69 kV", null, null, null]));  // other units of the same quantity

        var sheet = SheetOf(result, "Specifications");
        Assert.Equal((4, 0, 0), (Count(sheet, "changed"), Count(sheet, "new"), Count(sheet, "problems")));
        var m1 = await RowAsync(s, "M-1");
        Assert.Equal("14.9", m1.CustomFields["power_kw"]);
        Assert.Equal("400/690", m1.CustomFields["volts"]);
        Assert.Equal("4", m1.CustomFields["poles"]);
        Assert.Equal("H", m1.CustomFields["insulation"]);
        Assert.Equal("160L", m1.CustomFields["frame"]);
        var m2 = await RowAsync(s, "M-2");
        Assert.Equal("15", m2.CustomFields["power_kw"]);
        Assert.Equal("380..415", m2.CustomFields["volts"]);
        var m3 = await RowAsync(s, "M-3");
        Assert.Equal("7.5", m3.CustomFields["power_kw"]);
        Assert.Equal("380..415", m3.CustomFields["volts"]);
        var m4 = await RowAsync(s, "M-4");
        Assert.Equal("10", m4.CustomFields["power_kw"]);
        Assert.Equal("400/690", m4.CustomFields["volts"]);

        // The changes are shown as old to new, under the column's heading.
        var change = sheet.GetProperty("rows").EnumerateArray().First(r => r.GetProperty("key").GetString() == "M-1").GetProperty("changes").EnumerateArray()
            .Single(c => c.GetProperty("column").GetString() == "Power (kW)");
        Assert.Equal(JsonValueKind.Null, change.GetProperty("old").ValueKind);
        Assert.Equal("14.9", change.GetProperty("new").GetString());
    }

    [SkippableFact]
    public async Task A_download_uploaded_unchanged_gives_every_row_unchanged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors, new() { ["power_kw"] = "14.9", ["volts"] = "400/690", ["poles"] = "4", ["insulation"] = "F", ["frame"] = "132M" }, "Siemens", "1LE1", "SN-1");
        await AssetAsync(s, "M-2", s.Motors, new() { ["volts"] = "380..415", ["power_kw"] = "0.55" });
        await AssetAsync(s, "M-3", s.Motors);
        await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == s.Org.Tenant && a.AssetNumber == "M-1")
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.NameplateText, "Made in Italy\nIP55")));

        var bytes = await (await s.Org.Admin.GetAsync($"/api/import/specifications?categoryId={s.Motors}")).Content.ReadAsByteArrayAsync();
        var check = await CheckAsync(s.Org.Admin, bytes);
        var sheet = SheetOf(check, "Specifications");
        Assert.Equal((0, 0, 0, 3), (Count(sheet, "new"), Count(sheet, "changed"), Count(sheet, "problems"), Count(sheet, "unchanged")));

        var run = await RunAsync(s.Org.Admin, bytes);
        Assert.Equal(3, Count(SheetOf(run, "Specifications"), "unchanged"));
        Assert.Equal("Siemens", (await RowAsync(s, "M-1")).Manufacturer);
    }

    [SkippableFact]
    public async Task Dash_clears_and_empty_leaves()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors, new() { ["power_kw"] = "11", ["volts"] = "400/690", ["insulation"] = "F", ["frame"] = "132M" }, "Siemens", "1LE1", "SN-1");

        var result = await Send(s, Upload(["Asset number", "Asset name", "Brand", "Model", "Serial number", "Power (kW)", "Voltage (V)", "Insulation class", "Frame size"],
            ["M-1", "A different name", null, null, "-", null, "-", null, "-"]));
        Assert.Equal(1, Count(SheetOf(result, "Specifications"), "changed"));

        var asset = await RowAsync(s, "M-1");
        Assert.Equal("11", asset.CustomFields["power_kw"]);            // an empty cell leaves it
        Assert.Equal("F", asset.CustomFields["insulation"]);
        Assert.False(asset.CustomFields.ContainsKey("volts"));           // a dash clears it
        Assert.False(asset.CustomFields.ContainsKey("frame"));
        Assert.Null(asset.SerialNumber);
        Assert.Equal("Siemens", asset.Manufacturer);
        Assert.Equal("1LE1", asset.Model);
        Assert.Equal("Unit M-1", asset.Name);                            // the name column is a reference, ignored on import

        // Clearing what is already empty is no change.
        var again = await Send(s, Upload(["Asset number", "Voltage (V)", "Serial number"], ["M-1", "-", "-"]));
        Assert.Equal(1, Count(SheetOf(again, "Specifications"), "unchanged"));
    }

    [SkippableFact]
    public async Task Unknown_asset_and_wrong_category_are_reported()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors);
        await AssetAsync(s, "F-1", s.Fans);

        var result = await Send(s, Upload(["Asset number", "Power (kW)", "Voltage (V)"],
            ["NOPE", 5m, null],           // not an asset
            ["F-1", 5m, "400"],           // a fan has no power rating: nothing of its row is saved
            ["M-1", 5m, "400"]));
        var sheet = SheetOf(result, "Specifications");
        Assert.Equal((1, 2), (Count(sheet, "changed"), Count(sheet, "problems")));
        var problems = Problems(result).ByAsset;
        Assert.Equal(["Asset NOPE not found."], problems["NOPE"]);
        Assert.Equal(["Power doesn't apply to this asset's category."], problems["F-1"]);
        var fan = await RowAsync(s, "F-1");
        Assert.False(fan.CustomFields.ContainsKey("volts"));
        Assert.Equal("5", (await RowAsync(s, "M-1")).CustomFields["power_kw"]);
    }

    [SkippableFact]
    public async Task Bad_values_are_row_problems_with_a_reason()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        foreach (var n in new[] { "M-1", "M-2", "M-3", "M-4", "M-5", "M-6", "M-7" }) await AssetAsync(s, n, s.Motors, new() { ["power_kw"] = "11" });

        var result = await Send(s, Upload(["Asset number", "Power (kW)", "Poles", "Insulation class", "Voltage (V)"],
            ["M-1", "lots", null, null, null],
            ["M-2", "20 foo", null, null, null],
            ["M-3", "20 V", null, null, null],
            ["M-4", null, "4 kW", null, null],
            ["M-5", null, null, "Z", null],
            ["M-6", null, null, null, "400/690/230/110"],
            ["M-7", "20 hp", null, "F", "-"]));
        var p = Problems(result).ByAsset;
        Assert.Equal(6, p.Count);
        Assert.Contains("Power must be a number, a pair (400/690) or a range (380-415), with a unit if you like.", p["M-1"]);
        Assert.Contains("Power: the unit foo is not known.", p["M-2"]);
        Assert.Contains("Power: V can't be converted to kW.", p["M-3"]);
        Assert.Contains("Poles has no unit; enter the number alone.", p["M-4"]);
        Assert.Contains("Insulation class must be one of: F, H, B.", p["M-5"]);
        Assert.Contains("Voltage must be a number, a pair (400/690) or a range (380-415), with a unit if you like.", p["M-6"]);
        Assert.Equal("11", (await RowAsync(s, "M-1")).CustomFields["power_kw"]);
        Assert.Equal("14.9", (await RowAsync(s, "M-7")).CustomFields["power_kw"]);
    }

    [SkippableFact]
    public async Task Never_creates_assets()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors);
        Task<int> CountAsync() => DbAsync(fx, db => db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == s.Org.Tenant));
        Assert.Equal(1, await CountAsync());

        var result = await Send(s, Upload([.. Fixed, "Power (kW)"],
            ["M-NEW", "New one", "ABB", "M3BP", "SN-9", "plate", 11m], ["M-1", null, null, null, null, null, 11m]));
        var sheet = SheetOf(result, "Specifications");
        Assert.Equal((0, 1, 1), (Count(sheet, "new"), Count(sheet, "changed"), Count(sheet, "problems")));
        Assert.Equal(1, await CountAsync());
        Assert.Equal(["Asset M-NEW not found."], Problems(result).ByAsset["M-NEW"]);
    }

    [SkippableFact]
    public async Task Out_of_range_is_saved_with_a_warning()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors);
        await AssetAsync(s, "M-2", s.Motors);

        var result = await Send(s, Upload(["Asset number", "Power (kW)"], ["M-1", 600m], ["M-2", 0.5m]));
        var sheet = SheetOf(result, "Specifications");
        Assert.Equal((2, 0), (Count(sheet, "changed"), Count(sheet, "problems")));
        Assert.Equal("600", (await RowAsync(s, "M-1")).CustomFields["power_kw"]);
        Assert.Equal("0.5", (await RowAsync(s, "M-2")).CustomFields["power_kw"]);
        var notes = Notes(result).ToList();
        Assert.Contains("M-1: Power is 600 kW, outside the usual range 1 to 100.", notes);
        Assert.Contains("M-2: Power is 0.5 kW, outside the usual range 1 to 100.", notes);

        // A field with one end of a usual range says which end.
        await FieldAsync(s.Org, "amps", "Current", "Number", "A", [s.Motors], max: 200);
        await FieldAsync(s.Org, "hz", "Frequency", "Number", "Hz", [s.Motors], min: 45);
        var ends = await Send(s, Upload(["Asset number", "Current (A)", "Frequency (Hz)"], ["M-1", 250m, 40m]));
        Assert.Equal(0, Count(SheetOf(ends, "Specifications"), "problems"));
        Assert.Equal("250", (await RowAsync(s, "M-1")).CustomFields["amps"]);
        Assert.Contains("M-1: Current is 250 A, above the usual maximum 200.", Notes(ends));
        Assert.Contains("M-1: Frequency is 40 Hz, below the usual minimum 45.", Notes(ends));

        // The same value uploaded again is no change, so it isn't warned about again.
        var again = await Send(s, Upload(["Asset number", "Power (kW)"], ["M-1", 600m]));
        Assert.Equal(1, Count(SheetOf(again, "Specifications"), "unchanged"));
        Assert.DoesNotContain(Notes(again), n => n.Contains("usual"));
    }

    [SkippableFact]
    public async Task Out_of_range_warning_reads_in_arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors);
        s.Org.Admin.DefaultRequestHeaders.Add("Accept-Language", "ar");
        // Arabic names for the sheet and its columns are read as well (the field's Arabic label heads its column).
        var result = await ImportFiles.RunAsync(s.Org.Admin, Book(new Sheet("المواصفات", ["رقم الأصل", "القدرة (kW)"], ["M-1", 600m])));
        Assert.Equal(1, Count(SheetOf(result, "Specifications"), "changed"));
        var note = Assert.Single(Notes(result));
        Assert.DoesNotContain("usual", note);
        Assert.Matches(@"\p{IsArabic}", note);
        Assert.Contains("M-1", note);
        Assert.Contains("600 kW", note);
    }

    [SkippableFact]
    public async Task Select_matches_an_option_in_any_case_and_stores_its_spelling()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors);
        await Send(s, Upload(["Asset number", "Insulation class"], ["M-1", " b "]));
        Assert.Equal("B", (await RowAsync(s, "M-1")).CustomFields["insulation"]);
    }

    [SkippableFact]
    public async Task A_changed_brand_ends_linked_to_the_matching_list_brand()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await Send(s, new Sheet("Brands and models", ["Brand", "Model", "Active"], ["Grundfos", null, "Yes"], ["Grundfos", "CR 10", "Yes"]));
        await AssetAsync(s, "M-1", s.Motors, maker: "Siemens", model: "1LE1");
        await AssetAsync(s, "M-2", s.Motors, maker: "Siemens", model: "1LE1");

        var result = await Send(s, Upload(["Asset number", "Brand", "Model"], ["M-1", "Grundfos", "CR 10"], ["M-2", "Newco", "N-1"]));
        Assert.Equal(2, Count(SheetOf(result, "Specifications"), "changed"));
        Assert.Contains("New brands: 1", Notes(result));

        var brands = await DbAsync(fx, db => db.Brands.IgnoreQueryFilters().AsNoTracking().Where(b => b.TenantId == s.Org.Tenant).ToListAsync());
        var models = await DbAsync(fx, db => db.BrandModels.IgnoreQueryFilters().AsNoTracking().Where(m => m.TenantId == s.Org.Tenant).ToListAsync());
        var grundfos = brands.Single(b => b.Name == "Grundfos");
        var m1 = await RowAsync(s, "M-1");
        Assert.Equal("Grundfos", m1.Manufacturer);
        Assert.Equal(grundfos.Id, m1.BrandId);
        Assert.Equal(models.Single(m => m.BrandId == grundfos.Id && m.Name == "CR 10").Id, m1.ModelId);
        var m2 = await RowAsync(s, "M-2");
        Assert.Equal(brands.Single(b => b.Name == "Newco").Id, m2.BrandId);
        Assert.NotNull(m2.ModelId);
    }

    [SkippableFact]
    public async Task Overlong_text_is_a_row_problem()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SetupAsync();
        await AssetAsync(s, "M-1", s.Motors, serial: "SN-1");
        var result = await Send(s, Upload(["Asset number", "Serial number"], ["M-1", new string('x', 201)]));
        Assert.Equal(1, Count(SheetOf(result, "Specifications"), "problems"));
        Assert.Equal("SN-1", (await RowAsync(s, "M-1")).SerialNumber);
    }
}
