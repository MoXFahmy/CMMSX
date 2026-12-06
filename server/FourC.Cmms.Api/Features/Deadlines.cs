using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Sets response and completion deadlines on requests and work orders from the organization's targets (<see cref="Sla"/>).
/// A deadline typed by hand always wins; a date-only one means the end of that day in the organization's time zone.
/// </summary>
internal static class Deadlines
{
    /// <summary>A deadline sent back within the same minute (the form keeps minutes only) is not a change.</summary>
    private static readonly TimeSpan SameMinute = TimeSpan.FromMinutes(1);

    /// <summary>A deadline typed by hand: a date and time, else a date (the end of that day).</summary>
    private static (DateTimeOffset? At, DateOnly? Day) HandSet(DateTimeOffset? at, DateOnly? day, TimeZoneInfo zone) =>
        at is { } a ? (a, Sla.LocalDay(a, zone)) : day is { } d ? (Sla.EndOfDay(d, zone), d) : (null, null);

    private static void SetDue(WorkOrder w, DateTimeOffset? at, bool fromTarget, TimeZoneInfo zone)
    {
        w.DueAt = at;
        w.DueDate = at is { } a ? Sla.LocalDay(a, zone) : null;
        w.DueFromTarget = fromTarget && at is not null;
    }

    /// <summary>A new work order. <paramref name="applyTargets"/> is false for PM work (its window comes from the schedule).</summary>
    internal static void OnCreate(WorkOrder w, DateTimeOffset? dueAt, DateOnly? dueDate, TenantSettings s, DateTimeOffset raisedAt, bool fromRequest, bool applyTargets)
    {
        var zone = Sla.Zone(s.TimeZone);
        var (at, _) = HandSet(dueAt, dueDate, zone);
        if (at is not null) SetDue(w, at, false, zone);
        else SetDue(w, applyTargets ? Sla.CompleteBy(s, w.Priority, raisedAt) : null, true, zone);
        // A request's response is its decision; PM work has no response target.
        w.StartBy = applyTargets && !fromRequest ? Sla.RespondBy(s, w.Priority, raisedAt) : null;
    }

    /// <summary>
    /// An edited work order: a changed deadline becomes hand-set; otherwise a priority change recomputes target deadlines
    /// from when the work was raised. Saving other fields leaves the deadlines alone.
    /// </summary>
    internal static void OnUpdate(WorkOrder w, DateTimeOffset? dueAt, DateOnly? dueDate, WorkPriority priorityBefore, TenantSettings s, DateTimeOffset raisedAt)
    {
        var zone = Sla.Zone(s.TimeZone);
        var due = EditedDue(w, dueAt, dueDate, priorityBefore, w.Priority, s, raisedAt, zone);
        if (due.Sets) SetDue(w, due.At, due.FromTarget, zone);
        else w.DueFromTarget = due.FromTarget;
        // The response deadline follows the priority, whether or not the due time was changed in the same edit.
        if (w.Priority != priorityBefore && w.WorkRequestId is null && w.PmScheduleId is null && w.RespondedAt is null) w.StartBy = Sla.RespondBy(s, w.Priority, raisedAt);
    }

    /// <summary>
    /// The due day <see cref="OnUpdate"/> will give <paramref name="w"/> when the edit sets <paramref name="priorityAfter"/>, before anything changes
    /// (0.41.0: the qualification check needs the new job day before the edit is applied). The same decision (<see cref="EditedDue"/>); <paramref name="w"/>
    /// is left as it is.
    /// </summary>
    internal static DateOnly? DueDayAfter(WorkOrder w, DateTimeOffset? dueAt, DateOnly? dueDate, WorkPriority priorityAfter, TenantSettings s, DateTimeOffset raisedAt)
    {
        var zone = Sla.Zone(s.TimeZone);
        var due = EditedDue(w, dueAt, dueDate, w.Priority, priorityAfter, s, raisedAt, zone);
        return !due.Sets ? w.DueDate : due.At is { } at ? Sla.LocalDay(at, zone) : null;
    }

    /// <summary>What an edit does to the completion deadline: <c>Sets</c> a new one (<c>At</c>, from the target or not), else keeps it, its target flag being <c>FromTarget</c>.</summary>
    private readonly record struct DueEdit(bool Sets, DateTimeOffset? At, bool FromTarget);

    /// <summary>
    /// The completion deadline an edit gives <paramref name="w"/> (pure: <paramref name="w"/> is read as it stands before the change, with the edit's
    /// <paramref name="priorityAfter"/>): a changed deadline becomes hand-set (cleared: the priority's target again, PM work excepted); otherwise a
    /// priority change recomputes a deadline that came from the target. <see cref="OnUpdate"/> applies it; <see cref="DueDayAfter"/> reads its day.
    /// </summary>
    private static DueEdit EditedDue(WorkOrder w, DateTimeOffset? dueAt, DateOnly? dueDate, WorkPriority priorityBefore, WorkPriority priorityAfter, TenantSettings s,
        DateTimeOffset raisedAt, TimeZoneInfo zone)
    {
        var (at, day) = HandSet(dueAt, dueDate, zone);
        var changed = dueAt is { } a ? w.DueAt is not { } current || (a - current).Duration() >= SameMinute : day != w.DueDate;
        if (changed)
            // Cleared: back to the priority's target ("leave empty to use the target"), PM work excepted.
            return at is null && w.PmScheduleId is null && Sla.CompleteBy(s, priorityAfter, raisedAt) is { } target ? new(true, target, true) : new(true, at, false);
        if (priorityAfter != priorityBefore && w.DueFromTarget)
            // The new priority has no target: keep the deadline the job already has, now as if set by hand.
            return Sla.CompleteBy(s, priorityAfter, raisedAt) is { } due ? new(true, due, true) : new(false, w.DueAt, false);
        return new(false, w.DueAt, w.DueFromTarget);
    }

    /// <summary>A new request: its response deadline, and its completion deadline (the target, else the end of the "Needed by" day).</summary>
    internal static void OnCreate(WorkRequest r, TenantSettings s, DateTimeOffset raisedAt)
    {
        var zone = Sla.Zone(s.TimeZone);
        r.RespondBy = Sla.RespondBy(s, r.Priority, raisedAt);
        var due = Sla.CompleteBy(s, r.Priority, raisedAt);
        r.DueAt = due ?? (r.RequiredBy is { } d ? Sla.EndOfDay(d, zone) : null);
        r.DueFromTarget = due is not null;
    }

    /// <summary>
    /// The work order's deadline when a request is approved: typed by the approver, else the target of the (possibly new)
    /// priority counted from when the request was raised, else the request's own deadline.
    /// </summary>
    internal static (DateTimeOffset? At, bool FromTarget) OnApprove(WorkRequest r, WorkPriority priority, DateTimeOffset? dueAt, DateOnly? dueDate, TenantSettings s)
    {
        var zone = Sla.Zone(s.TimeZone);
        var (at, _) = HandSet(dueAt, dueDate, zone);
        if (at is not null) return (at, false);
        var target = Sla.CompleteBy(s, priority, r.CreatedAt);
        if (priority != r.Priority)
        {
            if (target is not null) return (target, true);
            // The new priority has no completion target: the requester's "Needed by", else the deadline it already had.
            return (r.RequiredBy is { } d ? Sla.EndOfDay(d, zone) : r.DueAt, false);
        }
        if (r.DueAt is null && target is not null) return (target, true); // targets set after the request was raised
        return (r.DueAt, r.DueFromTarget);
    }
}
