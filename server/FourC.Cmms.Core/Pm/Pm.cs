using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Core.Pm;

/// <summary>Calendar (0.12.0): the PM's dates come only from its shared calendars.</summary>
public enum PmScheduleType { FixedInterval = 1, DayOfWeekInMonth = 2, DateOfMonth = 3, Meter = 4, Calendar = 5 }
/// <summary>A multi-asset PM's work: one work order listing every asset (Round) or a group with a work order per asset (0.12.0).</summary>
public enum MultiAssetMode { Round = 1, Group = 2 }
/// <summary>How a group PM's planned hours and parts reach its work orders: the whole plan on each, or shared out evenly.</summary>
public enum GroupPlan { Copy = 1, Split = 2 }
/// <summary>Scheduled: next = last target date + interval. Actual: next = last work order completion + interval (4CSQL "Schedule"/"Actual").</summary>
public enum PmBasis { Scheduled = 1, Actual = 2 }
public enum FrequencyUnit { Day = 1, Week = 2, Month = 3, Year = 4 }
public enum MeterTrigger { Incremental = 1, Threshold = 2 }
/// <summary>Propagated (0.12.0): copied from the meter this one follows.</summary>
public enum ReadingSource { Manual = 1, WorkOrder = 2, Import = 3, Propagated = 4 }

/// <summary>
/// A work template (0.12.0; "PM task" before): reusable instructions for PM work and for work orders created from it
/// (legacy pmchecklist + checklistelements).
/// </summary>
public class PmTask : TenantEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    /// <summary>0.28.0: the name in Arabic; empty = the main name for everyone.</summary>
    public string? NameAr { get; set; }
    public string? Description { get; set; }
    /// <summary>Title of the work orders made from it; empty = the template's name (PM work keeps the PM's name).</summary>
    public string? Title { get; set; }
    public string? TitleAr { get; set; }
    public WorkType WorkType { get; set; } = WorkType.Preventive;
    /// <summary>Empty = the PM's or the form's priority.</summary>
    public WorkPriority? Priority { get; set; }
    /// <summary>Users told about work made from it (carried to the work orders).</summary>
    public List<Guid> RecipientIds { get; set; } = [];
    /// <summary>How long the asset is expected to be stopped, shown on the work order.</summary>
    public decimal? ExpectedStopHours { get; set; }
    public Guid? TradeId { get; set; }
    public decimal? EstimatedHours { get; set; }
    public string? SafetyNotes { get; set; }
    public string? SafetyNotesAr { get; set; }
    public bool IsActive { get; set; } = true;
    public List<PmTaskStep> Steps { get; set; } = [];
    /// <summary>Parts every work order generated from this task needs (planned and reserved on generation).</summary>
    public List<PmTaskPart> Parts { get; set; } = [];
    /// <summary>0.41.0: qualifications the people on work made from it should hold (copied to the work order); null = none.</summary>
    public List<Guid>? QualificationIds { get; set; }
    /// <summary>0.41.0: tools every work order generated from this task plans.</summary>
    public List<Inventory.PmTaskTool> Tools { get; set; } = [];
}

public class PmTaskPart : Entity
{
    public Guid PmTaskId { get; set; }
    public Guid PartId { get; set; }
    public Inventory.Part? Part { get; set; }
    /// <summary>Quantity per work order (per covered asset on a round).</summary>
    public decimal Quantity { get; set; }
}

public class PmTaskStep : Entity
{
    public Guid PmTaskId { get; set; }
    public int Sequence { get; set; }
    public required string Description { get; set; }
    /// <summary>0.28.0: the step in Arabic.</summary>
    public string? DescriptionAr { get; set; }
    // Smart checklists (0.13.0): what the step asks for, copied onto each work order's step.
    public StepType Type { get; set; }
    /// <summary>A Number step's unit (a step with a measurement point uses the point's); a Meter step's unit picks the asset's meter.</summary>
    public string? Unit { get; set; }
    public int? Decimals { get; set; }
    public Guid? MeasurementPointId { get; set; }
    public bool PhotoRequired { get; set; }
    /// <summary>A safety step: answered before the work starts and before any other step.</summary>
    public bool BeforeStart { get; set; }
    public FollowUpKind FollowUp { get; set; }
    public Guid? FollowUpTemplateId { get; set; }
}

