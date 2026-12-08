namespace FourC.Cmms.Migration;

/// <summary>How many records of one kind an import created and updated.</summary>
public sealed record LegacyCount(int Created, int Updated);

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

    public void Warn(string message) => Warnings.Add(message);
}
