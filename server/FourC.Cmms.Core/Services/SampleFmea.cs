using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Pm;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Services;

/// <summary>
/// 0.39.0: the sample FMEA of the demo organization: five failure modes for one category, with cause codes and recommended tasks, so the FMEA screens,
/// the report and the PM review have something to show. Written the way a mode made on screen is (sequence, ratings, codes, task order, steps); the
/// risk priority number is the database's. Makes no PMs. Nothing is made when the chosen category already has failure modes.
/// </summary>
public static class SampleFmea
{
    private const string PumpTemplateCode = "PM-PUMP-Q";

    private sealed record TaskSpec(string Description, FmeaStrategy Strategy, int Frequency, FrequencyUnit Unit, FmeaStep[] Steps);

    private sealed record ModeSpec(string Name, string Effect, string Causes, string Controls, byte S, byte O, byte D, string[] Codes, TaskSpec[] Tasks);

    private const string Grease = "Grease the bearings and check their temperature";

    private static readonly ModeSpec[] Modes =
    [
        new("Bearing seizure", "The pump stops and the shaft can be damaged.", "Too little or old grease; worn bearings.", "Greasing round; vibration check.", 8, 5, 5, ["LUBE", "WEAR"],
        [
            new(Grease, FmeaStrategy.Service, 3, FrequencyUnit.Month, [Check("Grease drive-end bearing"), Check("Grease non-drive-end bearing"), new FmeaStep("Bearing temperature", null, StepType.Number, "°C")]),
            new("Check vibration", FmeaStrategy.ConditionCheck, 1, FrequencyUnit.Month, [new FmeaStep("Vibration velocity", null, StepType.Number, "mm/s")]),
        ]),
        new("Seal leak", "Water leaks onto the floor and the bearings can be damaged.", "A worn seal face; dry running.", "Visual rounds.", 6, 6, 4, ["LEAK"],
            [new("Inspect the mechanical seal for leaks", FmeaStrategy.Inspect, 1, FrequencyUnit.Month, [])]),
        new("Impeller wear", "Less flow and pressure; more energy used.", "Wear from solids; cavitation.", "Flow and pressure readings.", 5, 4, 6, ["WEAR", "BLOCK"],
            [new("Check the pump's flow and pressure against its curve", FmeaStrategy.Test, 6, FrequencyUnit.Month, [])]),
        new("Motor overheating", "The motor trips or burns out.", "Overload; blocked cooling; poor connections.", "Overload relay.", 9, 3, 4, ["ELEC"],
            [new("Check motor current and winding temperature", FmeaStrategy.ConditionCheck, 1, FrequencyUnit.Month, [])]),
        new("Coupling misalignment", "Vibration and early bearing and seal wear.", "Loose bolts; a shifted base.", "Alignment check after repairs.", 4, 5, 4, ["MISU"],
            [new("Check coupling alignment", FmeaStrategy.Inspect, 1, FrequencyUnit.Year, [])]),
    ];

    private static FmeaStep Check(string description) => new(description, null, StepType.Check, null);

