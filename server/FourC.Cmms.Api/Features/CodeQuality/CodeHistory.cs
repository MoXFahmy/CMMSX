using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.CodeQuality;

/// <summary>One finished job, as far as the code history needs it.</summary>
public sealed record HistoryJob(Guid Id, Guid? AssetId, Guid? CategoryId, string? Manufacturer, string? Model,
    Guid? SymptomId, Guid? CauseId, Guid? RemedyId, DateTimeOffset CompletedAt);

/// <summary>Where a work order sits: its asset, and the asset's category, maker and model.</summary>
public sealed record HistoryKey(Guid? AssetId, Guid? CategoryId, string? Manufacturer, string? Model)
{
    /// <summary>"{categoryId}|{maker}|{model}", lower-cased and trimmed; null unless all three are set (blank counts as not set).</summary>
    public string? ModelKey { get; } = KeyOf(CategoryId, Manufacturer, Model);

    internal static string? KeyOf(Guid? categoryId, string? maker, string? model) =>
        categoryId is { } c && !string.IsNullOrWhiteSpace(maker) && !string.IsNullOrWhiteSpace(model)
            ? $"{c}|{maker.Trim()}|{model.Trim()}".ToLowerInvariant()
            : null;
}

public sealed record CodeName(Guid Id, string Code, string Name);

public sealed record LastJob(Guid Id, string Number, string Title, DateTimeOffset CompletedAt, CodeName? Symptom, CodeName? Cause, CodeName? Remedy);

public sealed record CodeHistoryDto(List<HistoryRow> Asset, List<HistoryRow> Model, List<HistoryRow> Category, List<HistoryRow> Organization, List<LastJob> LastJobs);

/// <summary>
/// The phone's code history (0.31.0), shared by its jobs: each tier's rows once per asset, model key (<see cref="HistoryKey.ModelKey"/>) and
/// category, the organization's rows once, and each asset's last jobs. A job's tiers are the entries under its own keys.
/// </summary>
public sealed record CodeHistoryBundle(Dictionary<Guid, List<HistoryRow>> Assets, Dictionary<string, List<HistoryRow>> Models,
    Dictionary<Guid, List<HistoryRow>> Categories, List<HistoryRow> Organization, Dictionary<Guid, List<LastJob>> LastJobs);

/// <summary>
/// 0.31.0: the failure codes used on past, finished work, in tiers (the asset, its model, its category, the organization),
/// which the suggestion rule (<see cref="CodeSuggest"/>) and the completion and past checks read.
/// </summary>
public static class CodeHistory
{
    public const int WindowYears = 3, TierCap = 200, OrganizationCap = 300, LastJobsCount = 3;

    /// <summary>Work that is finished (completed or closed) within the last <see cref="WindowYears"/> years.</summary>
    public static IQueryable<WorkOrder> Done(IQueryable<WorkOrder> q, DateTimeOffset now)
    {
        var from = now.AddYears(-WindowYears);
        return q.Where(w => (w.Status == WorkOrderStatus.Completed || w.Status == WorkOrderStatus.Closed) && w.CompletedAt != null && w.CompletedAt >= from);
    }

    /// <summary>
    /// Newest first; the job's id breaks a tie so the same jobs are kept wherever the cap is applied. The id is compared the way SQL Server
    /// orders a uniqueidentifier (SqlGuid), which differs from .NET's Guid order, so <see cref="NearbyAsync"/> and this agree.
    /// </summary>
    internal static IEnumerable<HistoryJob> Newest(IEnumerable<HistoryJob> jobs) =>
        jobs.OrderByDescending(j => j.CompletedAt).ThenByDescending(j => new System.Data.SqlTypes.SqlGuid(j.Id));

    /// <summary>A finished work order as a history job: its asset's category, maker and model as the asset has them now.</summary>
    internal static readonly System.Linq.Expressions.Expression<Func<WorkOrder, HistoryJob>> AsJob = w =>
        new HistoryJob(w.Id, w.AssetId, w.Asset!.CategoryId, w.Asset.Manufacturer, w.Asset.Model, w.SymptomId, w.FailureCodeId, w.RemedyId, w.CompletedAt!.Value);

