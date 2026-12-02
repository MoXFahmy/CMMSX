using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.CodeQuality;

/// <summary>
/// The past 12 months check (0.31.0, spec §4): the code check over checked work finished in the last <see cref="Months"/> months that has no
/// check row, or whose row is still flagged by an earlier past check. A count run only adds up what would be flagged; an apply run writes the
/// rows (<see cref="CodeCheckSource.PastCheck"/>) through the completion check's own row table, <see cref="CodeCheckService.ApplyOutcome"/>.
/// Each job's history is the finished work of its site as it stands now, without the job: the history the completion check reads, so both
/// reach the same verdict.
/// </summary>
public static class PastCodeCheck
{
    public const int Months = 12, Batch = 500;

    /// <summary>The jobs with at least one reason, and the jobs per reason. Run by <see cref="CodeCheckRunWorker"/> in the organization's context.</summary>
    public static async Task<(int Total, Dictionary<CodeCheckReason, int> Counts)> RunAsync(CmmsDbContext db, CodeCheckRunMode mode, DateTimeOffset now, CancellationToken ct)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown code check run mode.");
        var apply = mode == CodeCheckRunMode.Apply;
        var from = now.AddMonths(-Months);

        // Spec §1 and §4: every site's work and history, whoever asked for the run, so a job gets the verdict the completion check gives it.
        var done = CodeHistory.Done(db.WorkOrders.AllSites().AsNoTracking(), now);
        var window = done.Where(w => w.CompletedAt >= from && w.CompletedAt <= now);
        // Rows a supervisor reviewed, completion flags and cleared rows are never touched; only rows still flagged by a past check are refreshed.
        var kept = (await db.WorkOrderCodeChecks.AllSites().AsNoTracking()
            .Where(x => !(x.Status == CodeCheckStatus.Flagged && x.Source == CodeCheckSource.PastCheck)).Select(x => x.WorkOrderId).ToListAsync(ct)).ToHashSet();
        var lists = await CodeCheckService.CodeListsAsync(db, ct);
        var sites = await window.Select(w => w.SiteId).Distinct().ToListAsync(ct);

        var total = 0;
        var counts = new Dictionary<CodeCheckReason, int>();
        foreach (var siteId in sites)
        {
            var history = new SiteHistory(await done.Where(w => w.SiteId == siteId).Select(CodeHistory.AsJob).ToListAsync(ct));
            var candidates = await window.Where(w => w.SiteId == siteId).Select(w => new { w.Id, w.Type, w.AssetWasDown }).ToListAsync(ct);
            var selected = candidates.Where(c => CodeCheckRules.IsChecked(c.Type, c.AssetWasDown) && !kept.Contains(c.Id)).Select(c => c.Id).Order().ToList();
            foreach (var ids in selected.Chunk(Batch))
            {
                var orders = await window.Where(w => w.SiteId == siteId && ids.Contains(w.Id)).OrderBy(w => w.Id).ToListAsync(ct);
                var rows = apply ? await db.WorkOrderCodeChecks.AllSites().Where(x => ids.Contains(x.WorkOrderId)).ToDictionaryAsync(x => x.WorkOrderId, ct) : null;
                foreach (var w in orders)
                {
                    if (history.Find(w.Id) is not { } job) continue; // finished after the site's history was read: the next run has it
                    var row = rows?.GetValueOrDefault(w.Id);
                    if (row is not (null or { Status: CodeCheckStatus.Flagged, Source: CodeCheckSource.PastCheck })) continue; // reviewed or recompleted meanwhile
                    var outcome = CodeCheckRules.Evaluate(CodeCheckService.InputOf(w, history.For(job), lists));
                    if (outcome.Reasons.Count > 0) total++;
                    foreach (var reason in outcome.Reasons) counts[reason] = counts.GetValueOrDefault(reason) + 1;
                    if (apply && CodeCheckService.ApplyOutcome(row, w, outcome, CodeCheckSource.PastCheck, now) is { } added) db.WorkOrderCodeChecks.Add(added);
                }
                if (!apply) continue;
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
        return (total, counts);
    }
}

/// <summary>
/// One site's finished work (0.31.0), read once by the past check. A job's tiers come from the newest jobs on its asset, its model and its
/// category, indexed once, and its organization rows from the site's top rows with the job taken out, so no job walks the whole site. The
/// result is exactly <c>CodeHistory.Build(siteJobs, CodeHistory.OrganizationRows(siteJobs, job.Id), key, job.Id)</c> (PastCodeCheckHistoryTests).
/// </summary>
public sealed class SiteHistory
{
    /// <summary>
    /// One more than the cap of a tier: with the job itself left out, the newest <see cref="CodeHistory.TierCap"/> of the rest are still among
    /// them. A tier's jobs are all in the buckets the job reads (a job on the asset is on its model and in its category), so Build sees them all.
    /// </summary>
    private const int Keep = CodeHistory.TierCap + 1;

