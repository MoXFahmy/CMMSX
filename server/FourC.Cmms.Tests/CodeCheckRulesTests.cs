using System.Text.Json;
using FourC.Cmms.Api.Features.CodeQuality;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Tests;

/// <summary>The code check's rules and its row changes (0.31.0), db-free.</summary>
public class CodeCheckRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly CodeHistoryTiers NoHistory = new([], [], [], []);
    private static readonly Guid S1 = Guid.NewGuid(), S2 = Guid.NewGuid(), C1 = Guid.NewGuid(), C2 = Guid.NewGuid(), R1 = Guid.NewGuid(), R2 = Guid.NewGuid();

    private static CodeCheckInput Input(WorkType type = WorkType.Corrective, bool down = false, Guid? s = null, Guid? c = null, Guid? r = null,
        CodeHistoryTiers? history = null, IReadOnlySet<Guid>? catchAll = null, IReadOnlySet<Guid>? inactive = null) =>
        new(type, down, s, c, r, history ?? NoHistory, catchAll ?? new HashSet<Guid>(), inactive ?? new HashSet<Guid>());

    private static HistoryRow Row(Guid? s, Guid? c, Guid? r, int count) => new(s, c, r, count, T0);

    private static List<CodeCheckReason> Reasons(CodeCheckInput i) => CodeCheckRules.Evaluate(i).Reasons;

    // ---- The rules ----

    [Fact]
    public void Missing_on_breakdown_without_cause()
    {
        Assert.Equal([CodeCheckReason.Missing], Reasons(Input(WorkType.Breakdown)));
        Assert.Equal([CodeCheckReason.Missing], Reasons(Input(WorkType.Breakdown, s: S1, r: R1)));
        Assert.Empty(Reasons(Input(WorkType.Breakdown, c: C1)));
    }

    [Fact]
    public void Missing_when_symptom_but_no_remedy_and_asset_down()
    {
        Assert.Equal([CodeCheckReason.Missing], Reasons(Input(WorkType.Corrective, down: true, s: S1, c: C1)));
        Assert.Equal([CodeCheckReason.Missing], Reasons(Input(WorkType.Inspection, down: true, s: S1, c: C1)));
        Assert.Empty(Reasons(Input(WorkType.Corrective, down: true, s: S1, c: C1, r: R1)));
        Assert.Empty(Reasons(Input(WorkType.Corrective, down: false, s: S1, c: C1)));
    }

    [Fact]
    public void Missing_not_for_preventive_with_the_asset_down()
    {
        Assert.Empty(Reasons(Input(WorkType.Preventive, down: true)));
        Assert.Empty(Reasons(Input(WorkType.Preventive, down: true, s: S1, c: C1)));
    }

    [Fact]
    public void Missing_for_corrective_with_the_asset_down()
    {
        Assert.Equal([CodeCheckReason.Missing], Reasons(Input(WorkType.Corrective, down: true)));
    }

    [Fact]
    public void Missing_for_breakdown_without_the_asset_down()
    {
        Assert.Equal([CodeCheckReason.Missing], Reasons(Input(WorkType.Breakdown, down: false)));
    }

    [Fact]
    public void Corrective_without_codes_is_not_missing()
    {
        Assert.True(CodeCheckRules.IsChecked(WorkType.Corrective, false));
        Assert.Empty(Reasons(Input(WorkType.Corrective)));
    }

    [Fact]
    public void UnusualPair_needs_ten_jobs()
    {
        // 9 jobs with a symptom and a cause (plus jobs with only a symptom, which don't count): too thin to judge.
        var nine = new CodeHistoryTiers([Row(S1, C2, null, 9), Row(S1, null, null, 5)], [], [], []);
        Assert.DoesNotContain(CodeCheckReason.UnusualPair, Reasons(Input(s: S1, c: C1, history: nine)));

        var ten = new CodeHistoryTiers([Row(S1, C2, null, 6), Row(S2, C2, R1, 4)], [], [], []);
        Assert.Contains(CodeCheckReason.UnusualPair, Reasons(Input(s: S1, c: C1, history: ten)));

        // The first tier with ten decides: a thin asset tier falls through to the model, which has the pair.
        var model = new CodeHistoryTiers([Row(S1, C2, null, 3)], [Row(S1, C2, null, 9), Row(S1, C1, null, 1)], [Row(S1, C2, null, 50)], []);
        Assert.DoesNotContain(CodeCheckReason.UnusualPair, Reasons(Input(s: S1, c: C1, history: model)));

        // The organization tier never counts.
        var organization = new CodeHistoryTiers([], [], [], [Row(S1, C2, null, 40)]);
        Assert.DoesNotContain(CodeCheckReason.UnusualPair, Reasons(Input(s: S1, c: C1, history: organization)));
    }

    [Fact]
    public void UnusualPair_checks_cause_remedy_too()
    {
        var h = new CodeHistoryTiers([], [], [Row(null, C1, R2, 7), Row(S1, C2, R2, 3)], []);
        Assert.Equal([CodeCheckReason.UnusualPair], Reasons(Input(c: C1, r: R1, history: h)));

        var withPair = new CodeHistoryTiers([], [], [Row(null, C1, R2, 7), Row(S1, C1, R1, 3)], []);
        Assert.Empty(Reasons(Input(c: C1, r: R1, history: withPair)));
    }

    [Fact]
    public void PassedOver_only_against_high()
    {
        // C1 was never recorded here, so it is none of the suggestions shown (a shown second suggestion is not passed over).
        var asset = new CodeHistoryTiers([Row(null, C2, null, 3), Row(null, Guid.NewGuid(), null, 1)], [], [], []);
        var outcome = CodeCheckRules.Evaluate(Input(c: C1, history: asset));
        Assert.Equal([CodeCheckReason.PassedOver], outcome.Reasons);
        Assert.Equal((C2, SuggestConfidence.High), (outcome.Cause!.CodeId, outcome.Cause.Confidence));

        // The same share in the category tier is only medium: choosing otherwise is fine.
        var category = new CodeHistoryTiers([], [], [Row(null, C2, null, 3), Row(null, Guid.NewGuid(), null, 1)], []); // C1 is outside the list shown
        var medium = CodeCheckRules.Evaluate(Input(c: C1, history: category));
        Assert.Equal(SuggestConfidence.Medium, medium.Cause!.Confidence);
        Assert.Empty(medium.Reasons);

        // Choosing the high suggestion itself is fine.
        Assert.Empty(Reasons(Input(c: C2, history: asset)));

        // A remedy is ranked under the chosen cause: under C1 the remedy history is R1, so R2 is passed over.
        var remedies = new CodeHistoryTiers([Row(null, C1, R1, 4), Row(null, C2, R2, 8)], [], [], []);
        var r = CodeCheckRules.Evaluate(Input(c: C1, r: R2, history: remedies));
        Assert.Contains(CodeCheckReason.PassedOver, r.Reasons);
        Assert.Equal(R1, r.Remedy!.CodeId);
    }

    [Fact]
    public void PassedOver_not_for_a_shown_suggestion()
    {
        // High top (C2, 3 of 5), chosen C1 is the second suggestion shown: not passed over.
        var h = new CodeHistoryTiers([Row(null, C2, null, 3), Row(null, C1, null, 2)], [], [], []);
        Assert.Empty(Reasons(Input(c: C1, history: h)));
    }

    [Fact]
    public void PassedOver_for_a_code_outside_the_suggestions()
    {
        // Four causes shown at most three: C2 is High; the least used, used before, falls outside the top three.
        var (c3, c4) = (Guid.NewGuid(), Guid.NewGuid());
        var h = new CodeHistoryTiers([Row(null, C2, null, 8), Row(null, C1, null, 1), Row(null, c3, null, 1), Row(null, c4, null, 1)], [], [], []);
        var shown = CodeSuggest.Rank(h, CodeKind.Cause, null, null, new HashSet<Guid>());
        var outside = new[] { C1, c3, c4 }.Single(c => shown.All(s => s.CodeId != c));
        Assert.Contains(CodeCheckReason.PassedOver, Reasons(Input(c: outside, history: h)));
    }

    [Fact]
    public void PassedOver_never_for_an_empty_code()
    {
        var h = new CodeHistoryTiers([Row(S1, C2, R1, 5)], [], [], []);
        var outcome = CodeCheckRules.Evaluate(Input(history: h));
        Assert.Empty(outcome.Reasons);
        Assert.Equal((S1, C2, R1), (outcome.Symptom!.CodeId, outcome.Cause!.CodeId, outcome.Remedy!.CodeId));
        Assert.Equal(SuggestConfidence.High, outcome.Cause.Confidence);
    }

    [Fact]
    public void CatchAll_in_any_kind()
    {
        var catchAll = new HashSet<Guid> { S2, C2, R2 };
        Assert.Equal([CodeCheckReason.CatchAll], Reasons(Input(s: S2, catchAll: catchAll)));
        Assert.Equal([CodeCheckReason.CatchAll], Reasons(Input(c: C2, catchAll: catchAll)));
        Assert.Equal([CodeCheckReason.CatchAll], Reasons(Input(r: R2, catchAll: catchAll)));
        Assert.Empty(Reasons(Input(s: S1, c: C1, r: R1, catchAll: catchAll)));
    }

    [Fact]
    public void Codes_without_notes_are_not_flagged()
    {
        // The rules read the codes and the history, not the notes (0.31.0 tuning): a job with codes is flagged only for the code reasons.
        Assert.Empty(Reasons(Input(c: C1)));
        Assert.Empty(Reasons(Input(s: S1, c: C1, r: R1)));
        Assert.Equal([CodeCheckReason.Missing], Reasons(Input(WorkType.Breakdown, s: S1)));
        Assert.Equal([CodeCheckReason.CatchAll], Reasons(Input(c: C1, catchAll: new HashSet<Guid> { C1 })));
    }

    [Fact]
    public void Clean_job_has_no_reasons()
    {
        var h = new CodeHistoryTiers([Row(S1, C1, R1, 12)], [], [], []);
        var outcome = CodeCheckRules.Evaluate(Input(WorkType.Breakdown, down: true, s: S1, c: C1, r: R1, history: h));
        Assert.Empty(outcome.Reasons);
        Assert.Equal((S1, C1, R1), (outcome.Symptom!.CodeId, outcome.Cause!.CodeId, outcome.Remedy!.CodeId));
    }

    [Fact]
    public void Preventive_is_not_checked()
    {
        Assert.False(CodeCheckRules.IsChecked(WorkType.Preventive, false));
        Assert.False(CodeCheckRules.IsChecked(WorkType.Inspection, false));
        Assert.True(CodeCheckRules.IsChecked(WorkType.Preventive, true));
        Assert.True(CodeCheckRules.IsChecked(WorkType.Breakdown, false));
        Assert.True(CodeCheckRules.IsChecked(WorkType.Corrective, false));
    }

    [Fact]
    public void Reasons_come_in_one_order()
    {
        var h = new CodeHistoryTiers([Row(S1, C2, R1, 10)], [], [], []);
        var reasons = Reasons(Input(WorkType.Breakdown, s: S1, c: C1, history: h, catchAll: new HashSet<Guid> { C1 }));
        Assert.Equal([CodeCheckReason.Missing, CodeCheckReason.UnusualPair, CodeCheckReason.PassedOver, CodeCheckReason.CatchAll], reasons);
    }

    [Fact]
    public void Inactive_codes_are_never_suggested()
    {
        var h = new CodeHistoryTiers([Row(null, C2, null, 5)], [], [], []);
        var outcome = CodeCheckRules.Evaluate(Input(c: C1, history: h, inactive: new HashSet<Guid> { C2 }));
        Assert.Null(outcome.Cause);
        Assert.Empty(outcome.Reasons);
    }

    // ---- ApplyOutcome: every cell of the row-change table ----

    private static readonly CodeSuggestion Suggested = new(C2, SuggestConfidence.High, CodeTier.Asset, 4, 5);
    private static CodeCheckOutcome Fired(params CodeCheckReason[] reasons) => new([.. reasons], null, Suggested, null);
    private static readonly CodeCheckOutcome Quiet = new([], null, Suggested, null);

    private static WorkOrder Work(Guid? s = null, Guid? c = null, Guid? r = null) =>
        new() { TenantId = Guid.NewGuid(), Number = "WO-1", Title = "Job", SiteId = Guid.NewGuid(), SymptomId = s, FailureCodeId = c, RemedyId = r };

    private static WorkOrderCodeCheck Existing(WorkOrder w, CodeCheckStatus status, Guid? s = null, Guid? c = null, Guid? r = null) => new()
    {
        TenantId = w.TenantId, WorkOrderId = w.Id, Status = status, Reasons = [CodeCheckReason.Missing], SymptomId = s, CauseId = c, RemedyId = r,
        SuggestedSymptomId = S2, SuggestedSymptomConfidence = SuggestConfidence.Low, Source = CodeCheckSource.PastCheck, FlaggedAt = T0.AddDays(-30),
        ReviewedAt = status is CodeCheckStatus.Confirmed or CodeCheckStatus.Changed ? T0.AddDays(-20) : null,
        ReviewedById = status is CodeCheckStatus.Confirmed or CodeCheckStatus.Changed ? Guid.NewGuid() : null,
        ReviewedByName = status is CodeCheckStatus.Confirmed or CodeCheckStatus.Changed ? "Supervisor" : null,
    };

    private static string Snapshot(WorkOrderCodeCheck row) => JsonSerializer.Serialize(row);

    private static void AssertRefreshed(WorkOrderCodeCheck row, WorkOrder w, CodeCheckReason reason)
    {
        Assert.Equal(CodeCheckStatus.Flagged, row.Status);
        Assert.Equal([reason], row.Reasons);
        Assert.Equal((w.SymptomId, w.FailureCodeId, w.RemedyId), (row.SymptomId, row.CauseId, row.RemedyId));
        Assert.Null(row.SuggestedSymptomId); Assert.Null(row.SuggestedSymptomConfidence);
        Assert.Equal(C2, row.SuggestedCauseId); Assert.Equal(SuggestConfidence.High, row.SuggestedCauseConfidence);
        Assert.Null(row.SuggestedRemedyId); Assert.Null(row.SuggestedRemedyConfidence);
        Assert.Equal((CodeCheckSource.Completion, T0), (row.Source, row.FlaggedAt));
        Assert.Null(row.ReviewedAt); Assert.Null(row.ReviewedById); Assert.Null(row.ReviewedByName);
    }

    [Fact]
    public void ApplyOutcome_no_row_and_a_rule_fired_adds_a_flag()
    {
        var w = Work(s: S1, c: C1, r: R1);
        var row = CodeCheckService.ApplyOutcome(null, w, Fired(CodeCheckReason.CatchAll), CodeCheckSource.Completion, T0);
        Assert.NotNull(row);
        Assert.Equal((w.TenantId, w.Id), (row.TenantId, row.WorkOrderId));
        AssertRefreshed(row, w, CodeCheckReason.CatchAll);
    }

    [Fact]
    public void ApplyOutcome_no_row_and_no_rule_adds_nothing()
    {
        Assert.Null(CodeCheckService.ApplyOutcome(null, Work(c: C1), Quiet, CodeCheckSource.Completion, T0));
        Assert.Null(CodeCheckService.ApplyOutcome(null, Work(c: C1), null, CodeCheckSource.Completion, T0));
    }

    [Fact]
    public void ApplyOutcome_cleared_row_flags_again_when_a_rule_fires()
    {
        var w = Work(c: C1);
        var row = Existing(w, CodeCheckStatus.Cleared, c: C2);
        row.ReviewedAt = T0.AddDays(-1); row.ReviewedById = Guid.NewGuid(); row.ReviewedByName = "Earlier reviewer";
        Assert.Null(CodeCheckService.ApplyOutcome(row, w, Fired(CodeCheckReason.CatchAll), CodeCheckSource.Completion, T0));
        AssertRefreshed(row, w, CodeCheckReason.CatchAll);
    }

    [Fact]
    public void ApplyOutcome_cleared_row_stays_as_it_is_when_no_rule_fires()
    {
        var w = Work(c: C1);
        var row = Existing(w, CodeCheckStatus.Cleared, c: C2);
        var before = Snapshot(row);
        Assert.Null(CodeCheckService.ApplyOutcome(row, w, Quiet, CodeCheckSource.Completion, T0));
        Assert.Equal(before, Snapshot(row));
    }

    [Fact]
    public void ApplyOutcome_flagged_row_is_refreshed_when_a_rule_fires()
    {
        var w = Work(s: S1, c: C1);
        var row = Existing(w, CodeCheckStatus.Flagged, s: S1);
        Assert.Null(CodeCheckService.ApplyOutcome(row, w, Fired(CodeCheckReason.UnusualPair), CodeCheckSource.Completion, T0));
        AssertRefreshed(row, w, CodeCheckReason.UnusualPair);
    }

    [Fact]
    public void ApplyOutcome_flagged_row_is_cleared_when_no_rule_fires()
    {
        var w = Work(c: C1);
        var row = Existing(w, CodeCheckStatus.Flagged);
        Assert.Null(CodeCheckService.ApplyOutcome(row, w, Quiet, CodeCheckSource.Completion, T0));
        Assert.Equal(CodeCheckStatus.Cleared, row.Status);
    }

    [Theory]
    [InlineData(CodeCheckStatus.Confirmed, true)]
    [InlineData(CodeCheckStatus.Confirmed, false)]
    [InlineData(CodeCheckStatus.Changed, true)]
    [InlineData(CodeCheckStatus.Changed, false)]
    public void ApplyOutcome_reviewed_row_with_the_same_codes_is_kept(CodeCheckStatus status, bool fired)
    {
        var w = Work(s: S1, c: C2, r: R1);
        var row = Existing(w, status, s: S1, c: C2, r: R1);
        var before = Snapshot(row);
        Assert.Null(CodeCheckService.ApplyOutcome(row, w, fired ? Fired(CodeCheckReason.CatchAll) : Quiet, CodeCheckSource.Completion, T0));
        Assert.Equal(before, Snapshot(row));
    }

    [Theory]
    [InlineData(CodeCheckStatus.Confirmed)]
    [InlineData(CodeCheckStatus.Changed)]
    public void ApplyOutcome_reviewed_row_with_other_codes_is_flagged_when_a_rule_fires(CodeCheckStatus status)
    {
        var w = Work(s: S1, c: C1, r: R1);
        var row = Existing(w, status, s: S1, c: C2, r: R1);
        Assert.Null(CodeCheckService.ApplyOutcome(row, w, Fired(CodeCheckReason.PassedOver), CodeCheckSource.Completion, T0));
        AssertRefreshed(row, w, CodeCheckReason.PassedOver);
    }

    [Theory]
    [InlineData(CodeCheckStatus.Confirmed)]
    [InlineData(CodeCheckStatus.Changed)]
    public void ApplyOutcome_reviewed_row_with_other_codes_is_cleared_when_no_rule_fires(CodeCheckStatus status)
    {
        var w = Work(s: S1, c: C1, r: R1);
        var row = Existing(w, status, s: S1, c: C1, r: R2);
        Assert.Null(CodeCheckService.ApplyOutcome(row, w, Quiet, CodeCheckSource.Completion, T0));
        Assert.Equal(CodeCheckStatus.Cleared, row.Status);
    }

    [Theory]
    [InlineData(CodeCheckStatus.Flagged, CodeCheckStatus.Cleared)]
    [InlineData(CodeCheckStatus.Confirmed, CodeCheckStatus.Confirmed)]
    [InlineData(CodeCheckStatus.Changed, CodeCheckStatus.Changed)]
    [InlineData(CodeCheckStatus.Cleared, CodeCheckStatus.Cleared)]
    public void ApplyOutcome_unchecked_work_clears_only_a_flag(CodeCheckStatus status, CodeCheckStatus after)
    {
        var w = Work(s: S1, c: C1);
        var row = Existing(w, status);
        var before = Snapshot(row);
        Assert.Null(CodeCheckService.ApplyOutcome(row, w, null, CodeCheckSource.Completion, T0));
        Assert.Equal(after, row.Status);
        if (status == after) Assert.Equal(before, Snapshot(row));
    }
}
