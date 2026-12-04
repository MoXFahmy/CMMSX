namespace FourC.Cmms.Core.Inventory;

/// <summary>The pick list's rules (0.34.0) — pure, no database access.</summary>
public static class PickLists
{
    /// <summary>
    /// Whether a line is on the list for <paramref name="day"/>, and whether it is late. The job's date is its planned start, else its due date; the line is on the
    /// list when that date, or the day an open request for it is needed by, is no later than the day, and late when the earliest of the dates that brought it in
    /// is before the day. A job with neither date and no request is on no day's list: only the work order's own view shows it.
    /// </summary>
    public static (bool Include, bool Late) ForDay(DateOnly day, DateOnly? plannedStart, DateOnly? dueDate, DateOnly? earliestRequestNeededBy)
    {
        var job = plannedStart ?? dueDate;
        DateOnly? first = null;
        foreach (var date in new[] { job, earliestRequestNeededBy })
            if (date is { } d && d <= day && (first is null || d < first)) first = d;
        return first is { } earliest ? (true, earliest < day) : (false, false);
    }

    /// <summary>
    /// Shelf order of two bins: digit runs (Western or Arabic-Indic digits) by their value, other text without regard to case, so A-2 comes before A-10
    /// and رف-٢ before رف-١٠; a part with no bin last.
    /// </summary>
    public static int CompareBins(string? a, string? b)
    {
        var (x, y) = (a?.Trim(), b?.Trim());
        if (string.IsNullOrEmpty(x)) return string.IsNullOrEmpty(y) ? 0 : 1;
        if (string.IsNullOrEmpty(y)) return -1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            var (dx, dy) = (char.IsDigit(x[i]), char.IsDigit(y[j]));
            if (dx && dy)
            {
                var (nx, ny) = (DigitRun(x, ref i), DigitRun(y, ref j));
                var byValue = nx.Length != ny.Length ? nx.Length.CompareTo(ny.Length) : string.CompareOrdinal(nx, ny);
                if (byValue != 0) return byValue;
            }
            else if (dx != dy) return dx ? -1 : 1; // a number before text
            else
            {
                var (sx, sy) = (TextRun(x, ref i), TextRun(y, ref j));
                var byText = string.Compare(sx, sy, StringComparison.OrdinalIgnoreCase);
                if (byText != 0) return byText;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j); // the shorter bin first
    }

    /// <summary>The run of digits at <paramref name="at"/> as Western digits without leading zeros, moving past it.</summary>
    private static string DigitRun(string s, ref int at)
    {
        var start = at;
        while (at < s.Length && char.IsDigit(s[at])) at++;
        var digits = new string(s[start..at].Select(c => (char)('0' + (int)char.GetNumericValue(c))).ToArray()).TrimStart('0');
        return digits;
    }

    private static string TextRun(string s, ref int at)
    {
        var start = at;
        while (at < s.Length && !char.IsDigit(s[at])) at++;
        return s[start..at];
    }

    /// <summary>What goes back to the shelf: staged above what the line still reserves (all of it when the job is closed).</summary>
    public static decimal PutBack(decimal staged, decimal stillReserved) => Math.Max(staged - stillReserved, 0m);
}
