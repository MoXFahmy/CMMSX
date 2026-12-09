using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>
/// Imports PM checklist steps recorded on work orders (legacy workorderelements) and which assets each round work order
/// covered. Steps are copied when they hold a reading, finding or remark, and for work orders still open (so they can be
/// finished after cut-over); the rest is only a copy of the PM task. Streams the rows and saves in batches: MEG has 3.7 million.
/// Steps are matched by their 4CSQL key and a round work order's assets are saved together, so a re-run finishes a stopped one.
/// <para>
/// A mirror sync (0.45.0) follows 4CSQL. A step result CMX has is updated to 4CSQL's (its key keeps it, even when it now holds nothing), a
/// new one is added as an import adds it, and the Remove stage removes the keys this run did not see. An open round work order's assets follow
/// the assets 4CSQL covers (its steps, else its schedule's list): the surplus is marked doomed, and the missing ones and the new order wait in
/// the book for the Remove stage, which writes them only when the guard lets the kind through (R15). An open work order 4CSQL no longer has
/// loses them all. A closed, completed or cancelled round work order keeps the assets it has, whatever its schedule's list now says (R14);
/// only one that has none yet gets them, as an import gives them. One that isn't a round is left as it is. Step results are compared a page
/// of keys per query; the round work orders' assets are read once, by work order. When the steps could not be read to the end, the round
/// work orders not yet compared are left as they are, and the Remove stage writes none of the kind's changes (its table was skipped).
/// </para>
/// </summary>
static class StepImport
{
    private sealed record WoInfo(Guid Id, string Number, WorkOrderStatus Status, Guid? PmScheduleId);

    /// <summary>A step result as 4CSQL has it now; a mirror sync compares a page of them (<see cref="MirrorPage"/>) with CMX at a time.</summary>
    private sealed record Step(WoInfo Wo, string Key, string Description, Guid? AssetId, string? Reading, string? Remarks, bool Done);

    /// <summary>The most step keys one query of a mirror sync lists (SQL Server takes at most 2,100 parameters).</summary>
    private const int MirrorPage = 1000;

