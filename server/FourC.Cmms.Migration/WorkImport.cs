using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>Imports trades, failure codes, employees, work requests and work orders (with assignees, labour,
/// direct costs, job tasks, notes and status history). Idempotent by LegacyRef / record number; a work order's details by their 4CSQL keys.
/// Runs in the "People and requests" stage, and starts "Work orders" and "Work order details". A mirror sync's details follow 4CSQL
/// (WorkDetailMirror.cs).</summary>
static partial class WorkImport
{
    /// <summary>The author of a work order's 4CSQL notes (one comment per work order): a work order with a comment of theirs has its notes.</summary>
    private const string NotesAuthor = "4CSQL notes";

    private static string K(string? s) => (s ?? "").Trim();
    private static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
    private static DateTimeOffset? Utc(DateTime? d) => d is { Year: > 1900 } v ? new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)) : null;
    private static DateOnly? Day(DateTime? d) => d is { Year: > 1900 } v ? DateOnly.FromDateTime(v) : null;
    private static decimal Dec(double? v) => v is null || double.IsNaN(v.Value) || double.IsInfinity(v.Value) ? 0 : Math.Round((decimal)v.Value, 2);

    /// <summary>What the detail passes need from the work order pass.</summary>
    private sealed record DetailContext(CmmsDbContext Db, Guid TenantId, LegacyWork W, LegacyReport Report, ImportProgress Run, ImportBatcher B, MirrorBook Book,
        IReadOnlyDictionary<string, WorkOrder> WoByNo, IReadOnlyDictionary<string, Employee> EmpByNo,
        Func<int?, (WorkOrderStatus, HoldReason?)> MapStatus, Func<string?, string?> EmpName)
    {
        /// <summary>The work order with this 4CSQL number, if it came from 4CSQL (a work order made in CMX never gets 4CSQL details).</summary>
        public WorkOrder? Wo(string? no) => !string.IsNullOrWhiteSpace(no) && WoByNo.TryGetValue(K(no), out var x) && x.LegacyRef is not null ? x : null;
    }

    /// <summary>
    /// A 4CSQL labour row's hours and rate: overtime is the sum of its four kinds, the normal hours are the salary hours (else the total less the
    /// overtime), and one rate for both keeps the legacy labour cost.
    /// </summary>
    private static (decimal Hours, decimal Overtime, decimal Rate) LabourOf(LLabor l)
    {
        var overtime = Dec(l.OverTime1) + Dec(l.OverTime2) + Dec(l.OverTime3) + Dec(l.OverTime4);
        var normal = l.SalaryHours is > 0 ? Dec(l.SalaryHours) : Math.Max(Dec(l.TotHour) - overtime, 0);
        var total = normal + overtime;
        return (normal, overtime, total > 0 ? Math.Round(Dec(l.TotCost) / total, 2) : 0);
    }

    // The refs a mirror counts the 4CSQL rows of the keyless details by (MirrorBook.SourceCount): their CMX rows keep no key.
    private static string AssigneeRef(LAssign a) => $"assign:{K(a.WorkorderNo)}|{K(a.EmployeeNo)}";
    private static string DirectRef(LDirect d) => $"direct:{d.DirectID}";
    private static string NotesRef(string? workOrderNo) => $"notes:{K(workOrderNo)}";

    private static string? LabourNotes(LLabor l) => Trunc(l.Comment?.Trim(), 2000) is { Length: > 0 } c ? c : null;

    /// <summary>The CMX direct cost of a 4CSQL direct issue row (a row without a date is dated now).</summary>
    private static WorkOrderCost CostOf(Guid tenantId, Guid workOrderId, LDirect d) => new()
    {
        TenantId = tenantId, WorkOrderId = workOrderId, Description = Trunc(string.IsNullOrWhiteSpace(d.StockDesc) ? "Direct issue" : d.StockDesc.Trim(), 500)!,
        Quantity = d.Qty is > 0 ? (decimal)d.Qty.Value : 1, UnitCost = Math.Max(Dec(d.Price), 0), Vendor = Trunc(d.supplier?.Trim(), 200),
        Reference = Trunc(new[] { d.PRNo, d.invoicenumber }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim(), 100), CreatedAt = Utc(d.Date) ?? DateTimeOffset.UtcNow,
    };

    /// <summary>A work order's job tasks with a text, in order, each with its place in the work order's list.</summary>
    private static IEnumerable<(LJobTask Row, int Sequence)> Ordered(IEnumerable<LJobTask> rows) =>
        rows.OrderBy(t => t.SeqId).ThenBy(t => t.AutoId).Where(t => !string.IsNullOrWhiteSpace(t.Details)).Select((t, i) => (t, i + 1));

    /// <summary>
    /// A work order's 4CSQL status rows in order, each with the status it changed from. A row repeating the status before it is no change;
    /// the history as a whole decides each change's "from".
    /// </summary>
    private static IEnumerable<(LStatusAudit Row, WorkOrderStatus? From, WorkOrderStatus To, HoldReason? Hold)> History(IEnumerable<LStatusAudit> rows,
        Func<int?, (WorkOrderStatus, HoldReason?)> mapStatus)
    {
        WorkOrderStatus? prev = null;
        foreach (var s in rows.OrderBy(s => s.DT).ThenBy(s => s.ID))
        {
            var (st, hr) = mapStatus(s.WOStatus);
            if (prev == st) continue;
            yield return (s, prev, st, hr);
            prev = st;
        }
    }

    /// <summary>
    /// The CMX status (and hold reason) a 4CSQL work order status maps to, by the status's description. The work order pass maps with it, and the
    /// run's comparison counts the open 4CSQL work orders with it (Task 7).
    /// </summary>
    internal static (WorkOrderStatus, HoldReason?) MapStatusOf(LegacyWork w, int? id)
    {
        var n = (id is { } i ? w.Statuses.GetValueOrDefault(i) : null)?.ToLowerInvariant() ?? "";
        if (n.Contains("cancel")) return (WorkOrderStatus.Cancelled, null);
        if (n.Contains("close")) return (WorkOrderStatus.Closed, null);
        if (n.Contains("complete")) return (WorkOrderStatus.Completed, null);
        if (n.Contains("part")) return (WorkOrderStatus.OnHold, HoldReason.WaitingForParts);
        if (n.Contains("approv")) return (WorkOrderStatus.OnHold, HoldReason.WaitingForApproval);
        if (n.Contains("access")) return (WorkOrderStatus.OnHold, HoldReason.WaitingForAccess);
        if (n.Contains("contract")) return (WorkOrderStatus.OnHold, HoldReason.WaitingForContractor);
        if (n.Contains("wait") || n.Contains("hold")) return (WorkOrderStatus.OnHold, HoldReason.Other);
        if (n.Contains("progress") || n.Contains("acknowledg") || n.Contains("start")) return (WorkOrderStatus.InProgress, null);
        return (WorkOrderStatus.Open, null);
    }

    public static async Task RunAsync(CmmsDbContext db, Guid tenantId, LegacyWork w, LegacyReport report, ImportProgress run, ImportBatcher b, MirrorBook book,
        Func<string?, Site> siteFor, IReadOnlyDictionary<string, Location> locByCode, IReadOnlyDictionary<string, Asset> assetByNumber)
    {
        var ct = b.Token;
        var ci = StringComparer.OrdinalIgnoreCase;

        run.Expect(w.Employees.Count + w.Requests.Count);

        // ---------- Trades & failure codes ----------
        var trades = await db.Trades.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && !t.IsDeleted).ToListAsync(ct);
        var tradeById = new Dictionary<int, Trade>();
        foreach (var (id, read) in w.Trades)
        {
            book.Seen("Trade", $"trade:{id}");
            if (read is not { } name) continue; // a trade without a name is not imported, as before
            var t = trades.FirstOrDefault(x => x.LegacyRef == $"trade:{id}") ?? trades.FirstOrDefault(x => ci.Equals(x.Name, name));
            if (t is null)
            {
                var code = new string(name.ToUpperInvariant().Where(char.IsLetterOrDigit).Take(10).ToArray());
                if (code.Length == 0 || trades.Any(x => ci.Equals(x.Code, code))) code = $"T{id}";
                t = new Trade { Code = code, Name = Trunc(name, 200)! };
                db.Trades.Add(t); trades.Add(t); report.Created("Trade");
            }
            else report.Updated("Trade");
            t.LegacyRef = $"trade:{id}";
            tradeById[id] = t;
            await b.KeepAsync();
        }
        var codes = await db.FailureCodes.IgnoreQueryFilters().Where(f => f.TenantId == tenantId && !f.IsDeleted).ToListAsync(ct);
        var failureByCode = new Dictionary<string, FailureCode>(ci);
        foreach (var f in codes) failureByCode.TryAdd(f.Code, f);
        foreach (var f in w.FailureCodes.Where(f => !string.IsNullOrWhiteSpace(f.FailureCauseCode)))
        {
            var code = Trunc(K(f.FailureCauseCode), 50)!;
            book.Seen("Failure code", $"failure:{code}");
            if (!failureByCode.TryGetValue(code, out var fc)) { fc = new FailureCode { Code = code, Name = "" }; db.FailureCodes.Add(fc); failureByCode[code] = fc; report.Created("Failure code"); }
            else report.Updated("Failure code");
            fc.Name = Trunc(string.IsNullOrWhiteSpace(f.FailureCauseDescription) ? code : f.FailureCauseDescription.Trim(), 200)!;
            fc.IsActive = f.IsActive ?? true; fc.LegacyRef = $"failure:{code}";
            await b.KeepAsync();
        }
        await b.FlushAsync();

        // ---------- Employees (workforce records; logins are not migrated) ----------
        var emps = await db.Employees.IgnoreQueryFilters().Where(e => e.TenantId == tenantId && !e.IsDeleted).ToListAsync(ct);
        var empByNo = new Dictionary<string, Employee>(ci);
        foreach (var e in emps) empByNo.TryAdd(e.Code, e);
        foreach (var e in w.Employees)
        {
            run.Advance();
            if (string.IsNullOrWhiteSpace(e.EmployeeNO)) continue;
            book.Seen("Employee", $"employee:{Trunc(K(e.EmployeeNO), 50)}"); // R18: a row without a key is not seen
            var code = Trunc(K(e.EmployeeNO), 50)!;
            if (!empByNo.TryGetValue(code, out var emp)) { emp = new Employee { Code = code, FullName = "" }; db.Employees.Add(emp); empByNo[code] = emp; report.Created("Employee"); }
            else report.Updated("Employee");
            emp.LegacyRef = $"employee:{code}";
            emp.FullName = Trunc(string.IsNullOrWhiteSpace(e.FirstName) ? code : e.FirstName.Trim(), 200)!;
            emp.JobTitle = Trunc(e.Positions?.Trim(), 200);
            emp.Email = Trunc(e.Email?.Trim() is { Length: > 0 } em && em.Contains('@') ? em : null, 256);
            emp.Phone = Trunc((e.HandPhone ?? e.WorkPhone)?.Trim(), 50);
            emp.HourlyRate = e.HourlySalary is > 0 ? Dec(e.HourlySalary) : null;
            emp.OvertimeRate = e.OverTime1 is > 0 ? Dec(e.OverTime1) : null;
            emp.TradeIds = e.WorkTrade is { } wt && tradeById.TryGetValue(wt, out var tr) ? [tr.Id] : [];
            emp.SiteIds = e.Central == 1 || string.IsNullOrWhiteSpace(e.SiteCode) ? [] : [siteFor(e.SiteCode).Id];
            emp.IsContractor = e.IsInternal == false;
            await b.KeepAsync();
        }
        await b.FlushAsync();
        string? EmpName(string? no) => string.IsNullOrWhiteSpace(no) ? null : empByNo.TryGetValue(K(no), out var e) ? e.FullName : K(no);

        // ---------- Lookup mapping by description (works for customer-specific additions too) ----------
        WorkType MapType(int? id)
        {
            var n = (id is { } i ? w.WorkTypes.GetValueOrDefault(i) : null)?.ToLowerInvariant() ?? "";
            return n.Contains("prevent") ? WorkType.Preventive : n.Contains("breakdown") ? WorkType.Breakdown : n.Contains("inspect") ? WorkType.Inspection
                : n.Contains("predict") ? WorkType.Predictive : n.Contains("project") ? WorkType.Project : n.Contains("safety") ? WorkType.Safety
                : n.Contains("correct") || n.Length == 0 ? WorkType.Corrective : WorkType.Other;
        }
        WorkPriority MapPriority(int? id)
        {
            var n = (id is { } i ? w.Priorities.GetValueOrDefault(i) : null)?.ToLowerInvariant() ?? "";
            return n.Contains("emergen") ? WorkPriority.Urgent : n.Contains("urgent") || n.Contains("safety") || n.Contains("high") ? WorkPriority.High
                : n.Contains("routine") || n.Contains("low") ? WorkPriority.Low : WorkPriority.Medium;
        }
        (WorkOrderStatus, HoldReason?) MapStatus(int? id) => MapStatusOf(w, id);
        static (string Title, string? Description) Split(string? text, string fallback)
        {
            var t = (text ?? "").Trim();
            if (t.Length == 0) return (fallback, null);
            var first = t.Split('\n')[0].Trim();
            var title = first.Length > 300 ? first[..297] + "…" : first;
            return (title, t == first && first.Length <= 300 ? null : Trunc(t, 8000));
        }
        (Site site, Guid? loc, Guid? asset) Place(string? siteCode, string? locNo, string? assetNo)
        {
            var asset = !string.IsNullOrWhiteSpace(assetNo) && assetByNumber.TryGetValue(K(assetNo), out var a) ? a : null;
            var loc = !string.IsNullOrWhiteSpace(locNo) && locByCode.TryGetValue(K(locNo), out var l) ? l : null;
            var site = siteFor(siteCode);
            if (asset is not null && asset.SiteId != site.Id && string.IsNullOrWhiteSpace(siteCode)) site = siteFor(null);
            // Keep the record consistent: location and asset must belong to the chosen site.
            Guid? locId = loc is not null && loc.SiteId == site.Id ? loc.Id : asset is not null && asset.SiteId == site.Id ? asset.LocationId : null;
            Guid? assetId = asset is not null && asset.SiteId == site.Id ? asset.Id : null;
            return (site, locId, assetId);
        }

        // A MEG-sized database (290,000 work orders, a million child rows) must not sit in the change tracker: the records already
        // there are read untracked and tracked again only when changed, and every batch is let go once saved (ImportBatcher).

        // ---------- Work requests ----------
        // Before the work orders. A request raised into a work order is linked to it once the work orders are saved (below).
        var existing = await db.WorkOrders.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenantId && !x.IsDeleted).ToDictionaryAsync(x => x.Number, ci, ct);
        var woNumbers = new HashSet<string>(existing.Keys, ci);
        foreach (var r in w.WorkOrders.Where(r => !string.IsNullOrWhiteSpace(r.WorkorderNo))) woNumbers.Add(Trunc(K(r.WorkorderNo), 50)!);
        var requests = await db.WorkRequests.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenantId && !x.IsDeleted).ToDictionaryAsync(x => x.Number, ci, ct);
        var raised = new List<(WorkRequest Request, string WorkOrderNo)>();
        foreach (var r in w.Requests)
        {
            run.Advance();
            if (string.IsNullOrWhiteSpace(r.RequestNo)) continue;
            book.Seen("Work request", $"wr:{Trunc(K(r.RequestNo), 50)}"); // R18
            var number = Trunc(K(r.RequestNo), 50)!;
            var newRequest = !requests.TryGetValue(number, out var wr);
            if (newRequest) { wr = new WorkRequest { Number = number, Title = "" }; db.WorkRequests.Add(wr); requests[number] = wr; report.Created("Work request"); }
            else { b.Track(wr!); report.Updated("Work request"); }
            var requiredBefore = wr!.RequiredBy;
            var (title, desc) = Split(r.ProblemDesc, number);
            var (site, loc, asset) = Place(r.SiteCode, r.LocationNo, r.AssetNo);
            var linked = !string.IsNullOrWhiteSpace(r.WorkorderNo) && woNumbers.Contains(K(r.WorkorderNo)) ? K(r.WorkorderNo) : null;
            var st = (r.RequestStatus is { } rs ? w.RequestStatuses.GetValueOrDefault(rs) : null)?.ToLowerInvariant() ?? "";
            wr.LegacyRef = $"wr:{number}"; wr.Title = title; wr.Description = desc ?? (r.Remarks?.Trim() is { Length: > 0 } rm ? rm : null);
            wr.SiteId = site.Id; wr.LocationId = loc; wr.AssetId = asset; wr.Type = MapType(r.WorkType); wr.Priority = MapPriority(r.WorkPriority);
            wr.Status = st.Contains("cancel") ? WorkRequestStatus.Cancelled : linked is not null || st.Contains("raised") || st.Contains("close") ? WorkRequestStatus.Approved : WorkRequestStatus.New;
            if (linked is null) wr.WorkOrderId = null; else raised.Add((wr, linked));
            wr.RequiredBy = Day(r.RequiredDate); wr.CreatedAt = Utc(r.ReceivedDate) ?? wr.CreatedAt;
            // Only a due date that this run changes loses its due time (DueBackfill gives the new date its due time after the import). One that
            // stays is left alone, so a sync with nothing changed in 4CSQL changes nothing here (RD-F2); a due time still empty stays for the backfill.
            if (newRequest || wr.RequiredBy != requiredBefore) { wr.DueAt = null; wr.DueFromTarget = false; }
            wr.RequesterName = Trunc((r.requestby?.Trim() is { Length: > 0 } rb ? rb : null) ?? EmpName(r.EmployeeNo), 200);
            wr.RequesterPhone = Trunc(r.telno?.Trim() is { Length: > 0 } tel ? tel : null, 50);
            await b.ReleaseAsync(wr);
        }
        await b.EndAsync();

        // ---------- Work orders ----------
        run.Start("Work orders", w.WorkOrders.Count);
        var woByNo = new Dictionary<string, WorkOrder>(existing, ci);
        var n = 0;
        foreach (var r in w.WorkOrders)
        {
            run.Advance();
            if (string.IsNullOrWhiteSpace(r.WorkorderNo)) continue;
            book.Seen("Work order", $"wo:{Trunc(K(r.WorkorderNo), 50)}"); // R18
            var number = Trunc(K(r.WorkorderNo), 50)!;
            var newOrder = !woByNo.TryGetValue(number, out var wo);
            if (newOrder) { wo = new WorkOrder { Number = number, Title = "" }; db.WorkOrders.Add(wo); woByNo[number] = wo; report.Created("Work order"); }
            else { b.Track(wo!); report.Updated("Work order"); }
            var dueBefore = wo!.DueDate;
            var (title, desc) = Split(r.ProblemDescription, number);
            var (site, loc, asset) = Place(r.SiteCode, r.LocationNo, r.AssetNo);
            var (status, hold) = MapStatus(r.WorkStatus);
            wo.LegacyRef = $"wo:{number}"; wo.Title = title; wo.Description = desc; wo.Type = MapType(r.WorkType); wo.Priority = MapPriority(r.WorkPriority);
            wo.Status = status; wo.HoldReason = hold; wo.SiteId = site.Id; wo.LocationId = loc; wo.AssetId = asset;
            wo.TradeId = r.WOTrade is { } t && tradeById.TryGetValue(t, out var trd) ? trd.Id : null;
            wo.FailureCodeId = !string.IsNullOrWhiteSpace(r.FailureCauseCode) && failureByCode.TryGetValue(K(r.FailureCauseCode), out var fc) ? fc.Id : null;
            wo.CreatedAt = Utc(r.DateReceived) ?? wo.CreatedAt;
            wo.DueDate = Day(r.DateRequired); wo.PlannedStart = Day(r.EstDateStart);
            // As for requests above: only a due date that this run changes loses its due time (RD-F2).
            if (newOrder || wo.DueDate != dueBefore) { wo.DueAt = null; wo.DueFromTarget = false; }
            wo.EstimatedHours = r.EstDuration is > 0 and < 100000 ? Dec(r.EstDuration) : null;
            wo.StartedAt = Utc(r.ActDateStart);
            wo.CompletedAt = status is WorkOrderStatus.Completed or WorkOrderStatus.Closed ? Utc(r.ActDateEnd) ?? Utc(r.ActDateStart) : null;
            wo.ClosedAt = status == WorkOrderStatus.Closed ? wo.CompletedAt : null;
            wo.CompletionNotes = Trunc(r.ActionTaken?.Trim(), 8000) is { Length: > 0 } at ? at : null;
            wo.CauseNotes = Trunc(r.CauseDescription?.Trim(), 8000) is { Length: > 0 } cd ? cd : null;
            wo.PreventionNotes = Trunc(r.PreventionTaken?.Trim(), 8000) is { Length: > 0 } pt ? pt : null;
            wo.AssetWasDown = r.DownTime is > 0; wo.DowntimeHours = r.DownTime is > 0 and < 100000 ? Dec(r.DownTime) : null;
            wo.RequestedBy = Trunc((r.requestby?.Trim() is { Length: > 0 } rb ? rb : null) ?? EmpName(r.RequestorNo) ?? EmpName(r.EmployeeNo), 200);
            if (++n % 10000 == 0) run.Log($"  … {n} work orders");
            await b.ReleaseAsync(wo);
        }
        await b.EndAsync();

        // ---------- Work order details ----------
        run.Start("Work order details", w.Assignments.Count + w.Labor.Count + w.Direct.Count + w.Tasks.Count + w.WorkOrders.Count + w.StatusAudit.Count + raised.Count);
        var details = new DetailContext(db, tenantId, w, report, run, b, book, woByNo, empByNo, MapStatus, EmpName);
        if (book.Mirror) await MirrorDetailsAsync(details);
        else await AddDetailsAsync(details);
        await b.FlushAsync();

        // ---------- Requests raised into work orders: both exist now, so link them both ways ----------
        foreach (var (wr, no) in raised)
        {
            run.Advance();
            var wo = woByNo[no];
            if (wr.WorkOrderId != wo.Id) { b.Track(wr); wr.WorkOrderId = wo.Id; await b.ReleaseAsync(wr); }
            if (wo.WorkRequestId is null) { b.Track(wo); wo.WorkRequestId = wr.Id; await b.ReleaseAsync(wo); } // the first request that raised it
        }
        await b.EndAsync();
    }

    /// <summary>
    /// Adds each detail a work order from 4CSQL doesn't have yet, found by its 4CSQL key (0.29.7): a run stopped part-way and run again ends
    /// as one clean run would, and a run with the same backup adds nothing. A detail already there is neither created nor updated.
    /// </summary>
    private static async Task AddDetailsAsync(DetailContext ctx)
    {
        var (db, tenantId, w, report, run, b, book, _, empByNo, MapStatus, EmpName) = ctx;
        var ct = b.Token;
        var ci = StringComparer.OrdinalIgnoreCase;
        WorkOrder? Wo(string? no) => ctx.Wo(no);
        async Task<HashSet<string>> KeysAsync(IQueryable<string> keys) => (await keys.ToListAsync(ct)).ToHashSet(ci);
        var assigned = (await (from a in db.WorkOrderAssignees.IgnoreQueryFilters() join o in db.WorkOrders.IgnoreQueryFilters() on a.WorkOrderId equals o.Id
                               where o.TenantId == tenantId select new { a.WorkOrderId, a.EmployeeId }).ToListAsync(ct)).Select(a => (a.WorkOrderId, a.EmployeeId)).ToHashSet();
        var labourKeys = await KeysAsync(db.WorkOrderLabor.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.LegacyRef != null).Select(x => x.LegacyRef!));
        var taskKeys = await KeysAsync(db.WorkOrderTasks.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.LegacyRef != null && x.LegacyRef.StartsWith("jobtask:")).Select(x => x.LegacyRef!));
        var statusKeys = await KeysAsync(db.WorkOrderStatusChanges.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.LegacyRef != null).Select(x => x.LegacyRef!));
        var noted = (await db.WorkOrderComments.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.UserName == NotesAuthor).Select(x => x.WorkOrderId).ToListAsync(ct)).ToHashSet();
        var costed = (await db.WorkOrderCosts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.WorkOrderId).Distinct().ToListAsync(ct)).ToHashSet();

        foreach (var a in w.Assignments) // an assignee is the work order and the employee
        {
            run.Advance();
            book.Seen("Assignee", AssigneeRef(a));
            if (Wo(a.WorkorderNo) is { } wo && empByNo.TryGetValue(K(a.EmployeeNo), out var e) && assigned.Add((wo.Id, e.Id)))
            {
                var row = new WorkOrderAssignee { WorkOrderId = wo.Id, EmployeeId = e.Id };
                db.WorkOrderAssignees.Add(row); report.Created("Assignee");
                await b.ReleaseAsync(row);
            }
        }
        foreach (var l in w.Labor)
        {
            run.Advance();
            book.Seen("Labour entry", $"labor:{l.WorkorderLaborID}");
            if (Wo(l.WorkorderNo) is not { } wo || !empByNo.TryGetValue(K(l.EmployeeNo), out var e) || !labourKeys.Add($"labor:{l.WorkorderLaborID}")) continue;
            var (hours, overtime, rate) = LabourOf(l);
            var labor = new WorkOrderLabor
            {
                TenantId = tenantId, WorkOrderId = wo.Id, EmployeeId = e.Id, WorkDate = Day(l.StartDate) ?? Day(l.LogDate) ?? DateOnly.FromDateTime(DateTime.UtcNow),
                Hours = hours, OvertimeHours = overtime, Rate = rate, OvertimeRate = rate, Notes = LabourNotes(l), // one rate preserves the legacy labour cost
                CreatedAt = Utc(l.LogDate) ?? Utc(l.StartDate) ?? DateTimeOffset.UtcNow, LegacyRef = $"labor:{l.WorkorderLaborID}",
            };
            db.WorkOrderLabor.Add(labor);
            report.Created("Labour entry");
            await b.ReleaseAsync(labor);
        }
        // A work order's direct costs have no key a cost can keep, so they come across together, in one save: a work order with a cost has them.
        foreach (var g in w.Direct.GroupBy(d => K(d.WONo), ci))
        {
            run.Advance(g.Count());
            foreach (var d in g) book.Seen("Direct cost", DirectRef(d));
            if (Wo(g.Key) is not { } wo || !costed.Add(wo.Id)) continue;
            await b.StartGroupAsync(g.Count(), "Direct costs of one work order");
            foreach (var d in g)
            {
                var cost = CostOf(tenantId, wo.Id, d);
                db.WorkOrderCosts.Add(cost);
                report.Created("Direct cost");
                await b.ReleaseAsync(cost);
            }
            await b.EndGroupAsync();
        }
        foreach (var g in w.Tasks.GroupBy(t => K(t.WoNo), ci))
        {
            run.Advance(g.Count());
            foreach (var t in g) book.Seen("Task", $"jobtask:{t.AutoId}");
            if (Wo(g.Key) is not { } wo) continue;
            foreach (var (t, seq) in Ordered(g)) // seq: its place in the work order's list, whether or not it is already there
            {
                var key = $"jobtask:{t.AutoId}";
                if (!taskKeys.Add(key)) continue;
                var task = new WorkOrderTask { TenantId = tenantId, WorkOrderId = wo.Id, Sequence = seq, Description = Trunc(t.Details!.Trim(), 1000)!,
                    IsDone = wo.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed, LegacyRef = key };
                db.WorkOrderTasks.Add(task);
                report.Created("Task");
                await b.ReleaseAsync(task);
            }
        }
        foreach (var r in w.WorkOrders) // one comment per work order, by the notes' author
        {
            run.Advance();
            if (!string.IsNullOrWhiteSpace(r.Notes)) book.Seen("Notes", NotesRef(r.WorkorderNo));
            if (Wo(r.WorkorderNo) is { } wo && !string.IsNullOrWhiteSpace(r.Notes) && noted.Add(wo.Id))
            {
                var c = new WorkOrderComment { TenantId = tenantId, WorkOrderId = wo.Id, Body = r.Notes.Trim(), UserName = NotesAuthor, CreatedAt = wo.CreatedAt };
                db.WorkOrderComments.Add(c);
                await b.ReleaseAsync(c);
            }
        }
        foreach (var g in w.StatusAudit.GroupBy(s => K(s.WONo), ci))
        {
            run.Advance(g.Count());
            foreach (var s in g) book.Seen("Status change", $"woaudit:{s.ID}");
            if (Wo(g.Key) is not { } wo) continue;
            foreach (var (s, from, st, hr) in History(g, MapStatus)) // whether or not the change is already there
            {
                var key = $"woaudit:{s.ID}";
                if (!statusKeys.Add(key)) continue;
                var change = new WorkOrderStatusChange { TenantId = tenantId, WorkOrderId = wo.Id, FromStatus = from, ToStatus = st, HoldReason = hr,
                    ChangedAt = Utc(s.DT) ?? wo.CreatedAt, ChangedByName = EmpName(s.EmpNo), LegacyRef = key };
                db.WorkOrderStatusChanges.Add(change);
                report.Created("Status change");
                await b.ReleaseAsync(change);
            }
        }
    }
}
