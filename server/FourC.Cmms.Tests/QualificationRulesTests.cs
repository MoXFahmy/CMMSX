using System.Reflection;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.People;

namespace FourC.Cmms.Tests;

/// <summary>0.41.0: the pure qualification rules: validity, states, merged needs, gaps, the job day and reminders. No database.</summary>
public class QualificationRulesTests
{
    static readonly Guid Ali = Guid.NewGuid(), Omar = Guid.NewGuid();
    static readonly Guid Elic = Guid.NewGuid(), Fork = Guid.NewGuid(), Cse = Guid.NewGuid(), Elec = Guid.NewGuid();
    static DateOnly D(int y, int m, int d) => new(y, m, d);
    static QualificationRecord Rec(Guid who, Guid q, DateOnly issued, DateOnly? expires) => new(who, q, issued, expires);

    [Theory]
    [InlineData(2026, 1, 10, true)]
    [InlineData(2026, 12, 5, true)]
    [InlineData(2026, 1, 9, false)]
    [InlineData(2026, 12, 6, false)]
    public void Validity_is_inclusive(int y, int m, int d, bool valid)
    {
        var r = Rec(Ali, Elic, D(2026, 1, 10), D(2026, 12, 5));
        Assert.Equal(valid, QualificationRules.IsValid(r, D(y, m, d)));
        Assert.Equal(valid, QualificationRules.Holds([r], Ali, Elic, D(y, m, d)));
        Assert.False(QualificationRules.Holds([r], Omar, Elic, D(y, m, d)));
        Assert.False(QualificationRules.Holds([r], Ali, Fork, D(y, m, d)));
    }

    [Fact]
    public void No_expiry_is_valid_for_ever() =>
        Assert.True(QualificationRules.IsValid(Rec(Ali, Elic, D(2026, 1, 10), null), D(2099, 1, 1)));

    [Fact]
    public void States()
    {
        var today = D(2026, 12, 6);
        var forty = Rec(Ali, Elic, D(2026, 1, 1), today.AddDays(40));
        Assert.Equal(new QualificationState(QualificationStatus.Valid, null, null), QualificationRules.StateOf([forty], Ali, Elic, today, 30));

        var ten = Rec(Ali, Elic, D(2026, 1, 1), today.AddDays(10));
        var ending = QualificationRules.StateOf([ten], Ali, Elic, today, 30);
        Assert.Equal((QualificationStatus.Ending, 10), (ending.Status, ending.DaysLeft));
        Assert.Equal(today.AddDays(10), ending.On);
        Assert.Equal(QualificationStatus.Valid, QualificationRules.StateOf([ten], Ali, Elic, today, 0).Status);
        // Exactly RemindDays before the end is already ending; one day earlier is not.
        Assert.Equal(QualificationStatus.Ending, QualificationRules.StateOf([Rec(Ali, Elic, D(2026, 1, 1), today.AddDays(30))], Ali, Elic, today, 30).Status);
        Assert.Equal(QualificationStatus.Valid, QualificationRules.StateOf([Rec(Ali, Elic, D(2026, 1, 1), today.AddDays(31))], Ali, Elic, today, 30).Status);
        // No expiry never ends.
        Assert.Equal(QualificationStatus.Valid, QualificationRules.StateOf([Rec(Ali, Elic, D(2026, 1, 1), null)], Ali, Elic, today, 30).Status);

        // The valid record ending last decides (a renewal hides an old one that is about to end).
        var renewed = QualificationRules.StateOf([ten, Rec(Ali, Elic, D(2026, 11, 1), today.AddDays(400))], Ali, Elic, today, 30);
        Assert.Equal(QualificationStatus.Valid, renewed.Status);

        var ended = Rec(Ali, Elic, D(2025, 1, 1), D(2026, 12, 3));
        Assert.Equal(new QualificationState(QualificationStatus.Ended, D(2026, 12, 3), null), QualificationRules.StateOf([ended], Ali, Elic, today, 30));
        // The latest ended one is named.
        var older = Rec(Ali, Elic, D(2023, 1, 1), D(2024, 6, 1));
        Assert.Equal(D(2026, 12, 3), QualificationRules.StateOf([older, ended], Ali, Elic, today, 30).On);

        var future = Rec(Ali, Elic, D(2027, 1, 10), D(2028, 1, 9));
        var notStarted = QualificationRules.StateOf([ended, future], Ali, Elic, today, 30);
        Assert.Equal(new QualificationState(QualificationStatus.NotStarted, D(2027, 1, 10), null), notStarted);
        // The earliest one starting after the day is named.
        Assert.Equal(D(2027, 1, 10), QualificationRules.StateOf([Rec(Ali, Elic, D(2027, 6, 1), null), future], Ali, Elic, today, 30).On);

        Assert.Equal(new QualificationState(QualificationStatus.None, null, null), QualificationRules.StateOf([], Ali, Elic, today, 30));
        // Someone else's record, or another qualification's, is not this person's.
        Assert.Equal(QualificationStatus.None, QualificationRules.StateOf([forty], Omar, Elic, today, 30).Status);
        Assert.Equal(QualificationStatus.None, QualificationRules.StateOf([forty], Ali, Fork, today, 30).Status);
    }