    public static CodeHistoryTiers Build(IEnumerable<HistoryJob> nearby, IReadOnlyList<HistoryRow> organization, HistoryKey key, Guid? exclude)
    {
        var jobs = nearby.Where(j => j.Id != exclude).ToList();
        List<HistoryRow> Tier(bool applies, Func<HistoryJob, bool> test) =>
            applies ? Group(Newest(jobs.Where(test)).Take(TierCap)) : [];

        var modelKey = key.ModelKey;
        return new CodeHistoryTiers(
            Tier(key.AssetId is not null, j => j.AssetId == key.AssetId),
            Tier(modelKey is not null, j => HistoryKey.KeyOf(j.CategoryId, j.Manufacturer, j.Model) == modelKey),
            Tier(key.CategoryId is not null, j => j.CategoryId == key.CategoryId),
            organization);
    }

    /// <summary>Count and newest completion per symptom/cause/remedy triple; jobs with no code at all are left out. Most used first.</summary>
    public static List<HistoryRow> Group(IEnumerable<HistoryJob> jobs) => Order(jobs
        .Where(j => j.SymptomId is not null || j.CauseId is not null || j.RemedyId is not null)
        .GroupBy(j => (j.SymptomId, j.CauseId, j.RemedyId))
        .Select(g => new HistoryRow(g.Key.SymptomId, g.Key.CauseId, g.Key.RemedyId, g.Count(), g.Max(j => j.CompletedAt)))).ToList();

    /// <summary>The organization's top <see cref="OrganizationCap"/> triples, in memory (the same set and order as <see cref="OrganizationRowsAsync"/>).</summary>
    public static List<HistoryRow> OrganizationRows(IEnumerable<HistoryJob> jobs, Guid? exclude) =>
        Group(jobs.Where(j => j.Id != exclude)).Take(OrganizationCap).ToList();

    /// <summary>Count descending, newest use, then the three ids as text (ordinal, a missing id as empty), so the cut at 300 is the same everywhere.</summary>
    internal static IEnumerable<HistoryRow> Order(IEnumerable<HistoryRow> rows) => rows
        .OrderByDescending(r => r.Count).ThenByDescending(r => r.LastUsed)
        .ThenBy(r => Text(r.SymptomId), StringComparer.Ordinal).ThenBy(r => Text(r.CauseId), StringComparer.Ordinal).ThenBy(r => Text(r.RemedyId), StringComparer.Ordinal);

    private static string Text(Guid? id) => id?.ToString() ?? "";

    /// <summary>
    /// The same top rows read from the database: grouped there, cut at 300 by count and newest use, plus every row tied with the 300th
    /// (SQL orders ids differently from text), then ordered in memory with <see cref="Order"/> and cut.
    /// </summary>
    public static async Task<List<HistoryRow>> OrganizationRowsAsync(IQueryable<WorkOrder> done, Guid? exclude, CancellationToken ct)
    {
        var groups = done.Where(w => w.Id != exclude && (w.SymptomId != null || w.FailureCodeId != null || w.RemedyId != null))
            .GroupBy(w => new { w.SymptomId, w.FailureCodeId, w.RemedyId })
            .Select(g => new GroupRow { SymptomId = g.Key.SymptomId, CauseId = g.Key.FailureCodeId, RemedyId = g.Key.RemedyId, Count = g.Count(), Last = g.Max(w => w.CompletedAt)!.Value });
        var top = await groups.OrderByDescending(g => g.Count).ThenByDescending(g => g.Last).Take(OrganizationCap).ToListAsync(ct);
        if (top.Count == OrganizationCap)
        {
            var (count, last) = (top[^1].Count, top[^1].Last);
            var tied = await groups.Where(g => g.Count == count && g.Last == last).ToListAsync(ct);
            top = top.Where(g => !(g.Count == count && g.Last == last)).Concat(tied).ToList();
        }
        return Order(top.Select(g => new HistoryRow(g.SymptomId, g.CauseId, g.RemedyId, g.Count, g.Last))).Take(OrganizationCap).ToList();
    }

    private sealed class GroupRow
    {
        public Guid? SymptomId { get; init; }
        public Guid? CauseId { get; init; }
        public Guid? RemedyId { get; init; }
        public int Count { get; init; }
        public DateTimeOffset Last { get; init; }
    }