    /// <summary>Makes the sample failure modes; returns how many were made (0 when the category already has some, or there is no category).</summary>
    public static async Task<int> SeedAsync(CmmsDbContext db, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear(); // may run again after a dropped connection: everything is made afresh
        if (await ChooseCategoryAsync(db, ct) is not { } category) return 0;
        if (await db.FailureModes.AnyAsync(m => m.AssetCategoryId == category.Id, ct)) return 0;

        var codes = await db.FailureCodes.Where(c => c.IsActive && !c.IsCatchAll).Select(c => new { c.Code, c.Id }).ToListAsync(ct);
        var codeIds = codes.GroupBy(c => c.Code).ToDictionary(g => g.Key, g => g.First().Id);

        // The Bearing seizure service task is linked to the pump template when there is one, else to a new template made from it.
        var templateId = await db.PmTasks.Where(t => t.Code == PumpTemplateCode).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        var sequence = (await db.FailureModes.IgnoreQueryFilters().Where(m => m.TenantId == db.CurrentTenantId && m.AssetCategoryId == category.Id).MaxAsync(m => (int?)m.Sequence, ct) ?? 0);
        foreach (var spec in Modes)
        {
            var mode = new FailureMode
            {
                AssetCategoryId = category.Id, Name = spec.Name, Effect = spec.Effect, Causes = spec.Causes, Controls = spec.Controls, Severity = spec.S, Occurrence = spec.O,
                Detection = spec.D, Source = FailureModeSource.Manual, Sequence = ++sequence,
            };
            foreach (var code in spec.Codes)
                if (codeIds.TryGetValue(code, out var id)) mode.Codes.Add(new FailureModeCode { FailureCodeId = id });
            var n = 0;
            foreach (var t in spec.Tasks)
            {
                var task = new FailureModeTask
                {
                    Description = t.Description, Strategy = t.Strategy, Frequency = t.Frequency, Unit = t.Unit, Sequence = ++n, StepsJson = FmeaSteps.Write(t.Steps),
                };
                if (t.Description == Grease && t.Strategy == FmeaStrategy.Service)
                    task.PmTaskId = templateId ??= await TemplateAsync(db, category.Code, spec.Name, t, ct);
                mode.Tasks.Add(task);
            }
            db.FailureModes.Add(mode);
        }
        await db.SaveChangesAsync(ct);
        return Modes.Length;
    }

    /// <summary>
    /// The category the sample is for: the one the assets of the pump template's PMs are in; else MECH; else the one with the most assets named
    /// "Pump"; else the first active category by code.
    /// </summary>
    private static async Task<AssetCategory?> ChooseCategoryAsync(CmmsDbContext db, CancellationToken ct)
    {
        var ofPumpPms = await db.PmSchedules.Where(s => s.PmTask!.Code == PumpTemplateCode && s.Asset != null && s.Asset.CategoryId != null)
            .Select(s => s.Asset!.CategoryId!.Value).ToListAsync(ct);
        if (ofPumpPms.Count > 0 && await MostCommonAsync(db, ofPumpPms, ct) is { } byPms) return byPms;
        if (await db.AssetCategories.FirstOrDefaultAsync(c => c.Code == "MECH", ct) is { } mech) return mech;
        var pumps = await db.Assets.Where(a => a.Name.Contains("Pump") && a.CategoryId != null).Select(a => a.CategoryId!.Value).ToListAsync(ct);
        if (pumps.Count > 0 && await MostCommonAsync(db, pumps, ct) is { } byName) return byName;
        return await db.AssetCategories.Where(c => c.IsActive).OrderBy(c => c.Code).FirstOrDefaultAsync(ct);
    }

    /// <summary>The category that appears most often in <paramref name="categoryIds"/> (the first by code on a tie).</summary>
    private static async Task<AssetCategory?> MostCommonAsync(CmmsDbContext db, List<Guid> categoryIds, CancellationToken ct)
    {
        var distinct = categoryIds.Distinct().ToList();
        var categories = await db.AssetCategories.Where(c => distinct.Contains(c.Id)).ToListAsync(ct);
        return categories.OrderByDescending(c => categoryIds.Count(id => id == c.Id)).ThenBy(c => c.Code, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>A new work template "{category code}-11" from the task, with its steps (or the one already using that code); made through the entity as the template screen does.</summary>
    private static async Task<Guid> TemplateAsync(CmmsDbContext db, string categoryCode, string modeName, TaskSpec task, CancellationToken ct)
    {
        var code = $"{categoryCode}-11";
        if (await db.PmTasks.Where(t => t.Code == code).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct) is { } taken) return taken;
        var template = new PmTask { Code = code, Name = task.Description, Description = $"Service: {task.Description} (failure mode: {modeName})" };
        var n = 0;
        foreach (var s in task.Steps) template.Steps.Add(new PmTaskStep { Sequence = ++n, Description = s.Description, Type = s.Type, Unit = s.Unit });
        db.PmTasks.Add(template);
        return template.Id;
    }
}
