using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Tenancy;
using Xunit.Abstractions;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: count due dates: fixed phases, even spread over the working days, moves forward off days off, never before today. No database.</summary>
public class CountSlotTests(ITestOutputHelper output)
{
    /// <summary>A Sunday; Friday and Saturday are the days off.</summary>
    private static readonly DateOnly Sunday = new(2027, 1, 3);
    private static readonly IReadOnlySet<DayOfWeek> SundayToThursday = new HashSet<DayOfWeek> { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday };

    private static CountCycle Cycle(int interval, DateOnly? since = null) => new(since ?? Sunday, interval, SundayToThursday);

    private static Guid NextGuid(Random r) { var b = new byte[16]; r.NextBytes(b); return new Guid(b); }

    private sealed record Level(Guid Part, Guid Store, AbcClass Class);

    /// <summary>The seeded stock of the spread tests: 8,000 C, 400 B and 100 A levels of one store.</summary>
    private static List<Level> Seeded()
    {
        var r = new Random(20270103);
        var store = NextGuid(r);
        return [.. Enumerable.Range(0, 8000).Select(_ => new Level(NextGuid(r), store, AbcClass.C)),
                .. Enumerable.Range(0, 400).Select(_ => new Level(NextGuid(r), store, AbcClass.B)),
                .. Enumerable.Range(0, 100).Select(_ => new Level(NextGuid(r), store, AbcClass.A))];
    }

    private static CountCycle CycleOf(AbcClass c) => Cycle(c switch { AbcClass.A => 30, AbcClass.B => 90, _ => 365 });

    /// <summary>Counts of due dates per day in [from, to), following each level's dates by <paramref name="first"/> then a full interval after each count.</summary>
    private static int[] Spread(IEnumerable<Level> levels, Func<Level, DateOnly> first, DateOnly from, DateOnly to)
    {
        var perDay = new int[to.DayNumber - from.DayNumber];
        foreach (var l in levels)
            for (var due = first(l); due < to; due = CountSlots.AfterCycleCount(CycleOf(l.Class), l.Part, l.Store, due))
                if (due >= from) perDay[due.DayNumber - from.DayNumber]++;
        return perDay;
    }

    private void AssertEven(int[] perDay, DateOnly from, string what)
    {
        var onDaysOff = Enumerable.Range(0, perDay.Length).Where(i => !SundayToThursday.Contains(from.AddDays(i).DayOfWeek)).Sum(i => perDay[i]);
        Assert.Equal(0, onDaysOff);
        var working = Enumerable.Range(0, perDay.Length).Count(i => SundayToThursday.Contains(from.AddDays(i).DayOfWeek));
        var average = (double)perDay.Sum() / working;
        var max = perDay.Max();
        output.WriteLine($"{what}: total {perDay.Sum()} over {working} working days, average {average:0.00}, max {max} ({max / average:0.00} x average)");
        Assert.True(max <= 2 * average, $"{what}: max {max} is over twice the average {average:0.00}");
    }

    [Fact]
    public void Phase_is_fixed_for_a_part_and_store()
    {
        var part = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var store = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        // SHA-256 of the part's bytes then the store's, bytes 0-7 for the phase and 8-15 for the shift, as little-endian numbers.
        Assert.Equal(17, CountSlots.Phase(part, store, 30));
        Assert.Equal(17, CountSlots.Phase(part, store, 90));
        Assert.Equal(162, CountSlots.Phase(part, store, 365));
        Assert.Equal(1, CountSlots.Shift(part, store, 5));
        Assert.Equal(3, CountSlots.Shift(part, store, 7));
        // The same pair always gives the same answer; other pairs spread over the whole interval.
        Assert.Equal(CountSlots.Phase(part, store, 365), CountSlots.Phase(part, store, 365));
        var r = new Random(7);
        var phases = Enumerable.Range(0, 2000).Select(_ => CountSlots.Phase(NextGuid(r), store, 30)).ToList();
        Assert.All(phases, p => Assert.InRange(p, 0, 29));
        Assert.Equal(30, phases.Distinct().Count());
        Assert.NotEqual(CountSlots.Phase(part, store, 365), CountSlots.Phase(store, part, 365));
    }

