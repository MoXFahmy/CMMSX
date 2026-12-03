using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Core.Assets;

namespace FourC.Cmms.Tests;

/// <summary>The nameplate proposal: transcript + asset -> review rows and ticks (0.32.0; no database).</summary>
public class NameplateProposalTests
{
    private static CustomFieldDefinition Number(string key, string label, string? unit, decimal? min = null, decimal? max = null) =>
        new() { EntityType = "Asset", Key = key, Label = label, DataType = CustomFieldType.Number, IsSpecification = true, Unit = unit, Min = min, Max = max };

    private static readonly CustomFieldDefinition Power = Number("power_kw", "Power", "kW");
    private static readonly CustomFieldDefinition Voltage = Number("voltage_v", "Voltage", "V");

    private static PlateValue V(string text, string? unit = null, bool clear = true, int? hz = null) => new(text, unit, clear, hz);

    private static PlateTranscript Plate(Dictionary<string, IReadOnlyList<PlateValue>>? fields = null, PlateValue? brand = null, PlateValue? model = null,
        PlateValue? serial = null, string[]? other = null, bool found = true) =>
        new(found, brand, model, serial, fields ?? new Dictionary<string, IReadOnlyList<PlateValue>>(), other ?? []);

    private static Dictionary<string, IReadOnlyList<PlateValue>> One(string key, params PlateValue[] values) => new() { [key] = values };

    private static AssetSnapshot Asset(Dictionary<string, string?>? custom = null, Guid? brandId = null, Guid? modelId = null, string? manufacturer = null,
        string? model = null, string? serial = null, string? plateText = null) =>
        new(brandId, modelId, manufacturer, model, serial, custom ?? new Dictionary<string, string?>(), plateText);

    private static readonly BrandCatalog NoBrands = new([], new Dictionary<Guid, IReadOnlyList<(Guid, string)>>());

    private static Proposal Build(PlateTranscript t, AssetSnapshot? a = null, CustomFieldDefinition[]? fields = null, BrandCatalog? brands = null, int mains = 50) =>
        NameplateProposal.Build(t, a ?? Asset(), fields ?? [Power], brands ?? NoBrands, mains);

    private static ProposalRow Row(Proposal p, string field) => p.Rows.Single(r => r.Field == field);

    // ---- the tick table ------------------------------------------------------------------------------------

    [Fact]
    public void Empty_and_clear_is_new_and_ticked()
    {
        var row = Row(Build(Plate(One("power_kw", V("15", "kW")))), "power_kw");
        Assert.Equal(RowState.New, row.State);
        Assert.True(row.Ticked);
        Assert.Equal("15", row.Proposed);
        Assert.Equal("15 kW", row.Display);
        Assert.False(row.Converted);
    }

    [Fact]
    public void Empty_and_unsure_is_check_and_unticked()
    {
        var row = Row(Build(Plate(One("power_kw", V("15", "kW", clear: false)))), "power_kw");
        Assert.Equal(RowState.Check, row.State);
        Assert.False(row.Ticked);
        Assert.Equal("15", row.Proposed);
    }