    [Fact]
    public void Merge_names_block_needs_by_the_first_permit_type_and_warns_for_the_rest()
    {
        var active = new HashSet<Guid> { Elic, Fork, Cse };
        var merged = QualificationRules.Merge([Fork, Elic], [(Elec, new List<Guid> { Elic })], active);
        Assert.Equal([new QualificationNeed(Elic, QualificationLevel.Block, Elec), new QualificationNeed(Fork, QualificationLevel.Warn, null)], merged);

        // The first permit type in input order names it; the second is dropped as a duplicate.
        var hot = Guid.NewGuid();
        var two = QualificationRules.Merge([], [(hot, new List<Guid> { Cse, Elic }), (Elec, new List<Guid> { Elic })], active);
        Assert.Equal([new QualificationNeed(Cse, QualificationLevel.Block, hot), new QualificationNeed(Elic, QualificationLevel.Block, hot)], two);

        // Block needs first, even when the own list came first; duplicates once.
        var order = QualificationRules.Merge([Fork, Fork, Cse], [(Elec, new List<Guid> { Elic, Elic })], active);
        Assert.Equal([Elic, Fork, Cse], order.Select(n => n.QualificationId).ToArray());
        Assert.Equal([QualificationLevel.Block, QualificationLevel.Warn, QualificationLevel.Warn], order.Select(n => n.Level).ToArray());

        // An inactive or unknown id is dropped from both lists.
        var gone = Guid.NewGuid();
        Assert.Equal([new QualificationNeed(Fork, QualificationLevel.Warn, null)],
            QualificationRules.Merge([gone, Fork], [(Elec, new List<Guid> { gone })], active));

        Assert.Empty(QualificationRules.Merge([], [], active));
        Assert.Empty(QualificationRules.Merge([Fork], [], new HashSet<Guid>()));
    }

    [Fact]
    public void Gaps_need_every_person_to_hold_every_qualification()
    {
        var day = D(2026, 12, 10);
        var needs = new List<QualificationNeed> { new(Elic, QualificationLevel.Block, Elec) };
        var records = new List<QualificationRecord> { Rec(Ali, Elic, D(2026, 1, 1), D(2027, 1, 1)) };

        var gaps = QualificationRules.Gaps(needs, records, [Ali, Omar], day);
        var gap = Assert.Single(gaps);
        Assert.Equal((Omar, Elic, QualificationLevel.Block, (Guid?)Elec, QualificationStatus.None), (gap.EmployeeId, gap.QualificationId, gap.Level, gap.PermitTypeId, gap.State.Status));

        // Both hold it: no gap.
        Assert.Empty(QualificationRules.Gaps(needs, [.. records, Rec(Omar, Elic, D(2026, 2, 1), null)], [Ali, Omar], day));

        // A record ending the day before the job day is a gap; one ending on it is not.
        var ended = new List<QualificationRecord> { Rec(Ali, Elic, D(2025, 1, 1), day.AddDays(-1)) };
        var endedGap = Assert.Single(QualificationRules.Gaps(needs, ended, [Ali], day));
        Assert.Equal((QualificationStatus.Ended, (DateOnly?)day.AddDays(-1)), (endedGap.State.Status, endedGap.State.On));
        Assert.Empty(QualificationRules.Gaps(needs, [Rec(Ali, Elic, D(2025, 1, 1), day)], [Ali], day));

        // A record not yet started is a gap too.
        Assert.Equal(QualificationStatus.NotStarted, Assert.Single(QualificationRules.Gaps(needs, [Rec(Ali, Elic, day.AddDays(1), null)], [Ali], day)).State.Status);

        // Employees in input order, then needs in input order; a state that is "ending" is still valid (the check judges validity only).
        var two = new List<QualificationNeed> { new(Elic, QualificationLevel.Block, Elec), new(Fork, QualificationLevel.Warn, null) };
        var order = QualificationRules.Gaps(two, [], [Omar, Ali], day).Select(g => (g.EmployeeId, g.QualificationId)).ToArray();
        Assert.Equal([(Omar, Elic), (Omar, Fork), (Ali, Elic), (Ali, Fork)], order);
        Assert.Empty(QualificationRules.Gaps(needs, [Rec(Ali, Elic, D(2026, 1, 1), day.AddDays(3))], [Ali], day));
    }