/// <summary>When and where a PM task is performed (legacy pmschedule / pmmeters).</summary>
public class PmSchedule : TenantEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    /// <summary>0.28.0: the name in Arabic; empty = the main name for everyone.</summary>
    public string? NameAr { get; set; }
    public string? Description { get; set; }
    /// <summary>0.21.0: aimed at an asset group; each generation covers its current members at the PM's site.</summary>
    public Guid? AssetGroupId { get; set; }
    public Guid SiteId { get; set; }
    public Site? Site { get; set; }
    public Guid? LocationId { get; set; }
    public Location? Location { get; set; }
    public Guid? AssetId { get; set; }
    public Asset? Asset { get; set; }
    /// <summary>The work can only be done while the asset is stopped; copied to the work orders it generates.</summary>
    public bool OnlyWhenStopped { get; set; }
    /// <summary>The service contract the work is done under (0.17.0); copied to the work orders it generates.</summary>
    public Guid? ContractId { get; set; }
    public Guid? TradeId { get; set; }
    /// <summary>Team the generated work is given to.</summary>
    public Guid? TeamId { get; set; }
    /// <summary>A cost centre for the work it generates (0.20.0); none = each work order takes its asset's or location's.</summary>
    public Guid? CostCentreId { get; set; }
    /// <summary>0.41.0: generated work also gets its team's active members at the work's site, as well as the assignees.</summary>
    public bool AddTeamMembers { get; set; }
    public WorkPriority Priority { get; set; } = WorkPriority.Medium;
    public List<Guid> AssigneeIds { get; set; } = [];
    public Guid PmTaskId { get; set; }
    public PmTask? PmTask { get; set; }
    public List<PmScheduleTask> ExtraTasks { get; set; } = [];
    /// <summary>A "round" (legacy multi-asset PM): one work order per cycle covering these assets, in order. Empty for single-asset/location schedules.</summary>
    public List<PmScheduleAsset> Assets { get; set; } = [];

    public PmScheduleType Type { get; set; } = PmScheduleType.FixedInterval;
    public PmBasis Basis { get; set; } = PmBasis.Scheduled;
    public int Frequency { get; set; } = 1;
    public FrequencyUnit Unit { get; set; } = FrequencyUnit.Month;
    /// <summary>1–4, or 5 for the last week of the month (DayOfWeekInMonth).</summary>
    public int? WeekOfMonth { get; set; }
    public DayOfWeek? DayOfWeek { get; set; }
    /// <summary>1–31; clamped to the month's last day (DateOfMonth).</summary>
    public int? DayOfMonth { get; set; }
    /// <summary>Days allowed to complete the work: due date = target start + (period − 1).</summary>
    public int WorkPeriodDays { get; set; } = 1;
    /// <summary>DateOfMonth only: the work period is the whole month (legacy "Monthly").</summary>
    public bool WholeMonth { get; set; }
    /// <summary>Generate the work order this many days before the target start.</summary>
    public int LeadDays { get; set; } = 7;

    public DateOnly StartDate { get; set; }
    /// <summary>Target start of the next occurrence; null while an "Actual" schedule waits for its open work order.</summary>
    public DateOnly? NextDueDate { get; set; }
    public DateOnly? LastDueDate { get; set; }
    public DateTimeOffset? LastGeneratedAt { get; set; }
    public Guid? LastWorkOrderId { get; set; }
    public int GenerationCount { get; set; }

    public Guid? MeterId { get; set; }
    public Meter? Meter { get; set; }
    public MeterTrigger? MeterTrigger { get; set; }
    public decimal? MeterInterval { get; set; }
    public decimal? NextDueReading { get; set; }
    public decimal? LowerLimit { get; set; }
    public decimal? UpperLimit { get; set; }
    public Guid? LowerTaskId { get; set; }
    public Guid? UpperTaskId { get; set; }
    /// <summary>Meter schedules: also generate on the time interval, whichever comes first.</summary>
    public bool TimeBased { get; set; }

    /// <summary>Users told when it generates work; carried to its work orders (0.12.0).</summary>
    public List<Guid> RecipientIds { get; set; } = [];
    /// <summary>Overrides of the organization's PM rules; null = the organization's (0.12.0).</summary>
    public List<Assets.AssetStatus>? SkipStatusesOverride { get; set; }
    public List<DayOfWeek>? NonWorkingDaysOverride { get; set; }
    public bool? NoStackingOverride { get; set; }
    public MultiAssetMode MultiAssetMode { get; set; } = MultiAssetMode.Round;
    public GroupPlan GroupPlan { get; set; } = GroupPlan.Copy;
    /// <summary>Even spread: each period is split into this many occurrences, each for a block of the assets.</summary>
    public int? SpreadParts { get; set; }
    /// <summary>Spread: the part of the period the next occurrence is for (0-based).</summary>
    public int SpreadIndex { get; set; }
    /// <summary>Spread: the start of the current period.</summary>
    public DateOnly? CycleStart { get; set; }
    /// <summary>Shared calendars giving extra dates (or, for the Calendar type, all of them).</summary>
    public List<PmScheduleCalendar> Calendars { get; set; } = [];
    /// <summary>Meter triggers on top of the PM's own meter, whichever comes first.</summary>
    public List<PmScheduleMeter> ExtraMeters { get; set; } = [];

    public bool IsActive { get; set; } = true;
}

