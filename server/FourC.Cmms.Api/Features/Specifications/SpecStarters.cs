using FourC.Cmms.Core.Assets;

namespace FourC.Cmms.Api.Features.Specifications;

/// <summary>One rating of a starter: becomes a specification custom field with key <c>spec_{Key}</c>. A key shared across starters means the same thing in each.</summary>
public sealed record StarterRating(string Key, string Label, string LabelAr, CustomFieldType Type, string? Unit = null, string[]? Options = null);

public sealed record SpecStarter(string Key, string Name, string NameAr, IReadOnlyList<StarterRating> Ratings);

/// <summary>
/// The eight starter specification templates (0.32.0). They live in code and never change; attaching one copies its ticked ratings into the
/// organization's custom fields. Units are symbols <see cref="Units"/> knows.
/// </summary>
public static class SpecStarters
{
    private const CustomFieldType N = CustomFieldType.Number, T = CustomFieldType.Text, S = CustomFieldType.Select;

    public static IReadOnlyList<SpecStarter> All { get; } =
    [
        new("motor", "Electric motor", "محرك كهربائي",
        [
            new("power_kw", "Power", "القدرة", N, "kW"),
            new("voltage_v", "Voltage", "الجهد", N, "V"),
            new("current_a", "Current", "التيار", N, "A"),
            new("speed_rpm", "Speed", "السرعة", N, "rpm"),
            new("frequency_hz", "Frequency", "التردد", N, "Hz"),
            new("ip_rating", "IP rating", "درجة الحماية IP", T),
            new("insulation_class", "Insulation class", "فئة العزل", S, null, ["A", "B", "E", "F", "H"]),
            new("frame_size", "Frame size", "مقاس الهيكل", T),
        ]),
        new("centrifugal_pump", "Centrifugal pump", "مضخة طرد مركزي",
        [
            new("flow_m3h", "Flow", "التدفق", N, "m³/h"),
            new("head_m", "Head", "الضغط الرأسي", N, "m"),
            new("speed_rpm", "Speed", "السرعة", N, "rpm"),
            new("power_kw", "Power", "القدرة", N, "kW"),
            new("impeller_diameter_mm", "Impeller diameter", "قطر الدفاعة", N, "mm"),
            new("suction_size_mm", "Suction size", "مقاس السحب", N, "mm"),
            new("discharge_size_mm", "Discharge size", "مقاس الطرد", N, "mm"),
            new("max_pressure_bar", "Maximum pressure", "أقصى ضغط", N, "bar"),
        ]),
        new("air_compressor", "Air compressor", "ضاغط هواء",
        [
            new("free_air_m3min", "Free air delivery", "سعة الهواء الحر", N, "m³/min"),
            new("working_pressure_bar", "Working pressure", "ضغط التشغيل", N, "bar"),
            new("max_pressure_bar", "Maximum pressure", "أقصى ضغط", N, "bar"),
            new("power_kw", "Power", "القدرة", N, "kW"),
            new("voltage_v", "Voltage", "الجهد", N, "V"),
            new("speed_rpm", "Speed", "السرعة", N, "rpm"),
            new("compressor_type", "Type", "النوع", S, null, ["screw", "piston", "scroll", "centrifugal"]),
            new("receiver_volume_l", "Receiver volume", "سعة خزان الهواء", N, "L"),
        ]),
        new("fan", "Fan or blower", "مروحة أو نافخ هواء",
        [
            new("airflow_m3h", "Airflow", "تدفق الهواء", N, "m³/h"),
            new("static_pressure_pa", "Static pressure", "الضغط الساكن", N, "Pa"),
            new("speed_rpm", "Speed", "السرعة", N, "rpm"),
            new("power_kw", "Power", "القدرة", N, "kW"),
            new("voltage_v", "Voltage", "الجهد", N, "V"),
            new("impeller_diameter_mm", "Impeller diameter", "قطر الدفاعة", N, "mm"),
        ]),
        new("gearbox", "Gearbox", "علبة تروس",
        [
            new("ratio", "Ratio", "نسبة التخفيض", N),
            new("input_speed_rpm", "Input speed", "سرعة الدخل", N, "rpm"),
            new("output_speed_rpm", "Output speed", "سرعة الخرج", N, "rpm"),
            new("rated_torque_nm", "Rated torque", "عزم الدوران المقنن", N, "N·m"),
            new("power_kw", "Rated power", "القدرة المقننة", N, "kW"),
            new("oil_type", "Oil type", "نوع الزيت", T),
            new("oil_volume_l", "Oil volume", "كمية الزيت", N, "L"),
            new("mounting", "Mounting", "طريقة التركيب", T),
        ]),
        new("generator", "Generator", "مولد كهربائي",
        [
            new("apparent_power_kva", "Rated power (kVA)", "القدرة المقننة (kVA)", N, "kVA"),
            new("power_kw", "Rated power (kW)", "القدرة المقننة (kW)", N, "kW"),
            new("voltage_v", "Voltage", "الجهد", N, "V"),
            new("current_a", "Current", "التيار", N, "A"),
            new("frequency_hz", "Frequency", "التردد", N, "Hz"),
            new("power_factor", "Power factor", "معامل القدرة", N),
            new("speed_rpm", "Speed", "السرعة", N, "rpm"),
            new("phases", "Phases", "عدد الأوجه", S, null, ["1", "3"]),
            new("fuel", "Fuel", "الوقود", S, null, ["diesel", "gas", "petrol"]),
        ]),
        new("transformer", "Transformer", "محول كهربائي",
        [
            new("apparent_power_kva", "Rated power", "القدرة المقننة", N, "kVA"),
            new("primary_voltage_v", "Primary voltage", "جهد الابتدائي", N, "V"),
            new("secondary_voltage_v", "Secondary voltage", "جهد الثانوي", N, "V"),
            new("frequency_hz", "Frequency", "التردد", N, "Hz"),
            new("vector_group", "Vector group", "مجموعة التوصيل", T),
            new("impedance_pct", "Impedance", "المعاوقة", N, "%"),
            new("cooling", "Cooling", "نوع التبريد", S, null, ["ONAN", "ONAF", "AN", "AF"]),
            new("oil_volume_l", "Oil volume", "كمية الزيت", N, "L"),
        ]),
        new("conveyor", "Conveyor", "سير ناقل",
        [
            new("belt_width_mm", "Belt width", "عرض السير", N, "mm"),
            new("length_m", "Length", "الطول", N, "m"),
            new("belt_speed_ms", "Speed", "السرعة", N, "m/s"),
            new("capacity_th", "Capacity", "السعة", N, "t/h"),
            new("power_kw", "Drive power", "قدرة المحرك", N, "kW"),
            new("belt_type", "Belt type", "نوع السير", T),
        ]),
    ];

    public static SpecStarter? Find(string key) => All.FirstOrDefault(s => s.Key == key);
}
