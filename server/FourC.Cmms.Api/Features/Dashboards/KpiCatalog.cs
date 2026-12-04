using System.Globalization;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>A KPI with a monthly trend (0.36.0). <see cref="Unit"/> is count, percent, hours or money; <see cref="Permission"/> is its report's.</summary>
public sealed record KpiDef(string Key, string Name, string Unit, string Permission);

/// <summary>One KPI's figure per month, in the order of <see cref="KpiTrend.Months"/>; null where its report shows no figure.</summary>
public sealed record KpiSeries(string Key, string Name, string Unit, List<decimal?> Values);

/// <summary>Months as "yyyy-MM", oldest first, ending with the current one.</summary>
public sealed record KpiTrend(List<string> Months, List<KpiSeries> Series);

/// <summary>
/// The KPIs a trend can show. Each is a summary figure of one report, and its value for a month is exactly what that report shows when run
/// for that month (from its first day to its last) on the same sites; a person may see a KPI when they may see its report.
/// </summary>
public static class KpiCatalog
{
    public const int MostKeys = 10;
    public const int FewestMonths = 3;
    public const int MostMonths = 24;
    public const string ChooseKpis = "Choose from 1 to 10 KPIs.";
    public const string ChooseMonths = "Choose from 3 to 24 months.";
    public const string UnknownKpi = "Choose KPIs from the list.";

    /// <summary>The report each KPI is a figure of (and which summary figure it is).</summary>
    public static readonly IReadOnlyDictionary<string, string> Report = new Dictionary<string, string>
    {
        ["wo-raised"] = "wo-throughput",          // "Raised"
        ["wo-completed"] = "wo-throughput",       // "Completed"
        ["wo-on-time"] = "wo-throughput",         // "On time"
        ["backlog-end"] = "wo-backlog",           // "Open work orders", at each month's end
        ["pm-compliance"] = "pm-compliance",      // "PM compliance"
        ["breakdowns"] = "reliability",           // "Breakdowns"
        ["mttr"] = "reliability",                 // "Overall MTTR (h)"
        ["downtime"] = "downtime",                // "Total hours"
        ["maintenance-cost"] = "maintenance-costs", // "Total cost"
        ["labour-hours"] = "labor-hours",         // "Total hours"
    };

    private static KpiDef Def(string key, string name, string unit) => new(key, name, unit, Catalog.Single(r => r.Key == Report[key]).Permission);

    public static readonly IReadOnlyList<KpiDef> All =
    [
        Def("wo-raised", "Work orders raised", "count"),
        Def("wo-completed", "Work orders completed", "count"),
        Def("wo-on-time", "Completed on time", "percent"),
        Def("backlog-end", "Open work at month end", "count"),
        Def("pm-compliance", "PM compliance", "percent"),
        Def("breakdowns", "Breakdowns", "count"),
        Def("mttr", "Mean time to repair", "hours"),
        Def("downtime", "Downtime", "hours"),
        Def("maintenance-cost", "Maintenance cost", "money"),
        Def("labour-hours", "Labour hours", "hours"),
    ];

    public static KpiDef? Find(string key) => All.FirstOrDefault(k => k.Key == key);
}

