using FourC.Cmms.Core.Safety;
using Xunit;

namespace FourC.Cmms.Tests;

// 0.40.0 Task 2: the start, completion, cancel, delete and site rules over loaded rows. Pure functions, no database.
public class PermitGateTests
{
    private static readonly Guid Hot = Guid.NewGuid();
    private static readonly Guid Cse = Guid.NewGuid();
    private static DateTimeOffset At(int h, int m = 0, int s = 0) => new(2026, 12, 5, h, m, s, TimeSpan.Zero);

    private static GateRequirement[] ReqHot => [new(Hot, "Hot work")];

    private static GatePermit Permit(PermitStatus status, Guid? type = null, string number = "PTW-00012", DateTimeOffset? issued = null, DateTimeOffset? to = null, DateTimeOffset? first = null) =>
        new(Guid.NewGuid(), type ?? Hot, number, status, issued, to, first);

    private static GatePermit HotIssued() => Permit(PermitStatus.Issued, issued: At(9), to: At(17), first: At(9));

    private static GateIsolation Lock(string code = "MCC-2 breaker 14", DateTimeOffset? applied = null, DateTimeOffset? verified = null, DateTimeOffset? removed = null, DateTimeOffset? signed = null) =>
        new(Guid.NewGuid(), code, applied, verified, removed, signed);

    [Fact]
    public void No_rows_no_block()
    {
        foreach (var t in new[] { At(0), At(12), At(23, 59) })
        {
            Assert.Null(PermitGate.StartBlock([], [], [], t));
            Assert.Null(PermitGate.CompleteBlock([], [], []));
        }
        // Permits without a requirement never block either.
        Assert.Null(PermitGate.StartBlock([], [Permit(PermitStatus.Requested)], [], At(12)));
    }

    [Fact]
    public void Issued_means_issued_at_the_start_time()
    {
        var p = new[] { HotIssued() };
        Assert.Null(PermitGate.StartBlock(ReqHot, p, [], At(9)));
        Assert.Null(PermitGate.StartBlock(ReqHot, p, [], At(16, 59, 59)));

        var early = PermitGate.StartBlock(ReqHot, p, [], At(8, 55));
        Assert.NotNull(early);
        Assert.Equal(["This work can't start until its permit is issued: Hot work: PTW-00012 was issued after this start."], early!.Messages);

        var late = PermitGate.StartBlock(ReqHot, p, [], At(17));
        Assert.Equal(["This work can't start until its permit is issued: Hot work: PTW-00012 has expired."], late!.Messages);
    }

    [Theory]
    [InlineData(PermitStatus.Requested, "Hot work: PTW-00012 is requested, not issued")]
    [InlineData(PermitStatus.Approved, "Hot work: PTW-00012 is approved, not issued")]
    [InlineData(PermitStatus.Suspended, "Hot work: PTW-00012 is suspended")]
    [InlineData(PermitStatus.Closed, "Hot work: no permit requested")]
    [InlineData(PermitStatus.Cancelled, "Hot work: no permit requested")]
    public void Permit_items_by_status(PermitStatus status, string item)
    {
        var block = PermitGate.StartBlock(ReqHot, [Permit(status, issued: At(9), to: At(17))], [], At(12));
        Assert.NotNull(block);
        Assert.Equal([item], block!.PermitItems);
        Assert.Empty(block.LockItems);
        Assert.Equal([$"This work can't start until its permit is issued: {item}."], block.Messages);
    }

