using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>
/// Lock-out (0.40.0, spec §4): a lock goes on an isolation row of a work order, is checked, comes off, and the removals are signed off. One service
/// for the phone's queued changes (<c>TechActions</c>, at the time they really happened) and the web's buttons (now). Each move saves its own change;
/// a refusal is a <see cref="DomainException"/> (the web answers 400, the phone "rejected"). Checks, removals and sign-offs are recorded whatever the
/// work order's status (C18); only out-of-order times are refused. Putting a lock on needs Open, In progress or On hold work.
/// </summary>
public static class Lockout
{
    internal const string RowGone = "This isolation point is no longer on the work order.";
    internal const string AlreadyLocked = "Already locked by {0} with lock {1} at {2}.";
    internal const string AlsoRelies = "{0} also relies on this point.";
    internal const string NotOpen = "This work order is {0}, so no lock can go on it.";
    internal const string EnterNumber = "Enter the lock number.";
    internal const string NumberTooLong = "The lock number can be at most 30 characters.";
    internal const string CheckTooEarly = "The check can't be before the lock went on.";
    internal const string RemovalTooEarly = "The removal can't be before the lock went on.";
    internal const string NothingToSignOff = "There are no removed locks to sign off.";
    internal const string SignOffTooEarly = "The sign-off can't be before the lock came off.";
    internal const string AlreadyOff = "This lock is already off.";
    internal const string ByAPerson = "A lock is put on by a person.";
    /// <summary>The sign-off picture's caption, stored in English and shown in the reader's language (it marks a <see cref="Attachment.LockSignOff"/> file).</summary>
    internal const string SignOffCaption = "Locks removed — signed by {0}";
    private const int MaxLockNumber = 30;