/// <summary>
/// Monthly KPI trends (0.36.0). One query per report over the whole range, grouped into calendar months afterwards with the report's own rules:
/// the same work counted, the same date deciding the month, the same boundaries and rounding. KPIs from one report are worked out together.
/// Figures are kept for five minutes per organization, site scope, KPI, number of months, chosen site and day; the request's context decides the
/// scope, so two people who see different sites never share a figure.
/// </summary>
public sealed class KpiService(CmmsDbContext db, IMemoryCache cache, ITenantContext ctx)
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

    /// <summary>The <paramref name="months"/> calendar months ending with <paramref name="today"/>'s, oldest first, each from its first day to its last.</summary>
    public static IReadOnlyList<(DateOnly From, DateOnly To)> Months(DateOnly today, int months)
    {
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-(months - 1));
        return Enumerable.Range(0, months).Select(i => first.AddMonths(i)).Select(m => (m, m.AddMonths(1).AddDays(-1))).ToList();
    }

    /// <summary>
    /// The cache key of one KPI's figures. Sites and branches are listed in order; no limit ("all") and an empty list (nothing) are told apart,
    /// so a scope is never mistaken for another.
    /// </summary>
    public static string CacheKey(Guid? tenant, IReadOnlyList<Guid>? sites, IReadOnlyList<string>? branches, string key, int months, Guid? siteId, DateOnly today) =>
        string.Join(":", "kpi", tenant, sites is null ? "all" : "[" + string.Join(",", sites.Order()) + "]",
            branches is null ? "all" : "[" + string.Join("|", branches.Order(StringComparer.Ordinal)) + "]", key, months.ToString(CultureInfo.InvariantCulture), siteId,
            today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>The trend of <paramref name="keys"/> (each once, in the order given) over <paramref name="months"/> months, names in the person's language.</summary>
    public async Task<KpiTrend> TrendAsync(IReadOnlyList<string> keys, int months, Guid? siteId, DateOnly today, CancellationToken ct)
    {
        // Dashboards and the BI feed call this directly, so it guards its own inputs (the endpoint's 400s come first and are unchanged).
        var wanted = keys.Distinct().ToList();
        if (wanted.Count is < 1 or > KpiCatalog.MostKeys) throw new ArgumentOutOfRangeException(nameof(keys), wanted.Count, KpiCatalog.ChooseKpis);
        if (months is < KpiCatalog.FewestMonths or > KpiCatalog.MostMonths) throw new ArgumentOutOfRangeException(nameof(months), months, KpiCatalog.ChooseMonths);
        if (wanted.Any(k => KpiCatalog.Find(k) is null)) throw new DomainException(KpiCatalog.UnknownKpi);
        var periods = Months(today, months);
        string Key(string k) => CacheKey(ctx.TenantId, ctx.SiteIds, ctx.BranchPaths, k, months, siteId, today);
        var values = new Dictionary<string, decimal?[]>();
        foreach (var key in wanted)
        {
            if (values.ContainsKey(key)) continue;
            if (cache.TryGetValue(Key(key), out decimal?[]? hit) && hit is not null) { values[key] = hit; continue; }
            foreach (var (k, v) in await FamilyAsync(key, periods, siteId, ct))
            {
                cache.Set(Key(k), v, CacheFor);
                if (wanted.Contains(k)) values[k] = v;
            }
        }
        return new(periods.Select(p => p.From.ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToList(),
            wanted.Select(k => KpiCatalog.Find(k)!).Select(d => new KpiSeries(d.Key, Translator.T(d.Name), d.Unit, [.. values[d.Key]])).ToList());
    }

    private Task<Dictionary<string, decimal?[]>> FamilyAsync(string key, IReadOnlyList<(DateOnly From, DateOnly To)> ps, Guid? siteId, CancellationToken ct)
    {
        // The whole range as report choices: only its dates and site matter here.
        var a = new ReportArgs(ps[0].From, ps[^1].To, siteId, null, 0);
        return key switch
        {
            "wo-raised" => RaisedAsync(a, ps, ct),
            "wo-completed" or "wo-on-time" => DoneAsync(a, ps, ct),
            "backlog-end" => BacklogAsync(a, ps, ct),
            "pm-compliance" => PmAsync(a, ps, ct),
            "breakdowns" or "mttr" => ReliabilityAsync(a, ps, ct),
            "downtime" => DowntimeAsync(a, ps, ct),
            "maintenance-cost" => CostAsync(a, ps, ct),
            "labour-hours" => LabourAsync(a, ps, ct),
            _ => throw new DomainException(KpiCatalog.UnknownKpi),
        };
    }

    private static decimal?[] Each(IReadOnlyList<(DateOnly From, DateOnly To)> ps, Func<(DateOnly From, DateOnly To), decimal?> f) => ps.Select(f).ToArray();

    /// <summary>Throughput's "Raised": work created in the month's UTC window [Start(first), End(last)) and not cancelled.</summary>
    private async Task<Dictionary<string, decimal?[]>> RaisedAsync(ReportArgs a, IReadOnlyList<(DateOnly From, DateOnly To)> ps, CancellationToken ct)
    {
        var (s, e) = (Start(a.From), End(a.To));
        var created = await Wo(db, a).Where(w => w.CreatedAt >= s && w.CreatedAt < e && w.Status != WorkOrderStatus.Cancelled).Select(w => w.CreatedAt).ToListAsync(ct);
        return new() { ["wo-raised"] = Each(ps, p => created.Count(x => x >= Start(p.From) && x < End(p.To))) };
    }

    /// <summary>Throughput's "Completed" (completed in the month's UTC window) and "On time" (of those with a due day, completed by it).</summary>
    private async Task<Dictionary<string, decimal?[]>> DoneAsync(ReportArgs a, IReadOnlyList<(DateOnly From, DateOnly To)> ps, CancellationToken ct)
    {
        var (s, e) = (Start(a.From), End(a.To));
        var done = await Wo(db, a).Where(w => w.CompletedAt >= s && w.CompletedAt < e).Select(w => new { CompletedAt = w.CompletedAt!.Value, w.DueDate }).ToListAsync(ct);
        var byMonth = ps.Select(p => done.Where(x => x.CompletedAt >= Start(p.From) && x.CompletedAt < End(p.To)).ToList()).ToList();
        return new()
        {
            ["wo-completed"] = byMonth.Select(d => (decimal?)d.Count).ToArray(),
            ["wo-on-time"] = byMonth.Select(d =>
            {
                var withDue = d.Where(x => x.DueDate is not null).ToList();
                return Pct(withDue.Count(x => CompletedOnTime(x.CompletedAt, x.DueDate!.Value)), withDue.Count);
            }).ToArray(),
        };
    }

    /// <summary>
    /// The backlog report's "Open work orders" (open, in progress or on hold) as it stood at each month's end, End(last day): work created before
    /// then that had not left the open set by then. It leaves when completed (its completion time; closing keeps it) or cancelled (its last
    /// change to Cancelled, the time the cancelled-work report uses). Work completed or cancelled with no recorded time (imported history) is
    /// never counted. Work reopened later counts as open from its creation (reopening clears the completion time).
    /// </summary>
    private async Task<Dictionary<string, decimal?[]>> BacklogAsync(ReportArgs a, IReadOnlyList<(DateOnly From, DateOnly To)> ps, CancellationToken ct)
    {
        var (first, last) = (End(ps[0].To), End(a.To));
        var rows = await Wo(db, a)
            .Where(w => w.CreatedAt < last
                && (w.Status == WorkOrderStatus.Open || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold
                    || (w.Status != WorkOrderStatus.Cancelled && w.CompletedAt >= first)
                    || (w.Status == WorkOrderStatus.Cancelled && db.WorkOrderStatusChanges.Any(c => c.WorkOrderId == w.Id && c.ToStatus == WorkOrderStatus.Cancelled && c.ChangedAt >= first))))
            .Select(w => new
            {
                w.CreatedAt, w.Status, w.CompletedAt,
                CancelledAt = db.WorkOrderStatusChanges.Where(c => c.WorkOrderId == w.Id && c.ToStatus == WorkOrderStatus.Cancelled).Max(c => (DateTimeOffset?)c.ChangedAt),
            }).ToListAsync(ct);
        return new() { ["backlog-end"] = Each(ps, p => rows.Count(x => x.CreatedAt < End(p.To) && OpenAt(x.Status, x.CompletedAt, x.CancelledAt, End(p.To)))) };
    }

    /// <summary>Was work with this status and these times still open at <paramref name="at"/>?</summary>
    internal static bool OpenAt(WorkOrderStatus status, DateTimeOffset? completedAt, DateTimeOffset? cancelledAt, DateTimeOffset at) => status switch
    {
        WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold => true,
        WorkOrderStatus.Cancelled => cancelledAt >= at,
        _ => completedAt >= at,
    };

    /// <summary>PM compliance's figure: on time over on time, late and missed, for PM work due in the month (its PM due day, else its due day).</summary>
    private async Task<Dictionary<string, decimal?[]>> PmAsync(ReportArgs a, IReadOnlyList<(DateOnly From, DateOnly To)> ps, CancellationToken ct)
    {
        var items = await Wo(db, a).Where(w => w.PmScheduleId != null && (w.PmDueDate ?? w.DueDate) >= a.From && (w.PmDueDate ?? w.DueDate) <= a.To)
            .Select(w => new { Due = (w.PmDueDate ?? w.DueDate)!.Value, w.CompletedAt, w.Status }).ToListAsync(ct);
        // The report's today decides missed against not yet due.
        var today = ReportEndpoints.Today;
        return new()
        {
            ["pm-compliance"] = Each(ps, p =>
            {
                var o = items.Where(x => x.Due >= p.From && x.Due <= p.To).Select(x => PmOutcome(x.Due, x.CompletedAt, x.Status, today)).ToList();
                int C(string s) => o.Count(x => x == s);
                return Pct(C("onTime"), C("onTime") + C("late") + C("missed"));
            }),
        };
    }

    /// <summary>
    /// Reliability's "Breakdowns" and "Overall MTTR (h)" (downtime over breakdowns, one decimal), by the organization's local months. Each asset's
    /// stops and old-way breakdowns are loaded once for the whole range and measured month by month, as the report measures its one period.
    /// </summary>
    private async Task<Dictionary<string, decimal?[]>> ReliabilityAsync(ReportArgs a, IReadOnlyList<(DateOnly From, DateOnly To)> ps, CancellationToken ct)
    {
        var (tz, s, e) = await LocalPeriodAsync(db, a, ct);
        var clocks = await ClocksAsync(db, a, s, e, ct);
        var history = await Downtime.LoadAsync(db, clocks.Select(x => x.Id).ToList(), a.From, a.To, tz, ct);
        var now = DateTimeOffset.UtcNow;
        var months = ps.Select(p =>
        {
            var (ms, me) = (FourC.Cmms.Core.Assets.DowntimeMath.Midnight(p.From, tz), FourC.Cmms.Core.Assets.DowntimeMath.Midnight(p.To.AddDays(1), tz));
            var measured = clocks.Select(x =>
            {
                var h = history[x.Id];
                // The month's own old-way breakdowns: the report, run for the month, loads only those.
                var month = h with { OldBreakdowns = h.OldBreakdowns.Where(b => b.Day >= p.From && b.Day <= p.To).ToList() };
                return MeasureAsset(x, month, p.From, p.To, ms, me, tz, now);
            }).ToList();
            return (Breakdowns: measured.Sum(x => x.Breakdowns), Down: measured.Sum(x => x.Down));
        }).ToList();
        return new()
        {
            ["breakdowns"] = months.Select(m => (decimal?)m.Breakdowns).ToArray(),
            ["mttr"] = months.Select(m => m.Breakdowns == 0 ? null : (decimal?)Math.Round(m.Down / m.Breakdowns, 1)).ToArray(),
        };
    }

    /// <summary>The downtime log's "Total hours": each stop touching the local month (its first <see cref="DowntimeLogMost"/> by start), counted in the asset's running time.</summary>
    private async Task<Dictionary<string, decimal?[]>> DowntimeAsync(ReportArgs a, IReadOnlyList<(DateOnly From, DateOnly To)> ps, CancellationToken ct)
    {
        var (tz, s, e) = await LocalPeriodAsync(db, a, ct);
        var stops = await StopsIn(db, a, s, e).Select(d => new { d.StartedAt, d.EndedAt, d.Asset!.RunsHoursPerDay, d.Asset.RunsOn }).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        return new()
        {
            ["downtime"] = Each(ps, p =>
            {
                var (ms, me) = (FourC.Cmms.Core.Assets.DowntimeMath.Midnight(p.From, tz), FourC.Cmms.Core.Assets.DowntimeMath.Midnight(p.To.AddDays(1), tz));
                return stops.Where(d => d.StartedAt < me && (d.EndedAt == null || d.EndedAt > ms)).OrderBy(d => d.StartedAt).Take(DowntimeLogMost)
                    .Sum(d => FourC.Cmms.Core.Assets.DowntimeMath.Measure([new(d.StartedAt, d.EndedAt)], [], p.From, p.To, now, d.RunsHoursPerDay, d.RunsOn, tz).DownHours);
            }),
        };
    }

    /// <summary>Maintenance costs' "Total cost": the report's cost lines (labour, contractor, parts and other costs, each by its own date) of the month, to two decimals.</summary>
    private async Task<Dictionary<string, decimal?[]>> CostAsync(ReportArgs a, IReadOnlyList<(DateOnly From, DateOnly To)> ps, CancellationToken ct)
    {
        var lines = await CostLinesAsync(db, Wo(db, a), a.From, a.To, ct);
        return new() { ["maintenance-cost"] = Each(ps, p => R2(lines.Where(l => l.Y == p.From.Year && l.M == p.From.Month).Sum(l => l.Total))) };
    }

    /// <summary>Labour hours' "Total hours": normal plus overtime hours booked on work dates in the month (the report's join, employee included).</summary>
    private async Task<Dictionary<string, decimal?[]>> LabourAsync(ReportArgs a, IReadOnlyList<(DateOnly From, DateOnly To)> ps, CancellationToken ct)
    {
        var q = from l in db.WorkOrderLabor.AsNoTracking()
                join w in Wo(db, a) on l.WorkOrderId equals w.Id
                where l.WorkDate >= a.From && l.WorkDate <= a.To
                select new { l.WorkDate, l.Hours, l.OvertimeHours, l.Employee!.IsContractor };
        var xs = await q.ToListAsync(ct);
        return new() { ["labour-hours"] = Each(ps, p => xs.Where(x => x.WorkDate >= p.From && x.WorkDate <= p.To).Sum(x => x.Hours + x.OvertimeHours)) };
    }
}