    [Fact]
    public void No_permit_at_all_and_two_failing_requirements()
    {
        Assert.Equal(["Hot work: no permit requested"], PermitGate.StartBlock(ReqHot, [], [], At(12))!.PermitItems);

        var block = PermitGate.StartBlock(
            [new(Hot, "Hot work"), new(Cse, "Confined space entry")],
            [Permit(PermitStatus.Requested), Permit(PermitStatus.Approved, Cse, "PTW-00013")], [], At(12));
        Assert.Equal(["Hot work: PTW-00012 is requested, not issued", "Confined space entry: PTW-00013 is approved, not issued"], block!.PermitItems);
        Assert.Single(block.Messages);
        Assert.Equal("This work can't start until its permit is issued: Hot work: PTW-00012 is requested, not issued; Confined space entry: PTW-00013 is approved, not issued.", block.Messages[0]);
    }

    [Fact]
    public void A_live_permit_beats_a_closed_one_and_another_type_does_not_count()
    {
        var closed = Permit(PermitStatus.Closed, issued: At(1), to: At(2), first: At(1));
        Assert.Null(PermitGate.StartBlock(ReqHot, [closed, HotIssued()], [], At(12)));
        // An issued permit of another type does not cover this requirement.
        var other = Permit(PermitStatus.Issued, Cse, "PTW-00013", At(9), At(17), At(9));
        Assert.Equal(["Hot work: no permit requested"], PermitGate.StartBlock(ReqHot, [other], [], At(12))!.PermitItems);
    }

    [Fact]
    public void Locks_at_the_start_time()
    {
        var on = Lock(applied: At(8), verified: At(8, 10));
        var notChecked = PermitGate.StartBlock([], [], [on], At(8, 5));
        Assert.Equal(["This work can't start until its locks are on and checked: MCC-2 breaker 14: not checked."], notChecked!.Messages);
        Assert.Null(PermitGate.StartBlock([], [], [on], At(8, 10)));

        var never = PermitGate.StartBlock([], [], [Lock()], At(9));
        Assert.Equal(["This work can't start until its locks are on and checked: MCC-2 breaker 14: not applied."], never!.Messages);

        var removed = Lock(applied: At(8), verified: At(8, 10), removed: At(8, 20));
        Assert.Equal(["This work can't start until its locks are on and checked: MCC-2 breaker 14: removed."], PermitGate.StartBlock([], [], [removed], At(8, 30))!.Messages);
        Assert.Null(PermitGate.StartBlock([], [], [removed], At(8, 15)));
    }

    [Fact]
    public void Both_parts_give_two_messages()
    {
        var block = PermitGate.StartBlock(ReqHot, [], [Lock(applied: At(8))], At(9));
        Assert.Equal(["Hot work: no permit requested"], block!.PermitItems);
        Assert.Equal(["MCC-2 breaker 14: not checked"], block.LockItems);
        Assert.Equal(
        [
            "This work can't start until its permit is issued: Hot work: no permit requested.",
            "This work can't start until its locks are on and checked: MCC-2 breaker 14: not checked.",
        ], block.Messages);
    }

    [Fact]
    public void Completion()
    {
        Assert.Null(PermitGate.CompleteBlock(ReqHot, [Permit(PermitStatus.Closed, issued: At(9), to: At(17), first: At(9))], []));

        var none = PermitGate.CompleteBlock(ReqHot, [Permit(PermitStatus.Requested)], []);
        Assert.Equal(["This work needs its permit before it can be completed: Hot work."], none!.Messages);

        var step = new (GateIsolation Row, string? Item)[]
        {
            (Lock(), "MCC-2 breaker 14: never applied"),
            (Lock(applied: At(8)), "MCC-2 breaker 14: not checked"),
            (Lock(verified: At(9)), "MCC-2 breaker 14: never applied"),
            (Lock(applied: At(8), verified: At(9)), "MCC-2 breaker 14: still on"),
            (Lock(applied: At(8), verified: At(9), removed: At(10)), "MCC-2 breaker 14: removal not signed off"),
            (Lock(applied: At(8), verified: At(9), removed: At(10), signed: At(11)), null),
        };
        foreach (var (row, item) in step)
        {
            var block = PermitGate.CompleteBlock([], [], [row]);
            if (item is null) { Assert.Null(block); continue; }
            Assert.Equal([item], block!.LockItems);
            Assert.Equal([$"Every lock must go on, be checked, come off and be signed off before the work is completed: {item}."], block.Messages);
        }
    }