    [Fact]
    public void Same_value_is_same()
    {
        var a = Asset(new() { ["power_kw"] = "15.0" });
        var row = Row(Build(Plate(One("power_kw", V("15", "kW"))), a), "power_kw");
        Assert.Equal(RowState.Same, row.State);
        Assert.False(row.Ticked);
        Assert.Equal("15", row.Proposed);
        Assert.Equal("15.0", row.Current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Different_value_is_differs_and_unticked(bool clear)
    {
        var a = Asset(new() { ["power_kw"] = "15" });
        var row = Row(Build(Plate(One("power_kw", V("18.5", "kW", clear))), a), "power_kw");
        Assert.Equal(RowState.Differs, row.State);
        Assert.False(row.Ticked);
        Assert.Equal("18.5", row.Proposed);
        Assert.Equal("15", row.Current);
    }

    [Fact]
    public void Not_on_plate_row_is_shown_with_nothing_to_save()
    {
        var p = Build(Plate(), Asset(new() { ["power_kw"] = "15" }), [Power, Voltage]);
        Assert.Equal(["brand", "model", "serial", "power_kw", "voltage_v"], p.Rows.Select(r => r.Field));
        foreach (var row in p.Rows)
        {
            Assert.Equal(RowState.NotOnPlate, row.State);
            Assert.False(row.Ticked);
            Assert.Null(row.Proposed);
        }
        Assert.Equal("15", Row(p, "power_kw").Current);
        Assert.Equal("Power", Row(p, "power_kw").Label);
    }

    [Fact]
    public void Plate_not_found_proposes_nothing_and_keeps_also()
    {
        var t = Plate(One("power_kw", V("15", "kW")), new PlateValue("WEG", null, true), other: ["IP55"], found: false);
        var p = Build(t, Asset(plateText: "old line"));
        Assert.All(p.Rows, r => { Assert.Equal(RowState.NotOnPlate, r.State); Assert.False(r.Ticked); Assert.Null(r.Proposed); Assert.False(r.IsNewListEntry); });
        Assert.Equal("old line", p.AlsoOnPlate);
    }

    // ---- units ---------------------------------------------------------------------------------------------

    [Fact]
    public void Hp_is_converted_and_wording_kept_in_also()
    {
        var p = Build(Plate(One("power_kw", V("20", "hp"))));
        var row = Row(p, "power_kw");
        Assert.Equal("14.9", row.Proposed);
        Assert.True(row.Converted);
        Assert.Equal(RowState.New, row.State);
        Assert.True(row.Ticked);
        Assert.Equal("14.9 kW", row.Display);
        Assert.Equal("20 hp", row.AsPrinted);
        Assert.Contains("Power: 20 hp", p.AlsoOnPlate.Split('\n'));
    }

    [Theory]
    [InlineData("15", "furlongs")]
    [InlineData("15", "A")]        // a unit of another quantity
    public void Unknown_unit_is_not_filled_and_goes_to_also(string text, string unit)
    {
        var p = Build(Plate(One("power_kw", V(text, unit))));
        var row = Row(p, "power_kw");
        Assert.Equal(RowState.NotOnPlate, row.State);
        Assert.False(row.Ticked);
        Assert.Null(row.Proposed);
        Assert.Contains($"Power: {text} {unit}", p.AlsoOnPlate.Split('\n'));
    }

    [Fact]
    public void Unparseable_plate_value_is_not_filled_and_goes_to_also()
    {
        var p = Build(Plate(One("power_kw", V("see manual", "kW"))));
        Assert.Equal(RowState.NotOnPlate, Row(p, "power_kw").State);
        Assert.Null(Row(p, "power_kw").Proposed);
        Assert.Contains("Power: see manual kW", p.AlsoOnPlate.Split('\n'));
    }

    [Fact]
    public void Overflowing_conversion_is_refused_instead_of_throwing()
    {
        Assert.False(Units.TryConvert(9999999999999999999999999999m, "MW", "kW", out _));
        var p = Build(Plate(One("power_kw", V("9999999999999999999999999999", "MW"))));
        var row = Row(p, "power_kw");
        Assert.Equal(RowState.NotOnPlate, row.State);
        Assert.Null(row.Proposed);
        Assert.Contains("Power: 9999999999999999999999999999 MW", p.AlsoOnPlate.Split('\n'));
    }

    [Fact]
    public void Field_without_a_unit_takes_the_bare_number()
    {
        var ratio = Number("gear_ratio", "Gearbox ratio", null);
        var row = Row(Build(Plate(One("gear_ratio", V("15.2"))), fields: [ratio]), "gear_ratio");
        Assert.Equal("15.2", row.Proposed);
        Assert.Equal("15.2", row.Display);
        Assert.Equal(RowState.New, row.State);
    }

    // ---- pairs, ranges, frequency columns ------------------------------------------------------------------

    [Fact]
    public void Pair_and_range_fill_the_field()
    {
        var pair = Row(Build(Plate(One("voltage_v", V("Δ400/Y690", "V"))), fields: [Voltage]), "voltage_v");
        Assert.Equal("400/690", pair.Proposed);
        Assert.Equal("400/690 V", pair.Display);
        Assert.Equal(RowState.New, pair.State);

        var range = Row(Build(Plate(One("voltage_v", V("380–415", "V"))), fields: [Voltage]), "voltage_v");
        Assert.Equal("380..415", range.Proposed);
        Assert.Equal("380–415 V", range.Display);
    }

    [Fact]
    public void Every_value_of_a_pair_is_converted()
    {
        var row = Row(Build(Plate(One("voltage_v", V("0.4/0.69", "kV"))), fields: [Voltage]), "voltage_v");
        Assert.Equal("400/690", row.Proposed);
        Assert.True(row.Converted);
    }

    [Fact]
    public void Two_frequency_columns_take_the_mains_column()
    {
        var t = Plate(One("power_kw", V("18.5", "kW", hz: 50), V("22", "kW", hz: 60)));

        var at50 = Build(t, mains: 50);
        Assert.Equal("18.5", Row(at50, "power_kw").Proposed);
        Assert.Equal(RowState.New, Row(at50, "power_kw").State);
        Assert.True(Row(at50, "power_kw").Ticked);
        Assert.Contains("60 Hz: Power 22 kW", at50.AlsoOnPlate.Split('\n'));
        Assert.DoesNotContain("50 Hz: Power 18.5 kW", at50.AlsoOnPlate.Split('\n'));

        var at60 = Build(t, mains: 60);
        Assert.Equal("22", Row(at60, "power_kw").Proposed);
        Assert.Equal(RowState.New, Row(at60, "power_kw").State);
        Assert.True(Row(at60, "power_kw").Ticked);
        Assert.Contains("50 Hz: Power 18.5 kW", at60.AlsoOnPlate.Split('\n'));
    }

    [Fact]
    public void Lone_value_from_the_other_column_is_not_taken_on_a_two_column_plate()
    {
        var current = Number("current_a", "Current", "A");
        var fields = new Dictionary<string, IReadOnlyList<PlateValue>>
        {
            ["power_kw"] = [V("18.5", "kW", hz: 50), V("22", "kW", hz: 60)],
            ["current_a"] = [V("26", "A", hz: 60)],   // the 50 Hz current was lost to glare
        };
        var p = Build(Plate(fields), fields: [Power, current], mains: 50);
        var row = Row(p, "current_a");
        Assert.Equal(RowState.NotOnPlate, row.State);
        Assert.False(row.Ticked);
        Assert.Null(row.Proposed);
        Assert.Contains("60 Hz: Current 26 A", p.AlsoOnPlate.Split('\n'));
    }

    [Fact]
    public void Single_column_plate_is_read_as_it_is_even_at_the_other_frequency()
    {
        var row = Row(Build(Plate(One("power_kw", V("22", "kW", hz: 60))), mains: 50), "power_kw");
        Assert.Equal("22", row.Proposed);
        Assert.Equal(RowState.New, row.State);
        Assert.True(row.Ticked);
    }

    [Fact]
    public void Two_untagged_values_for_one_field_are_not_filled()
    {
        var p = Build(Plate(One("power_kw", V("15", "kW"), V("18.5", "kW"))));
        Assert.Equal(RowState.NotOnPlate, Row(p, "power_kw").State);
        Assert.False(Row(p, "power_kw").Ticked);
        Assert.Null(Row(p, "power_kw").Proposed);
        var lines = p.AlsoOnPlate.Split('\n');
        Assert.Contains("Power: 15 kW", lines);
        Assert.Contains("Power: 18.5 kW", lines);
    }

    // ---- unit missing, date and boolean --------------------------------------------------------------------

    [Fact]
    public void Value_with_no_unit_on_a_unit_field_is_proposed_but_never_ticked()
    {
        var empty = Row(Build(Plate(One("power_kw", V("15")))), "power_kw");
        Assert.Equal("15", empty.Proposed);
        Assert.Equal(RowState.Check, empty.State);
        Assert.False(empty.Ticked);

        var differs = Row(Build(Plate(One("power_kw", V("18.5"))), Asset(new() { ["power_kw"] = "15" })), "power_kw");
        Assert.Equal(RowState.Differs, differs.State);
        Assert.False(differs.Ticked);

        var same = Row(Build(Plate(One("power_kw", V("15"))), Asset(new() { ["power_kw"] = "15" })), "power_kw");
        Assert.Equal(RowState.Same, same.State);
        Assert.False(same.Ticked);
    }

    [Fact]
    public void Unit_on_a_unitless_field_is_not_filled_and_goes_to_also()
    {
        var ratio = Number("gear_ratio", "Gearbox ratio", null);
        var p = Build(Plate(One("gear_ratio", V("15.2", "kW"))), fields: [ratio]);
        Assert.Equal(RowState.NotOnPlate, Row(p, "gear_ratio").State);
        Assert.Null(Row(p, "gear_ratio").Proposed);
        Assert.Contains("Gearbox ratio: 15.2 kW", p.AlsoOnPlate.Split('\n'));
    }

    [Theory]
    [InlineData(CustomFieldType.Date, "12/2019")]
    [InlineData(CustomFieldType.Boolean, "yes")]
    public void Date_and_boolean_fields_are_never_filled_from_a_plate(CustomFieldType type, string text)
    {
        var f = new CustomFieldDefinition { EntityType = "Asset", Key = "k", Label = "Made", DataType = type };
        var p = Build(Plate(One("k", V(text))), fields: [f]);
        var row = Row(p, "k");
        Assert.Equal(RowState.NotOnPlate, row.State);
        Assert.False(row.Ticked);
        Assert.Null(row.Proposed);
        Assert.Contains($"Made: {text}", p.AlsoOnPlate.Split('\n'));
    }

    // ---- ranges and options --------------------------------------------------------------------------------

    [Fact]
    public void Out_of_range_is_marked()
    {
        var f = Number("power_kw", "Power", "kW", min: 0.1m, max: 10m);
        var row = Row(Build(Plate(One("power_kw", V("15", "kW"))), fields: [f]), "power_kw");
        Assert.True(row.OutOfRange);
        Assert.Equal(RowState.New, row.State);   // the tick follows the usual table
        Assert.True(row.Ticked);

        var inside = Row(Build(Plate(One("power_kw", V("5", "kW"))), fields: [f]), "power_kw");
        Assert.False(inside.OutOfRange);

        var pair = Row(Build(Plate(One("power_kw", V("5/50", "kW"))), fields: [f]), "power_kw");
        Assert.True(pair.OutOfRange);   // any value outside counts
    }

    [Fact]
    public void Select_value_not_in_options_goes_to_also()
    {
        var eff = new CustomFieldDefinition { EntityType = "Asset", Key = "eff", Label = "Efficiency class", DataType = CustomFieldType.Select, Options = ["IE2", "IE3"] };

        var match = Row(Build(Plate(One("eff", V("ie3"))), fields: [eff]), "eff");
        Assert.Equal("IE3", match.Proposed);   // the option's own spelling
        Assert.Equal(RowState.New, match.State);
        Assert.True(match.Ticked);

        var p = Build(Plate(One("eff", V("IE9"))), fields: [eff]);
        Assert.Equal(RowState.NotOnPlate, Row(p, "eff").State);
        Assert.Null(Row(p, "eff").Proposed);
        Assert.Contains("Efficiency class: IE9", p.AlsoOnPlate.Split('\n'));
    }

    [Fact]
    public void Text_fields_compare_trimmed_and_ignoring_case()
    {
        var f = new CustomFieldDefinition { EntityType = "Asset", Key = "frame", Label = "Frame", DataType = CustomFieldType.Text };
        var a = Asset(new() { ["frame"] = " d160m " });
        Assert.Equal(RowState.Same, Row(Build(Plate(One("frame", V("D160M"))), a, [f]), "frame").State);
        Assert.Equal(RowState.Differs, Row(Build(Plate(One("frame", V("D180M"))), a, [f]), "frame").State);
    }

    // ---- odd current values --------------------------------------------------------------------------------

    [Fact]
    public void Unparseable_current_value_is_differs_and_unticked()
    {
        var a = Asset(new() { ["power_kw"] = "15 kW" });
        var row = Row(Build(Plate(One("power_kw", V("15", "kW"))), a), "power_kw");
        Assert.Equal(RowState.Differs, row.State);
        Assert.False(row.Ticked);
        Assert.Equal("15", row.Proposed);
    }

    [Fact]
    public void Pairs_compare_by_stored_form()
    {
        var a = Asset(new() { ["voltage_v"] = "400/690" });
        Assert.Equal(RowState.Same, Row(Build(Plate(One("voltage_v", V("Δ400/Y690", "V"))), a, [Voltage]), "voltage_v").State);
        var b = Asset(new() { ["voltage_v"] = "400" });
        Assert.Equal(RowState.Differs, Row(Build(Plate(One("voltage_v", V("400/690", "V"))), b, [Voltage]), "voltage_v").State);
    }

    // ---- brand, model, serial ------------------------------------------------------------------------------

    private static readonly Guid WegId = Guid.NewGuid(), AbbId = Guid.NewGuid(), W22Id = Guid.NewGuid(), M3Id = Guid.NewGuid();

    private static BrandCatalog Catalog() => new(
        [(WegId, "Weg"), (AbbId, "ABB")],
        new Dictionary<Guid, IReadOnlyList<(Guid, string)>> { [WegId] = [(W22Id, "W22")], [AbbId] = [(M3Id, "M3BP")] });

    [Fact]
    public void Brand_matches_ignoring_case_spaces_and_legal_endings()
    {
        var p = Build(Plate(brand: V("WEG S.A."), model: V("w-22")), brands: Catalog());
        var brand = Row(p, "brand");
        Assert.Equal(WegId, brand.MatchedId);
        Assert.False(brand.IsNewListEntry);
        Assert.Equal("Weg", brand.Proposed);
        Assert.Equal(RowState.New, brand.State);
        Assert.True(brand.Ticked);
        Assert.Equal("Brand", brand.Label);
        var model = Row(p, "model");
        Assert.Equal(W22Id, model.MatchedId);
        Assert.Equal("W22", model.Proposed);
        Assert.Equal("Model", model.Label);
    }

    [Theory]
    [InlineData("WEG S.A.", "weg")]
    [InlineData("Siemens AG", "siemens")]
    [InlineData("Bauer Gear Motor GmbH", "bauergearmotor")]
    [InlineData("Ebara Corporation", "ebara")]
    [InlineData("Weg-Motors Co., Ltd.", "wegmotors")]
    [InlineData("  A.B.B.  ", "abb")]
    [InlineData("Coventry", "coventry")]            // "co" only goes as a whole word
    [InlineData("Grundfos A/S", "grundfosas")]      // "as" is not in the list of endings
    [InlineData("Foo Bar Holding Inc", "foobarholding")]
    [InlineData("S.p.A.", "spa")]                   // a name made only of endings is kept
    public void NormalizeMaker_drops_case_punctuation_spaces_and_legal_endings(string name, string expected) =>
        Assert.Equal(expected, NameplateProposal.NormalizeMaker(name));

    [Fact]
    public void Unmatched_brand_is_a_new_list_entry()
    {
        var p = Build(Plate(brand: V("Leroy-Somer"), model: V("W22")), brands: Catalog());
        var brand = Row(p, "brand");
        Assert.True(brand.IsNewListEntry);
        Assert.Null(brand.MatchedId);
        Assert.Equal("Leroy-Somer", brand.Proposed);
        Assert.Equal(RowState.New, brand.State);
        Assert.True(brand.Ticked);
        var model = Row(p, "model");   // "W22" exists under Weg, but not under a new brand
        Assert.True(model.IsNewListEntry);
        Assert.Null(model.MatchedId);
        Assert.Equal("W22", model.Proposed);
    }

    [Fact]
    public void Model_is_matched_only_inside_the_matched_brand()
    {
        var p = Build(Plate(brand: V("ABB"), model: V("W22")), brands: Catalog());
        Assert.Equal(AbbId, Row(p, "brand").MatchedId);
        Assert.True(Row(p, "model").IsNewListEntry);   // W22 belongs to Weg
    }

    [Fact]
    public void Model_without_a_brand_on_the_plate_uses_the_assets_brand()
    {
        var p = Build(Plate(model: V("W22")), Asset(brandId: WegId, manufacturer: "Weg"), brands: Catalog());
        Assert.Equal(W22Id, Row(p, "model").MatchedId);
        Assert.False(Row(p, "model").IsNewListEntry);
    }

    [Fact]
    public void Brand_and_model_are_same_when_linked_or_when_the_text_matches()
    {
        var linked = Build(Plate(brand: V("WEG"), model: V("W22")), Asset(brandId: WegId, modelId: W22Id, manufacturer: "Weg", model: "W22"), brands: Catalog());
        Assert.Equal(RowState.Same, Row(linked, "brand").State);
        Assert.Equal(RowState.Same, Row(linked, "model").State);
        Assert.False(Row(linked, "brand").Ticked);

        var textOnly = Build(Plate(brand: V("Weg S.A."), model: V("W 22")), Asset(manufacturer: "weg", model: "w22"), brands: Catalog());
        Assert.Equal(RowState.Same, Row(textOnly, "brand").State);
        Assert.Equal(RowState.Same, Row(textOnly, "model").State);

        var other = Build(Plate(brand: V("WEG")), Asset(brandId: AbbId, manufacturer: "ABB"), brands: Catalog());
        Assert.Equal(RowState.Differs, Row(other, "brand").State);
        Assert.False(Row(other, "brand").Ticked);

        var otherText = Build(Plate(brand: V("WEG")), Asset(manufacturer: "Siemens"), brands: Catalog());
        Assert.Equal(RowState.Differs, Row(otherText, "brand").State);
    }

    [Fact]
    public void Model_is_ticked_with_a_new_ticked_brand_or_a_same_brand()
    {
        var withNew = Build(Plate(brand: V("WEG"), model: V("W22")), brands: Catalog());
        Assert.True(Row(withNew, "brand").Ticked);
        Assert.True(Row(withNew, "model").Ticked);

        var same = Build(Plate(brand: V("WEG"), model: V("W22")), Asset(brandId: WegId, manufacturer: "Weg"), brands: Catalog());
        Assert.Equal(RowState.Same, Row(same, "brand").State);
        Assert.Equal(RowState.New, Row(same, "model").State);
        Assert.True(Row(same, "model").Ticked);

        var underOwnBrand = Build(Plate(model: V("W22")), Asset(brandId: WegId, manufacturer: "Weg"), brands: Catalog());
        Assert.True(Row(underOwnBrand, "model").Ticked);   // brand not on the plate, model matched under the asset's brand
    }

    [Fact]
    public void Model_is_not_ticked_when_the_brand_differs()
    {
        var p = Build(Plate(brand: V("WEG"), model: V("W22")), Asset(brandId: AbbId, manufacturer: "ABB"), brands: Catalog());
        Assert.Equal(RowState.Differs, Row(p, "brand").State);
        Assert.False(Row(p, "brand").Ticked);
        Assert.Equal(RowState.Check, Row(p, "model").State);
        Assert.False(Row(p, "model").Ticked);
    }

    [Fact]
    public void Model_is_not_ticked_when_the_brand_is_unsure()
    {
        var p = Build(Plate(brand: V("WEG", clear: false), model: V("W22")), brands: Catalog());
        Assert.False(Row(p, "brand").Ticked);
        Assert.Equal(RowState.Check, Row(p, "model").State);
        Assert.False(Row(p, "model").Ticked);
    }

    [Fact]
    public void Model_is_not_ticked_under_a_new_brand_that_is_unticked()
    {
        var p = Build(Plate(brand: V("Leroy-Somer"), model: V("LSES")), Asset(brandId: AbbId, manufacturer: "ABB"), brands: Catalog());
        Assert.False(Row(p, "brand").Ticked);
        Assert.True(Row(p, "model").IsNewListEntry);
        Assert.False(Row(p, "model").Ticked);
    }

    [Fact]
    public void Model_is_not_ticked_when_there_is_no_brand_at_all()
    {
        var p = Build(Plate(model: V("W22")), brands: Catalog());
        Assert.True(Row(p, "model").IsNewListEntry);
        Assert.Equal(RowState.Check, Row(p, "model").State);
        Assert.False(Row(p, "model").Ticked);
    }

    [Fact]
    public void Unsure_brand_is_check_and_unticked()
    {
        var row = Row(Build(Plate(brand: V("WEG", clear: false)), brands: Catalog()), "brand");
        Assert.Equal(RowState.Check, row.State);
        Assert.False(row.Ticked);
        Assert.Equal(WegId, row.MatchedId);
    }

    [Fact]
    public void Serial_follows_the_tick_table()
    {
        Assert.Equal(RowState.New, Row(Build(Plate(serial: V("SN-1234"))), "serial").State);
        Assert.True(Row(Build(Plate(serial: V("SN-1234"))), "serial").Ticked);
        Assert.Equal(RowState.Same, Row(Build(Plate(serial: V("sn-1234")), Asset(serial: " SN-1234 ")), "serial").State);
        var differs = Row(Build(Plate(serial: V("SN-9999")), Asset(serial: "SN-1234")), "serial");
        Assert.Equal(RowState.Differs, differs.State);
        Assert.False(differs.Ticked);
        Assert.Equal("Serial number", differs.Label);
    }

    // ---- also on the plate ---------------------------------------------------------------------------------

    [Fact]
    public void Also_keeps_current_text_and_adds_only_new_lines()
    {
        var t = Plate(One("power_kw", V("20", "hp")), other: ["IP55", "ip55", " Made in Brazil ", "Ins. F"]);
        var p = Build(t, Asset(plateText: "IP55\r\nMade in brazil"));
        Assert.StartsWith("IP55\r\nMade in brazil\n", p.AlsoOnPlate);   // existing text exactly as it was
        var lines = p.AlsoOnPlate.Split('\n').Select(l => l.Trim()).ToList();
        Assert.Equal(1, lines.Count(l => l.Equals("IP55", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, lines.Count(l => l.Equals("Made in Brazil", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("Ins. F", lines);
        Assert.Contains("Power: 20 hp", lines);
    }

    [Fact]
    public void Other_lines_are_added_to_also()
    {
        var p = Build(Plate(other: ["IP55", "Ins. F"]));
        Assert.Equal("IP55\nIns. F", p.AlsoOnPlate);
    }

    [Fact]
    public void Also_is_empty_when_there_is_nothing_to_add()
    {
        Assert.Equal("", Build(Plate()).AlsoOnPlate);
        Assert.Equal("keep", Build(Plate(), Asset(plateText: "keep")).AlsoOnPlate);
    }
}