    /// <summary>The newest <see cref="TierCap"/> jobs on the asset, on the same model, and in the same category, each leaving out <paramref name="exclude"/>; no job twice.</summary>
    public static async Task<List<HistoryJob>> NearbyAsync(IQueryable<WorkOrder> done, HistoryKey key, Guid? exclude, CancellationToken ct)
    {
        var jobs = done.Where(w => w.Id != exclude);
        var found = new Dictionary<Guid, HistoryJob>();
        async Task AddAsync(IQueryable<WorkOrder> q)
        {
            var rows = await q.OrderByDescending(w => w.CompletedAt).ThenByDescending(w => w.Id).Take(TierCap).Select(AsJob).ToListAsync(ct);
            foreach (var r in rows) found.TryAdd(r.Id, r);
        }

        if (key.AssetId is { } asset) await AddAsync(jobs.Where(w => w.AssetId == asset));
        if (key.ModelKey is not null)
        {
            // Same comparison as HistoryKey.ModelKey: category, then maker and model trimmed and case-insensitive.
            var category = key.CategoryId!.Value;
            var (maker, model) = (key.Manufacturer!.Trim().ToLowerInvariant(), key.Model!.Trim().ToLowerInvariant());
            await AddAsync(jobs.Where(w => w.Asset!.CategoryId == category && w.Asset.Manufacturer != null && w.Asset.Model != null
                && w.Asset.Manufacturer.Trim().ToLower() == maker && w.Asset.Model.Trim().ToLower() == model));
        }
        if (key.CategoryId is { } cat) await AddAsync(jobs.Where(w => w.Asset!.CategoryId == cat));
        return found.Values.ToList();
    }

    /// <summary>
    /// The tiers for a key from <paramref name="workOrders"/> (whatever view the caller chose), leaving out <paramref name="exclude"/>, with the
    /// finished-work query they came from. The one place the window and the caps are applied, so every reader agrees.
    /// </summary>
    public static async Task<(CodeHistoryTiers Tiers, IQueryable<WorkOrder> Done)> TiersAsync(IQueryable<WorkOrder> workOrders, HistoryKey key, Guid? exclude, DateTimeOffset now, CancellationToken ct)
    {
        var done = Done(workOrders.AsNoTracking(), now);
        var nearby = await NearbyAsync(done, key, exclude, ct);
        var organization = await OrganizationRowsAsync(done, exclude, ct);
        return (Build(nearby, organization, key, exclude), done);
    }

    /// <summary>The key of a work order the viewer can see (null when it isn't there or isn't theirs to see).</summary>
    public static async Task<HistoryKey?> KeyAsync(IQueryable<WorkOrder> workOrders, Guid workOrderId, CancellationToken ct)
    {
        var w = await workOrders.AsNoTracking().Where(x => x.Id == workOrderId)
            .Select(x => new { x.AssetId, CategoryId = x.Asset != null ? x.Asset.CategoryId : null, Manufacturer = x.Asset != null ? x.Asset.Manufacturer : null, Model = x.Asset != null ? x.Asset.Model : null })
            .FirstOrDefaultAsync(ct);
        return w is null ? null : new HistoryKey(w.AssetId, w.CategoryId, w.Manufacturer, w.Model);
    }

    /// <summary>The newest <see cref="LastJobsCount"/> finished jobs on the asset, with their code names in the viewer's language.</summary>
    public static async Task<List<LastJob>> LastJobsAsync(IQueryable<WorkOrder> done, Guid assetId, Guid? exclude, CancellationToken ct)
    {
        var rows = await done.Where(w => w.AssetId == assetId && w.Id != exclude)
            .OrderByDescending(w => w.CompletedAt).ThenByDescending(w => w.Id).Take(LastJobsCount)
            .Select(LastJobRow.From(Bilingual.Arabic)).ToListAsync(ct);
        return rows.Select(r => r.ToLastJob()).ToList();
    }

    /// <summary>A last job as read from the database (shared by <see cref="LastJobsAsync"/> and <see cref="BundleAsync"/>).</summary>
    private sealed class LastJobRow
    {
        public Guid Id { get; init; }
        public Guid? AssetId { get; init; }
        public string Number { get; init; } = "";
        public string Title { get; init; } = "";
        public DateTimeOffset CompletedAt { get; init; }
        public Guid? SymptomId { get; init; }
        public string? SymptomCode { get; init; }
        public string? SymptomName { get; init; }
        public Guid? CauseId { get; init; }
        public string? CauseCode { get; init; }
        public string? CauseName { get; init; }
        public Guid? RemedyId { get; init; }
        public string? RemedyCode { get; init; }
        public string? RemedyName { get; init; }

