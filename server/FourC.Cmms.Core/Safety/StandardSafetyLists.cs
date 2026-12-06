using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Safety;

/// <summary>
/// 0.40.0: the standard hazards and permit types every organization starts with (sign-up) or adds with "Add the standard list". The precautions,
/// questions and Arabic texts are plain defaults the organization edits afterwards. Only codes the organization doesn't have among its live
/// rows are added, so pressing the button twice, or after deleting one item, adds only what is missing.
/// </summary>
public static class StandardSafetyLists
{
    private sealed record StandardHazard(string Code, string Name, string NameAr, string Precautions, string PrecautionsAr);

    private sealed record StandardType(string Code, string Name, string NameAr, List<GasReading> Readings, int Hours, bool Approval,
        List<PermitQuestion> Questions, List<PermitRole> Extra);

    private static readonly StandardHazard[] Hazards =
    [
        new("ELEC", "Electricity", "الكهرباء",
            "Isolate and lock the supply\nProve dead before touching\nKeep tools and leads insulated",
            "اعزل مصدر الكهرباء وأقفله\nتأكد من انعدام الجهد قبل اللمس\nاستخدم أدوات وأسلاك معزولة"),
        new("MECH", "Moving parts", "الأجزاء المتحركة",
            "Stop the machine and lock it off\nWait until all movement has stopped\nPut the guards back before restarting",
            "أوقف الآلة وأقفلها\nانتظر حتى تتوقف كل حركة\nأعد واقيات الحماية قبل إعادة التشغيل"),
        new("PRESS", "Stored pressure", "الضغط المخزن",
            "Release and vent the pressure\nProve the line is at zero before opening\nOpen joints slowly",
            "فرّغ الضغط وصرّفه\nتأكد أن الخط عند الصفر قبل الفتح\nافتح الوصلات ببطء"),
        new("HOT", "Hot surfaces", "الأسطح الساخنة",
            "Let surfaces cool before the work\nWear heat-resistant gloves\nMark hot parts clearly",
            "اترك الأسطح تبرد قبل العمل\nارتدِ قفازات مقاومة للحرارة\nضع علامة واضحة على الأجزاء الساخنة"),
        new("FIRE", "Fire and flammable materials", "الحريق والمواد القابلة للاشتعال",
            "Remove or cover combustible materials\nKeep a fire extinguisher at hand\nAllow no ignition source near flammables",
            "أزل المواد القابلة للاحتراق أو غطّها\nأبقِ طفاية حريق في متناول اليد\nلا تسمح بوجود مصدر اشتعال قرب المواد القابلة للاشتعال"),
        new("AIR", "Toxic or oxygen-poor air", "هواء سام أو ناقص الأكسجين",
            "Test the air before entering\nVentilate the space\nKeep rescue equipment ready",
            "افحص الهواء قبل الدخول\nهوِّ المكان\nأبقِ معدات الإنقاذ جاهزة"),
        new("CHEM", "Chemicals", "المواد الكيميائية",
            "Read the safety data sheet first\nWear gloves, goggles and the right clothing\nKnow where the eyewash is",
            "اقرأ ورقة بيانات السلامة أولًا\nارتدِ القفازات والنظارات والملابس المناسبة\nاعرف مكان غسيل العينين"),
        new("FALL", "Falls from height", "السقوط من ارتفاع",
            "Wear a harness tied to an anchor point\nUse guarded platforms or tagged scaffolds\nClose off the area below",
            "ارتدِ حزام أمان مثبتًا بنقطة ارتكاز\nاستخدم منصات محمية أو سقالات موسومة\nأغلق المنطقة الواقعة أسفل العمل"),
        new("DROP", "Falling objects", "سقوط الأجسام",
            "Wear a hard hat\nTie off tools and keep loose items away from edges\nKeep people out of the area below",
            "ارتدِ خوذة الحماية\nثبّت الأدوات وأبعد الأغراض السائبة عن الحواف\nامنع الأشخاص من دخول المنطقة أسفل العمل"),
        new("NOISE", "Noise", "الضوضاء",
            "Wear ear protection\nLimit the time spent in loud areas",
            "ارتدِ واقيات الأذن\nقلّل الوقت المقضي في الأماكن الصاخبة"),
        new("LIFT", "Heavy lifting", "رفع الأحمال الثقيلة",
            "Check the load and the lifting gear before use\nStay clear of the load\nUse a trained operator and clear signals",
            "افحص الحمل ومعدات الرفع قبل الاستخدام\nابتعد عن الحمل\nاستعن بمشغّل مدرّب وإشارات واضحة"),
        new("DIG", "Excavation collapse", "انهيار الحفر",
            "Shore or slope the sides\nKeep soil and equipment back from the edge\nInspect the sides every day",
            "ادعم جوانب الحفر أو اجعلها مائلة\nأبعد التربة والمعدات عن الحافة\nافحص الجوانب كل يوم"),
    ];