    [Fact]
    public void Gaps_list_a_repeated_employee_once()
    {
        var needs = new List<QualificationNeed> { new(Elic, QualificationLevel.Block, null), new(Fork, QualificationLevel.Warn, null) };
        var gaps = QualificationRules.Gaps(needs, [], [Ali, Omar, Ali], D(2026, 12, 10));
        Assert.Equal([(Ali, Elic), (Ali, Fork), (Omar, Elic), (Omar, Fork)], gaps.Select(g => (g.EmployeeId, g.QualificationId)).ToArray());
    }

    [Fact]
    public void Gaps_without_needs_or_people_do_not_read_the_records()
    {
        var needs = new List<QualificationNeed> { new(Elic, QualificationLevel.Block, null) };
        Assert.Empty(QualificationRules.Gaps([], new Unreadable(), [Ali], D(2026, 12, 10)));
        Assert.Empty(QualificationRules.Gaps(needs, new Unreadable(), [], D(2026, 12, 10)));
    }

    /// <summary>A record list that throws when it is read: proves the early return.</summary>
    sealed class Unreadable : List<QualificationRecord>, IReadOnlyList<QualificationRecord>
    {
        public new IEnumerator<QualificationRecord> GetEnumerator() => throw new InvalidOperationException("The records were read.");
        IEnumerator<QualificationRecord> IEnumerable<QualificationRecord>.GetEnumerator() => throw new InvalidOperationException("The records were read.");
        QualificationRecord IReadOnlyList<QualificationRecord>.this[int index] => throw new InvalidOperationException("The records were read.");
    }

    [Fact]
    public void Job_day()
    {
        var today = D(2026, 12, 5);
        Assert.Equal(D(2026, 12, 10), QualificationRules.JobDay(D(2026, 12, 10), null, today));
        Assert.Equal(D(2026, 12, 10), QualificationRules.JobDay(D(2026, 12, 10), D(2026, 12, 12), today));
        Assert.Equal(D(2026, 12, 12), QualificationRules.JobDay(null, D(2026, 12, 12), today));
        Assert.Equal(today, QualificationRules.JobDay(null, null, today));
        Assert.Equal(today, QualificationRules.JobDay(D(2026, 12, 1), null, today));
        Assert.Equal(today, QualificationRules.JobDay(null, D(2026, 12, 1), today));
    }

    [Fact]
    public void Default_expiry()
    {
        Assert.Equal(D(2029, 1, 9), QualificationRules.DefaultExpiry(D(2026, 1, 10), 36));
        Assert.Equal(D(2027, 2, 27), QualificationRules.DefaultExpiry(D(2026, 2, 28), 12));
        Assert.Null(QualificationRules.DefaultExpiry(D(2026, 1, 10), null));
    }

