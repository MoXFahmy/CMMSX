namespace FourC.Cmms.Core.Inventory;

/// <summary>One stock line of a store, ranked for ABC classing: what it used in the window, and the class a manager pinned (null = not pinned).</summary>
public sealed record AbcLevel(Guid LevelId, decimal UsageValue, AbcClass? PinnedClass);

/// <summary>ABC classing rules (0.34.0): no database, no clock. Classes are worked out one store at a time.</summary>
public static class Abc
{
    /// <summary>
    /// The class of every level of one store. Levels are ranked by usage value, highest first (ties by id); equal values form a group that shares one class.
    /// A group is A while the value above it is under <paramref name="shareA"/> percent of the total, B while under <paramref name="shareA"/> + <paramref name="shareB"/>
    /// percent, otherwise C, so the top group is always A, even when it alone passes the A share. No use (or a negative net use) is C.
    /// A pinned level keeps its pinned class, but still takes its place in the ranking.
    /// </summary>
    public static IReadOnlyDictionary<Guid, AbcClass> Classify(IReadOnlyList<AbcLevel> levels, int shareA, int shareB)
    {
        var result = new Dictionary<Guid, AbcClass>();
        var total = levels.Sum(l => Math.Max(l.UsageValue, 0));
        var cumulative = 0m;
        foreach (var group in levels.OrderByDescending(l => l.UsageValue).ThenBy(l => l.LevelId).GroupBy(l => l.UsageValue))
        {
            var value = group.Key;
            // Compared as cumulative × 100 < share × total, so no percentage is ever rounded.
            var cls = value <= 0 ? AbcClass.C
                : cumulative * 100 < shareA * total ? AbcClass.A
                : cumulative * 100 < (shareA + shareB) * total ? AbcClass.B
                : AbcClass.C;
            foreach (var l in group) result[l.LevelId] = l.PinnedClass ?? cls;
            if (value > 0) cumulative += value * group.Count();
        }
        return result;
    }

    /// <summary>The 12 months of use that count, as whole days: a year ago to yesterday, both included.</summary>
    public static (DateOnly From, DateOnly To) Window(DateOnly today) => (today.AddYears(-1), today.AddDays(-1));
}
