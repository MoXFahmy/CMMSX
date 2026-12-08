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
/// </summary>
static class StepImport
{
    private sealed record WoInfo(Guid Id, string Number, WorkOrderStatus Status, Guid? PmScheduleId);

    public static async Task RunAsync(CmmsDbContext db, Guid tenantId, SqlConnection legacy, LegacyReport report, ImportProgress run, ImportBatcher b,
        MirrorBook book, IReadOnlyDictionary<string, Asset> assetByNumber, ISet<string> skippedTables)
    {
        var ct = b.Token;
        if (!await Legacy.HasStepsAsync(legacy, ct)) return;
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

        // Which assets a round work order covered: those its steps were recorded for, else the schedule's list. They are saved together
        // (a round work order with assets has them all), so a re-run never leaves one half-covered.
        var elements = new List<(string AssetNo, int AssetSeqNo)>();
        async Task CoverAsync(WoInfo wo)
        {
            if (wo.PmScheduleId is not { } sid || !roundLists.TryGetValue(sid, out var list) || covered.Contains(wo.Id)) return;
            var assetIds = RoundImport.CoveredAssets(elements, list.Where(numberById.ContainsKey).Select(id => numberById[id]).ToList())
                .Where(assetIdByNo.ContainsKey).Select(no => assetIdByNo[no]).ToList();
            if (assetIds.Count == 0) return;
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

        WoInfo? current = null;
        string? currentNo = null;
        var skippedWos = 0;
        var imported = 0;
        try
        {
            await foreach (var r in Legacy.StreamStepsAsync(legacy, skippedTables).WithCancellation(ct))
            {
                run.Advance();
                book.Seen("Step result", $"step:{r.Woelementid}");
                var no = K(r.WorkorderNo);
                if (!ci.Equals(no, currentNo))
                {
                    if (current is not null) await CoverAsync(current);
                    elements.Clear();
                    currentNo = no;
                    current = wos.GetValueOrDefault(no);
                    if (current is null && no.Length > 0) skippedWos++;
                }
                if (current is null) continue;
                elements.Add((K(r.assetno), r.AssetSeqNo ?? 0));

                var reading = Trunc(K(r.readings), 100);
                var remarks = Trunc(RoundImport.JoinRemarks(r.findings, r.Remarks), 2000);
                var open = current.Status is WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold;
                if (string.IsNullOrEmpty(reading) && remarks is null && !open) continue;
                var key = $"step:{r.Woelementid}";
                if (!existing.Add(key)) continue;
                var seq = lastSeq.GetValueOrDefault(current.Id) + 1;
                lastSeq[current.Id] = seq;
                var step = new WorkOrderTask
                {
                    TenantId = tenantId, WorkOrderId = current.Id, Sequence = seq, LegacyRef = key,
                    Description = Trunc(K(r.TaskDesc) is { Length: > 0 } d ? d : $"Step {r.SeqNo}", 1000)!,
                    AssetId = assetIdByNo.TryGetValue(K(r.assetno), out var aid) ? aid : null,
                    Reading = string.IsNullOrEmpty(reading) ? null : reading, Remarks = remarks,
                    IsDone = current.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed,
                };
                db.WorkOrderTasks.Add(step); report.Created("Step result");
                if (++imported % 50_000 == 0) run.Log($"  … {imported} step results");
                await b.ReleaseAsync(step);
            }
        }
        catch (SqlException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); } // a stop ends the read
        if (current is not null) await CoverAsync(current);
        elements.Clear();
        foreach (var wo in wos.Values) await CoverAsync(wo); // round work orders with no recorded steps cover the schedule's list
        await b.EndAsync();
        if (skippedTables.Contains("workorderelements")) report.Warn("PM steps could not be read from 4CSQL and were skipped.");
        if (skippedWos > 0) report.Warn($"PM steps of {skippedWos} work order(s) that were not imported were skipped.");
    }
}