    [Fact]
    public void Reminders()
    {
        var end = D(2026, 12, 20);
        var r = Rec(Ali, Elic, D(2025, 1, 1), end);
        Assert.True(QualificationRules.RemindDue(r, [], 30, end.AddDays(-30), null));
        Assert.False(QualificationRules.RemindDue(r, [], 30, end.AddDays(-31), null));
        Assert.True(QualificationRules.RemindDue(r, [], 30, end, null));
        Assert.False(QualificationRules.RemindDue(r, [], 30, end.AddDays(1), null));
        // Once per ExpiresOn; a changed expiry reminds again.
        Assert.False(QualificationRules.RemindDue(r, [], 30, end.AddDays(-5), end));
        Assert.True(QualificationRules.RemindDue(r, [], 30, end.AddDays(-5), end.AddDays(-100)));
        // No reminder when the organization asked for none, or the record never ends.
        Assert.False(QualificationRules.RemindDue(r, [], 0, end.AddDays(-5), null));
        Assert.False(QualificationRules.RemindDue(Rec(Ali, Elic, D(2025, 1, 1), null), [], 30, end, null));
        // Renewed: another record is valid the day after.
        var renewal = Rec(Ali, Elic, D(2026, 12, 1), D(2029, 12, 1));
        Assert.False(QualificationRules.RemindDue(r, [renewal], 30, end.AddDays(-5), null));
        // A renewal for someone else or another qualification doesn't count.
        Assert.True(QualificationRules.RemindDue(r, [Rec(Omar, Elic, D(2026, 12, 1), null), Rec(Ali, Fork, D(2026, 12, 1), null)], 30, end.AddDays(-5), null));
        // A renewal that starts later than the day after leaves a gap, so the reminder stands.
        Assert.True(QualificationRules.RemindDue(r, [Rec(Ali, Elic, end.AddDays(5), null)], 30, end.AddDays(-5), null));

        Assert.False(QualificationRules.EndedDue(r, [], end, null));
        Assert.True(QualificationRules.EndedDue(r, [], end.AddDays(1), null));
        Assert.True(QualificationRules.EndedDue(r, [], end.AddDays(7), null));
        Assert.False(QualificationRules.EndedDue(r, [], end.AddDays(8), null));
        Assert.False(QualificationRules.EndedDue(r, [], end.AddDays(1), end));
        Assert.True(QualificationRules.EndedDue(r, [], end.AddDays(1), end.AddDays(-500)));
        Assert.False(QualificationRules.EndedDue(r, [renewal], end.AddDays(1), null));
        Assert.False(QualificationRules.EndedDue(Rec(Ali, Elic, D(2025, 1, 1), null), [], end.AddDays(1), null));
        // A renewal that has not started yet does not stop the "ended" message.
        Assert.True(QualificationRules.EndedDue(r, [Rec(Ali, Elic, end.AddDays(30), null)], end.AddDays(1), null));
    }

    [Fact]
    public void Rule_texts_have_arabic()
    {
        const string S0 = "QZXSAMPLEA", S1 = "QZXSAMPLEB", S2 = "QZXSAMPLEC", S3 = "QZXSAMPLED";
        var texts = typeof(QualificationRules).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (f.Name, Text: (string)f.GetRawConstantValue()!)).ToList();
        Assert.True(texts.Count >= 25, $"{texts.Count} texts");
        var missing = texts
            .Select(t => (t.Name, Arabic: Translator.T(string.Format(t.Text, S0, S1, S2, S3), "ar")))
            .Where(t => ArabicCoverageTests.EnglishLeft(t.Arabic.Replace(S0, " ").Replace(S1, " ").Replace(S2, " ").Replace(S3, " ")).Count > 0)
            .Select(t => $"{t.Name}: {t.Arabic}").ToList();
        Assert.True(missing.Count == 0, string.Join("\n", missing));

        // A translated template keeps its holes: every {n} of the English is still in the Arabic (the list-item shapes have no template).
        var noTemplate = new[] { nameof(QualificationRules.TeamItem), nameof(QualificationRules.PermitIssueItem) };
        var lost = texts.Where(t => !noTemplate.Contains(t.Name))
            .Where(t => Enumerable.Range(0, 4).Any(i => t.Text.Contains($"{{{i}}}") && !Translator.T(t.Text, "ar").Contains($"{{{i}}}")))
            .Select(t => t.Name).ToList();
        Assert.True(lost.Count == 0, string.Join(", ", lost));
        // Each text really is translated (an English-only text would pass the check above only when it has no English words).
        var same = texts.Where(t => !noTemplate.Contains(t.Name) && Translator.T(t.Text, "ar") == t.Text).Select(t => t.Name).ToList();
        Assert.True(same.Count == 0, string.Join(", ", same));
    }

    [Fact]
    public void Mail_texts_read_in_arabic_with_the_date_in_place()
    {
        var ar = Translator.T(string.Format(QualificationRules.QualificationEndingMail, "رخصة كهربائية", "3 ديسمبر 2026"), "ar");
        Assert.Contains("رخصة كهربائية", ar);
        Assert.Contains("3 ديسمبر 2026", ar);
        Assert.Empty(ArabicCoverageTests.EnglishLeft(ar));
        Assert.Equal("Your Forklift licence ends on 3 Dec 2026.", string.Format(QualificationRules.QualificationEndingMail, "Forklift licence", "3 Dec 2026"));
        Assert.Equal("Your Forklift licence ended on 3 Dec 2026.", string.Format(QualificationRules.QualificationEndedMail, "Forklift licence", "3 Dec 2026"));
    }
}
