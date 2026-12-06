namespace FourC.Cmms.Core.People;

// Qualification rules (0.41.0): pure and database-free, so every path (work orders, permits, teams, reminders) judges the same way.

/// <summary>How a missing qualification is met: a warning, or a refusal. Stored as numbers: never reorder.</summary>
public enum QualificationLevel { Warn = 1, Block = 2 }

/// <summary>What a person's records say about one qualification on one day.</summary>
public enum QualificationStatus { Valid = 1, Ending = 2, Ended = 3, NotStarted = 4, None = 5 }

/// <summary>One person's record of one qualification (a renewal is a new record). <paramref name="ExpiresOn"/> is the last valid day; null = never ends.</summary>
public sealed record QualificationRecord(Guid EmployeeId, Guid QualificationId, DateOnly IssuedOn, DateOnly? ExpiresOn);

/// <summary>A qualification a job needs; <paramref name="PermitTypeId"/> names the permit type behind a block (null for a warning).</summary>
public sealed record QualificationNeed(Guid QualificationId, QualificationLevel Level, Guid? PermitTypeId);

/// <summary>The state of a person's qualification on a day: <paramref name="On"/> is the end (Ending, Ended) or the start (NotStarted) date; <paramref name="DaysLeft"/> is set for Ending.</summary>
public sealed record QualificationState(QualificationStatus Status, DateOnly? On, int? DaysLeft);

/// <summary>A person who doesn't hold a needed qualification on the job day, with the state to show.</summary>
public sealed record QualificationGap(Guid EmployeeId, Guid QualificationId, QualificationLevel Level, Guid? PermitTypeId, QualificationState State);

public static class QualificationRules
{
    // Messages. English in code; translated at the edge (Translator.T). Each sentence is translated on its own, never joined first.
    public const string Block = "{0} can't be put on this job. {1} needs a valid {2}: {3}.";
    public const string Warn = "{0} has no valid {1} for this job: {2}.";
    public const string LeftOff = "Left off this work: {0}. {1} needs a valid {2}: {3}.";
    public const string TeamAdded = "Added {0} of {1} team members. Left off: {2}.";
    /// <summary>A list item, built already in the reader's language: it has no ar.json template (a bare "{0} ({1}: {2})" would match too much).</summary>
    public const string TeamItem = "{0} ({1}: {2})";
    public const string PermitIssue = "This permit can't be issued while people on the job lack a qualification it needs: {0}.";
    /// <summary>A list item, built already in the reader's language: it has no ar.json template.</summary>
    public const string PermitIssueItem = "{0}: {1} {2}";
    // Stored forms: the creation note a background create leaves on the work order's history (StoredText shows them in the reader's language).
    public const string CheckedNote = "Qualifications: {0}.";
    public const string CheckedAfterNote = "{0} Qualifications: {1}.";
    /// <summary>The left-off sentence without its final full stop, for the stored note's list.</summary>
    public const string LeftOffItem = "Left off this work: {0}. {1} needs a valid {2}: {3}";
    /// <summary>The warn sentence without its final full stop, for the stored note's list.</summary>
    public const string WarnItem = "{0} has no valid {1} for this job: {2}";
    public const string Banner = "{0} has no valid {1}, which {2} needs. The permit can't be issued while they are on the job.";
    public const string ScheduleEdit = "{0} has no valid {1} today and will be left off generated work until it is recorded.";
    public const string CrewTypeWarn = "{0} has no valid {1}, which this crew type needs: {2}.";
    public const string ContractorNote = "A contractor's qualifications aren't kept in CMX. Check them before you sign.";
    public const string HolderChoose = "Choose the holder from your people or a contractor company.";
    public const string InUse = "This qualification is needed by {0} templates and {1} permit types, or held by {2} people. Mark it inactive instead.";

    // State words put inside the messages above.
    public const string NoneRecorded = "none recorded";
    public const string EndedOn = "ended on {0}";
    public const string StartsOn = "starts on {0}";

    // Limits and field checks.
    public const string TooManyQualifications = "An organization can have at most 300 qualifications.";
    public const string TooManyCrewTypes = "An organization can have at most 100 crew types.";
    public const string TooManyListed = "At most 10 qualifications.";
    public const string IssueAhead = "The issue date can be at most a year ahead.";
    public const string ExpiryBeforeIssue = "The expiry can't be before the issue date.";
    public const string ExpiryTooFar = "The expiry must be within 50 years of the issue date.";

    // E-mail and push to the person's own user.
    public const string QualificationEndingMail = "Your {0} ends on {1}.";
    public const string QualificationEndedMail = "Your {0} ended on {1}.";

    /// <summary>A record is valid on a day when it has started and, if it ends, hasn't yet ended (the expiry is the last valid day).</summary>
    public static bool IsValid(QualificationRecord r, DateOnly day) => r.IssuedOn <= day && (r.ExpiresOn is not { } end || day <= end);

    /// <summary>A person holds a qualification on a day when any of their records of it is valid then.</summary>
    public static bool Holds(IEnumerable<QualificationRecord> records, Guid employeeId, Guid qualificationId, DateOnly day) =>
        records.Any(r => r.EmployeeId == employeeId && r.QualificationId == qualificationId && IsValid(r, day));