    /// <summary>
    /// Puts lock <paramref name="lockNumber"/> on the row at <paramref name="at"/>. A lock already on (or one still on at <paramref name="at"/>, when it came
    /// off later) is refused, naming who put it on, which lock and when in the organization's time. A lock that came off starts a new cycle: its check,
    /// removal and sign-off are cleared (the old cycle stays in the activity log). Answers the sentence naming other live permits relying on the point, if any.
    /// </summary>
    public static async Task<string?> ApplyAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, Guid isolationId, string? lockNumber, DateTimeOffset at,
        CancellationToken ct)
    {
        var row = await RowAsync(db, workOrderId, isolationId, ct);
        var status = await db.WorkOrders.Where(w => w.Id == workOrderId).Select(w => (WorkOrderStatus?)w.Status).FirstOrDefaultAsync(ct) ?? throw new DomainException(RowGone);
        if (status is not (WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold))
            throw new DomainException(string.Format(NotOpen, status.ToString().ToLowerInvariant()));
        var number = lockNumber.Clean() ?? throw new DomainException(EnterNumber);
        if (number.Length > MaxLockNumber) throw new DomainException(NumberTooLong);
        if (row.AppliedAt is { } on && (row.RemovedAt is null || at < row.RemovedAt))
            throw new DomainException(string.Format(AlreadyLocked, row.AppliedByName, row.LockNumber, await TechEndpoints.LocalTimeAsync(db, on, ct)));

        row.LockNumber = number;
        row.AppliedAt = at;
        row.AppliedById = ctx.UserId;
        row.AppliedByName = Person(ctx);
        row.VerifiedAt = null;
        row.VerifiedById = null;
        row.VerifiedByName = null;
        row.RemovedAt = null;
        row.RemovedById = null;
        row.RemovedByName = null;
        row.SignedOffAt = null;
        row.SignedOffById = null;
        row.SignedOffByName = null;
        row.SignOffAttachmentId = null;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            // Someone put a lock on the same point between this read and this save: the answer names them, as when their lock was already on. Only this
            // row is let go (the phone's change may hold other tracked rows of its own).
            db.Entry(row).State = EntityState.Detached;
            var won = await db.WorkOrderIsolations.AsNoTracking().FirstOrDefaultAsync(i => i.Id == isolationId && i.WorkOrderId == workOrderId, ct)
                      ?? throw new DomainException(RowGone);
            if (won.AppliedAt is { } wonAt && won.RemovedAt is null)
                throw new DomainException(string.Format(AlreadyLocked, won.AppliedByName, won.LockNumber, await TechEndpoints.LocalTimeAsync(db, wonAt, ct)));
            throw;
        }

        var others = (await SafetyPlanEndpoints.UsedByAsync(db, [row.IsolationPointId], workOrderId, ct))[row.IsolationPointId].ToList();
        return others.Count == 0 ? null : string.Format(AlsoRelies, string.Join(", ", others));
    }

    /// <summary>Records the lock's check at <paramref name="at"/>; a check already recorded in this cycle stays as it is.</summary>
    public static async Task VerifyAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, Guid isolationId, DateTimeOffset at, CancellationToken ct)
    {
        var row = await RowAsync(db, workOrderId, isolationId, ct);
        if (row.AppliedAt is not { } on || at < on) throw new DomainException(CheckTooEarly);
        // A lock that came off can't be checked any more; a queued check from before the removal is still recorded, as queued times are elsewhere.
        if (row.RemovedAt is { } off && at >= off) throw new DomainException(AlreadyOff);
        if (row.VerifiedAt is not null) return;
        row.VerifiedAt = at;
        row.VerifiedById = ctx.UserId;
        row.VerifiedByName = Person(ctx);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Records the lock coming off at <paramref name="at"/>; a removal already recorded in this cycle stays as it is.</summary>
    public static async Task RemoveAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, Guid isolationId, DateTimeOffset at, CancellationToken ct)
    {
        var row = await RowAsync(db, workOrderId, isolationId, ct);
        if (row.AppliedAt is not { } on || at < on) throw new DomainException(RemovalTooEarly);
        if (row.RemovedAt is not null) return;
        row.RemovedAt = at;
        row.RemovedById = ctx.UserId;
        row.RemovedByName = Person(ctx);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Signs off every removed, unsigned lock of the work order at <paramref name="at"/> with the drawn signature <paramref name="picture"/> (added to the
    /// context by the caller and saved with this change): it is marked as a lock sign-off, so it can't be deleted on its own, and captioned "Locks removed
    /// — signed by …". Refused, with nothing stamped, when no lock is waiting or <paramref name="at"/> is before a removal. Answers how many.
    /// </summary>
    public static async Task<int> SignOffAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, Attachment picture, DateTimeOffset at, CancellationToken ct)
    {
        picture.SafetyRecord = Attachment.LockSignOff;
        picture.Description = string.Format(SignOffCaption, picture.SignedBy);
        var rows = await db.WorkOrderIsolations.Where(i => i.WorkOrderId == workOrderId && i.RemovedAt != null && i.SignedOffAt == null).ToListAsync(ct);
        if (rows.Count == 0) throw new DomainException(NothingToSignOff);
        if (rows.Any(r => at < r.RemovedAt)) throw new DomainException(SignOffTooEarly);
        var person = Person(ctx);
        var now = DateTimeOffset.UtcNow;
        foreach (var row in rows)
        {
            row.SignedOffAt = at;
            row.SignedOffById = ctx.UserId;
            row.SignedOffByName = person;
            row.SignOffAttachmentId = picture.Id;
            row.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    /// <summary>The work order's row, as the person sees it (its filter follows the work order's).</summary>
    private static async Task<WorkOrderIsolation> RowAsync(CmmsDbContext db, Guid workOrderId, Guid isolationId, CancellationToken ct) =>
        await db.WorkOrderIsolations.FirstOrDefaultAsync(i => i.Id == isolationId && i.WorkOrderId == workOrderId, ct) ?? throw new DomainException(RowGone);

    private static string Person(ITenantContext ctx) => ctx.UserName is { Length: > 200 } name ? name[..200] : ctx.UserName ?? "";
}
