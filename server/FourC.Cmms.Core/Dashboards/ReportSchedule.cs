using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Dashboards;

public enum ScheduleFrequency { Daily = 1, Weekly = 2, Monthly = 3 }

/// <summary>
/// A saved report or a dashboard e-mailed on a schedule (0.36.0). Exactly one of <see cref="SavedReportId"/> and <see cref="DashboardId"/> is set.
/// The hour is the organization's own (its time zone); <see cref="NextRunAt"/> is that moment in UTC. Each recipient gets the target worked out
/// for them: their sites, their permissions, their language.
/// </summary>
public class ReportSchedule : TenantEntity
{
    public const int MaxRecipients = 50, MaxResult = 300, MaxPerOwner = 50, SendNowPerHour = 5;

    public Guid? SavedReportId { get; set; }
    public Guid? DashboardId { get; set; }
    public ScheduleFrequency Frequency { get; set; }
    /// <summary>Weekly only.</summary>
    public DayOfWeek? DayOfWeek { get; set; }
    /// <summary>Monthly only: 1 to 28, so every month has the day.</summary>
    public int? DayOfMonth { get; set; }
    /// <summary>0 to 23, in the organization's time zone.</summary>
    public int Hour { get; set; }
    public List<Guid> RecipientUserIds { get; set; } = [];
    public Guid OwnerUserId { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset NextRunAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    /// <summary>What the last run did, in English ("Sent to 4 · Skipped 1: opted out", "Paused: the report was deleted"); shown translated.</summary>
    public string? LastResult { get; set; }
    /// <summary>"Send now" uses in the hour that began at <see cref="SendNowFrom"/> (at most <see cref="SendNowPerHour"/>, counted in the database so every server agrees).</summary>
    public int SendNowCount { get; set; }
    public DateTimeOffset? SendNowFrom { get; set; }
}

/// <summary>When a schedule runs next.</summary>
public static class ScheduleClock
{
    /// <summary>
    /// The first run strictly after <paramref name="after"/>: the schedule's day and hour in <paramref name="zone"/>, as a UTC instant.
    /// An hour that doesn't exist that day (clocks go forward) runs at the first moment after the jump; an hour that happens twice (clocks go back)
    /// runs the first time.
    /// </summary>
    public static DateTimeOffset Next(ReportSchedule s, TimeZoneInfo zone, DateTimeOffset after)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, zone).DateTime);
        // Yesterday too: a zone behind UTC can still be on the day before. A month always holds days 1 to 28, so 33 days find every schedule.
        for (var d = day.AddDays(-1); d <= day.AddDays(33); d = d.AddDays(1))
        {
            if (!Runs(s, d)) continue;
            var at = Instant(d.ToDateTime(new TimeOnly(Math.Clamp(s.Hour, 0, 23), 0)), zone);
            if (at > after) return at;
        }
        throw new InvalidOperationException("The schedule has no day to run on.");
    }

    private static bool Runs(ReportSchedule s, DateOnly d) => s.Frequency switch
    {
        ScheduleFrequency.Daily => true,
        ScheduleFrequency.Weekly => d.DayOfWeek == s.DayOfWeek,
        ScheduleFrequency.Monthly => d.Day == s.DayOfMonth,
        _ => false,
    };

    /// <summary>A wall-clock time in <paramref name="zone"/> as a UTC instant.</summary>
    private static DateTimeOffset Instant(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // In the gap the clocks skip: the first minute after it is the moment the clocks jumped.
        for (var i = 0; i < 24 * 60 && zone.IsInvalidTime(local); i++) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