public class PmScheduleCalendar
{
    public Guid PmScheduleId { get; set; }
    public Guid ScheduleCalendarId { get; set; }
}

public class PmScheduleMeter
{
    public Guid PmScheduleId { get; set; }
    public Guid MeterId { get; set; }
    public decimal Interval { get; set; }
    public decimal? NextDueReading { get; set; }
}

/// <summary>Multiple PM: on every Nth generation use this task instead of the routine one (e.g. monthly instead of weekly).</summary>
public class PmScheduleTask
{
    public Guid PmScheduleId { get; set; }
    public Guid PmTaskId { get; set; }
    public int EveryNth { get; set; }
}

/// <summary>An asset covered by a round schedule, in round order.</summary>
public class PmScheduleAsset
{
    public Guid PmScheduleId { get; set; }
    public Guid AssetId { get; set; }
    public Asset? Asset { get; set; }
    public int Sequence { get; set; }
    /// <summary>This asset's own template; empty = the PM's (0.12.0).</summary>
    public Guid? PmTaskId { get; set; }
}

public class Meter : TenantEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public Guid AssetId { get; set; }
    public Asset? Asset { get; set; }
    public required string Unit { get; set; }
    public decimal? CurrentReading { get; set; }
    public DateTimeOffset? LastReadAt { get; set; }
    /// <summary>Readings rising faster than this per day are flagged as probable typos (legacy max_daily_reading).</summary>
    public decimal? MaxDailyIncrement { get; set; }
    /// <summary>The meter this one follows: its increases are added here as readings (0.12.0).</summary>
    public Guid? SourceMeterId { get; set; }
    public bool IsActive { get; set; } = true;
}

public class MeterReading : Entity, ITenantOwned, ILegacyKeyed
{
    public Guid TenantId { get; set; }
    public Guid MeterId { get; set; }
    public decimal Value { get; set; }
    public DateTimeOffset ReadAt { get; set; }
    public string? Note { get; set; }
    public ReadingSource Source { get; set; } = ReadingSource.Manual;
    public Guid? WorkOrderId { get; set; }
    public string? ByName { get; set; }
    public string? LegacyRef { get; set; }
}

/// <summary>Pure date arithmetic for PM schedules — no database access, fully unit-testable.</summary>
public static class PmCalendar
{
    public static DateOnly AddInterval(DateOnly d, int frequency, FrequencyUnit unit) => unit switch
    {
        FrequencyUnit.Day => d.AddDays(frequency),
        FrequencyUnit.Week => d.AddDays(7 * frequency),
        FrequencyUnit.Month => d.AddMonths(frequency),
        _ => d.AddYears(frequency),
    };

    /// <summary>The n-th (1–4) or last (5) given weekday of a month.</summary>
    public static DateOnly NthWeekday(int year, int month, int week, DayOfWeek day)
    {
        if (week >= 5)
        {
            var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
            return last.AddDays(-(((int)last.DayOfWeek - (int)day + 7) % 7));
        }
        var first = new DateOnly(year, month, 1);
        return first.AddDays(((int)day - (int)first.DayOfWeek + 7) % 7 + 7 * (Math.Clamp(week, 1, 4) - 1));
    }

    /// <summary>The first day on or after <paramref name="d"/> that is not a non-working weekday; <paramref name="d"/> itself when every weekday is listed.</summary>
    public static DateOnly NextWorkingDay(DateOnly d, IReadOnlyCollection<DayOfWeek> nonWorking)
    {
        for (var i = 0; i < 7; i++)
            if (!nonWorking.Contains(d.AddDays(i).DayOfWeek)) return d.AddDays(i);
        return d;
    }