    public static async Task RunAsync(CmmsDbContext db, Guid tenantId, SqlConnection legacy, LegacyReport report, ImportProgress run, ImportBatcher b,
        MirrorBook book, IReadOnlyDictionary<string, Asset> assetByNumber, ISet<string> skippedTables)
    {
        var ct = b.Token;
        static bool IsOpen(WorkOrderStatus s) => s is WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold;
        // R7: a 4CSQL version that doesn't record steps per work order: they were not read, as a skipped table, so the Remove stage keeps the step results.
        if (!await Legacy.HasStepsAsync(legacy, ct)) { skippedTables.Add("workorderelements"); return; }
        run.Expect(await Legacy.CountStepsAsync(legacy, ct));
        var ci = StringComparer.OrdinalIgnoreCase;
        static string K(string? s) => (s ?? "").Trim();
        static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

        var wos = (await db.WorkOrders.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && !x.IsDeleted && x.LegacyRef != null)
                .Select(x => new WoInfo(x.Id, x.Number, x.Status, x.PmScheduleId)).ToListAsync(ct))
            .GroupBy(x => x.Number, ci).ToDictionary(g => g.Key, g => g.First(), ci);
        var roundLists = await db.PmSchedules.IgnoreQueryFilters().Where(s => s.TenantId == tenantId && !s.IsDeleted && s.Assets.Any())
            .Select(s => new { s.Id, Assets = s.Assets.OrderBy(a => a.Sequence).Select(a => a.AssetId).ToList() }).ToDictionaryAsync(s => s.Id, s => s.Assets, ct);
        var covered = (await (from a in db.WorkOrderAssets join w in db.WorkOrders.IgnoreQueryFilters() on a.WorkOrderId equals w.Id
                              where w.TenantId == tenantId select a.WorkOrderId).Distinct().ToListAsync(ct)).ToHashSet();
        var existing = (await db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.LegacyRef != null).Select(t => t.LegacyRef!).ToListAsync(ct)).ToHashSet(ci);
        var lastSeq = await db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.TenantId == tenantId).GroupBy(t => t.WorkOrderId)
            .Select(g => new { g.Key, Max = g.Max(t => t.Sequence) }).ToDictionaryAsync(x => x.Key, x => x.Max, ct);
        var assetIdByNo = assetByNumber.ToDictionary(kv => kv.Key, kv => kv.Value.Id, ci);
        var numberById = assetByNumber.Values.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First().AssetNumber);
        // A mirror sync: the assets of the work orders from 4CSQL (only round work orders have them), and which work orders this run read.
        var roundAssets = new Dictionary<Guid, List<WorkOrderAsset>>();
        if (book.Mirror)
            roundAssets = (await (from a in db.WorkOrderAssets.IgnoreQueryFilters().AsNoTracking() join w in db.WorkOrders.IgnoreQueryFilters() on a.WorkOrderId equals w.Id
                                  where w.TenantId == tenantId && !w.IsDeleted && w.LegacyRef != null select a).ToListAsync(ct))
                .GroupBy(a => a.WorkOrderId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Sequence).ToList());
        var seenWos = book.SeenOf("Work order");
        var mirrored = new HashSet<Guid>(); // the work orders whose assets a mirror sync compared

        // Which assets a round work order covered: those its steps were recorded for, else the schedule's list (null: not a round). They are
        // saved together (a round work order with assets has them all), so a re-run never leaves one half-covered.
        var elements = new List<(string AssetNo, int AssetSeqNo)>();
        List<Guid>? CoveredBy(WoInfo wo) => wo.PmScheduleId is { } sid && roundLists.TryGetValue(sid, out var list)
            ? RoundImport.CoveredAssets(elements, list.Where(numberById.ContainsKey).Select(id => numberById[id]).ToList())
                .Where(assetIdByNo.ContainsKey).Select(no => assetIdByNo[no]).Distinct().ToList()
            : null;
        async Task CoverAsync(WoInfo wo)
        {
            if (covered.Contains(wo.Id) || CoveredBy(wo) is not { Count: > 0 } assetIds) return;
            await b.StartGroupAsync(assetIds.Count, "Assets of one round work order");
            covered.Add(wo.Id);
            report.Created("Round work order");
            var seq = 0;
            foreach (var assetId in assetIds)
            {
                var x = new WorkOrderAsset { WorkOrderId = wo.Id, AssetId = assetId, Sequence = ++seq };
                db.WorkOrderAssets.Add(x);
                await b.ReleaseAsync(x);
            }
            await b.EndGroupAsync();
        }
        // A mirror sync, once the work order's steps are all read: an open round's assets follow what it covers now, and a closed, completed or
        // cancelled one keeps those it has (R14). The changes wait in the book; the Remove stage writes them together when the guard lets the
        // kind through (R15).
        void CoverMirror(WoInfo wo)
        {
            if (!mirrored.Add(wo.Id)) return;
            var have = roundAssets.GetValueOrDefault(wo.Id) ?? [];
            if (!IsOpen(wo.Status) && have.Count > 0) return; // history stays as it was: neither added to nor doomed
            List<Guid>? want = seenWos.Contains($"wo:{wo.Number}") ? CoveredBy(wo) : [];
            if (want is null) return; // not a round: left as it is
            foreach (var id in want) book.Seen("Round asset", $"roundasset:{wo.Number}|{numberById[id]}");
            book.Managed("Round asset", have.Count);
            foreach (var a in have.Where(a => !want.Contains(a.AssetId))) book.Doomed("Round asset", a);
            var byAsset = have.ToDictionary(a => a.AssetId);
            var changes = want.Select((id, i) => (Row: byAsset.GetValueOrDefault(id), AssetId: id, Sequence: i + 1))
                .Where(c => c.Row is null || c.Row.Sequence != c.Sequence).ToList();
            if (changes.Count == 0) return;
            book.Pending("Round asset", changes.Count, async () =>
            {
                await b.StartGroupAsync(changes.Count, "Assets of one round work order");
                if (have.Count == 0) report.Created("Round work order");
                else report.Updated("Round work order");
                foreach (var (row, assetId, seq) in changes)
                {
                    var x = row ?? new WorkOrderAsset { WorkOrderId = wo.Id, AssetId = assetId };
                    if (row is null) db.WorkOrderAssets.Add(x);
                    else b.Track(x); // tracked unchanged first, so the new order below is saved
                    x.Sequence = seq;
                    await b.ReleaseAsync(x);
                }
                await b.EndGroupAsync();
            });
        }

        var imported = 0;
        async Task AddStepAsync(Step p)
        {
            var seq = lastSeq.GetValueOrDefault(p.Wo.Id) + 1;
            lastSeq[p.Wo.Id] = seq;
            var step = new WorkOrderTask
            {
                TenantId = tenantId, WorkOrderId = p.Wo.Id, Sequence = seq, LegacyRef = p.Key, Description = p.Description, AssetId = p.AssetId,
                Reading = p.Reading, Remarks = p.Remarks, IsDone = p.Done,
            };
            db.WorkOrderTasks.Add(step); report.Created("Step result");
            if (++imported % 50_000 == 0) run.Log($"  … {imported} step results");
            await b.ReleaseAsync(step);
        }
        // A mirror sync's step results, a page of keys a query: those CMX has are updated when they differ, the others added.
        var pending = new List<Step>();
        async Task MirrorStepsAsync()
        {
            if (pending.Count == 0) return;
            var keys = pending.Select(p => p.Key).Distinct(ci).ToArray();
            var have = (await db.WorkOrderTasks.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenantId && keys.Contains(t.LegacyRef!)).ToListAsync(ct))
                .GroupBy(t => t.LegacyRef!, ci).ToDictionary(g => g.Key, g => g.First(), ci);
            var done = new HashSet<string>(ci);
            foreach (var p in pending.Where(p => done.Add(p.Key)))
            {
                if (!have.TryGetValue(p.Key, out var t))
                {
                    if (existing.Add(p.Key)) await AddStepAsync(p);
                    continue;
                }
                if (t.WorkOrderId == p.Wo.Id && t.Description == p.Description && t.AssetId == p.AssetId && t.Reading == p.Reading && t.Remarks == p.Remarks && t.IsDone == p.Done) continue;
                b.Track(t);
                if (t.WorkOrderId != p.Wo.Id) lastSeq[p.Wo.Id] = t.Sequence = lastSeq.GetValueOrDefault(p.Wo.Id) + 1; // moved: last in its new work order
                (t.WorkOrderId, t.Description, t.AssetId, t.Reading, t.Remarks, t.IsDone) = (p.Wo.Id, p.Description, p.AssetId, p.Reading, p.Remarks, p.Done);
                report.Updated("Step result");
                await b.ReleaseAsync(t);
            }
            pending.Clear();
        }

        WoInfo? current = null;
        string? currentNo = null;
        var skippedWos = 0;
        try
        {
            await foreach (var r in Legacy.StreamStepsAsync(legacy, skippedTables).WithCancellation(ct))
            {
                run.Advance();
                book.Seen("Step result", $"step:{r.Woelementid}");
                var no = K(r.WorkorderNo);
                if (!ci.Equals(no, currentNo))
                {
                    if (current is not null && book.Mirror) CoverMirror(current);
                    else if (current is not null) await CoverAsync(current);
                    elements.Clear();
                    currentNo = no;
                    current = wos.GetValueOrDefault(no);
                    if (current is null && no.Length > 0) skippedWos++;
                }
                if (current is null) continue;
                elements.Add((K(r.assetno), r.AssetSeqNo ?? 0));

                var reading = Trunc(K(r.readings), 100);
                var remarks = Trunc(RoundImport.JoinRemarks(r.findings, r.Remarks), 2000);
                var open = IsOpen(current.Status);
                var key = $"step:{r.Woelementid}";
                if (string.IsNullOrEmpty(reading) && remarks is null && !open && !(book.Mirror && existing.Contains(key))) continue;
                var step = new Step(current, key, Trunc(K(r.TaskDesc) is { Length: > 0 } d ? d : $"Step {r.SeqNo}", 1000)!,
                    assetIdByNo.TryGetValue(K(r.assetno), out var aid) ? aid : null, string.IsNullOrEmpty(reading) ? null : reading, remarks,
                    current.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed);
                if (!book.Mirror)
                {
                    if (existing.Add(key)) await AddStepAsync(step);
                    continue;
                }
                pending.Add(step);
                if (pending.Count >= MirrorPage) await MirrorStepsAsync();
            }
        }
        catch (SqlException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); } // a stop ends the read
        await MirrorStepsAsync();
        // The last work order's assets, then those of the round work orders with no recorded steps (they cover the schedule's list). A mirror
        // sync whose read failed part-way (the table is now skipped) leaves the last work order's steps unknown, so it compares no more: the
        // Remove stage writes none of the kind's changes (R15), and the next sync compares them all.
        if (!book.Mirror)
        {
            if (current is not null) await CoverAsync(current);
            elements.Clear();
            foreach (var wo in wos.Values) await CoverAsync(wo);
        }
        else if (!skippedTables.Contains("workorderelements"))
        {
            if (current is not null) CoverMirror(current);
            elements.Clear();
            foreach (var wo in wos.Values) CoverMirror(wo);
        }
        await b.EndAsync();
        if (skippedTables.Contains("workorderelements")) report.Warn("PM steps could not be read from 4CSQL and were skipped.");
        if (skippedWos > 0) report.Warn($"PM steps of {skippedWos} work order(s) that were not imported were skipped.");
    }
}