    /// <summary>
    /// What a person's records say on a day. A valid record (the one ending last; never-ending counts as last) gives Valid, or Ending with the days left
    /// when the end is within <paramref name="remindDays"/>; else the earliest record starting later gives NotStarted; else the latest ended gives Ended; else None.
    /// </summary>
    public static QualificationState StateOf(IEnumerable<QualificationRecord> records, Guid employeeId, Guid qualificationId, DateOnly day, int remindDays)
    {
        var mine = records.Where(r => r.EmployeeId == employeeId && r.QualificationId == qualificationId).ToList();
        var valid = mine.Where(r => IsValid(r, day)).OrderBy(r => r.ExpiresOn ?? DateOnly.MaxValue).LastOrDefault();
        if (valid is not null)
        {
            if (remindDays > 0 && valid.ExpiresOn is { } end && day.DayNumber >= end.DayNumber - remindDays)
                return new QualificationState(QualificationStatus.Ending, end, end.DayNumber - day.DayNumber);
            return new QualificationState(QualificationStatus.Valid, null, null);
        }
        var next = mine.Where(r => r.IssuedOn > day).OrderBy(r => r.IssuedOn).FirstOrDefault();
        if (next is not null) return new QualificationState(QualificationStatus.NotStarted, next.IssuedOn, null);
        var last = mine.Where(r => r.ExpiresOn is { } end && end < day).OrderBy(r => r.ExpiresOn).LastOrDefault();
        if (last is not null) return new QualificationState(QualificationStatus.Ended, last.ExpiresOn, null);
        return new QualificationState(QualificationStatus.None, null, null);
    }

    /// <summary>
    /// The qualifications a job needs. Block needs first (named by the first permit type, in input order, that lists them), then Warn needs from the
    /// work order's own list. Block wins when a qualification is in both; ids not in <paramref name="active"/> are dropped; each id once.
    /// </summary>
    public static IReadOnlyList<QualificationNeed> Merge(IEnumerable<Guid> own, IEnumerable<(Guid PermitTypeId, IReadOnlyList<Guid> QualificationIds)> permitTypes, IReadOnlySet<Guid> active)
    {
        var needs = new List<QualificationNeed>();
        var seen = new HashSet<Guid>();
        foreach (var (permitTypeId, ids) in permitTypes)
            foreach (var id in ids ?? [])
                if (active.Contains(id) && seen.Add(id)) needs.Add(new QualificationNeed(id, QualificationLevel.Block, permitTypeId));
        foreach (var id in own)
            if (active.Contains(id) && seen.Add(id)) needs.Add(new QualificationNeed(id, QualificationLevel.Warn, null));
        return needs;
    }

    /// <summary>Everyone who doesn't hold a need on the day: people in input order of first appearance (each once), then needs in input order. Nothing at all when there is no need or no one (the records are not read).</summary>
    public static IReadOnlyList<QualificationGap> Gaps(IReadOnlyList<QualificationNeed> needs, IReadOnlyList<QualificationRecord> records, IReadOnlyCollection<Guid> employeeIds, DateOnly day)
    {
        if (needs.Count == 0 || employeeIds.Count == 0) return [];
        var gaps = new List<QualificationGap>();
        foreach (var employee in employeeIds.Distinct())
            foreach (var need in needs)
            {
                var state = StateOf(records, employee, need.QualificationId, day, 0);
                if (state.Status != QualificationStatus.Valid) gaps.Add(new QualificationGap(employee, need.QualificationId, need.Level, need.PermitTypeId, state));
            }
        return gaps;
    }

    /// <summary>The day a job is judged on: its planned start, else its due day, else today; a day before today counts as today.</summary>
    public static DateOnly JobDay(DateOnly? plannedStart, DateOnly? dueDate, DateOnly today)
    {
        var day = plannedStart ?? dueDate ?? today;
        return day < today ? today : day;
    }

    /// <summary>The last valid day of a record issued on a day, from the qualification's validity in months; null when it has none.</summary>
    public static DateOnly? DefaultExpiry(DateOnly issuedOn, int? validityMonths) => validityMonths is { } m ? issuedOn.AddMonths(m).AddDays(-1) : null;

    /// <summary>
    /// The early "ends soon" message is due: reminders on, the record ends, today is within <paramref name="remindDays"/> of the end (up to the end itself),
    /// it wasn't sent for this expiry, and no other record of the same person and qualification covers the day after.
    /// </summary>
    public static bool RemindDue(QualificationRecord r, IEnumerable<QualificationRecord> others, int remindDays, DateOnly today, DateOnly? remindedFor)
    {
        if (remindDays <= 0 || r.ExpiresOn is not { } end) return false;
        if (today.DayNumber < end.DayNumber - remindDays || today > end) return false;
        if (remindedFor == end) return false;
        return !Renewed(r, others, end.AddDays(1));
    }

    /// <summary>The "ended" message is due: it ended before today, within the last 7 days, wasn't sent for this expiry, and no other record covers today.</summary>
    public static bool EndedDue(QualificationRecord r, IEnumerable<QualificationRecord> others, DateOnly today, DateOnly? endedNotifiedFor)
    {
        if (r.ExpiresOn is not { } end || today <= end || end.DayNumber < today.DayNumber - 7) return false;
        if (endedNotifiedFor == end) return false;
        return !Renewed(r, others, today);
    }

    static bool Renewed(QualificationRecord r, IEnumerable<QualificationRecord> others, DateOnly day) =>
        others.Any(o => o.EmployeeId == r.EmployeeId && o.QualificationId == r.QualificationId && IsValid(o, day));
}