    public static DateOnly ClampedDay(int year, int month, int day) => new(year, month, Math.Min(Math.Max(day, 1), DateTime.DaysInMonth(year, month)));

    /// <summary>First occurrence on or after <paramref name="start"/>.</summary>
    public static DateOnly FirstOnOrAfter(PmSchedule s, DateOnly start)
    {
        switch (s.Type)
        {
            case PmScheduleType.DayOfWeekInMonth:
                for (var m = 0; m < 24; m++)
                {
                    var month = new DateOnly(start.Year, start.Month, 1).AddMonths(m);
                    var d = NthWeekday(month.Year, month.Month, s.WeekOfMonth ?? 1, s.DayOfWeek ?? System.DayOfWeek.Monday);
                    if (d >= start) return d;
                }
                return start;
            case PmScheduleType.DateOfMonth:
                var same = ClampedDay(start.Year, start.Month, s.DayOfMonth ?? start.Day);
                if (same >= start) return same;
                var next = new DateOnly(start.Year, start.Month, 1).AddMonths(1);
                return ClampedDay(next.Year, next.Month, s.DayOfMonth ?? start.Day);
            default:
                return start;
        }
    }

    /// <summary>The occurrence after <paramref name="from"/> (a previous target date, or a completion date for Actual schedules).</summary>
    public static DateOnly Next(PmSchedule s, DateOnly from)
    {
        var freq = Math.Max(1, s.Frequency);
        switch (s.Type)
        {
            case PmScheduleType.DayOfWeekInMonth:
            {
                var m = new DateOnly(from.Year, from.Month, 1).AddMonths(freq);
                return NthWeekday(m.Year, m.Month, s.WeekOfMonth ?? 1, s.DayOfWeek ?? System.DayOfWeek.Monday);
            }
            case PmScheduleType.DateOfMonth:
            {
                var m = new DateOnly(from.Year, from.Month, 1).AddMonths(freq);
                return ClampedDay(m.Year, m.Month, s.DayOfMonth ?? from.Day);
            }
            default:
                return AddInterval(from, freq, s.Unit);
        }
    }

    public static DateOnly DueDate(PmSchedule s, DateOnly targetStart) =>
        s.Type == PmScheduleType.DateOfMonth && s.WholeMonth ? targetStart.AddMonths(1).AddDays(-1) : targetStart.AddDays(Math.Max(1, s.WorkPeriodDays) - 1);

    /// <summary>
    /// The due date kept off non-working days: a work period ends on the next working day; a "whole month" ends on the last
    /// working day of its month (never before the start).
    /// </summary>
    public static DateOnly DueDate(PmSchedule s, DateOnly targetStart, IReadOnlyCollection<DayOfWeek> nonWorking)
    {
        var due = DueDate(s, targetStart);
        if (nonWorking.Count == 0 || !nonWorking.Contains(due.DayOfWeek)) return due;
        if (!(s.Type == PmScheduleType.DateOfMonth && s.WholeMonth)) return NextWorkingDay(due, nonWorking);
        for (var d = due; d >= targetStart; d = d.AddDays(-1))
            if (!nonWorking.Contains(d.DayOfWeek)) return d;
        return due;
    }

    /// <summary>Upcoming target dates from NextDueDate. Actual-basis schedules only know their next date.</summary>
    public static IEnumerable<DateOnly> Forecast(PmSchedule s, DateOnly to, int max = 60)
    {
        if (s.NextDueDate is not { } d || !UsesCalendar(s)) yield break;
        for (var i = 0; i < max && d <= to; i++)
        {
            yield return d;
            if (s.Basis == PmBasis.Actual) yield break;
            d = Next(s, d);
        }
    }

    public static bool UsesCalendar(PmSchedule s) => s.Type != PmScheduleType.Meter || s.TimeBased;

    /// <summary>Multiple PM: the task with the largest "every Nth" that divides the generation count wins.</summary>
    public static Guid TaskFor(PmSchedule s, int generationNumber) =>
        s.ExtraTasks.Where(t => t.EveryNth > 1 && generationNumber % t.EveryNth == 0).OrderByDescending(t => t.EveryNth).Select(t => (Guid?)t.PmTaskId).FirstOrDefault() ?? s.PmTaskId;

    /// <summary>The schedule in a few words ("Every 3 months"), in English or, for <paramref name="language"/> "ar", in Arabic.</summary>
    public static string Describe(PmSchedule s, string? language)
        => language == Languages.Arabic ? DescribeArabic(s) : Describe(s);