    [Fact]
    public void First_placing_spreads_levels_evenly()
    {
        var levels = Seeded();
        var to = Sunday.AddDays(365);
        var perDay = Spread(levels, l => CountSlots.FirstPlacing(CycleOf(l.Class), l.Part, l.Store, Sunday, null), Sunday, to);
        AssertEven(perDay, Sunday, "first placing");
    }

    [Fact]
    public void After_a_full_count_dues_stay_spread()
    {
        var levels = Seeded();
        var counted = Sunday.AddDays(21); // everything counted on one day, in the middle of the cycle
        var next = levels.ToDictionary(l => l, l => CountSlots.AfterOtherCount(CycleOf(l.Class), l.Part, l.Store, counted, counted));
        Assert.All(next, kv => Assert.True(kv.Value >= counted));
        // The first year after the full count is the settling in (A comes due in a month, C in a year); the next year is the steady state.
        var from = counted.AddDays(365);
        var perDay = Spread(levels, l => next[l], from, from.AddDays(365));
        AssertEven(perDay, from, "year after a full count");
    }

    [Fact]
    public void After_a_cycle_count_next_due_is_exactly_the_interval()
    {
        var part = Guid.NewGuid(); var store = Guid.NewGuid();
        var counted = Sunday.AddDays(7); // a Sunday: 30 days on is a Tuesday
        Assert.Equal(counted.AddDays(30), CountSlots.AfterCycleCount(Cycle(30), part, store, counted));
        Assert.Equal(counted.AddDays(7), CountSlots.AfterCycleCount(Cycle(7), part, store, counted));
        // Counted on a Monday, 30 days later is a Wednesday: still exactly the interval.
        Assert.Equal(counted.AddDays(1).AddDays(30), CountSlots.AfterCycleCount(Cycle(30), part, store, counted.AddDays(1)));
    }

    [Fact]
    public void Class_change_re_places_the_level_and_never_later_when_shorter()
    {
        var r = new Random(11);
        var today = Sunday.AddDays(100);
        var shorter = Cycle(30);
        for (var i = 0; i < 200; i++)
        {
            Guid part = NextGuid(r), store = NextGuid(r);
            var counted = today.AddDays(-r.Next(0, 60));
            var placed = CountSlots.FirstPlacing(shorter, part, store, today, counted);
            // Already due earlier than the new class would place it: that date stays (never later when shorter).
            var early = today.AddDays(r.Next(0, 5));
            var kept = CountSlots.OnClassChange(shorter, part, store, today, counted, early, oldInterval: 90);
            Assert.Equal(early < placed ? early : placed, kept);
            // Due later than the new placing: re-placed earlier, to the new class's slot.
            Assert.Equal(placed, CountSlots.OnClassChange(shorter, part, store, today, counted, placed.AddDays(40), oldInterval: 90));
            // A longer interval has no cap: it is simply re-placed.
            Assert.Equal(CountSlots.FirstPlacing(Cycle(365), part, store, today, counted), CountSlots.OnClassChange(Cycle(365), part, store, today, counted, today.AddDays(1), oldInterval: 30));
            // Not set yet and never counted: the first slot from today.
            Assert.Equal(CountSlots.FirstPlacing(shorter, part, store, today, null), CountSlots.OnClassChange(shorter, part, store, today, null, null, oldInterval: 90));
        }
    }

    [Fact]
    public void A_shorter_interval_keeps_an_overdue_date_overdue()
    {
        var r = new Random(13);
        var today = Sunday.AddDays(100);
        for (var i = 0; i < 100; i++)
        {
            Guid part = NextGuid(r), store = NextGuid(r);
            var overdue = today.AddDays(-r.Next(1, 40));
            // Never later than the date it has, even though that date is before today.
            Assert.Equal(overdue, CountSlots.OnClassChange(Cycle(30), part, store, today, today.AddDays(-r.Next(0, 60)), overdue, oldInterval: 90));
            // A longer interval has no such cap: the new date is never before today.
            Assert.True(CountSlots.OnClassChange(Cycle(365), part, store, today, null, overdue, oldInterval: 30) >= today);
        }
    }

