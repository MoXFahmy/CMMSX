using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Pm;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>
/// Imports 4CSQL PM parts lists (<c>checklistInv</c>) as PM task parts. Runs after the inventory import, which creates the parts.
/// The "PM parts" stage: it saves in batches (0.29.7) and lets go of everything at its end.
/// <para>
/// A mirror sync (0.45.0): the parts of each task 4CSQL lists (and CMX has from it) are 4CSQL's set. A changed quantity is updated in place;
/// a part from 4CSQL that 4CSQL no longer lists is marked doomed (a part made in CMX stays, R19), and a new one waits in the book for the
/// Remove stage (R15). A task made in CMX, or one this run did not read, is left as it is.
/// </para>
/// </summary>
internal static class PmPartsImport
{
    public static async Task RunAsync(CmmsDbContext db, Guid tenantId, LegacyWork w, LegacyReport report, ImportBatcher b, MirrorBook book)
    {
        var ct = b.Token;
        var ci = StringComparer.OrdinalIgnoreCase;
        foreach (var r in w.ChecklistParts) book.Seen("PM task part", $"pmpart:{(r.ChecklistNo ?? "").Trim()}|{(r.PartNo ?? "").Trim()}"); // before any rule leaves one out
        var rows = w.ChecklistParts.Select(r => (r.ChecklistNo, r.PartNo, r.Qty)).ToList();
        var lines = PmPartsRules.Lines(rows);
        var tasks = await db.PmTasks.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && !t.IsDeleted).Select(t => new { t.Id, t.Code }).ToListAsync(ct);
        var taskByCode = tasks.GroupBy(t => t.Code, ci).ToDictionary(g => g.Key, g => g.First().Id, ci);
        var parts = await db.Parts.IgnoreQueryFilters().Where(p => p.TenantId == tenantId && !p.IsDeleted).Select(p => new { p.Id, p.PartNumber, p.LegacyRef }).ToListAsync(ct);
        var partByNo = parts.GroupBy(p => p.PartNumber, ci).ToDictionary(g => g.Key, g => g.First().Id, ci);
        if (book.Mirror)
        {
            var fromLegacy = parts.Where(p => p.LegacyRef is { } r && r.StartsWith("stock:", StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).ToHashSet();
            await MirrorAsync(db, tenantId, w, report, b, book, lines, taskByCode, partByNo, fromLegacy);
            return;
        }
        var taskIds = taskByCode.Values.ToList();
        var existing = await db.PmTaskParts.Where(p => taskIds.Contains(p.PmTaskId)).ToDictionaryAsync(p => (p.PmTaskId, p.PartId), ct);
        var skipped = PmPartsRules.Unusable(rows); // repeats added into one line are not skipped
        foreach (var (taskCode, partNo, qty) in lines)
        {
            var code = taskCode.Length > 50 ? taskCode[..50] : taskCode; // PM task numbers are cut to 50 characters, as in PmImport
            if (!taskByCode.TryGetValue(code, out var taskId) || !partByNo.TryGetValue(partNo, out var partId)) { skipped++; continue; }
            if (existing.TryGetValue((taskId, partId), out var line))
            {
                if (line.Quantity != qty) { line.Quantity = qty; report.Updated("PM task part"); await b.KeepAsync(); }
                continue;
            }
            line = new PmTaskPart { PmTaskId = taskId, PartId = partId, Quantity = qty };
            db.PmTaskParts.Add(line);
            existing[(taskId, partId)] = line;
            report.Created("PM task part");
            await b.KeepAsync();
        }
        await b.EndAsync();
        if (skipped > 0) report.Warn($"PM parts: {skipped} row(s) of checklistInv skipped (task or part not found, or no quantity).");
    }

    /// <summary>
    /// A mirror sync's PM parts: for each task from 4CSQL that this run read, CMX's rows against 4CSQL's lines, by part. The rows are read
    /// once, untracked; a row is tracked again only when its quantity changes.
    /// </summary>
    private static async Task MirrorAsync(CmmsDbContext db, Guid tenantId, LegacyWork w, LegacyReport report, ImportBatcher b, MirrorBook book,
        IReadOnlyList<(string TaskCode, string PartNo, decimal Quantity)> lines, Dictionary<string, Guid> taskByCode, Dictionary<string, Guid> partByNo,
        HashSet<Guid> fromLegacy)
    {
        var ct = b.Token;
        var ci = StringComparer.OrdinalIgnoreCase;
        static string Code(string? c) { var t = (c ?? "").Trim(); return t.Length > 50 ? t[..50] : t; } // PM task numbers are cut to 50 characters, as in PmImport
        var read = book.SeenOf("PM task");
        var compared = (await db.PmTasks.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && !t.IsDeleted && t.LegacyRef != null).Select(t => new { t.Id, t.LegacyRef }).ToListAsync(ct))
            .Where(t => read.Contains(t.LegacyRef!)).Select(t => t.Id).ToHashSet();
        var want = compared.ToDictionary(id => id, _ => new Dictionary<Guid, decimal>());
        var skipped = PmPartsRules.Unusable(w.ChecklistParts.Select(r => (r.ChecklistNo, r.PartNo, r.Qty)));
        foreach (var (taskCode, partNo, qty) in lines)
        {
            if (!taskByCode.TryGetValue(Code(taskCode), out var taskId) || !partByNo.TryGetValue(partNo, out var partId)) { skipped++; continue; }
            if (want.TryGetValue(taskId, out var parts)) parts[partId] = parts.GetValueOrDefault(partId) + qty; // two spellings of one part add up
        }
        var have = (await (from p in db.PmTaskParts.IgnoreQueryFilters().AsNoTracking() join t in db.PmTasks.IgnoreQueryFilters() on p.PmTaskId equals t.Id
                           where t.TenantId == tenantId && !t.IsDeleted select p).ToListAsync(ct)).ToLookup(p => p.PmTaskId);
        foreach (var (taskId, wanted) in want)
        {
            var rows = have[taskId].ToList();
            book.Managed("PM task part", rows.Count);
            foreach (var row in rows)
            {
                if (!wanted.TryGetValue(row.PartId, out var qty))
                {
                    if (fromLegacy.Contains(row.PartId)) book.Doomed("PM task part", row); // a part made in CMX was never 4CSQL's to list (R19)
                    continue;
                }
                if (row.Quantity == qty) continue;
                b.Track(row);
                row.Quantity = qty;
                report.Updated("PM task part");
                await b.ReleaseAsync(row);
            }
            var had = rows.Select(r => r.PartId).ToHashSet();
            var missing = wanted.Where(kv => !had.Contains(kv.Key)).Select(kv => new PmTaskPart { PmTaskId = taskId, PartId = kv.Key, Quantity = kv.Value }).ToList();
            if (missing.Count == 0) continue;
            book.Pending("PM task part", missing.Count, async () =>
            {
                foreach (var row in missing)
                {
                    db.PmTaskParts.Add(row);
                    report.Created("PM task part");
                    await b.ReleaseAsync(row);
                }
            });
        }
        await b.EndAsync();
        if (skipped > 0) report.Warn($"PM parts: {skipped} row(s) of checklistInv skipped (task or part not found, or no quantity).");
    }
}
