using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>One line of a run's comparison: what 4CSQL has of <paramref name="Key"/>, what CMX has, and whether they agree (0.45.0).</summary>
public sealed record LegacyComparisonRow(string Key, decimal Source, decimal Cmx, bool Matches);

/// <summary>
/// A part whose 4CSQL stored balance (<paramref name="Stored"/>) and CMX on-hand quantity (<paramref name="Cmx"/>) differ, with the total of its
/// ledger rows in CMX (<paramref name="Ledger"/>): when the ledger agrees with CMX, 4CSQL's stored balance is the odd one out.
/// </summary>
public sealed record LegacyStockDiff(string Part, decimal Stored, decimal Cmx, decimal Ledger);

/// <summary>
/// The comparison every import and sync ends with (0.45.0): 4CSQL's count next to CMX's for twelve keys, and a stock check, so an operator can
/// see the next morning whether CMX can be trusted. It is built after the Remove stage and the balances that follow it, and must compare like
/// with like, or it would differ every night and be ignored. <b>Source</b> is what this run read from 4CSQL, as the importer turns it into CMX
/// records: <see cref="MirrorBook.SourceCount"/> (distinct keys seen; rows without a key are not seen), except for the kinds whose 4CSQL rows
/// the importer may leave out after seeing them, which count the records it made (<see cref="MirrorBook.MadeCount"/>): PM schedules (a round
/// split by site is its parts, not also the round's own key; a PM without its task makes none) and purchase orders (one without its supplier
/// makes none). <b>Cmx</b> is the live records of the kind with a 4CSQL key, less the refs no 4CSQL row makes (<see cref="MirrorKinds.Never"/>)
/// unless this run saw them. A record the Remove stage kept (in use, or held by the guard) stays in CMX's count, and shows as a difference.
/// </summary>
internal static class LegacyComparison
{
    /// <summary>The most parts a report lists as differing (the largest differences first); <see cref="LegacyReport.StockDiffCount"/> holds how many there are.</summary>
    public const int MaxStockDiffs = 50;

    /// <summary>A part agrees when its 4CSQL balance and its CMX on-hand quantity differ by no more than this.</summary>
    public const decimal Tolerance = 0.0001m;

    private static string K(string? s) => (s ?? "").Trim();
    private static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    /// <summary>4CSQL's stored balance as the materials pass reads it (<c>Num</c> of InventoryImport.RunAsync: three decimals, nothing absurd counts).</summary>
    private static decimal Balance(double? v) => v is null || double.IsNaN(v.Value) || double.IsInfinity(v.Value) || Math.Abs(v.Value) > 1e12 ? 0 : Math.Round((decimal)v.Value, 3);

    public static async Task BuildAsync(CmmsDbContext db, Guid tenantId, LegacyReport report, MirrorBook book, LegacyWork work, LegacyMaterials materials, CancellationToken ct)
    {
        var ci = StringComparer.OrdinalIgnoreCase;
        var rows = new List<LegacyComparisonRow>();
        void Add(string key, decimal source, decimal cmx) => rows.Add(new LegacyComparisonRow(key, source, cmx, source == cmx));

        // The refs of the kind's live records, less the ones no 4CSQL row makes (unless this run did see it).
        int CmxCount(string kindName, IEnumerable<string> refs)
        {
            var kind = MirrorKinds.All.Single(k => k.Kind == kindName);
            var seen = book.SeenOf(kindName);
            return refs.Count(r => kind.Owns(r) && (!MirrorKinds.Never(r) || seen.Contains(r)));
        }
        async Task<List<string>> LiveRefs<T>() where T : TenantEntity =>
            await db.Set<T>().IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenantId && !x.IsDeleted && x.LegacyRef != null).Select(x => x.LegacyRef!).ToListAsync(ct);

        Add("sites", book.SourceCount("Site"), CmxCount("Site", await LiveRefs<Site>()));
        Add("locations", book.SourceCount("Location"), CmxCount("Location", await LiveRefs<Location>())); // not the departments, which share the entity
        Add("assets", book.SourceCount("Asset"), CmxCount("Asset", await LiveRefs<Asset>()));
        Add("people", book.SourceCount("Employee"), CmxCount("Employee", await LiveRefs<Employee>()));
        Add("requests", book.SourceCount("Work request"), CmxCount("Work request", await LiveRefs<WorkRequest>()));

