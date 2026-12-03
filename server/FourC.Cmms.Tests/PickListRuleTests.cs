using FourC.Cmms.Core.Inventory;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: the pick list's rules without a database: which jobs are on a day's list, shelf order and what goes back.</summary>
public class PickListRuleTests
{
    private static DateOnly D(int day) => new DateOnly(2026, 11, 10).AddDays(day);

    [Fact]
    public void Day_includes_jobs_planned_or_due_by_the_day_and_marks_earlier_ones_late()
    {
        Assert.Equal((true, false), PickLists.ForDay(D(0), D(0), null, null));   // planned for the day itself: on time
        Assert.Equal((true, true), PickLists.ForDay(D(0), D(-2), D(5), null));   // planned two days ago: late
        Assert.Equal((false, false), PickLists.ForDay(D(0), D(1), null, null));  // tomorrow: not yet
        Assert.Equal((false, false), PickLists.ForDay(D(0), D(3), D(-9), null)); // its planned start rules, not the due date
    }

    [Fact]
    public void Job_without_planned_start_uses_its_due_date()
    {
        Assert.Equal((true, false), PickLists.ForDay(D(0), null, D(0), null));
        Assert.Equal((true, true), PickLists.ForDay(D(0), null, D(-1), null));
        Assert.Equal((false, false), PickLists.ForDay(D(0), null, D(2), null));
        Assert.Equal((false, false), PickLists.ForDay(D(0), null, null, null));  // no date, no request: only the work order view lists it
    }

    [Fact]
    public void Request_needed_earlier_brings_the_line_forward_as_late()
    {
        Assert.Equal((true, true), PickLists.ForDay(D(0), D(5), null, D(-1)));   // the job is for next week, the request was needed yesterday
        Assert.Equal((true, false), PickLists.ForDay(D(0), D(5), null, D(0)));   // needed today: on the list, not late
        Assert.Equal((true, true), PickLists.ForDay(D(0), null, null, D(-3)));   // no job dates at all, only the request
        Assert.Equal((false, false), PickLists.ForDay(D(0), D(5), null, D(2)));  // needed later than the day: nothing brings it in
        Assert.Equal((true, true), PickLists.ForDay(D(0), D(-1), null, D(3)));   // the job itself is late; the later request changes nothing
        Assert.Equal((true, false), PickLists.ForDay(D(0), D(0), null, D(3)));
    }

    [Fact]
    public void Bins_sort_naturally()
    {
        static List<string?> Sorted(params string?[] bins) => bins.Order(Comparer<string?>.Create(PickLists.CompareBins)).ToList();

        Assert.Equal(["A-2", "A-10", "B-1"], Sorted("B-1", "A-10", "A-2"));
        Assert.Equal(["رف-٢", "رف-١٠"], Sorted("رف-١٠", "رف-٢"));                // Arabic-Indic digits by value
        Assert.Equal(["A-٢", "A-10"], Sorted("A-10", "A-٢"));                     // Western and Arabic-Indic digits mix
        Assert.Equal(["a-1", "B-1"], Sorted("B-1", "a-1"));                       // letters without regard to case
        Assert.Equal(["A1", null, "  "], Sorted(null, "A1", "  "));              // no bin last, whether null or blank
        Assert.Equal(0, PickLists.CompareBins(null, ""));
        Assert.True(PickLists.CompareBins("A-2", "A-02") == 0);                   // leading zeros do not matter to the value
        Assert.True(PickLists.CompareBins("A-1", "A-1-1") < 0);                   // a shorter bin before its sub-bins
    }

    [Fact]
    public void Put_back_is_staged_above_what_is_still_needed()
    {
        Assert.Equal(0m, PickLists.PutBack(3m, 5m));
        Assert.Equal(0m, PickLists.PutBack(5m, 5m));
        Assert.Equal(2m, PickLists.PutBack(5m, 3m));
        Assert.Equal(5m, PickLists.PutBack(5m, 0m));   // the job is closed: all of it goes back
        Assert.Equal(0m, PickLists.PutBack(0m, 0m));
    }
}
