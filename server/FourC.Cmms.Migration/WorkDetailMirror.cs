using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>
/// A mirror sync's work order details (0.45.0): they follow 4CSQL for every work order from 4CSQL, those 4CSQL deleted included.
/// <list type="bullet">
/// <item>Labour, job tasks and status changes keep their 4CSQL key: a changed field is updated in place, a new key is added, and the Remove
/// stage removes a key this run did not see.</item>
/// <item>Assignees, direct costs and the notes comment keep none: they count as seen through their work order. The surplus is marked doomed for
/// the Remove stage. Missing assignees and costs are staged in the book next to it (R15) and written by the Remove stage only when the guard
/// lets the kind through, so a held kind keeps CMX as it was; a missing notes comment is added at once (it never has a doomed twin). A cost a
/// person added or a tool charge is never touched, nor is a work order made in CMX.</item>
/// </list>
/// Per-record cost (0.40.0 lesson): the CMX rows are read untracked, at most <see cref="MirrorPage"/> keys or work orders a query, into
/// dictionaries; a row is tracked again only when it changes, and nothing scans the change tracker outside a save.
/// </summary>
static partial class WorkImport
{
    /// <summary>The most keys or work orders one query of the mirror lists (SQL Server takes at most 2,100 parameters).</summary>
    private const int MirrorPage = 1000;

    private static async Task MirrorDetailsAsync(DetailContext x)
    {
        await MirrorLabourAsync(x);
        await MirrorTasksAsync(x);
        await MirrorStatusAsync(x);
        await MirrorKeylessAsync(x);
    }

