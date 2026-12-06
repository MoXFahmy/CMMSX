namespace FourC.Cmms.Core.Safety;

/// <summary>0.40.0: a permit type a work order requires, with its name for the messages.</summary>
public sealed record GateRequirement(Guid PermitTypeId, string TypeName);

/// <summary>0.40.0: a permit of the work order as the gate sees it.</summary>
public sealed record GatePermit(Guid Id, Guid PermitTypeId, string Number, PermitStatus Status, DateTimeOffset? IssuedAt, DateTimeOffset? ValidTo, DateTimeOffset? FirstIssuedAt);

/// <summary>0.40.0: an isolation row of the work order as the gate sees it, named by its code.</summary>
public sealed record GateIsolation(Guid Id, string Code, DateTimeOffset? AppliedAt, DateTimeOffset? VerifiedAt, DateTimeOffset? RemovedAt, DateTimeOffset? SignedOffAt);

/// <summary>
/// 0.40.0: why a start or a completion is refused: the permit items and the lock items (bare, in input order) and the sentences made of them,
/// the permit sentence first and the lock sentence second, each only when it has items.
/// </summary>
public sealed record GateBlock(IReadOnlyList<string> PermitItems, IReadOnlyList<string> LockItems, IReadOnlyList<string> Messages);

/// <summary>
/// 0.40.0: the start, completion, cancel, delete and site rules of permits and lock-out, as pure functions over rows the caller has loaded. All
/// texts are English here and translated at the edge; a sentence's items are joined with "; ".
/// </summary>
public static class PermitGate
{
    // Sentences (spec "Messages").
    public const string PermitStart = "This work can't start until its permit is issued: {0}.";
    public const string LockStart = "This work can't start until its locks are on and checked: {0}.";
    public const string PermitComplete = "This work needs its permit before it can be completed: {0}.";
    public const string LockComplete = "Every lock must go on, be checked, come off and be signed off before the work is completed: {0}.";

    // Hold notes.
    public const string ReopenHeld = "Reopened and put on hold: {0}.";
    /// <summary>The same after the note the reopen came with ("Refused by Rana: Still flickers"): {0} is that note, {1} the items.</summary>
    public const string ReopenHeldAfterNote = "{0} Reopened and put on hold: {1}.";
    public const string AddedHeld = "Put on hold: a permit or lock was added while the work was in progress.";
    public const string SuspendedHeld = "Permit {0} suspended: {1}";
    public const string ClosedHeld = "Permit {0} closed";

    // Cancel, delete, site and skip.
    public const string CancelBlocked = "Remove the locks and close the permit first.";
    public const string AutoCancelReason = "Work order cancelled";
    public const string DeleteBlocked = "This work order has safety records. Cancel it instead.";
    public const string SiteLocked = "Remove its isolation points and close or cancel its permits before moving this work order to another site.";
    public const string Skipped = "{0} isolation points of the plan are on another site and were left out.";
    /// <summary>The same after the note a work order was made with ("Generated from PM PM-0004"): {0} is that note, {1} the count.</summary>
    public const string SkippedAfterNote = "{0} {1} isolation points of the plan are on another site and were left out.";

    // Permit items: {0} is the type's name, {1} the permit's number.
    public const string PermitNone = "{0}: no permit requested";
    public const string PermitRequested = "{0}: {1} is requested, not issued";
    public const string PermitApproved = "{0}: {1} is approved, not issued";
    public const string PermitSuspended = "{0}: {1} is suspended";
    public const string PermitExpired = "{0}: {1} has expired";
    public const string PermitLate = "{0}: {1} was issued after this start";

    // Lock items: {0} is the row's code. The first four are at start; the last four at completion (the first failing step of the cycle).
    public const string LockNotApplied = "{0}: not applied";
    public const string LockNotChecked = "{0}: not checked";
    public const string LockRemoved = "{0}: removed";
    public const string LockNeverApplied = "{0}: never applied";
    public const string LockStillOn = "{0}: still on";
    public const string LockNotSignedOff = "{0}: removal not signed off";

    /// <summary>Requested, Approved, Issued or Suspended.</summary>
    public static bool IsLive(PermitStatus s) => s is PermitStatus.Requested or PermitStatus.Approved or PermitStatus.Issued or PermitStatus.Suspended;

    /// <summary>
    /// "Issued" at time t: <c>Issued</c> and <c>IssuedAt ≤ t &lt; ValidTo</c>. A permit issued at 09:00 does not cover a start queued at 08:55. Without a
    /// <c>ValidTo</c> (or an <c>IssuedAt</c>) it covers nothing: the gate fails closed.
    /// </summary>
    public static bool IssuedAt(GatePermit p, DateTimeOffset t) =>
        p.Status == PermitStatus.Issued && p.IssuedAt is { } from && from <= t && p.ValidTo is { } to && t < to;

