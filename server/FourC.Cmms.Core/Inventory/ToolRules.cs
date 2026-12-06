using System.Globalization;

namespace FourC.Cmms.Core.Inventory;

// Tool rules (0.41.0): hours, due back, charge and shortage. Pure and database-free.

/// <summary>A tool a job plans for on a day (the day is the job day, organization-local).</summary>
public sealed record ToolDemand(Guid WorkOrderId, Guid PartId, Guid StoreId, DateOnly Day, int Quantity);

/// <summary>More of a tool planned at a store on a day than the store has units.</summary>
public sealed record ToolShortage(Guid PartId, Guid StoreId, DateOnly Day, int Planned, int Supply);

public static class ToolRules
{
    // Texts. English in code; translated at the edge (Translator.T, Validator.Problem).
    public const string NotSerial = "Only a part with serial numbers can be a tool.";
    public const string NotATool = "This part isn't a tool.";
    public const string KitOrShelf = "A kit or a shelf item can't be a tool.";
    public const string UnitsFitted = "Units of this part are fitted to assets, so it can't be a tool.";
    public const string StillOut = "Tools of this part are checked out. Return them first.";
    public const string CheckedOut = "This tool is checked out to {0} since {1}. Return it first.";
    public const string NoFit = "A tool can't be fitted to an asset. Check it out instead.";
    public const string AlreadyOut = "Already checked out to {0} at {1}.";
    public const string AlreadyReturned = "Already returned by {0} at {1}.";
    public const string ReturnedConflict = "This tool was already returned by {0} at {1}. Reload to see it.";
    public const string TooManyHours = "Hours used can't be more than the time the tool was out ({0} h).";
    public const string HoursStep = "Hours used must be in steps of 0.25.";
    public const string NotCharged = "Not charged: the work order is closed.";
    public const string CostLocked = "This cost comes from returning a tool. Change the return on the tool instead.";
    public const string ChargeLocked = "The work order is closed, so this tool charge can't change.";
    public const string LostNote = "Lost while checked out to {0} ({1})";
    public const string Overdue = "{0} was due back at {1}. Please return it.";
    public const string Short = "Short of {0} on {1}: {2} planned, {3} in {4}.";
    public const string CostDescription = "Tool: {0} ({1})";
    public const string NotInCrib = "This tool isn't in the crib.";
    public const string NeedTarget = "Check the tool out to a person, a job or both.";
    public const string WrongSite = "The job must be at the tool's site.";
    public const string StoreSite = "Choose a store at the job's site.";
    public const string JobClosed = "Tools can't be checked out to closed or cancelled work.";
    public const string NotCheckedOut = "This tool isn't checked out.";
    public const string NotBackYet = "This tool hasn't been returned yet.";
    /// <summary>The holder or the closer of a checkout when no name is known; it goes into AlreadyOut, CheckedOut, ReturnedConflict and LostNote.</summary>
    public const string Someone = "someone else";
    public const string DueBackPast = "Due back can't be in the past.";
    public const string DueBackFar = "Due back can be at most 30 days ahead.";
    public const string QuantityRange = "A tool's quantity is 1 to 10 units.";
    public const string PlannedHoursRange = "Planned hours are 0 to 1,000.";
    public const string RateRange = "The hourly charge is 0 to 100,000.";
    public const string TooManyTools = "At most 30 tools.";

    const decimal Quarter = 0.25m;
    const decimal MaxHoursPerDay = 12m;

    /// <summary>The time a tool was out in hours, rounded up to the next quarter hour; 0 when it came back at or before it went out.</summary>
    public static decimal TimeOut(DateTimeOffset outAt, DateTimeOffset backAt)
    {
        if (backAt <= outAt) return 0m;
        const long quarterTicks = TimeSpan.TicksPerMinute * 15;
        var quarters = ((backAt - outAt).Ticks + quarterTicks - 1) / quarterTicks;
        return quarters * Quarter;
    }

    /// <summary>The hours a return starts with: the time out, capped at 12 hours for each calendar day (in the zone) from the out day to the back day, both included.</summary>
    public static decimal DefaultHours(DateTimeOffset outAt, DateTimeOffset backAt, TimeZoneInfo zone)
    {
        var timeOut = TimeOut(outAt, backAt);
        if (timeOut == 0m) return 0m;
        var days = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(backAt, zone).DateTime).DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(outAt, zone).DateTime).DayNumber + 1;
        return Math.Min(timeOut, MaxHoursPerDay * days);
    }

    /// <summary>The problem with hours entered on a return (in English), or null: negative or not in quarter hours, or more than the time out.</summary>
    public static string? HoursProblem(decimal hours, decimal timeOut)
    {
        if (hours < 0m || hours % Quarter != 0m) return HoursStep;
        if (hours > timeOut) return string.Format(CultureInfo.InvariantCulture, TooManyHours, timeOut.ToString("0.##", CultureInfo.InvariantCulture));
        return null;
    }

    /// <summary>
    /// When a tool is due back. Not asked: 23:59 (zone) on the day it went out, or on the next day when that is not after it went out. Asked: kept, but never before it went
    /// out and at most 30 days after; otherwise the error text (English) comes with the (unchanged) asked time.
    /// </summary>
    public static (DateTimeOffset DueBack, string? Error) DueBack(DateTimeOffset outAt, DateTimeOffset? asked, TimeZoneInfo zone)
    {
        if (asked is { } want)
        {
            if (want < outAt) return (want, DueBackPast);
            if (want > outAt.AddDays(30)) return (want, DueBackFar);
            return (want, null);
        }
        var day = TimeZoneInfo.ConvertTime(outAt, zone).Date;
        var due = EndOfDay(day, zone);
        if (due <= outAt) due = EndOfDay(day.AddDays(1), zone);
        return (due, null);
    }

    static DateTimeOffset EndOfDay(DateTime day, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.Date.AddHours(23).AddMinutes(59), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    /// <summary>The charge for the hours at the rate, to two places.</summary>
    public static decimal Charge(decimal hours, decimal rate) => Math.Round(hours * rate, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Where the tools planned for a day outnumber the units the store has: demand added up by part, store and day, against the supply of that part at that store
    /// (a missing entry is 0). Ordered by day, then part, then store.
    /// </summary>
    public static IReadOnlyList<ToolShortage> Shortages(IEnumerable<ToolDemand> demand, IReadOnlyDictionary<(Guid PartId, Guid StoreId), int> supply) =>
        demand.GroupBy(d => (d.PartId, d.StoreId, d.Day))
            .Select(g => (g.Key, Planned: g.Sum(d => d.Quantity), Supply: supply.TryGetValue((g.Key.PartId, g.Key.StoreId), out var s) ? s : 0))
            .Where(x => x.Planned > x.Supply)
            .OrderBy(x => x.Key.Day).ThenBy(x => x.Key.PartId).ThenBy(x => x.Key.StoreId)
            .Select(x => new ToolShortage(x.Key.PartId, x.Key.StoreId, x.Key.Day, x.Planned, x.Supply))
            .ToList();
}