    /// <summary>The organization's rows of <typeparamref name="T"/> with these 4CSQL <paramref name="keys"/>, untracked, by key.</summary>
    private static async Task<Dictionary<string, T>> ByKeyAsync<T>(CmmsDbContext db, Guid tenantId, string[] keys, CancellationToken ct) where T : Entity, ILegacyKeyed =>
        (await db.Set<T>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => EF.Property<Guid>(r, nameof(ITenantOwned.TenantId)) == tenantId && keys.Contains(EF.Property<string>(r, nameof(ILegacyKeyed.LegacyRef))))
            .ToListAsync(ct))
        .GroupBy(r => r.LegacyRef!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private static async Task MirrorLabourAsync(DetailContext x)
    {
        var (db, tenantId, w, report, run, b, book, _, empByNo, _, _) = x;
        foreach (var l in w.Labor) book.Seen("Labour entry", $"labor:{l.WorkorderLaborID}"); // before any rule below leaves the row out
        var rows = w.Labor.DistinctBy(l => l.WorkorderLaborID)
            .Select(l => (Row: l, Wo: x.Wo(l.WorkorderNo), Employee: empByNo.GetValueOrDefault(K(l.EmployeeNo))))
            .Where(r => r.Wo is not null && r.Employee is not null).Select(r => (r.Row, Wo: r.Wo!, Employee: r.Employee!));
        foreach (var page in rows.Chunk(MirrorPage))
        {
            var have = await ByKeyAsync<WorkOrderLabor>(db, tenantId, page.Select(r => $"labor:{r.Row.WorkorderLaborID}").ToArray(), b.Token);
            foreach (var (l, wo, e) in page)
            {
                var key = $"labor:{l.WorkorderLaborID}";
                var (hours, overtime, rate) = LabourOf(l);
                var notes = LabourNotes(l);
                var day = Day(l.StartDate) ?? Day(l.LogDate);
                var at = Utc(l.LogDate) ?? Utc(l.StartDate);
                if (!have.TryGetValue(key, out var labor))
                {
                    labor = new WorkOrderLabor
                    {
                        TenantId = tenantId, WorkOrderId = wo.Id, EmployeeId = e.Id, WorkDate = day ?? DateOnly.FromDateTime(DateTime.UtcNow), Hours = hours,
                        OvertimeHours = overtime, Rate = rate, OvertimeRate = rate, Notes = notes, CreatedAt = at ?? DateTimeOffset.UtcNow, LegacyRef = key,
                    };
                    db.WorkOrderLabor.Add(labor);
                    report.Created("Labour entry");
                }
                // A date 4CSQL doesn't give keeps the one CMX has (it was the day of the first import).
                else if (labor.WorkOrderId != wo.Id || labor.EmployeeId != e.Id || labor.Hours != hours || labor.OvertimeHours != overtime || labor.Rate != rate
                         || labor.OvertimeRate != rate || labor.Notes != notes || (day is { } d && labor.WorkDate != d) || (at is { } t && labor.CreatedAt != t))
                {
                    b.Track(labor);
                    (labor.WorkOrderId, labor.EmployeeId, labor.Hours, labor.OvertimeHours, labor.Rate, labor.OvertimeRate, labor.Notes) = (wo.Id, e.Id, hours, overtime, rate, rate, notes);
                    labor.WorkDate = day ?? labor.WorkDate;
                    labor.CreatedAt = at ?? labor.CreatedAt;
                    report.Updated("Labour entry");
                }
                else continue;
                await b.ReleaseAsync(labor);
            }
        }
        run.Advance(w.Labor.Count);
    }

    private static async Task MirrorTasksAsync(DetailContext x)
    {
        var (db, tenantId, w, report, run, b, book, _, _, _, _) = x;
        foreach (var t in w.Tasks) book.Seen("Task", $"jobtask:{t.AutoId}");
        var rows = w.Tasks.GroupBy(t => K(t.WoNo), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Wo: x.Wo(g.Key), Rows: g)).Where(g => g.Wo is not null)
            .SelectMany(g => Ordered(g.Rows).Select(o => (o.Row, Wo: g.Wo!, o.Sequence)))
            .DistinctBy(t => t.Row.AutoId);
        foreach (var page in rows.Chunk(MirrorPage))
        {
            var have = await ByKeyAsync<WorkOrderTask>(db, tenantId, page.Select(t => $"jobtask:{t.Row.AutoId}").ToArray(), b.Token);
            foreach (var (t, wo, seq) in page)
            {
                var key = $"jobtask:{t.AutoId}";
                var text = Trunc(t.Details!.Trim(), 1000)!;
                var done = wo.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed;
                if (!have.TryGetValue(key, out var task))
                {
                    task = new WorkOrderTask { TenantId = tenantId, WorkOrderId = wo.Id, Sequence = seq, Description = text, IsDone = done, LegacyRef = key };
                    db.WorkOrderTasks.Add(task);
                    report.Created("Task");
                }
                else if (task.WorkOrderId != wo.Id || task.Sequence != seq || task.Description != text || task.IsDone != done)
                {
                    b.Track(task);
                    (task.WorkOrderId, task.Sequence, task.Description, task.IsDone) = (wo.Id, seq, text, done);
                    report.Updated("Task");
                }
                else continue;
                await b.ReleaseAsync(task);
            }
        }
        run.Advance(w.Tasks.Count);
    }

    private static async Task MirrorStatusAsync(DetailContext x)
    {
        var (db, tenantId, w, report, run, b, book, _, _, mapStatus, empName) = x;
        foreach (var s in w.StatusAudit) book.Seen("Status change", $"woaudit:{s.ID}");
        var rows = w.StatusAudit.GroupBy(s => K(s.WONo), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Wo: x.Wo(g.Key), Rows: g)).Where(g => g.Wo is not null)
            .SelectMany(g => History(g.Rows, mapStatus).Select(h => (Wo: g.Wo!, h.Row, h.From, h.To, h.Hold)))
            .DistinctBy(h => $"woaudit:{h.Row.ID}", StringComparer.OrdinalIgnoreCase);
        foreach (var page in rows.Chunk(MirrorPage))
        {
            var have = await ByKeyAsync<WorkOrderStatusChange>(db, tenantId, page.Select(h => $"woaudit:{h.Row.ID}").ToArray(), b.Token);
            foreach (var (wo, s, from, to, hold) in page)
            {
                var key = $"woaudit:{s.ID}";
                var at = Utc(s.DT) ?? wo.CreatedAt;
                var by = empName(s.EmpNo);
                if (!have.TryGetValue(key, out var change))
                {
                    change = new WorkOrderStatusChange { TenantId = tenantId, WorkOrderId = wo.Id, FromStatus = from, ToStatus = to, HoldReason = hold, ChangedAt = at,
                        ChangedByName = by, LegacyRef = key };
                    db.WorkOrderStatusChanges.Add(change);
                    report.Created("Status change");
                }
                else if (change.WorkOrderId != wo.Id || change.FromStatus != from || change.ToStatus != to || change.HoldReason != hold || change.ChangedAt != at
                         || change.ChangedByName != by)
                {
                    b.Track(change);
                    (change.WorkOrderId, change.FromStatus, change.ToStatus, change.HoldReason, change.ChangedAt, change.ChangedByName) = (wo.Id, from, to, hold, at, by);
                    report.Updated("Status change");
                }
                else continue;
                await b.ReleaseAsync(change);
            }
        }
        run.Advance(w.StatusAudit.Count);
    }

    /// <summary>
    /// The details without a 4CSQL key, for every work order from 4CSQL (a page of them at a time): one 4CSQL has deleted has none left, so
    /// all of its are doomed. Only CMX rows a pass can match with 4CSQL are counted (<see cref="MirrorBook.Managed"/>) and compared: every
    /// assignee and notes comment of such a work order, and its direct costs that no person and no tool checkout made.
    /// </summary>
    private static async Task MirrorKeylessAsync(DetailContext x)
    {
        var (db, tenantId, w, _, run, b, book, woByNo, empByNo, _, _) = x;
        var ct = b.Token;
        var ci = StringComparer.OrdinalIgnoreCase;
        foreach (var a in w.Assignments) book.Seen("Assignee", AssigneeRef(a));
        foreach (var d in w.Direct) book.Seen("Direct cost", DirectRef(d));
        var crews = w.Assignments.GroupBy(a => K(a.WorkorderNo), ci)
            .ToDictionary(g => g.Key, g => g.Select(a => empByNo.GetValueOrDefault(K(a.EmployeeNo))).OfType<Employee>().Select(e => e.Id).ToHashSet(), ci);
        var direct = w.Direct.GroupBy(d => K(d.WONo), ci).ToDictionary(g => g.Key, g => g.ToList(), ci);
        var notes = new Dictionary<string, string>(ci);
        foreach (var r in w.WorkOrders.Where(r => !string.IsNullOrWhiteSpace(r.Notes)))
        {
            book.Seen("Notes", NotesRef(r.WorkorderNo));
            notes.TryAdd(K(r.WorkorderNo), r.Notes!.Trim()); // the first row with notes, as an import takes it
        }

        foreach (var page in woByNo.Values.Where(wo => wo.LegacyRef is not null).Chunk(MirrorPage))
        {
            var ids = page.Select(wo => wo.Id).ToArray();
            var assignees = (await db.WorkOrderAssignees.IgnoreQueryFilters().AsNoTracking().Where(a => ids.Contains(a.WorkOrderId)).ToListAsync(ct)).ToLookup(a => a.WorkOrderId);
            var costs = (await db.WorkOrderCosts.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.TenantId == tenantId && ids.Contains(c.WorkOrderId) && c.CreatedById == null && c.ToolCheckoutId == null).ToListAsync(ct)).ToLookup(c => c.WorkOrderId);
            var comments = (await db.WorkOrderComments.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.TenantId == tenantId && ids.Contains(c.WorkOrderId) && c.UserName == NotesAuthor).ToListAsync(ct)).ToLookup(c => c.WorkOrderId);
            foreach (var wo in page)
            {
                MirrorAssignees(x, wo, crews.GetValueOrDefault(wo.Number) ?? [], [.. assignees[wo.Id]]);
                MirrorCosts(x, wo, direct.GetValueOrDefault(wo.Number) ?? [], [.. costs[wo.Id]]);
                await MirrorNotesAsync(x, wo, notes.GetValueOrDefault(wo.Number), [.. comments[wo.Id].OrderBy(c => c.CreatedAt)]);
            }
        }
        run.Advance(w.Assignments.Count + w.Direct.Count + w.WorkOrders.Count);
    }

    /// <summary>A work order's assignees: the employees 4CSQL assigns it to (those CMX has). The missing ones wait for the Remove stage (R15).</summary>
    private static void MirrorAssignees(DetailContext x, WorkOrder wo, HashSet<Guid> want, List<WorkOrderAssignee> have)
    {
        x.Book.Managed("Assignee", have.Count);
        foreach (var a in have.Where(a => !want.Contains(a.EmployeeId))) x.Book.Doomed("Assignee", a);
        var had = have.Select(a => a.EmployeeId).ToHashSet();
        var missing = want.Where(id => !had.Contains(id)).Select(id => new WorkOrderAssignee { WorkOrderId = wo.Id, EmployeeId = id }).ToList();
        if (missing.Count == 0) return;
        x.Book.Pending("Assignee", missing.Count, async () =>
        {
            foreach (var row in missing)
            {
                x.Db.WorkOrderAssignees.Add(row);
                x.Report.Created("Assignee");
                await x.B.ReleaseAsync(row);
            }
        });
    }

    /// <summary>
    /// A work order's direct costs against 4CSQL's set, as a multiset of date, description, quantity and unit cost (so the total too): a CMX
    /// row that matches a 4CSQL row stays, the CMX rows left over are doomed, and the 4CSQL rows left over wait for the Remove stage (R15),
    /// which adds them together, in one save. A 4CSQL row without a date matches a CMX row of any date, as CMX dated it when it came across.
    /// </summary>
    private static void MirrorCosts(DetailContext x, WorkOrder wo, List<LDirect> rows, List<WorkOrderCost> have)
    {
        x.Book.Managed("Direct cost", have.Count);
        var unmatched = new List<WorkOrderCost>(have);
        var missing = new List<WorkOrderCost>();
        foreach (var d in rows.OrderBy(d => Utc(d.Date) is null)) // the dated rows first: an undated one takes what they leave
        {
            var cost = CostOf(x.TenantId, wo.Id, d);
            var dated = Utc(d.Date) is not null;
            var quantity = Math.Round(cost.Quantity, 3, MidpointRounding.AwayFromZero); // as the database keeps it
            var match = unmatched.FindIndex(c => c.Description == cost.Description && c.Quantity == quantity && c.UnitCost == cost.UnitCost && (!dated || c.CreatedAt == cost.CreatedAt));
            if (match >= 0) unmatched.RemoveAt(match);
            else missing.Add(cost);
        }
        foreach (var c in unmatched) x.Book.Doomed("Direct cost", c);
        if (missing.Count == 0) return;
        x.Book.Pending("Direct cost", missing.Count, async () =>
        {
            await x.B.StartGroupAsync(missing.Count, "Direct costs of one work order");
            foreach (var cost in missing)
            {
                x.Db.WorkOrderCosts.Add(cost);
                x.Report.Created("Direct cost");
                await x.B.ReleaseAsync(cost);
            }
            await x.B.EndGroupAsync();
        });
    }

    /// <summary>A work order's "4CSQL notes" comment: its text follows 4CSQL's notes, and it goes when they are empty.</summary>
    private static async Task MirrorNotesAsync(DetailContext x, WorkOrder wo, string? body, List<WorkOrderComment> have)
    {
        x.Book.Managed("Notes", have.Count);
        var keep = body is null ? null : have.FirstOrDefault();
        foreach (var c in have.Where(c => c != keep)) x.Book.Doomed("Notes", c);
        if (body is null) return;
        if (keep is null)
        {
            keep = new WorkOrderComment { TenantId = x.TenantId, WorkOrderId = wo.Id, Body = body, UserName = NotesAuthor, CreatedAt = wo.CreatedAt };
            x.Db.WorkOrderComments.Add(keep);
            x.Report.Created("Notes");
        }
        else if (keep.Body != body)
        {
            x.B.Track(keep);
            keep.Body = body;
            x.Report.Updated("Notes");
        }
        else return;
        await x.B.ReleaseAsync(keep);
    }
}