    /// <summary>A lock is on when it was applied and not removed.</summary>
    public static bool LockOn(GateIsolation i) => i.AppliedAt is not null && i.RemovedAt is null;

    /// <summary>The start gate's permit and lock parts at time t, or null when it may start (or there is nothing to check).</summary>
    public static GateBlock? StartBlock(IReadOnlyList<GateRequirement> requirements, IReadOnlyList<GatePermit> permits, IReadOnlyList<GateIsolation> isolations, DateTimeOffset t)
    {
        if (requirements.Count == 0 && isolations.Count == 0) return null;

        var permitItems = new List<string>();
        foreach (var r in requirements)
        {
            var live = permits.FirstOrDefault(p => p.PermitTypeId == r.PermitTypeId && IsLive(p.Status));
            var item = live is null ? string.Format(PermitNone, r.TypeName) : live.Status switch
            {
                PermitStatus.Requested => string.Format(PermitRequested, r.TypeName, live.Number),
                PermitStatus.Approved => string.Format(PermitApproved, r.TypeName, live.Number),
                PermitStatus.Suspended => string.Format(PermitSuspended, r.TypeName, live.Number),
                _ when IssuedAt(live, t) => null,
                _ when live.IssuedAt is { } from && t < from => string.Format(PermitLate, r.TypeName, live.Number),
                _ => string.Format(PermitExpired, r.TypeName, live.Number), // past ValidTo, or no ValidTo or IssuedAt at all (fail closed)
            };
            if (item is not null) permitItems.Add(item);
        }

        var lockItems = new List<string>();
        foreach (var i in isolations)
        {
            var item =
                i.AppliedAt is not { } applied || applied > t ? string.Format(LockNotApplied, i.Code)
                : i.VerifiedAt is not { } verified || verified > t ? string.Format(LockNotChecked, i.Code)
                : i.RemovedAt is { } removed && removed <= t ? string.Format(LockRemoved, i.Code)
                : null;
            if (item is not null) lockItems.Add(item);
        }

        return Block(permitItems, lockItems, PermitStart, LockStart);
    }

    /// <summary>The completion gate: each required type had a permit issued at some time, and every lock had a full cycle.</summary>
    public static GateBlock? CompleteBlock(IReadOnlyList<GateRequirement> requirements, IReadOnlyList<GatePermit> permits, IReadOnlyList<GateIsolation> isolations)
    {
        if (requirements.Count == 0 && isolations.Count == 0) return null;

        var permitItems = requirements
            .Where(r => !permits.Any(p => p.PermitTypeId == r.PermitTypeId && p.FirstIssuedAt is not null))
            .Select(r => r.TypeName)
            .ToList();

        var lockItems = new List<string>();
        foreach (var i in isolations)
        {
            var item =
                i.AppliedAt is null ? string.Format(LockNeverApplied, i.Code)
                : i.VerifiedAt is null ? string.Format(LockNotChecked, i.Code)
                : i.RemovedAt is null ? string.Format(LockStillOn, i.Code)
                : i.SignedOffAt is null ? string.Format(LockNotSignedOff, i.Code)
                : null;
            if (item is not null) lockItems.Add(item);
        }

        return Block(permitItems, lockItems, PermitComplete, LockComplete);
    }

    /// <summary>Cancelling is refused while any lock is on or any permit is Issued or Suspended (B3).</summary>
    public static bool CancelBlocks(IReadOnlyList<GatePermit> permits, IReadOnlyList<GateIsolation> isolations) =>
        isolations.Any(LockOn) || permits.Any(p => p.Status is PermitStatus.Issued or PermitStatus.Suspended);

    /// <summary>Deleting is refused with any row ever applied or any permit ever issued (B3).</summary>
    public static bool DeleteBlocks(IReadOnlyList<GatePermit> permits, IReadOnlyList<GateIsolation> isolations) =>
        isolations.Any(i => i.AppliedAt is not null) || permits.Any(p => p.FirstIssuedAt is not null);

    /// <summary>Changing the work order's site is refused with any isolation row or any live permit (B6).</summary>
    public static bool SiteLocks(IReadOnlyList<GatePermit> permits, IReadOnlyList<GateIsolation> isolations) =>
        isolations.Count > 0 || permits.Any(p => IsLive(p.Status));

    private static GateBlock? Block(List<string> permitItems, List<string> lockItems, string permitSentence, string lockSentence)
    {
        if (permitItems.Count == 0 && lockItems.Count == 0) return null;
        var messages = new List<string>();
        if (permitItems.Count > 0) messages.Add(string.Format(permitSentence, string.Join("; ", permitItems)));
        if (lockItems.Count > 0) messages.Add(string.Format(lockSentence, string.Join("; ", lockItems)));
        return new GateBlock(permitItems, lockItems, messages);
    }
}