        /// <summary>The title and code names in the viewer's language (<paramref name="ar"/>), else English.</summary>
        public static System.Linq.Expressions.Expression<Func<WorkOrder, LastJobRow>> From(bool ar) => w => new LastJobRow
        {
            Id = w.Id, AssetId = w.AssetId, Number = w.Number, Title = ar && w.TitleAr != null ? w.TitleAr : w.Title, CompletedAt = w.CompletedAt!.Value,
            SymptomId = w.SymptomId, SymptomCode = w.Symptom != null ? w.Symptom.Code : null, SymptomName = w.Symptom != null ? (ar && w.Symptom.NameAr != null ? w.Symptom.NameAr : w.Symptom.Name) : null,
            CauseId = w.FailureCodeId, CauseCode = w.FailureCode != null ? w.FailureCode.Code : null, CauseName = w.FailureCode != null ? (ar && w.FailureCode.NameAr != null ? w.FailureCode.NameAr : w.FailureCode.Name) : null,
            RemedyId = w.RemedyId, RemedyCode = w.Remedy != null ? w.Remedy.Code : null, RemedyName = w.Remedy != null ? (ar && w.Remedy.NameAr != null ? w.Remedy.NameAr : w.Remedy.Name) : null,
        };

        public LastJob ToLastJob()
        {
            static CodeName? Name(Guid? id, string? code, string? name) => id is { } i && code is not null ? new CodeName(i, code, name ?? code) : null;
            return new LastJob(Id, Number, Title, CompletedAt, Name(SymptomId, SymptomCode, SymptomName), Name(CauseId, CauseCode, CauseName), Name(RemedyId, RemedyCode, RemedyName));
        }
    }