    [Fact]
    public void Non_working_days_move_forward_to_a_fixed_working_day()
    {
        var c = Cycle(30);
        var friday = Sunday.AddDays(5); var saturday = Sunday.AddDays(6); var monday = Sunday.AddDays(1);
        Assert.Equal(DayOfWeek.Friday, friday.DayOfWeek);
        // The (shift + 1)-th working day after the day off.
        Assert.Equal(Sunday.AddDays(7), CountSlots.OnWorkingDay(c, friday, 0));
        Assert.Equal(Sunday.AddDays(8), CountSlots.OnWorkingDay(c, friday, 1));
        Assert.Equal(Sunday.AddDays(11), CountSlots.OnWorkingDay(c, friday, 4));
        Assert.Equal(Sunday.AddDays(7), CountSlots.OnWorkingDay(c, saturday, 0));
        Assert.Equal(Sunday.AddDays(11), CountSlots.OnWorkingDay(c, saturday, 4));
        // A working day stays where it is, whatever the shift.
        Assert.Equal(monday, CountSlots.OnWorkingDay(c, monday, 3));
        // Placed dates are always working days, never before the raw slot, and the same each time.
        var r = new Random(5);
        for (var i = 0; i < 500; i++)
        {
            Guid part = NextGuid(r), store = NextGuid(r);
            var today = Sunday.AddDays(r.Next(0, 400));
            var due = CountSlots.FirstPlacing(c, part, store, today, null);
            Assert.Contains(due.DayOfWeek, SundayToThursday);
            Assert.Equal(due, CountSlots.FirstPlacing(c, part, store, today, null));
        }
    }

    [Fact]
    public void Never_before_today()
    {
        var r = new Random(3);
        var today = Sunday.AddDays(900);
        for (var i = 0; i < 300; i++)
        {
            Guid part = NextGuid(r), store = NextGuid(r);
            foreach (var interval in new[] { 30, 90, 365 })
            {
                var c = Cycle(interval);
                var old = today.AddDays(-r.Next(0, 1500)); // counted long ago, or lately
                Assert.True(CountSlots.FirstPlacing(c, part, store, today, old) >= today);
                Assert.True(CountSlots.FirstPlacing(c, part, store, today, null) >= today);
                Assert.True(CountSlots.AfterOtherCount(c, part, store, old, today) >= today);
                Assert.True(CountSlots.OnClassChange(c, part, store, today, old, null, oldInterval: interval) >= today);
                Assert.True(CountSlots.OnClassChange(c, part, store, today, old, today.AddDays(400), oldInterval: 365 + interval) >= today);
            }
        }
    }

    [Fact]
    public void Keep_up_for_8500_C_levels_five_days_is_33()
    {
        var s = new InventorySettings();
        Assert.Equal(33, CountSlots.KeepUp(0, 0, 8500, s, 5));
        Assert.Equal(0, CountSlots.KeepUp(0, 0, 0, s, 5));
        // Exactly one a day when a week's worth of lines is a week's cycle: 30 A levels on a 30-day cycle, seven days.
        Assert.Equal(1, CountSlots.KeepUp(30, 0, 0, s, 7));
        Assert.Equal(2, CountSlots.KeepUp(31, 0, 0, s, 7));
    }

    [Fact]
    public void Working_days_come_from_the_organizations_hours()
    {
        Assert.Equal(7, CountSlots.WorkingDays(new TenantSettings()).Count);
        var week = new TenantSettings { WorkingHours = [.. SundayToThursday.Select(d => new WorkingDay(d, "08:00", "16:00"))] };
        Assert.Equal(SundayToThursday, CountSlots.WorkingDays(week));
    }
}