    /// <summary>
    /// <paramref name="frequency"/> units in Arabic, which counts things differently by number: 1 شهر, 2 شهرين, 3–10 أشهر, 11–99 شهرًا, 100 شهر.
    /// </summary>
    public static string ArabicCount(int frequency, FrequencyUnit unit)
    {
        var (one, two, few, many) = unit switch
        {
            FrequencyUnit.Day => ("يوم", "يومين", "أيام", "يومًا"),
            FrequencyUnit.Week => ("أسبوع", "أسبوعين", "أسابيع", "أسبوعًا"),
            FrequencyUnit.Year => ("سنة", "سنتين", "سنوات", "سنة"),
            _ => ("شهر", "شهرين", "أشهر", "شهرًا"),
        };
        var rest = frequency % 100;
        return frequency switch
        {
            1 => one,
            2 => two,
            _ when rest is >= 3 and <= 10 => $"{frequency} {few}",
            _ when rest >= 11 => $"{frequency} {many}",
            _ => $"{frequency} {one}",
        };
    }

    private static string DescribeArabic(PmSchedule s)
    {
        string Every(int n, FrequencyUnit unit) => $"كل {ArabicCount(Math.Max(1, n), unit)}";
        string[] days = ["الأحد", "الإثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];
        string[] weeks = ["", "الأول", "الثاني", "الثالث", "الرابع", "الأخير"];
        return s.Type switch
        {
            PmScheduleType.FixedInterval => Every(s.Frequency, s.Unit) + (s.Basis == PmBasis.Actual ? " بعد الإنجاز" : ""),
            PmScheduleType.DayOfWeekInMonth => $"{days[(int)(s.DayOfWeek ?? System.DayOfWeek.Monday)]} {weeks[Math.Clamp(s.WeekOfMonth ?? 1, 1, 5)]} · {Every(s.Frequency, FrequencyUnit.Month)}",
            PmScheduleType.DateOfMonth => $"اليوم {s.DayOfMonth} · {Every(s.Frequency, FrequencyUnit.Month)}",
            PmScheduleType.Calendar => "في تواريخ تقويماتها",
            _ => s.MeterTrigger == Pm.MeterTrigger.Threshold
                ? (s.LowerLimit, s.UpperLimit) switch
                {
                    ({ } lo, { } hi) => $"عند الخروج عن {lo:0.###}–{hi:0.###}",
                    ({ } lo, null) => $"عند الانخفاض عن {lo:0.###}",
                    (null, { } hi) => $"عند تجاوز {hi:0.###}",
                    _ => "حد العداد",
                }
                : $"كل {s.MeterInterval:0.###}" + (s.TimeBased ? $" أو {Every(s.Frequency, s.Unit)}" : ""),
        };
    }

    public static string Describe(PmSchedule s)
    {
        string Every(int n, string unit) => n == 1 ? $"Every {unit}" : $"Every {n} {unit}s";
        var weeks = new[] { "", "1st", "2nd", "3rd", "4th", "last" };
        return s.Type switch
        {
            PmScheduleType.FixedInterval => Every(s.Frequency, s.Unit.ToString().ToLowerInvariant()) + (s.Basis == PmBasis.Actual ? " after completion" : ""),
            PmScheduleType.DayOfWeekInMonth => $"{weeks[Math.Clamp(s.WeekOfMonth ?? 1, 1, 5)]} {s.DayOfWeek} · {Every(s.Frequency, "month").ToLowerInvariant()}",
            PmScheduleType.DateOfMonth => $"Day {s.DayOfMonth} · {Every(s.Frequency, "month").ToLowerInvariant()}",
            PmScheduleType.Calendar => "On its calendars' dates",
            _ => s.MeterTrigger == Pm.MeterTrigger.Threshold
                ? (s.LowerLimit, s.UpperLimit) switch
                {
                    ({ } lo, { } hi) => $"When outside {lo:0.###}–{hi:0.###}",
                    ({ } lo, null) => $"When below {lo:0.###}",
                    (null, { } hi) => $"When above {hi:0.###}",
                    _ => "Threshold",
                }
                : $"Every {s.MeterInterval:0.###}" + (s.TimeBased ? $" or {Every(s.Frequency, s.Unit.ToString().ToLowerInvariant()).ToLowerInvariant()}" : ""),
        };
    }
}
