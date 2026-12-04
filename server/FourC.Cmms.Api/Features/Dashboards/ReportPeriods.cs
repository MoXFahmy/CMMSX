using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// Relative report periods (0.36.0). The same words as the web's period presets (web/src/pages/reports/presets.ts), resolved on the
/// organization's own date, so a saved report or a schedule always means "the last 30 days" as of the day it runs.
/// </summary>
public static class ReportPeriods
{
    public const string Choose = "Choose a period from the list.";

    /// <summary>The organization's own date today (its time zone's, not UTC's): what every relative period, KPI trend and feed month ends on.</summary>
    public static async Task<DateOnly> OrgTodayAsync(CmmsDbContext db, CancellationToken ct)
    {
        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        return Downtime.LocalDay(DateTimeOffset.UtcNow, Downtime.Zone(settings.TimeZone));
    }

    public static readonly string[] Keys = ["last7", "last30", "thisMonth", "lastMonth", "last90", "ytd", "last12", "lastYear"];

    /// <summary>
    /// A preset wins over <paramref name="from"/>/<paramref name="to"/>. With no preset the dates stand; an open end is
    /// <paramref name="today"/>, and an open start is a year back (the reports' own default).
    /// </summary>
    public static (DateOnly From, DateOnly To) Resolve(string? preset, DateOnly? from, DateOnly? to, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(preset))
        {
            var end = to ?? today;
            return (from ?? end.AddMonths(-12).AddDays(1), end);
        }
        return preset switch
        {
            "last7" => (today.AddDays(-6), today),
            "last30" => (today.AddDays(-29), today),
            "thisMonth" => (new DateOnly(today.Year, today.Month, 1), today),
            "lastMonth" => LastMonth(today),
            "last90" => (today.AddDays(-89), today),
            "ytd" => (new DateOnly(today.Year, 1, 1), today),
            "last12" => (today.AddMonths(-12).AddDays(1), today),
            "lastYear" => (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
            _ => throw new DomainException(Choose),
        };
    }

    private static (DateOnly, DateOnly) LastMonth(DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        return (first, first.AddMonths(1).AddDays(-1));
    }
}
