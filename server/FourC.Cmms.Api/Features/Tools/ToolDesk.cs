using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Tools;

/// <summary>
/// A tool back from a job (0.41.0), returned or lost: the hours charged at the checkout's rate and the charge it wrote on the job (none when the work was
/// closed, or 0 hours). <c>RowVersion</c> is for changing the return.
/// </summary>
public sealed record ReturnedTool(Guid CheckoutId, Guid UnitId, string UnitNumber, string PartName, string? EmployeeName, DateTimeOffset OutAt, DateTimeOffset? ReturnedAt,
    DateTimeOffset? LostAt, decimal? Hours, decimal Rate, decimal? Charge, string RowVersion);

/// <summary>A tool going out: to a person, a job or both; due back left out = 23:59 of the day it goes out (organization zone).</summary>
public sealed record CheckoutInput(Guid? EmployeeId, Guid? WorkOrderId, DateTimeOffset? DueBackAt, string? Notes);

/// <summary>A tool coming back (or lost): hours left out = the default; <c>RowVersion</c> is the one the screen showed (left out = no check).</summary>
public sealed record ReturnInput(decimal? Hours, string? Notes, string? RowVersion);

/// <summary>The hours of a return changed afterwards; the charge follows.</summary>
public sealed record ChangeReturnInput(decimal Hours, string? RowVersion);

/// <summary>A closed checkout, its charge on the work order (none for a person-only checkout, 0 hours or closed work) and a note for the person.</summary>
public sealed record ReturnOutcome(ToolCheckout Checkout, WorkOrderCost? Charge, string? Note);

/// <summary>A tool the phone's person has out (0.41.0).</summary>
public sealed record MyTool(Guid CheckoutId, Guid UnitId, string UnitNumber, string PartName, Guid? WorkOrderId, string? WorkOrderNumber, DateTimeOffset OutAt,
    DateTimeOffset DueBackAt, bool Overdue);

/// <summary>A tool out on a job (0.41.0).</summary>
public sealed record JobTool(Guid WorkOrderId, Guid CheckoutId, Guid UnitId, string UnitNumber, string PartName, string? EmployeeName, DateTimeOffset OutAt, DateTimeOffset DueBackAt);

/// <summary>
/// The checkout was already closed (returned or lost) by someone else: 409 on the web ("This tool was already returned by {0} at {1}. Reload to see it.");
/// the phone answers done with "Already returned by {0} at {1}.", because the tool is back either way.
/// </summary>
public sealed class ToolReturnedException(string by, string at) : DomainException(string.Format(ToolRules.ReturnedConflict, by, at), 409)
{
    public string By { get; } = by;
    public string At { get; } = at;
}

/// <summary>
/// Tools (0.41.0): checkout, return, mark lost and the change of a return's hours, for the web and the phone. A checkout moves no stock and leaves the unit in its
/// store; a return of a job checkout writes one <see cref="WorkOrderCost"/> at the rate the tool went out with. Each move saves on its own and turns the races it
/// can lose into plain answers (F3): a second open checkout of a unit (the filtered unique index) into "Already checked out", and a return or loss that
/// someone else's return beat into <see cref="ToolReturnedException"/>. Every other save error propagates. Callers don't save again.
/// </summary>
public static class ToolDesk
{
    public const string OpenPerUnit = "UX_ToolCheckouts_OpenPerUnit";
    public const int MaxNotes = 300;

    // ---------------- Checkout ----------------

