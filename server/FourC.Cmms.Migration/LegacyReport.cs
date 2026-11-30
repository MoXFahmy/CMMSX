namespace FourC.Cmms.Migration;

/// <summary>How many records of one kind an import created and updated.</summary>
public sealed record LegacyCount(int Created, int Updated);

/// <summary>
/// What a 4CSQL import did: counts per kind of record ("Asset", "Work order", …), every warning, the 4CSQL version and how long it
/// took. Plain data, so it round-trips through System.Text.Json (an import job keeps it as JSON).
/// </summary>
public sealed class LegacyReport
{
    public SortedDictionary<string, LegacyCount> Counts { get; init; } = new();
    public List<string> Warnings { get; init; } = [];
    /// <summary>The 4CSQL version (its <c>patchinfo</c> table); null when the database doesn't say.</summary>
    public string? LegacyVersion { get; set; }
    public double Seconds { get; set; }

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
