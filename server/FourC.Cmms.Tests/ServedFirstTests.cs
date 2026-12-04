using FourC.Cmms.Core.Inventory;

namespace FourC.Cmms.Tests;

public class ServedFirstTests
{
    private static DateOnly D(int day) => new DateOnly(2026, 11, 1).AddDays(day);

    private static PlanLine Line(string number, DateOnly? due, decimal reserved, decimal staged = 0, DateOnly? start = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), number, due, start, reserved, staged);

    [Fact]
    public void With_nothing_staged_shortages_are_unchanged()
    {
        var rnd = new Random(34);
        for (var round = 0; round < 200; round++)
        {
            var lines = Enumerable.Range(0, rnd.Next(0, 9)).Select(i => Line($"WO-{rnd.Next(1, 6)}",
                rnd.Next(4) == 0 ? null : D(rnd.Next(0, 5)), rnd.Next(0, 13) / 2m,
                start: rnd.Next(3) == 0 ? null : D(rnd.Next(0, 3)))).ToList();
            var onHand = rnd.Next(-4, 41) / 2m;
            var expected = ShortagesOracle.Shortages(onHand, lines);
            var actual = Reservations.Shortages(onHand, lines);
            Assert.Equal(expected.Count, actual.Count);
            foreach (var l in lines) Assert.Equal(expected[l.LineId], actual[l.LineId]);
        }
    }

    [Fact]
    public void Staged_quantity_is_served_before_earlier_due_jobs()
    {
        var early = Line("WO-1", D(1), 5);
        var staged = Line("WO-2", D(10), 5, staged: 4);
        var s = Reservations.Shortages(6m, [early, staged]);
        // Its 4 staged are kept for it; of the 2 left, the earlier job takes both, so the staged job is short only 1 of 5.
        Assert.Equal(1m, s[staged.LineId]);
        Assert.Equal(3m, s[early.LineId]);
    }

    [Fact]
    public void Staged_above_still_reserved_counts_only_what_is_still_reserved()
    {
        var early = Line("WO-1", D(1), 5);
        var staged = Line("WO-2", D(10), 2, staged: 9);
        var s = Reservations.Shortages(6m, [early, staged]);
        Assert.Equal(0m, s[staged.LineId]);
        Assert.Equal(1m, s[early.LineId]);
    }

    [Fact]
    public void Issue_to_another_job_reports_the_staged_job_as_shorted()
    {
        var staged = Line("WO-2", D(10), 5, staged: 5);
        var other = Line("WO-1", D(1), 3);
        var changes = Reservations.WouldShort(5m, [staged, other], 2m, other.WorkOrderId);
        var c = Assert.Single(changes);
        Assert.Equal(staged.WorkOrderId, c.WorkOrderId);
        Assert.Equal(2m, c.MoreShort);
    }

    [Fact]
    public void Issue_to_the_staged_job_uses_its_own_staged_stock_first()
    {
        var staged = Line("WO-2", D(10), 5, staged: 5);
        var other = Line("WO-1", D(1), 3);
        Assert.Empty(Reservations.WouldShort(8m, [staged, other], 5m, staged.WorkOrderId));
    }

    [Fact]
    public void CanStage_is_what_is_left_after_other_staged_lines()
    {
        var a = Line("WO-1", D(1), 5, staged: 4);
        var b = Line("WO-2", D(2), 5);
        var c = Line("WO-3", D(3), 3, staged: 9);
        Assert.Equal(3m, Reservations.CanStage(10m, [a, b, c], b.LineId));
        Assert.Equal(5m, Reservations.CanStage(20m, [a, b, c], b.LineId));
        Assert.Equal(0m, Reservations.CanStage(-2m, [a, b, c], b.LineId));
        Assert.Equal(0m, Reservations.CanStage(6m, [a, b, c], b.LineId));
    }

    [Fact]
    public void A_partial_issue_lowers_the_staged_of_that_line_by_what_was_issued()
    {
        // The job still needs 8 and has 5 staged; 3 are issued to it, so afterwards it needs 5 and has 2 staged (not 5).
        var staged = Line("WO-2", D(10), 8, staged: 5);
        var other = Line("WO-1", D(1), 4);
        // Before: 5 staged are kept for it, the earlier job takes the other 3 (1 short). After: on hand 5, 2 staged kept, the earlier job again takes 3 (1 short).
        // Had the staged stayed at 5, all 5 on hand would be kept for the staged job and the earlier job would be 4 short: 3 more.
        Assert.Empty(Reservations.WouldShort(8m, [staged, other], 3m, staged.WorkOrderId));
    }
}