    /// <summary>Checks a tool unit out of its crib at <paramref name="at"/> (the phone's queued time, else now). Saves.</summary>
    public static async Task<ToolCheckout> CheckOutAsync(CmmsDbContext db, ITenantContext ctx, Guid unitId, CheckoutInput input, DateTimeOffset at, CancellationToken ct)
    {
        var unit = await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == unitId && a.PartId != null, ct) ?? throw new DomainException("This unit no longer exists.");
        var part = await db.Parts.AsNoTracking().Where(p => p.Id == unit.PartId).Select(p => new { p.IsTool, p.ToolRate }).FirstAsync(ct);
        if (!part.IsTool) throw new DomainException(ToolRules.NotATool);
        // Out already (a second offline checkout of the same unit too): who has it and since when.
        if (await OpenOfUnitAsync(db, unitId, ct) is { } open) throw await AlreadyOutAsync(db, open, ct);
        if (UnitRules.StateOf(unit) != UnitState.InStore || unit.StoreId is not { } storeId) throw new DomainException(ToolRules.NotInCrib);
        if (input.EmployeeId is null && input.WorkOrderId is null) throw new DomainException(ToolRules.NeedTarget);
        var siteId = await db.Stores.AllSites().AsNoTracking().Where(s => s.Id == storeId).Select(s => s.SiteId).FirstAsync(ct);
        if (input.EmployeeId is { } employeeId && !await db.Employees.AnyAsync(e => e.Id == employeeId && e.IsActive, ct))
            throw new DomainException("Choose an active person.");
        if (input.WorkOrderId is { } workOrderId)
        {
            var wo = await db.WorkOrders.AsNoTracking().Where(w => w.Id == workOrderId).Select(w => new { w.SiteId, w.Status }).FirstOrDefaultAsync(ct)
                     ?? throw new DomainException("This work order no longer exists.");
            if (wo.SiteId != siteId) throw new DomainException(ToolRules.WrongSite);
            if (wo.Status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled) throw new DomainException(ToolRules.JobClosed);
        }
        var (dueBack, dueProblem) = ToolRules.DueBack(at, input.DueBackAt, await ZoneAsync(db, ct));
        if (dueProblem is not null) throw new DomainException(dueProblem);
        var notes = input.Notes.Clean();
        var v = new Validator().MaxLength("notes", notes, "Notes", MaxNotes);
        if (!v.IsValid) throw new DomainException(v.Messages.First());

