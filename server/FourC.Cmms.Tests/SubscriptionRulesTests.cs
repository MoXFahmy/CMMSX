using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Tenancy;

namespace FourC.Cmms.Tests;

/// <summary>The subscription cycle's rules (0.29.4), with no database: every boundary of the day counts.</summary>
public class SubscriptionRulesTests
{
    private static readonly DateOnly Today = new(2027, 3, 1);

    private static DateOnly Ends(int daysFromToday) => Today.AddDays(daysFromToday);

    [Theory]
    [InlineData(31, SubscriptionState.Active)]
    [InlineData(30, SubscriptionState.EndingSoon)]
    [InlineData(1, SubscriptionState.EndingSoon)]
    [InlineData(0, SubscriptionState.ReadOnly)]
    [InlineData(-13, SubscriptionState.ReadOnly)]
    [InlineData(-14, SubscriptionState.Suspended)]
    [InlineData(-103, SubscriptionState.Suspended)]
    [InlineData(-104, SubscriptionState.DueForDeletion)]
    public void Dates_decide_the_state(int endsInDays, SubscriptionState expected) =>
        Assert.Equal(expected, SubscriptionRules.Target(PlanKind.Paid, Ends(endsInDays), false, null, Today));

    [Theory]
    [InlineData(PlanKind.Trial)]
    [InlineData(PlanKind.Paid)]
    public void Trials_and_paid_plans_follow_the_same_dates(PlanKind kind) =>
        Assert.Equal(SubscriptionState.ReadOnly, SubscriptionRules.Target(kind, Ends(-5), false, null, Today));

    [Fact]
    public void Internal_never_moves() =>
        Assert.Equal(SubscriptionState.Active, SubscriptionRules.Target(PlanKind.Internal, Ends(-200), false, null, Today));

    [Fact]
    public void No_end_date_never_moves() =>
        Assert.Equal(SubscriptionState.Active, SubscriptionRules.Target(PlanKind.Paid, null, false, null, Today));

    [Fact]
    public void A_manual_suspension_holds_whatever_the_dates_say()
    {
        Assert.Equal(SubscriptionState.Suspended, SubscriptionRules.Target(PlanKind.Paid, Ends(365), true, Today, Today));
        Assert.Equal(SubscriptionState.Suspended, SubscriptionRules.Target(PlanKind.Internal, null, true, Today.AddDays(-89), Today));
    }

    [Fact]
    public void A_manual_suspension_is_due_for_deletion_after_90_days()
    {
        Assert.Equal(SubscriptionState.DueForDeletion, SubscriptionRules.Target(PlanKind.Paid, Ends(365), true, Today.AddDays(-90), Today));
        Assert.Equal(SubscriptionState.Suspended, SubscriptionRules.Target(PlanKind.Paid, Ends(365), true, Today.AddDays(-89), Today));
    }

    [Fact]
    public void The_constants_are_the_owners_numbers()
    {
        Assert.Equal(30, SubscriptionRules.EndingSoonDays);
        Assert.Equal(14, SubscriptionRules.ReadOnlyDays);
        Assert.Equal(90, SubscriptionRules.DeletionAfterDays);
        Assert.Equal([30, 14, 7], SubscriptionRules.ReminderDays);
    }

    [Fact]
    public void Dates_derived_from_the_end()
    {
        var ends = new DateOnly(2027, 3, 1);
        Assert.Equal(new DateOnly(2027, 3, 15), SubscriptionRules.SuspendedOn(ends));
        Assert.Equal(new DateOnly(2027, 3, 15), SubscriptionRules.ReadOnlyUntil(ends));
        Assert.Null(SubscriptionRules.ReadOnlyUntil(null));
        Assert.Equal(new DateOnly(2027, 6, 13), SubscriptionRules.DeletionDueOn(new DateOnly(2027, 3, 15)));
        Assert.Null(SubscriptionRules.DeletionDueOn(null));
    }

    [Fact]
    public void Reminders_fire_once_per_threshold()
    {
        Assert.Null(SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(31), null, Today));
        Assert.Equal(30, SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(30), null, Today));
        Assert.Null(SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(30), 30, Today));
        Assert.Equal(14, SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(13), 30, Today));
        Assert.Equal(14, SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(10), null, Today));
        Assert.Equal(7, SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(7), 14, Today));
        Assert.Null(SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(7), 7, Today));
        Assert.Null(SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(0), null, Today));
        Assert.Null(SubscriptionRules.ReminderDue(PlanKind.Paid, Ends(-3), null, Today));
        Assert.Null(SubscriptionRules.ReminderDue(PlanKind.Internal, Ends(10), null, Today));
        Assert.Null(SubscriptionRules.ReminderDue(PlanKind.Paid, null, null, Today));
    }

    [Fact]
    public void Today_uses_the_time_zone()
    {
        // 23:30 UTC on 28 Feb is already 1 March in Cairo (UTC+2 in winter).
        var now = new DateTimeOffset(2027, 2, 28, 23, 30, 0, TimeSpan.Zero);
        var cairo = SubscriptionRules.Today("Africa/Cairo", now);
        Assert.Equal(new DateOnly(2027, 3, 1), cairo);
        Assert.Equal(new DateOnly(2027, 2, 28), SubscriptionRules.Today("UTC", now));
        Assert.Equal(SubscriptionState.ReadOnly, SubscriptionRules.Target(PlanKind.Paid, new DateOnly(2027, 3, 1), false, null, cairo));
    }

    [Fact]
    public void Writable_leaves_out_organizations_that_cannot_accept_changes()
    {
        Tenant T(string slug, SubscriptionState state, bool active = true) => new() { Name = slug, Slug = slug, State = state, IsActive = active };
        var all = new[]
        {
            T("a", SubscriptionState.Active), T("e", SubscriptionState.EndingSoon), T("r", SubscriptionState.ReadOnly), T("s", SubscriptionState.Suspended, false),
            T("d", SubscriptionState.DueForDeletion, false), T("off", SubscriptionState.Active, false),
        };
        Assert.Equal(["a", "e"], all.AsQueryable().Writable().Select(t => t.Slug).ToArray());
    }
}
