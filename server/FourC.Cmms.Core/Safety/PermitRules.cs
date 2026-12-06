using System.Globalization;

namespace FourC.Cmms.Core.Safety;

/// <summary>0.40.0: validity, gas tests, answers and the four-eyes rules of a permit, as pure functions. Texts are English and translated at the edge.</summary>
public static class PermitRules
{
    public const string ValidityTooLong = "Valid until can't be more than {0} hours after the issue.";
    public const string ValidityPast = "Valid until can't be in the past.";
    public const string GasReadingMissing = "Enter every reading: {0}.";
    public const string GasTestStale = "Record a gas test taken in the last 60 minutes.";
    public const string GasOutOfLimits = "Gas test out of limits: {0}.";
    public const string GasFailure = "{0} {1} {2} (limit {3})";
    public const string AnswerAll = "Answer every question.";
    public const string AnswerNo = "Every question must be Yes or Not applicable: {0}";
    /// <summary>0.41.0 (B2): a holder given only as a typed name is refused for a permit type that needs qualifications. The same sentence as <see cref="People.QualificationRules.HolderChoose"/>, so it has one Arabic text.</summary>
    public const string NameOnlyHolder = People.QualificationRules.HolderChoose;

    /// <summary>The gas test may be taken at most this long before the issue.</summary>
    public const int GasTestMaxAgeMinutes = 60;

    /// <summary>
    /// The permit's end: none asked means the cap (<paramref name="issuedAt"/> plus the type's longest validity). Asking for more than the cap, or
    /// for a time not after the issue, is an error (the returned time is then the cap).
    /// </summary>
    public static (DateTimeOffset ValidTo, string? Error) Validity(DateTimeOffset issuedAt, DateTimeOffset? asked, int maxValidityHours)
    {
        var cap = issuedAt.AddHours(maxValidityHours);
        if (asked is not { } a) return (cap, null);
        if (a > cap) return (cap, string.Format(ValidityTooLong, maxValidityHours));
        if (a <= issuedAt) return (cap, ValidityPast);
        return (a, null);
    }

    /// <summary>The readings outside their limits (limits are inclusive; a missing side is not checked), or null when all are within.</summary>
    public static string? Failures(IReadOnlyList<GasValue> values)
    {
        var items = new List<string>();
        foreach (var v in values)
        {
            decimal? broken = v.Min is { } min && v.Value < min ? min : v.Max is { } max && v.Value > max ? max : null;
            if (broken is { } limit) items.Add(string.Format(GasFailure, v.Name, Fmt(v.Value), v.Unit, Fmt(limit)));
        }
        return items.Count == 0 ? null : string.Join("; ", items);
    }

    /// <summary>The type's readings that were not entered, or null when every one was.</summary>
    public static string? MissingReadings(IReadOnlyList<GasReading> limits, IReadOnlyCollection<string> entered)
    {
        var missing = limits.Where(l => !entered.Contains(l.Name, StringComparer.OrdinalIgnoreCase)).Select(l => l.Name).ToList();
        return missing.Count == 0 ? null : string.Format(GasReadingMissing, string.Join(", ", missing));
    }

    /// <summary>What stops an issue on its gas test: none when one is needed, one older than 60 minutes or taken after the issue, or one out of limits.</summary>
    public static string? IssueGasProblem(bool required, DateTimeOffset? takenAt, bool passed, string? failures, DateTimeOffset issueAt)
    {
        if (!required) return null;
        if (takenAt is not { } taken || taken < issueAt.AddMinutes(-GasTestMaxAgeMinutes) || taken > issueAt) return GasTestStale;
        return passed ? null : string.Format(GasOutOfLimits, failures);
    }

    /// <summary>Every question answered, and none with No; the first No is named.</summary>
    public static string? AnswersProblem(IReadOnlyList<PermitQuestion> questions, IReadOnlyList<PermitAnswer> answers)
    {
        if (answers.Count != questions.Count) return AnswerAll;
        for (var i = 0; i < questions.Count; i++)
            if (answers[i] == PermitAnswer.No) return string.Format(AnswerNo, questions[i].Text);
        return null;
    }

    /// <summary>The approver is never the requester.</summary>
    public static bool MayApprove(Guid userId, Guid? requestedById) => requestedById != userId;

    /// <summary>The issuer is never the holder (the holder's user, when there is one).</summary>
    public static bool MayIssue(Guid userId, Guid? holderUserId) => holderUserId != userId;

    private static string Fmt(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