        var checkout = new ToolCheckout
        {
            UnitId = unitId, PartId = unit.PartId!.Value, StoreId = storeId, SiteId = siteId, EmployeeId = input.EmployeeId, WorkOrderId = input.WorkOrderId,
            OutAt = at, OutById = ctx.UserId, OutByName = Cut(ctx.UserName ?? "", 200), DueBackAt = dueBack, Rate = part.ToolRate ?? 0m, Notes = notes,
        };
        db.ToolCheckouts.Add(checkout);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains(OpenPerUnit, StringComparison.Ordinal) == true)
        {
            // Another checkout of the unit landed between this one's read and its save: answer as if this one had seen it.
            db.Entry(checkout).State = EntityState.Detached;
            if (await OpenOfUnitAsync(db, unitId, ct) is { } winner) throw await AlreadyOutAsync(db, winner, ct);
            throw;
        }
        return checkout;
    }

    // ---------------- Return and lost ----------------

    /// <summary>Returns a checked-out tool at <paramref name="at"/>, never before it went out (F19). Saves; a job checkout's hours are charged on its work order.</summary>
    public static async Task<ReturnOutcome> ReturnAsync(CmmsDbContext db, ITenantContext ctx, Guid checkoutId, ReturnInput input, DateTimeOffset at, CancellationToken ct)
    {
        var c = await OpenToCloseAsync(db, checkoutId, input.RowVersion, ct);
        var (outcome, _) = await CloseAsync(db, ctx, c, input, at, lost: false, retry: true, ct);
        return outcome;
    }

    /// <summary>
    /// The phone's return that knows only the unit (F2, queued before the checkout synced): it closes the unit's open checkout that this person made. When there is
    /// none, the unit's latest checkout being closed answers "Already returned" (<see cref="ToolReturnedException"/>); anything else, including an open checkout
    /// someone else made, is refused "This tool isn't checked out."
    /// </summary>
    public static async Task<ReturnOutcome> ReturnWithoutIdAsync(CmmsDbContext db, ITenantContext ctx, Guid unitId, decimal? hours, DateTimeOffset at, CancellationToken ct)
    {
        var mine = await db.ToolCheckouts.AsNoTracking().Where(c => c.UnitId == unitId && c.ReturnedAt == null && c.LostAt == null)
            .Where(c => c.OutById == ctx.UserId).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        if (mine is { } id) return await ReturnAsync(db, ctx, id, new ReturnInput(hours, null, null), at, ct);
        var latest = await db.ToolCheckouts.AsNoTracking().Where(c => c.UnitId == unitId).OrderByDescending(c => c.OutAt).FirstOrDefaultAsync(ct);
        if (latest is { } last && (last.ReturnedAt ?? last.LostAt) is not null) throw await ReturnedAsync(db, last, ct);
        throw new DomainException(ToolRules.NotCheckedOut);
    }

    /// <summary>
    /// Marks a checked-out tool lost (web only): the hours and charge as a return's, <c>LostAt</c> instead of <c>ReturnedAt</c>, and the unit scrapped out of its
    /// store (stock −1). The checkout is saved first, so a return that beat it leaves nothing scrapped.
    /// </summary>
    public static async Task<ReturnOutcome> LostAsync(CmmsDbContext db, ITenantContext ctx, Guid checkoutId, ReturnInput input, DateTimeOffset at, CancellationToken ct)
    {
        var outer = db.Database.CurrentTransaction is not null;
        return await Atomic.RunAsync(db, async tk =>
        {
            if (!outer) db.ChangeTracker.Clear(); // may run again after a dropped connection: load afresh
            var c = await OpenToCloseAsync(db, checkoutId, input.RowVersion, tk);
            var (outcome, note) = await CloseAsync(db, ctx, c, input, at, lost: true, retry: true, tk);
            var closed = outcome.Checkout;
            var unit = await db.Assets.AllSites().FirstAsync(a => a.Id == closed.UnitId, tk);
            await SerialUnits.ScrapAsync(db, ctx, unit, note, closed.LostAt!.Value, forLostTool: true, tk);
            await db.SaveChangesAsync(tk);
            return outcome;
        }, ct);
    }

    /// <summary>The checkout to close, tracked; refused when it is gone or already closed.</summary>
    private static async Task<ToolCheckout> OpenToCloseAsync(CmmsDbContext db, Guid checkoutId, string? rowVersion, CancellationToken ct)
    {
        var c = await db.ToolCheckouts.FirstOrDefaultAsync(x => x.Id == checkoutId, ct) ?? throw new DomainException(ToolRules.NotCheckedOut);
        if ((c.ReturnedAt ?? c.LostAt) is not null) throw await ReturnedAsync(db, c, ct);
        if (!string.IsNullOrEmpty(rowVersion)) db.Entry(c).Property(x => x.RowVersion).OriginalValue = rowVersion.ToVersion();
        return c;
    }

    /// <summary>
    /// Closes the checkout (returned or lost) and writes its charge; saves. A save that loses to another close answers <see cref="ToolReturnedException"/>.
    /// A save that loses to any other change of the row (the overdue reminder stamps it) is made again once on what is stored now, when the caller gave
    /// no row version to hold to (<paramref name="retry"/>; the phone never does). Also gives the lost note ("Lost while checked out to {0} ({1})").
    /// </summary>
    private static async Task<(ReturnOutcome Outcome, string LostNote)> CloseAsync(CmmsDbContext db, ITenantContext ctx, ToolCheckout c, ReturnInput input, DateTimeOffset at,
        bool lost, bool retry, CancellationToken ct)
    {
        var back = at < c.OutAt ? c.OutAt : at; // F19: a phone's queued time before the server's checkout time
        var timeOut = ToolRules.TimeOut(c.OutAt, back);
        var hours = input.Hours ?? ToolRules.DefaultHours(c.OutAt, back, await ZoneAsync(db, ct));
        if (ToolRules.HoursProblem(hours, timeOut) is { } problem) throw new DomainException(problem);
        var notes = input.Notes.Clean();
        var v = new Validator().MaxLength("notes", notes, "Notes", MaxNotes);
        if (!v.IsValid) throw new DomainException(v.Messages.First());

        var wo = c.WorkOrderId is { } wid
            ? await db.WorkOrders.AllSites().AsNoTracking().Where(w => w.Id == wid).Select(w => new { w.Number, w.Status }).FirstOrDefaultAsync(ct)
            : null;
        var unitNumber = await db.Assets.AllSites().AsNoTracking().Where(a => a.Id == c.UnitId).Select(a => a.AssetNumber).FirstAsync(ct);
        var lostNote = "";
        if (lost)
        {
            var person = await EmployeeNameAsync(db, c.EmployeeId, ct);
            lostNote = string.Format(ToolRules.LostNote, person ?? wo?.Number ?? ToolRules.Someone,
                person is not null && wo is not null ? wo.Number : await TechEndpoints.LocalTimeAsync(db, c.OutAt, ct));
        }
        var partName = await db.Parts.AsNoTracking().Where(p => p.Id == c.PartId).Select(p => p.Name).FirstAsync(ct);

        c.Hours = hours;
        if (lost) c.LostAt = back; else c.ReturnedAt = back;
        c.ReturnedById = ctx.UserId;
        c.ReturnedByName = Cut(ctx.UserName ?? "", 200);
        if (notes is not null) c.Notes = Cut(c.Notes is null ? notes : $"{c.Notes} {notes}", MaxNotes);

        WorkOrderCost? charge = null;
        string? note = null;
        if (wo is not null)
        {
            if (wo.Status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled) note = ToolRules.NotCharged;
            else if (hours > 0)
            {
                charge = NewCharge(c, partName, unitNumber, hours, back);
                db.WorkOrderCosts.Add(charge);
            }
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Another return (or loss) of this checkout got in first: its row version moved, or its charge holds the checkout's one charge.
            db.Entry(c).State = EntityState.Detached;
            if (charge is not null) db.Entry(charge).State = EntityState.Detached;
            var now = await db.ToolCheckouts.AllSites().AsNoTracking().FirstOrDefaultAsync(x => x.Id == c.Id, ct);
            if (now is not null && (now.ReturnedAt ?? now.LostAt) is not null) throw await ReturnedAsync(db, now, ct);
            // Still open: something else changed the row (M2). With no row version to hold to, close it once more on what is stored now.
            if (now is not null && retry && ex is DbUpdateConcurrencyException && string.IsNullOrEmpty(input.RowVersion))
                return await CloseAsync(db, ctx, await OpenToCloseAsync(db, c.Id, null, ct), input, at, lost, retry: false, ct);
            throw;
        }
        return (new ReturnOutcome(c, charge, note), lostNote);
    }

    private static WorkOrderCost NewCharge(ToolCheckout c, string partName, string unitNumber, decimal hours, DateTimeOffset at) => new()
    {
        WorkOrderId = c.WorkOrderId!.Value, Description = Cut(string.Format(ToolRules.CostDescription, partName, unitNumber), 500), Quantity = hours, UnitCost = c.Rate,
        Reference = Cut(unitNumber, 100), ToolCheckoutId = c.Id, CreatedAt = at, // dated by the return, so cost reports count it then
    };

    // ---------------- Changing a return ----------------

    /// <summary>
    /// Changes the hours of a closed checkout; its charge is rewritten, removed (0 hours) or written again. Refused while the tool is out and once its work order
    /// is Closed or Cancelled. Saves; a stale row version answers the usual 409.
    /// </summary>
    public static async Task<ToolCheckout> ChangeAsync(CmmsDbContext db, ITenantContext ctx, Guid checkoutId, ChangeReturnInput input, CancellationToken ct)
    {
        var c = await db.ToolCheckouts.FirstOrDefaultAsync(x => x.Id == checkoutId, ct) ?? throw new DomainException(ToolRules.NotCheckedOut);
        if ((c.ReturnedAt ?? c.LostAt) is not { } back) throw new DomainException(ToolRules.NotBackYet);
        if (!string.IsNullOrEmpty(input.RowVersion)) db.Entry(c).Property(x => x.RowVersion).OriginalValue = input.RowVersion.ToVersion();
        var status = c.WorkOrderId is { } wid
            ? await db.WorkOrders.AllSites().AsNoTracking().Where(w => w.Id == wid).Select(w => (WorkOrderStatus?)w.Status).FirstOrDefaultAsync(ct)
            : null;
        if (status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled) throw new DomainException(ToolRules.ChargeLocked);
        if (ToolRules.HoursProblem(input.Hours, ToolRules.TimeOut(c.OutAt, back)) is { } problem) throw new DomainException(problem);

        c.Hours = input.Hours;
        var row = await db.WorkOrderCosts.FirstOrDefaultAsync(x => x.ToolCheckoutId == c.Id, ct);
        if (status is not null && input.Hours > 0)
        {
            if (row is null)
            {
                var unitNumber = await db.Assets.AllSites().AsNoTracking().Where(a => a.Id == c.UnitId).Select(a => a.AssetNumber).FirstAsync(ct);
                var partName = await db.Parts.AsNoTracking().Where(p => p.Id == c.PartId).Select(p => p.Name).FirstAsync(ct);
                db.WorkOrderCosts.Add(NewCharge(c, partName, unitNumber, input.Hours, back));
            }
            else row.Quantity = input.Hours;
        }
        else if (row is not null) db.WorkOrderCosts.Remove(row);
        await db.SaveChangesAsync(ct);
        return c;
    }

    // ---------------- Reads ----------------

    /// <summary>"This tool is checked out to {0} since {1}. Return it first." while the unit has an open checkout (in any site), else null.</summary>
    public static async Task<string?> OpenCheckoutProblemAsync(CmmsDbContext db, Guid unitId, CancellationToken ct) =>
        await OpenOfUnitAsync(db, unitId, ct) is { } open
            ? string.Format(ToolRules.CheckedOut, await HolderAsync(db, open, ct), await TechEndpoints.LocalTimeAsync(db, open.OutAt, ct))
            : null;

    /// <summary>The unit's open checkout (not returned, not lost), in any site.</summary>
    internal static Task<ToolCheckout?> OpenOfUnitAsync(CmmsDbContext db, Guid unitId, CancellationToken ct) =>
        db.ToolCheckouts.AllSites().AsNoTracking().FirstOrDefaultAsync(c => c.UnitId == unitId && c.ReturnedAt == null && c.LostAt == null, ct);

    /// <summary>Who has each of these units out now: the person, else the job's number.</summary>
    public static async Task<Dictionary<Guid, string>> HoldersAsync(CmmsDbContext db, IReadOnlyCollection<Guid> unitIds, CancellationToken ct)
    {
        if (unitIds.Count == 0) return [];
        var open = await db.ToolCheckouts.AllSites().AsNoTracking().Where(c => unitIds.Contains(c.UnitId) && c.ReturnedAt == null && c.LostAt == null)
            .Select(c => new { c.UnitId, c.EmployeeId, c.WorkOrderId }).ToListAsync(ct);
        var (people, jobs) = await NamesAsync(db, open.Select(c => c.EmployeeId), open.Select(c => c.WorkOrderId), ct);
        return open.ToDictionary(c => c.UnitId, c => Holder(people, jobs, c.EmployeeId, c.WorkOrderId));
    }

    /// <summary>The tools out to this person, oldest first, for the phone (0.41.0).</summary>
    public static async Task<List<MyTool>> MineAsync(CmmsDbContext db, Guid employeeId, CancellationToken ct)
    {
        var open = await db.ToolCheckouts.AllSites().AsNoTracking().Where(c => c.EmployeeId == employeeId && c.ReturnedAt == null && c.LostAt == null)
            .OrderBy(c => c.OutAt).ToListAsync(ct);
        if (open.Count == 0) return [];
        var (units, parts) = await UnitsAndPartsAsync(db, open, ct);
        var (_, jobs) = await NamesAsync(db, [], open.Select(c => c.WorkOrderId), ct);
        var now = DateTimeOffset.UtcNow;
        return open.Select(c => new MyTool(c.Id, c.UnitId, units.GetValueOrDefault(c.UnitId, ""), parts.GetValueOrDefault(c.PartId, ""), c.WorkOrderId,
            c.WorkOrderId is { } w ? jobs.GetValueOrDefault(w) : null, c.OutAt, c.DueBackAt, c.DueBackAt < now)).ToList();
    }

    /// <summary>The tools out on these jobs, for the phone (0.41.0).</summary>
    public static async Task<ILookup<Guid, JobTool>> OutOnJobsAsync(CmmsDbContext db, IReadOnlyCollection<Guid> workOrderIds, CancellationToken ct)
    {
        if (workOrderIds.Count == 0) return Array.Empty<JobTool>().ToLookup(t => t.WorkOrderId);
        var open = await db.ToolCheckouts.AllSites().AsNoTracking()
            .Where(c => c.WorkOrderId != null && workOrderIds.Contains(c.WorkOrderId.Value) && c.ReturnedAt == null && c.LostAt == null).OrderBy(c => c.OutAt).ToListAsync(ct);
        var (units, parts) = await UnitsAndPartsAsync(db, open, ct);
        var (people, _) = await NamesAsync(db, open.Select(c => c.EmployeeId), [], ct);
        return open.Select(c => new JobTool(c.WorkOrderId!.Value, c.Id, c.UnitId, units.GetValueOrDefault(c.UnitId, ""), parts.GetValueOrDefault(c.PartId, ""),
            c.EmployeeId is { } e ? people.GetValueOrDefault(e) : null, c.OutAt, c.DueBackAt)).ToLookup(t => t.WorkOrderId);
    }

    /// <summary>
    /// The tools back from a job (returned or lost), latest first, with the charge each wrote on it (<paramref name="charges"/>, by checkout, from the job's
    /// costs the caller already read). One query, and the names' when there are any.
    /// </summary>
    public static async Task<List<ReturnedTool>> BackFromJobAsync(CmmsDbContext db, Guid workOrderId, IReadOnlyDictionary<Guid, decimal> charges, CancellationToken ct)
    {
        var back = await db.ToolCheckouts.AsNoTracking().Where(c => c.WorkOrderId == workOrderId && (c.ReturnedAt != null || c.LostAt != null))
            .OrderByDescending(c => c.ReturnedAt ?? c.LostAt).ToListAsync(ct);
        if (back.Count == 0) return [];
        var (units, parts) = await UnitsAndPartsAsync(db, back, ct);
        var (people, _) = await NamesAsync(db, back.Select(c => c.EmployeeId), [], ct);
        return back.Select(c => new ReturnedTool(c.Id, c.UnitId, units.GetValueOrDefault(c.UnitId, ""), parts.GetValueOrDefault(c.PartId, ""),
            c.EmployeeId is { } e ? people.GetValueOrDefault(e) : null, c.OutAt, c.ReturnedAt, c.LostAt, c.Hours, c.Rate,
            charges.TryGetValue(c.Id, out var charge) ? charge : null, Convert.ToBase64String(c.RowVersion))).ToList();
    }

    /// <summary>The units' numbers and the parts' names (in the reader's language) of these checkouts.</summary>
    internal static async Task<(Dictionary<Guid, string> Units, Dictionary<Guid, string> Parts)> UnitsAndPartsAsync(CmmsDbContext db, IEnumerable<ToolCheckout> checkouts,
        CancellationToken ct)
    {
        var unitIds = checkouts.Select(c => c.UnitId).Distinct().ToList();
        var partIds = checkouts.Select(c => c.PartId).Distinct().ToList();
        var units = unitIds.Count == 0 ? [] : await db.Assets.AllSites().AsNoTracking().Where(a => unitIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.AssetNumber, ct);
        var parts = partIds.Count == 0 ? [] : (await db.Parts.AsNoTracking().Where(p => partIds.Contains(p.Id)).Select(p => new { p.Id, p.Name, p.NameAr }).ToListAsync(ct))
            .ToDictionary(p => p.Id, p => Bilingual.Pick(p.Name, p.NameAr));
        return (units, parts);
    }

    /// <summary>The people's full names and the numbers of the jobs the person sees, by id (a checkout's job is at its unit's site).</summary>
    internal static async Task<(Dictionary<Guid, string> People, Dictionary<Guid, string> Jobs)> NamesAsync(CmmsDbContext db, IEnumerable<Guid?> employeeIds,
        IEnumerable<Guid?> workOrderIds, CancellationToken ct)
    {
        var personIds = employeeIds.OfType<Guid>().Distinct().ToList();
        var jobIds = workOrderIds.OfType<Guid>().Distinct().ToList();
        var people = personIds.Count == 0 ? [] : await db.Employees.AsNoTracking().Where(e => personIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var jobs = jobIds.Count == 0 ? [] : await db.WorkOrders.AsNoTracking().Where(w => jobIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        return (people, jobs);
    }

    /// <summary>Who holds a checkout: the person, else the job's number.</summary>
    internal static string Holder(Dictionary<Guid, string> people, Dictionary<Guid, string> jobs, Guid? employeeId, Guid? workOrderId) =>
        (employeeId is { } e ? people.GetValueOrDefault(e) : null) ?? (workOrderId is { } w ? jobs.GetValueOrDefault(w) : null) ?? ToolRules.Someone;

    private static async Task<string> HolderAsync(CmmsDbContext db, ToolCheckout c, CancellationToken ct)
    {
        var (people, jobs) = await NamesAsync(db, [c.EmployeeId], [c.WorkOrderId], ct);
        return Holder(people, jobs, c.EmployeeId, c.WorkOrderId);
    }

    private static async Task<string?> EmployeeNameAsync(CmmsDbContext db, Guid? employeeId, CancellationToken ct) =>
        employeeId is { } id ? await db.Employees.AsNoTracking().Where(e => e.Id == id).Select(e => e.FullName).FirstOrDefaultAsync(ct) : null;

    private static async Task<DomainException> AlreadyOutAsync(CmmsDbContext db, ToolCheckout open, CancellationToken ct) =>
        new(string.Format(ToolRules.AlreadyOut, await HolderAsync(db, open, ct), await TechEndpoints.LocalTimeAsync(db, open.OutAt, ct)));

    private static async Task<ToolReturnedException> ReturnedAsync(CmmsDbContext db, ToolCheckout closed, CancellationToken ct) =>
        new(closed.ReturnedByName.Clean() ?? ToolRules.Someone, await TechEndpoints.LocalTimeAsync(db, (closed.ReturnedAt ?? closed.LostAt)!.Value, ct));

    internal static async Task<TimeZoneInfo> ZoneAsync(CmmsDbContext db, CancellationToken ct) => Sla.Zone((await SlaQueries.SettingsAsync(db, ct)).TimeZone);

    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;
}
