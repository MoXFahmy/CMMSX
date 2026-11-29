using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Api.Features;

/// <summary>The subscription cycle's rules (0.29.4): pure, so every boundary can be tested without a database.</summary>
public static class SubscriptionRules
{
    /// <summary>"Ending soon" starts this many days before Ends on.</summary>
    public const int EndingSoonDays = 30;
    /// <summary>Read-only lasts this many days from Ends on.</summary>
    public const int ReadOnlyDays = 14;
    /// <summary>An organization is due for deletion this many days after it was suspended.</summary>
    public const int DeletionAfterDays = 90;
    /// <summary>Reminders go out this many days before Ends on.</summary>
    public static readonly int[] ReminderDays = [30, 14, 7];

    /// <summary>The organization's date today, in its time zone: a day starts on time wherever the organization is.</summary>
    public static DateOnly Today(string timeZone, DateTimeOffset now) => Sla.LocalDay(now, Sla.Zone(timeZone));

    /// <summary>The state the dates (or a manual suspension) put an organization in on <paramref name="today"/>.</summary>
    public static SubscriptionState Target(PlanKind kind, DateOnly? endsOn, bool suspendedManually, DateOnly? suspendedOn, DateOnly today)
    {
        if (suspendedManually)
            return DeletionDueOn(suspendedOn) is { } due && today >= due ? SubscriptionState.DueForDeletion : SubscriptionState.Suspended;
        if (kind == PlanKind.Internal || endsOn is not { } end) return SubscriptionState.Active;
        var daysLeft = end.DayNumber - today.DayNumber;
        if (daysLeft > EndingSoonDays) return SubscriptionState.Active;
        if (daysLeft >= 1) return SubscriptionState.EndingSoon;
        var daysSince = -daysLeft;
        if (daysSince < ReadOnlyDays) return SubscriptionState.ReadOnly;
        return daysSince < ReadOnlyDays + DeletionAfterDays ? SubscriptionState.Suspended : SubscriptionState.DueForDeletion;
    }

    /// <summary>The day an organization is suspended when its dates run out.</summary>
    public static DateOnly SuspendedOn(DateOnly endsOn) => endsOn.AddDays(ReadOnlyDays);

    /// <summary>The day read-only ends ("you can view and export your data until 15 Mar").</summary>
    public static DateOnly? ReadOnlyUntil(DateOnly? endsOn) => endsOn?.AddDays(ReadOnlyDays);

    /// <summary>The day a suspended organization is due for deletion.</summary>
    public static DateOnly? DeletionDueOn(DateOnly? suspendedOn) => suspendedOn?.AddDays(DeletionAfterDays);

    /// <summary>
    /// The reminder (30, 14 or 7) to send today, or null: the smallest threshold that has been reached, unless it (or a closer one) was
    /// already sent for this Ends on. None for Internal plans, no end date, or once the end has come.
    /// </summary>
    public static int? ReminderDue(PlanKind kind, DateOnly? endsOn, int? reminderSent, DateOnly today)
    {
        if (kind == PlanKind.Internal || endsOn is not { } end) return null;
        var daysLeft = end.DayNumber - today.DayNumber;
        if (daysLeft <= 0) return null;
        var reached = ReminderDays.Where(d => d >= daysLeft).ToList();
        if (reached.Count == 0) return null;
        var due = reached.Min();
        return reminderSent is not { } sent || sent > due ? due : null;
    }
}
