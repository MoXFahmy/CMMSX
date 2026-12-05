using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Fmea;

/// <summary>
/// The "Failure modes (FMEA)" report (0.39.0): each active failure mode with its ratings, RPN and band, its cause codes, the breakdowns of the
/// last 12 months, its tasks, the work templates they were adopted onto, and the PMs on those templates. Failure modes belong to the whole
/// organization, so the breakdown and PM counts are organization-wide numbers (C14): they lift the site filter, and nothing but a number
/// reaches the person from a site they can't see.
/// </summary>
internal static class FmeaReport
{
    /// <summary>The report lists at most this many modes (the first by RPN, then category and name). Settable for tests only.</summary>
    internal static int Most = 5000;

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);

    internal static async Task<ReportResult> RunAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct)
    {
        var ar = Bilingual.Arabic; // names in the reader's language
        var active = from m in db.FailureModes.AsNoTracking()
                     join c in db.AssetCategories.AsNoTracking() on m.AssetCategoryId equals c.Id
                     where m.IsActive && (a.CategoryId == null || m.AssetCategoryId == a.CategoryId)
                     select new { Mode = m, Category = c };
        var most = Most;
        var list = await active.OrderByDescending(x => x.Mode.Rpn).ThenBy(x => ar && x.Category.NameAr != null ? x.Category.NameAr : x.Category.Name)
            .ThenBy(x => ar && x.Mode.NameAr != null ? x.Mode.NameAr : x.Mode.Name).ThenBy(x => x.Mode.Id).Take(most + 1)
            .Select(x => new
            {
                x.Mode.Id, Category = ar && x.Category.NameAr != null ? x.Category.NameAr : x.Category.Name, Name = ar && x.Mode.NameAr != null ? x.Mode.NameAr : x.Mode.Name,
                x.Mode.Severity, x.Mode.Occurrence, x.Mode.Detection, x.Mode.Rpn,
            }).ToListAsync(ct);
        var cut = list.Count > most;
        if (cut) list = list.Take(most).ToList();
        // The summary counts every mode the choice matches, not only the rows shown.
        var sums = await active.GroupBy(x => 1).Select(g => new { Modes = g.Count(), High = g.Count(x => x.Mode.Rpn >= 200), Severe = g.Count(x => x.Mode.Severity >= 9) }).FirstOrDefaultAsync(ct);

        var ids = list.Select(x => x.Id).ToList();
        var (from, to, today) = await FmeaHistory.WindowAsync(db, ct);
        var breakdowns = await FmeaHistory.BreakdownsByModeAsync(db, ids, from, to, ct);
        var codes = await CodesAsync(db, ids, ct);
        var (tasks, templates, pms) = await TasksAsync(db, ids, ct);

        var rows = list.Select(x => Row(("category", x.Category), ("mode", x.Name), ("severity", (int)x.Severity), ("occurrence", (int)x.Occurrence), ("detection", (int)x.Detection),
            ("rpn", x.Rpn), ("band", Translator.T(FmeaMath.Band(x.Rpn).ToString())), ("codes", codes.GetValueOrDefault(x.Id, "")), ("breakdowns", breakdowns.GetValueOrDefault(x.Id)),
            ("tasks", tasks.GetValueOrDefault(x.Id)), ("templates", templates.GetValueOrDefault(x.Id)), ("pms", pms.GetValueOrDefault(x.Id)))).ToList();
        return new("fmea", "Failure modes (FMEA)", AsOf(today, cut ? "the first 5,000" : null),
            [new("category", "Category"), new("mode", "Failure mode"), new("severity", "Severity", "number"), new("occurrence", "Occurrence", "number"), new("detection", "Detection", "number"),
             new("rpn", "RPN", "number"), new("band", "RPN band"), new("codes", "Cause codes"), new("breakdowns", "Breakdowns (12 months)", "number"), new("tasks", "Tasks", "number"),
             new("templates", "Work templates", "number"), new("pms", "PMs", "number")],
            rows, null,
            [new("Failure modes", sums?.Modes ?? 0), new("High risk", sums?.High ?? 0), new("Severity 9 or more", sums?.Severe ?? 0)]);
    }

    private static void Add(Dictionary<Guid, HashSet<Guid>> map, Guid template, Guid pm)
    {
        if (!map.TryGetValue(template, out var set)) map[template] = set = [];
        set.Add(pm);
    }

    /// <summary>Each mode's linked cause codes as "LUBE, WEAR" (by code). A code made inactive or deleted stays listed, as on the mode itself.</summary>
    private static async Task<Dictionary<Guid, string>> CodesAsync(CmmsDbContext db, List<Guid> modeIds, CancellationToken ct)
    {
        var links = await db.FailureModeCodes.AsNoTracking().Where(l => modeIds.Contains(l.FailureModeId)).Select(l => new { l.FailureModeId, l.FailureCodeId }).ToListAsync(ct);
        var codeIds = links.Select(l => l.FailureCodeId).Distinct().ToList();
        var names = await db.FailureCodes.IgnoreQueryFilters().AsNoTracking().Where(c => c.TenantId == db.CurrentTenantId && codeIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Code, ct);
        return links.GroupBy(l => l.FailureModeId)
            .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(l => names.GetValueOrDefault(l.FailureCodeId)).OfType<string>().Order(StringComparer.CurrentCultureIgnoreCase)));
    }

    /// <summary>
    /// Per mode: its tasks, the distinct work templates they were adopted onto (a deleted template counts as none), and the active PMs on those
    /// templates (as the PM's own template or an extra one) at every site: numbers only.
    /// </summary>
    private static async Task<(Dictionary<Guid, int> Tasks, Dictionary<Guid, int> Templates, Dictionary<Guid, int> Pms)> TasksAsync(CmmsDbContext db, List<Guid> modeIds, CancellationToken ct)
    {
        var linked = await db.FailureModeTasks.AsNoTracking().Where(t => modeIds.Contains(t.FailureModeId)).Select(t => new { t.FailureModeId, t.PmTaskId }).ToListAsync(ct);
        var wanted = linked.Where(t => t.PmTaskId != null).Select(t => t.PmTaskId!.Value).Distinct().ToList();
        // The templates' own filter hides a soft-deleted one.
        var existing = wanted.Count == 0 ? [] : (await db.PmTasks.AsNoTracking().Where(p => wanted.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
        var templatesOf = linked.Where(t => t.PmTaskId is { } p && existing.Contains(p)).GroupBy(t => t.FailureModeId).ToDictionary(g => g.Key, g => g.Select(t => t.PmTaskId!.Value).ToHashSet());

        // PM ids per template. Separate single-set statements: the lift of the site filter must not reach another set.
        var pmsOf = new Dictionary<Guid, HashSet<Guid>>();
        if (existing.Count > 0)
        {
            var own = await db.PmSchedules.AllSites().AsNoTracking().Where(p => p.IsActive && existing.Contains(p.PmTaskId)).Select(p => new { p.Id, p.PmTaskId }).ToListAsync(ct);
            var extras = await db.PmScheduleTasks.AllSites().AsNoTracking().Where(e => existing.Contains(e.PmTaskId)).Select(e => new { e.PmScheduleId, e.PmTaskId }).ToListAsync(ct);
            var extraIds = extras.Select(e => e.PmScheduleId).Distinct().ToList();
            var activeExtras = extraIds.Count == 0 ? [] : (await db.PmSchedules.AllSites().AsNoTracking().Where(p => p.IsActive && extraIds.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            foreach (var p in own) Add(pmsOf, p.PmTaskId, p.Id);
            foreach (var e in extras.Where(e => activeExtras.Contains(e.PmScheduleId))) Add(pmsOf, e.PmTaskId, e.PmScheduleId);
        }
        return (linked.GroupBy(t => t.FailureModeId).ToDictionary(g => g.Key, g => g.Count()),
            templatesOf.ToDictionary(x => x.Key, x => x.Value.Count),
            templatesOf.ToDictionary(x => x.Key, x => x.Value.SelectMany(t => pmsOf.GetValueOrDefault(t) ?? []).Distinct().Count()));
    }
}