    private static readonly StandardType[] Types =
    [
        new("HOT", "Hot work", "أعمال ساخنة",
            [new GasReading("O₂", "الأكسجين", "%vol", 19.5m, 23.5m), new GasReading("LEL", "الغازات القابلة للاشتعال", "%LEL", null, 10m)],
            8, true,
            [new PermitQuestion("Combustibles removed or covered within 11 m?", "هل أُزيلت المواد القابلة للاحتراق أو غُطّيت ضمن 11 مترًا؟"),
             new PermitQuestion("Fire extinguisher at the work?", "هل توجد طفاية حريق عند موقع العمل؟"),
             new PermitQuestion("Fire watch during the work and after it?", "هل يوجد مراقب حريق أثناء العمل وبعده؟")],
            [new PermitRole("Fire watch", "مراقب الحريق")]),
        new("CSE", "Confined space entry", "دخول الأماكن المحصورة",
            [new GasReading("O₂", "الأكسجين", "%vol", 19.5m, 23.5m), new GasReading("LEL", "الغازات القابلة للاشتعال", "%LEL", null, 10m),
             new GasReading("H₂S", "كبريتيد الهيدروجين", "ppm", null, 10m), new GasReading("CO", "أول أكسيد الكربون", "ppm", null, 25m)],
            8, true,
            [new PermitQuestion("Space isolated, drained and ventilated?", "هل عُزل المكان وصُرّف وهُوّي؟"),
             new PermitQuestion("Attendant at the entry the whole time?", "هل يوجد مرافق عند المدخل طوال الوقت؟"),
             new PermitQuestion("Rescue plan and equipment ready?", "هل خطة الإنقاذ ومعداته جاهزة؟")],
            [new PermitRole("Attendant", "المرافق")]),
        new("ELEC", "Electrical work", "أعمال كهربائية", [], 12, true,
            [new PermitQuestion("Circuit isolated, locked and proved dead?", "هل عُزلت الدائرة وأُقفلت وتأكد انعدام الجهد فيها؟"),
             new PermitQuestion("Insulated tools and arc-rated clothing in use?", "هل تُستخدم أدوات معزولة وملابس مقاومة للقوس الكهربائي؟")], []),
        new("HGT", "Work at height", "العمل على ارتفاع", [], 12, false,
            [new PermitQuestion("Harness and anchor points checked?", "هل فُحصت أحزمة الأمان ونقاط الارتكاز؟"),
             new PermitQuestion("Scaffold or platform tagged safe?", "هل وُسمت السقالة أو المنصة بأنها آمنة؟"),
             new PermitQuestion("Area below closed off?", "هل أُغلقت المنطقة أسفل العمل؟")], []),
        new("EXC", "Excavation", "أعمال الحفر", [], 24, true,
            [new PermitQuestion("Underground services found and marked?", "هل حُددت المرافق تحت الأرض ووُضعت عليها علامات؟"),
             new PermitQuestion("Sides shored or sloped?", "هل دُعمت جوانب الحفر أو جُعلت مائلة؟"),
             new PermitQuestion("Edges closed off?", "هل أُغلقت الحواف؟")], []),
    ];

    /// <summary>
    /// Adds the standard hazards and permit types whose codes the organization doesn't have among its live rows (types take <c>Sequence</c> 1–5 in
    /// table order) and says how many. Runs inside provisioning, in a context whose tenant isn't the new organization's, so it reads with
    /// <c>IgnoreQueryFilters</c> and sets <c>TenantId</c> on each new row. It does not save: provisioning saves once, the button saves after the call.
    /// </summary>
    public static async Task<(int Hazards, int PermitTypes)> AddAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)
    {
        var haveHazards = (await db.Hazards.IgnoreQueryFilters().Where(h => h.TenantId == tenantId && !h.IsDeleted).Select(h => h.Code).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var haveTypes = (await db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && !t.IsDeleted).Select(t => t.Code).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var hazards = Hazards.Where(h => !haveHazards.Contains(h.Code)).ToList();
        db.Hazards.AddRange(hazards.Select(h => new Hazard
        {
            TenantId = tenantId, Code = h.Code, Name = h.Name, NameAr = h.NameAr, Precautions = h.Precautions, PrecautionsAr = h.PrecautionsAr,
        }));

        var types = Types.Select((t, i) => (Type: t, Sequence: i + 1)).Where(x => !haveTypes.Contains(x.Type.Code)).ToList();
        db.PermitTypes.AddRange(types.Select(x => new PermitType
        {
            TenantId = tenantId, Code = x.Type.Code, Name = x.Type.Name, NameAr = x.Type.NameAr, GasTestRequired = x.Type.Readings.Count > 0,
            GasReadings = [.. x.Type.Readings], MaxValidityHours = x.Type.Hours, NeedsApproval = x.Type.Approval,
            Questions = [.. x.Type.Questions], ExtraSignatures = [.. x.Type.Extra], Sequence = x.Sequence,
        }));
        return (hazards.Count, types.Count);
    }
}