    private readonly Dictionary<Guid, HistoryJob> _jobs;
    private readonly Dictionary<Guid, List<HistoryJob>> _byAsset, _byCategory;
    private readonly Dictionary<string, List<HistoryJob>> _byModel;
    /// <summary>Every code combination of the site, in <see cref="CodeHistory.Order"/>, and the first <see cref="CodeHistory.OrganizationCap"/> of them.</summary>
    private readonly List<HistoryRow> _rows, _top;
    private readonly Dictionary<(Guid?, Guid?, Guid?), Use> _uses = [];
    private readonly Dictionary<((Guid?, Guid?, Guid?) Codes, bool OnlyNewest), List<HistoryRow>> _without = [];

    /// <summary>A combination's place in <see cref="_rows"/>, how many jobs share its newest use, and the newest use before that.</summary>
    private sealed record Use(int Rank, int AtNewest, DateTimeOffset? Before);

    public SiteHistory(IEnumerable<HistoryJob> jobs)
    {
        var all = jobs.ToList();
        _jobs = all.ToDictionary(j => j.Id);
        _byAsset = Index(all.Where(j => j.AssetId is not null), j => j.AssetId!.Value);
        _byCategory = Index(all.Where(j => j.CategoryId is not null), j => j.CategoryId!.Value);
        _byModel = Index(all.Where(j => ModelKey(j) is not null), j => ModelKey(j)!);

        _rows = CodeHistory.Group(all);
        _top = _rows.Take(CodeHistory.OrganizationCap).ToList();
        var rank = _rows.Select((r, i) => (Codes: (r.SymptomId, r.CauseId, r.RemedyId), i)).ToDictionary(x => x.Codes, x => x.i);
        foreach (var g in all.Where(Coded).GroupBy(Codes))
        {
            var newest = _rows[rank[g.Key]].LastUsed;
            _uses[g.Key] = new Use(rank[g.Key], g.Count(j => j.CompletedAt == newest), g.Where(j => j.CompletedAt < newest).Select(j => (DateTimeOffset?)j.CompletedAt).Max());
        }
    }

    public HistoryJob? Find(Guid workOrderId) => _jobs.GetValueOrDefault(workOrderId);

    /// <summary>The job's tiers, as the completion check builds them for it: its own asset, model and category, without the job.</summary>
    public CodeHistoryTiers For(HistoryJob job)
    {
        var key = new HistoryKey(job.AssetId, job.CategoryId, job.Manufacturer, job.Model);
        var nearby = new Dictionary<Guid, HistoryJob>();
        void Add(List<HistoryJob>? bucket)
        {
            foreach (var j in bucket ?? []) nearby.TryAdd(j.Id, j);
        }
        if (key.AssetId is { } asset) Add(_byAsset.GetValueOrDefault(asset));
        if (key.ModelKey is { } model) Add(_byModel.GetValueOrDefault(model));
        if (key.CategoryId is { } category) Add(_byCategory.GetValueOrDefault(category));
        return CodeHistory.Build(nearby.Values, OrganizationWithout(job), key, job.Id);
    }

    /// <summary>
    /// <c>CodeHistory.OrganizationRows(siteJobs, job.Id)</c> without regrouping the site: taking the job out only lowers its own combination
    /// (one fewer use, and an older newest use when it was the only newest), so the new top rows are among the old top rows and the one after
    /// them. A job without codes is in no row, and a combination past the cap only falls further.
    /// </summary>
    public IReadOnlyList<HistoryRow> OrganizationWithout(HistoryJob job)
    {
        if (!_uses.TryGetValue(Codes(job), out var use) || use.Rank >= CodeHistory.OrganizationCap) return _top;
        var row = _rows[use.Rank];
        var onlyNewest = use.AtNewest == 1 && job.CompletedAt == row.LastUsed;
        if (_without.TryGetValue((Codes(job), onlyNewest), out var known)) return known;

        var rest = _rows.Take(CodeHistory.OrganizationCap + 1).Where((_, i) => i != use.Rank);
        if (row.Count > 1) rest = rest.Append(row with { Count = row.Count - 1, LastUsed = onlyNewest ? use.Before!.Value : row.LastUsed });
        var rows = CodeHistory.Order(rest).Take(CodeHistory.OrganizationCap).ToList();
        _without[(Codes(job), onlyNewest)] = rows;
        return rows;
    }

    private static Dictionary<TKey, List<HistoryJob>> Index<TKey>(IEnumerable<HistoryJob> jobs, Func<HistoryJob, TKey> key) where TKey : notnull =>
        jobs.GroupBy(key).ToDictionary(g => g.Key, g => CodeHistory.Newest(g).Take(Keep).ToList());

    private static string? ModelKey(HistoryJob j) => HistoryKey.KeyOf(j.CategoryId, j.Manufacturer, j.Model);

    private static bool Coded(HistoryJob j) => j.SymptomId is not null || j.CauseId is not null || j.RemedyId is not null;

    private static (Guid?, Guid?, Guid?) Codes(HistoryJob j) => (j.SymptomId, j.CauseId, j.RemedyId);
}