    [Fact]
    public void Completion_gives_permit_sentence_first()
    {
        var block = PermitGate.CompleteBlock(ReqHot, [], [Lock()]);
        Assert.Equal(2, block!.Messages.Count);
        Assert.StartsWith("This work needs its permit", block.Messages[0]);
        Assert.StartsWith("Every lock must go on", block.Messages[1]);
    }

    [Fact]
    public void Cancel_delete_and_site_rules()
    {
        var on = Lock(applied: At(8));
        var removed = Lock(applied: At(8), removed: At(9));
        Assert.True(PermitGate.LockOn(on));
        Assert.False(PermitGate.LockOn(removed));
        Assert.False(PermitGate.LockOn(Lock()));

        Assert.True(PermitGate.CancelBlocks([], [on]));
        Assert.True(PermitGate.CancelBlocks([Permit(PermitStatus.Issued)], []));
        Assert.True(PermitGate.CancelBlocks([Permit(PermitStatus.Suspended)], []));
        Assert.False(PermitGate.CancelBlocks([Permit(PermitStatus.Requested), Permit(PermitStatus.Approved, Cse)], [removed, Lock()]));

        Assert.True(PermitGate.DeleteBlocks([], [removed]));
        Assert.True(PermitGate.DeleteBlocks([], [on]));
        Assert.True(PermitGate.DeleteBlocks([Permit(PermitStatus.Closed, first: At(9))], []));
        Assert.False(PermitGate.DeleteBlocks([Permit(PermitStatus.Requested)], [Lock()]));

        Assert.True(PermitGate.SiteLocks([], [Lock()]));
        Assert.True(PermitGate.SiteLocks([Permit(PermitStatus.Requested)], []));
        Assert.True(PermitGate.SiteLocks([Permit(PermitStatus.Suspended)], []));
        Assert.False(PermitGate.SiteLocks([Permit(PermitStatus.Closed), Permit(PermitStatus.Cancelled)], []));
    }

    [Fact]
    public void IsLive_and_IssuedAt()
    {
        foreach (var s in new[] { PermitStatus.Requested, PermitStatus.Approved, PermitStatus.Issued, PermitStatus.Suspended }) Assert.True(PermitGate.IsLive(s));
        foreach (var s in new[] { PermitStatus.Closed, PermitStatus.Cancelled }) Assert.False(PermitGate.IsLive(s));

        var p = HotIssued();
        Assert.False(PermitGate.IssuedAt(p, At(8, 59)));
        Assert.True(PermitGate.IssuedAt(p, At(9)));
        Assert.True(PermitGate.IssuedAt(p, At(16, 59, 59)));
        Assert.False(PermitGate.IssuedAt(p, At(17)));
        Assert.False(PermitGate.IssuedAt(Permit(PermitStatus.Suspended, issued: At(9), to: At(17)), At(12)));
    }

    [Fact]
    public void An_issued_permit_without_valid_to_does_not_cover_a_start()
    {
        // Fail closed (Task 4 ruling): no end of validity is read as already ended, and so is a missing issue time.
        var open = Permit(PermitStatus.Issued, issued: At(9), first: At(9));
        Assert.False(PermitGate.IssuedAt(open, At(12)));
        Assert.Equal(["Hot work: PTW-00012 has expired"], PermitGate.StartBlock(ReqHot, [open], [], At(12))!.PermitItems);
        var noTime = Permit(PermitStatus.Issued, to: At(17));
        Assert.False(PermitGate.IssuedAt(noTime, At(12)));
        Assert.Equal(["Hot work: PTW-00012 has expired"], PermitGate.StartBlock(ReqHot, [noTime], [], At(12))!.PermitItems);
    }
}