        // Work orders, and the open ones: the importer's own status mapping on 4CSQL's side (a number 4CSQL lists twice is one work order, the
        // last row's status, as the pass leaves it), CMX's own open statuses on CMX's.
        var orders = await db.WorkOrders.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenantId && !x.IsDeleted && x.LegacyRef != null)
            .Select(x => new { Ref = x.LegacyRef!, x.Status }).ToListAsync(ct);
        var cmxOrders = orders.Where(o => o.Ref.StartsWith("wo:", StringComparison.OrdinalIgnoreCase)).ToList();
        var sourceOpen = work.WorkOrders.Where(r => !string.IsNullOrWhiteSpace(r.WorkorderNo)).GroupBy(r => Trunc(K(r.WorkorderNo), 50)!, ci)
            .Count(g => WorkOrderWorkflow.IsActive(WorkImport.MapStatusOf(work, g.Last().WorkStatus).Item1));
        Add("workOrders", book.SourceCount("Work order"), cmxOrders.Count);
        Add("openWorkOrders", sourceOpen, cmxOrders.Count(o => WorkOrderWorkflow.IsActive(o.Status)));

        Add("pmSchedules", book.MadeCount("PM schedule"), CmxCount("PM schedule", await LiveRefs<PmSchedule>()));
        Add("parts", book.SourceCount("Part"), CmxCount("Part", await LiveRefs<Part>()));

        var (stored, onHand, differing) = await StockAsync(db, tenantId, materials, ct);
        // The differing parts, the largest difference first, a part's name as the tie break (the same on every run).
        var ordered = differing.OrderByDescending(d => Math.Abs(d.Stored - d.Cmx)).ThenBy(d => d.Part, StringComparer.OrdinalIgnoreCase).ToList();
        var listed = ordered.Take(MaxStockDiffs).ToList();
        var ledger = await LedgerAsync(db, tenantId, listed.Select(d => d.PartId).OfType<Guid>().ToList(), ct);
        rows.Add(new LegacyComparisonRow("stockOnHand", stored, onHand, ordered.Count == 0));

        Add("suppliers", book.SourceCount("Supplier"), CmxCount("Supplier", await LiveRefs<Supplier>()));
        Add("purchaseOrders", book.MadeCount("Purchase order"), CmxCount("Purchase order", await LiveRefs<PurchaseOrder>()));

        report.Comparison.Clear();
        report.Comparison.AddRange(rows);
        report.StockDiffs.Clear();
        report.StockDiffs.AddRange(listed.Select(d => new LegacyStockDiff(d.Part, d.Stored, d.Cmx, d.PartId is { } id ? ledger.GetValueOrDefault(id) : 0)));
        report.StockDiffCount = ordered.Count;
    }

    private sealed record Differing(string Part, Guid? PartId, decimal Stored, decimal Cmx);

    /// <summary>
    /// The stock check: the sum of 4CSQL's stored balances over the parts it brought, the sum of CMX's on-hand quantities over the parts with a
    /// 4CSQL key, and the parts where the two differ. A part CMX kept that 4CSQL no longer lists counts as 0 in 4CSQL. The levels were set to their
    /// ledger totals by the materials pass (and after the Remove stage), so a part differs when 4CSQL's stored balance does not match its ledger.
    /// </summary>
    private static async Task<(decimal Stored, decimal OnHand, List<Differing> Differing)> StockAsync(CmmsDbContext db, Guid tenantId, LegacyMaterials materials, CancellationToken ct)
    {
        var ci = StringComparer.OrdinalIgnoreCase;
        var stored = new Dictionary<string, (string Number, decimal Balance)>(ci); // by ref; the first row of a part, as the pass finds its part
        foreach (var s in materials.Parts.Where(s => !string.IsNullOrWhiteSpace(s.StockNo)))
        {
            var no = Trunc(K(s.StockNo), 100)!;
            stored.TryAdd($"stock:{no}", (no, Balance(s.StockBalance)));
        }
        var parts = await db.Parts.IgnoreQueryFilters().AsNoTracking().Where(p => p.TenantId == tenantId && !p.IsDeleted && p.LegacyRef != null)
            .Select(p => new { p.Id, p.PartNumber, Ref = p.LegacyRef! }).ToListAsync(ct);
        var levels = (await db.StockLevels.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == tenantId).GroupBy(l => l.PartId)
            .Select(g => new { PartId = g.Key, Qty = g.Sum(l => l.QuantityOnHand) }).ToListAsync(ct)).ToDictionary(x => x.PartId, x => x.Qty);
        var cmx = new Dictionary<string, (string Number, Guid Id, decimal OnHand)>(ci);
        foreach (var p in parts)
            cmx[p.Ref] = cmx.TryGetValue(p.Ref, out var have) ? (have.Number, have.Id, have.OnHand + levels.GetValueOrDefault(p.Id)) : (p.PartNumber, p.Id, levels.GetValueOrDefault(p.Id));

        var differing = new List<Differing>();
        foreach (var key in stored.Keys.Union(cmx.Keys, ci))
        {
            var s = stored.TryGetValue(key, out var sv) ? sv.Balance : 0;
            var c = cmx.TryGetValue(key, out var cv) ? cv.OnHand : 0;
            if (Math.Abs(s - c) > Tolerance)
                differing.Add(new Differing(cmx.TryGetValue(key, out var named) ? named.Number : stored[key].Number, cmx.TryGetValue(key, out var id) ? id.Id : null, s, c));
        }
        return (stored.Values.Sum(v => v.Balance), cmx.Values.Sum(v => v.OnHand), differing);
    }

    /// <summary>The total of each part's ledger rows in CMX (what the Remove stage left), for the parts the report lists.</summary>
    private static async Task<Dictionary<Guid, decimal>> LedgerAsync(CmmsDbContext db, Guid tenantId, List<Guid> partIds, CancellationToken ct)
    {
        if (partIds.Count == 0) return [];
        return (await db.StockTransactions.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenantId && partIds.Contains(t.PartId)).GroupBy(t => t.PartId)
            .Select(g => new { PartId = g.Key, Qty = g.Sum(t => t.Quantity) }).ToListAsync(ct)).ToDictionary(x => x.PartId, x => x.Qty);
    }
}