    /// <summary>
    /// The phone's code history for its jobs' keys (0.31.0), from <paramref name="done"/> (the viewer's finished work, see <see cref="Done"/>):
    /// for each key, row for row what <c>code-history</c> answers. One query per tier takes the newest <see cref="TierCap"/> jobs of every
    /// asset, model and category at once, with the filters and order of <see cref="NearbyAsync"/>; each key's tiers are then built from its
    /// three parts with <see cref="Build"/>, as the endpoint builds them. The organization's rows are read once, and every asset's last jobs in
    /// one query. Nothing is excluded: the phone's jobs are open, so none of them is in the history. Keys with no rows get no entry.
    /// </summary>
    public static async Task<CodeHistoryBundle> BundleAsync(IQueryable<WorkOrder> done, IReadOnlyList<HistoryKey> keys, CancellationToken ct)
    {
        keys = keys.Distinct().ToList();
        var assetIds = keys.Where(k => k.AssetId is not null).Select(k => k.AssetId!.Value).Distinct().ToList();
        var categoryIds = keys.Where(k => k.CategoryId is not null).Select(k => k.CategoryId!.Value).Distinct().ToList();
        var models = keys.Where(k => k.ModelKey is not null).ToList();

        // EF can't translate GroupBy(..).SelectMany(g => g.Take(n)), so each tier takes its distinct keys and, for each, the newest jobs under
        // the same filter as NearbyAsync (one query: CROSS APPLY ... TOP(200)).
        var byAsset = (assetIds.Count == 0 ? [] : await done.Where(w => w.AssetId != null && assetIds.Contains(w.AssetId.Value)).Select(w => w.AssetId).Distinct()
            .SelectMany(a => done.Where(w => w.AssetId == a).OrderByDescending(w => w.CompletedAt).ThenByDescending(w => w.Id).Take(TierCap))
            .Select(AsJob).ToListAsync(ct)).ToLookup(j => j.AssetId);
        var byCategory = (categoryIds.Count == 0 ? [] : await done.Where(w => w.Asset!.CategoryId != null && categoryIds.Contains(w.Asset.CategoryId.Value)).Select(w => w.Asset!.CategoryId).Distinct()
            .SelectMany(c => done.Where(w => w.Asset!.CategoryId == c).OrderByDescending(w => w.CompletedAt).ThenByDescending(w => w.Id).Take(TierCap))
            .Select(AsJob).ToListAsync(ct)).ToLookup(j => j.CategoryId);
        // Models: each category, maker and model (trimmed and case-insensitive, compared in SQL as NearbyAsync does) is one key.
        var makers = models.Select(k => k.Manufacturer!.Trim().ToLowerInvariant()).Distinct().ToList();
        var modelNames = models.Select(k => k.Model!.Trim().ToLowerInvariant()).Distinct().ToList();
        var modelCategories = models.Select(k => k.CategoryId!.Value).Distinct().ToList();
        var byModel = (models.Count == 0 ? [] : await done.Where(w => w.Asset!.CategoryId != null && modelCategories.Contains(w.Asset.CategoryId.Value)
                && w.Asset.Manufacturer != null && w.Asset.Model != null
                && makers.Contains(w.Asset.Manufacturer.Trim().ToLower()) && modelNames.Contains(w.Asset.Model.Trim().ToLower()))
            .Select(w => new { w.Asset!.CategoryId, Maker = w.Asset.Manufacturer!.Trim().ToLower(), Model = w.Asset.Model!.Trim().ToLower() }).Distinct()
            .SelectMany(k => done.Where(w => w.Asset!.CategoryId == k.CategoryId && w.Asset.Manufacturer != null && w.Asset.Model != null
                    && w.Asset.Manufacturer.Trim().ToLower() == k.Maker && w.Asset.Model.Trim().ToLower() == k.Model)
                .OrderByDescending(w => w.CompletedAt).ThenByDescending(w => w.Id).Take(TierCap))
            .Select(AsJob).ToListAsync(ct)).ToLookup(j => j.CategoryId);
        var organization = await OrganizationRowsAsync(done, null, ct);

        var bundle = new CodeHistoryBundle([], [], [], organization, []);
        foreach (var key in keys)
        {
            var nearby = new Dictionary<Guid, HistoryJob>();
            void Add(IEnumerable<HistoryJob> jobs) { foreach (var j in jobs) nearby.TryAdd(j.Id, j); }
            if (key.AssetId is { } asset) Add(byAsset[asset]);
            if (key.ModelKey is not null)
            {
                var (maker, model) = (key.Manufacturer!.Trim().ToLowerInvariant(), key.Model!.Trim().ToLowerInvariant());
                Add(byModel[key.CategoryId].Where(j => SqlSame(j.Manufacturer, maker) && SqlSame(j.Model, model)));
            }
            if (key.CategoryId is { } category) Add(byCategory[category]);
            var tiers = Build(nearby.Values, organization, key, null);
            // A key's asset and category tiers come from those parts alone, so every key with that asset or category has the same ones.
            if (key.AssetId is { } a && tiers.Asset.Count > 0) bundle.Assets.TryAdd(a, [.. tiers.Asset]);
            if (key.ModelKey is { } m && tiers.Model.Count > 0) bundle.Models.TryAdd(m, [.. tiers.Model]);
            if (key.CategoryId is { } c && tiers.Category.Count > 0) bundle.Categories.TryAdd(c, [.. tiers.Category]);
        }

        if (assetIds.Count > 0)
        {
            var last = await done.Where(w => w.AssetId != null && assetIds.Contains(w.AssetId.Value)).Select(w => w.AssetId).Distinct()
                .SelectMany(a => done.Where(w => w.AssetId == a).OrderByDescending(w => w.CompletedAt).ThenByDescending(w => w.Id).Take(LastJobsCount))
                .Select(LastJobRow.From(Bilingual.Arabic)).ToListAsync(ct);
            // In the keys' order, not the order SQL returns the rows in, so the phone bundle's bytes (and its ETag) are the same for the same data.
            var lastByAsset = last.ToLookup(r => r.AssetId!.Value);
            foreach (var a in assetIds)
                if (lastByAsset[a].Any())
                    bundle.LastJobs[a] = lastByAsset[a].OrderByDescending(r => r.CompletedAt).ThenByDescending(r => new System.Data.SqlTypes.SqlGuid(r.Id)).Select(r => r.ToLastJob()).ToList();
        }
        return bundle;
    }

    /// <summary>
    /// Whether a stored maker or model is the one SQL Server matched in <see cref="NearbyAsync"/>: its trim removes spaces only, and the
    /// database compares case-insensitively.
    /// </summary>
    private static bool SqlSame(string? stored, string wanted) => stored is not null && string.Equals(stored.Trim(' '), wanted, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>GET /api/work-orders/{id}/code-history</c>: the tiers for a work order, from the work the viewer can see.</summary>
    public static void Map(RouteGroupBuilder api) =>
        api.MapGet("/work-orders/{id:guid}/code-history", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var key = await KeyAsync(db.WorkOrders, id, ct);
            if (key is null) return Results.NotFound();
            var (tiers, done) = await TiersAsync(db.WorkOrders, key, id, DateTimeOffset.UtcNow, ct);
            var last = key.AssetId is { } asset ? await LastJobsAsync(done, asset, id, ct) : [];
            return Results.Ok(new CodeHistoryDto([.. tiers.Asset], [.. tiers.Model], [.. tiers.Category], [.. tiers.Organization], last));
        }).WithTags("Work orders").RequirePermission(Permissions.WorkOrdersView);
}
