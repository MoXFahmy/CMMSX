using System.Security.Cryptography;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Tenancy;

namespace FourC.Cmms.Core.Inventory;

/// <summary>One class's count cycle: the day cycle counting started, the days between counts, and the days of the week that are worked.</summary>
public sealed record CountCycle(DateOnly Since, int Interval, IReadOnlySet<DayOfWeek> WorkingDays);

/// <summary>
/// Fixed, evenly spread next-count dates (0.34.0): no database, no clock. A level has a raw slot every <see cref="CountCycle.Interval"/> days from
/// <see cref="CountCycle.Since"/>, offset by a phase taken from a hash of its part and store, so levels spread over the cycle and always land on the
/// same days. A slot on a day off moves forward to a fixed working day (also taken from the hash), never backwards.
/// </summary>
public static class CountSlots
{
    private static byte[] Hash(Guid partId, Guid storeId)
    {
        var bytes = new byte[32];
        partId.TryWriteBytes(bytes.AsSpan(0, 16));
        storeId.TryWriteBytes(bytes.AsSpan(16, 16));
        return SHA256.HashData(bytes);
    }

    /// <summary>Where in the cycle (0 to interval − 1 days after the start) this part's slots fall in this store.</summary>
    public static int Phase(Guid partId, Guid storeId, int interval) =>
        (int)(BitConverter.ToUInt64(Hash(partId, storeId), 0) % (ulong)Math.Max(interval, 1));

    /// <summary>How many working days a slot on a day off moves on, less one (0 to <paramref name="workingDaysPerWeek"/> − 1).</summary>
    public static int Shift(Guid partId, Guid storeId, int workingDaysPerWeek) =>
        (int)(BitConverter.ToUInt64(Hash(partId, storeId), 8) % (ulong)Math.Max(workingDaysPerWeek, 1));

    /// <summary><paramref name="raw"/> when it is a working day; otherwise the (<paramref name="shift"/> + 1)-th working day after it.</summary>
    public static DateOnly OnWorkingDay(CountCycle c, DateOnly raw, int shift)
    {
        if (c.WorkingDays.Count == 0 || c.WorkingDays.Contains(raw.DayOfWeek)) return raw;
        var day = raw;
        for (var left = shift + 1; left > 0;)
        {
            day = day.AddDays(1);
            if (c.WorkingDays.Contains(day.DayOfWeek)) left--;
        }
        return day;
    }

    /// <summary>The <paramref name="k"/>-th slot of the level: the raw day, moved to a working day.</summary>
    private static DateOnly Slot(CountCycle c, Guid partId, Guid storeId, int k) =>
        OnWorkingDay(c, c.Since.AddDays(Phase(partId, storeId, c.Interval) + k * c.Interval), Shift(partId, storeId, c.WorkingDays.Count));

    /// <summary>The slot index whose raw day is nearest to <paramref name="t"/> (halves round up), never below 0.</summary>
    private static int Nearest(CountCycle c, Guid partId, Guid storeId, DateOnly t)
    {
        var offset = t.DayNumber - c.Since.DayNumber - Phase(partId, storeId, c.Interval);
        return offset <= 0 ? 0 : (2 * offset + c.Interval) / (2 * c.Interval);
    }

    /// <summary>The first slot from index <paramref name="k"/> on that is not before <paramref name="today"/>.</summary>
    private static DateOnly NotBefore(CountCycle c, Guid partId, Guid storeId, int k, DateOnly today)
    {
        var slot = Slot(c, partId, storeId, k);
        while (slot < today) slot = Slot(c, partId, storeId, ++k);
        return slot;
    }

    /// <summary>The first slot on or after <paramref name="today"/>, looking one slot back too (a late slot may have been moved forward onto today).</summary>
    private static DateOnly FirstFrom(CountCycle c, Guid partId, Guid storeId, DateOnly today)
    {
        var offset = today.DayNumber - c.Since.DayNumber - Phase(partId, storeId, c.Interval);
        return NotBefore(c, partId, storeId, Math.Max(0, offset / c.Interval - 1), today);
    }

    /// <summary>The first date for a level that has none: the slot nearest a full interval after its last count (never before today), or the first slot from today when it was never counted.</summary>
    public static DateOnly FirstPlacing(CountCycle c, Guid partId, Guid storeId, DateOnly today, DateOnly? lastCounted) =>
        lastCounted is { } last ? NotBefore(c, partId, storeId, Nearest(c, partId, storeId, last.AddDays(c.Interval)), today) : FirstFrom(c, partId, storeId, today);

    /// <summary>The date after a count made on the level's due day: a full interval later (on a working day).</summary>
    public static DateOnly AfterCycleCount(CountCycle c, Guid partId, Guid storeId, DateOnly countedOn) =>
        OnWorkingDay(c, countedOn.AddDays(c.Interval), Shift(partId, storeId, c.WorkingDays.Count));

    /// <summary>The date after a count made any other way (a full count, a spot check): back on the level's own slots, nearest a full interval later, never before today.</summary>
    public static DateOnly AfterOtherCount(CountCycle c, Guid partId, Guid storeId, DateOnly countedOn, DateOnly today) =>
        NotBefore(c, partId, storeId, Nearest(c, partId, storeId, countedOn.AddDays(c.Interval)), today);

    /// <summary>
    /// The date after a change of class (<paramref name="c"/> is the new class's cycle): the slot nearest a full interval after the last count, or the first slot
    /// from today when never counted; never before today. When the new interval is shorter than <paramref name="oldInterval"/>, never later than the date it
    /// already has (<paramref name="current"/>), so a date already set, even one overdue, is never pushed back.
    /// </summary>
    public static DateOnly OnClassChange(CountCycle c, Guid partId, Guid storeId, DateOnly today, DateOnly? lastCounted, DateOnly? current, int oldInterval)
    {
        var date = FirstPlacing(c, partId, storeId, today, lastCounted);
        return c.Interval < oldInterval && current is { } due && due < date ? due : date;
    }

    /// <summary>Lines a day that keep up with the cycles: the levels of each class over its interval, as a week's worth over the working days, rounded up.</summary>
    public static int KeepUp(int levelsA, int levelsB, int levelsC, InventorySettings s, int workingDaysPerWeek)
    {
        long a = s.IntervalA, b = s.IntervalB, cc = s.IntervalC;
        var week = Math.Clamp(workingDaysPerWeek, 1, 7);
        var top = (levelsA * b * cc + levelsB * a * cc + levelsC * a * b) * 7;
        var bottom = a * b * cc * week;
        return (int)((top + bottom - 1) / bottom);
    }

    /// <summary>The days of the week the organization works (some hours that day); every day when it has none.</summary>
    public static IReadOnlySet<DayOfWeek> WorkingDays(TenantSettings s)
    {
        var pattern = WorkingHours.Organization(s);
        var days = Enum.GetValues<DayOfWeek>().Where(d => WorkingHours.HoursOn(pattern, d) > 0).ToHashSet();
        return days.Count > 0 ? days : Enum.GetValues<DayOfWeek>().ToHashSet();
    }
}
