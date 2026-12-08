namespace FourC.Cmms.Migration;

/// <summary>How many records of one kind an import created and updated, and (a mirror sync, 0.45.0) removed.</summary>
public sealed record LegacyCount(int Created, int Updated, int Removed = 0);

/// <summary>
/// A kind whose removals a mirror sync held back (0.45.0): <paramref name="WouldRemove"/> records CMX has and 4CSQL no longer shows, and why
/// (<paramref name="Reason"/>: "skipped", "empty", "tooMany" or "inUse", the <see cref="MirrorHold"/> in camel case).
/// </summary>
public sealed record LegacyHeld(string Kind, int WouldRemove, string Reason);

/// <summary>
/// What a 4CSQL import did: counts per kind of record ("Asset", "Work order", …), every warning, the 4CSQL version and how long it
/// took. Plain data, so it round-trips through System.Text.Json (an import job keeps it as JSON).
/// </summary>
public sealed class LegacyReport
{
    private readonly SortedDictionary<string, LegacyCount> _counts = new(StringComparer.Ordinal);

    /// <summary>The counts by kind, in ordinal order (the same on every machine, whatever its culture; kept when read back from JSON).</summary>
    public SortedDictionary<string, LegacyCount> Counts
    {
        get => _counts;
        init => _counts = new SortedDictionary<string, LegacyCount>(value, StringComparer.Ordinal);
    }
    public List<string> Warnings { get; init; } = [];
    /// <summary>The 4CSQL version (its <c>patchinfo</c> table); null when the database doesn't say.</summary>
    public string? LegacyVersion { get; set; }
    public double Seconds { get; set; }
    /// <summary>Whether the import read 4CSQL in one snapshot (only when that database already allows snapshot isolation).</summary>
    public bool Snapshot { get; set; }
    /// <summary>Whether the run was a mirror sync (0.45.0): it removed what 4CSQL no longer has, unless the guard held a kind back.</summary>
    public bool Mirror { get; set; }
    /// <summary>The kinds whose removals the guard held back (a mirror sync only), in the order the Remove stage met them.</summary>
    public List<LegacyHeld> Held { get; init; } = [];
    /// <summary>
    /// 4CSQL's count next to CMX's for twelve keys (sites, locations, assets, people, requests, workOrders, openWorkOrders, pmSchedules, parts,
    /// stockOnHand, suppliers, purchaseOrders), in that order, built at the end of every run (<see cref="LegacyComparison"/>, 0.45.0).
    /// </summary>
    public List<LegacyComparisonRow> Comparison { get; init; } = [];
    /// <summary>The parts whose 4CSQL stored balance and CMX on-hand quantity differ: at most 50, the largest difference first.</summary>
    public List<LegacyStockDiff> StockDiffs { get; init; } = [];
    /// <summary>How many parts differ in all (<see cref="StockDiffs"/> lists the first 50).</summary>
    public int StockDiffCount { get; set; }

    public void Created(string kind)
    {
        var c = Counts.GetValueOrDefault(kind) ?? new LegacyCount(0, 0);
        Counts[kind] = c with { Created = c.Created + 1 };
    }

    public void Updated(string kind)
    {
        var c = Counts.GetValueOrDefault(kind) ?? new LegacyCount(0, 0);
        Counts[kind] = c with { Updated = c.Updated + 1 };
    }

    /// <summary><paramref name="n"/> records of <paramref name="kind"/> removed (a mirror sync's Remove stage).</summary>
    public void Removed(string kind, int n)
    {
        var c = Counts.GetValueOrDefault(kind) ?? new LegacyCount(0, 0);
        Counts[kind] = c with { Removed = c.Removed + n };
    }

    /// <summary>The removal of <paramref name="n"/> records of <paramref name="kind"/> was held back for <paramref name="reason"/> (by the guard, or because they are in use).</summary>
    public void Hold(string kind, int n, MirrorHold reason) => Held.Add(new LegacyHeld(kind, n, reason switch
    {
        MirrorHold.Skipped => "skipped",
        MirrorHold.Empty => "empty",
        MirrorHold.TooMany => "tooMany",
        MirrorHold.InUse => "inUse",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Only a hold has a reason."),
    }));

    public void Warn(string message) => Warnings.Add(message);
}
