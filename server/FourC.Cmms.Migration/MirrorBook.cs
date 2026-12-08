namespace FourC.Cmms.Migration;

/// <summary>
/// What one import read from 4CSQL, by kind (0.45.0 shadow sync; the kind is the report's, see <see cref="LegacyReport.Counts"/>). Every pass
/// records the <c>LegacyRef</c> of each 4CSQL row as soon as it reads the row, before any rule that might skip it, so a row the importer
/// leaves alone is still seen. The book is kept on every run (Task 7's comparison reads its counts); only a mirror sync acts on it: its Remove
/// stage removes the records CMX has that the book has not seen, and the surplus child rows a pass marked <see cref="Doomed"/>.
/// Refs match case-insensitively, as the importer matches them.
/// </summary>
internal sealed class MirrorBook(bool mirror)
{
    private static readonly IReadOnlySet<string> NoRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<object>> _doomed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _managed = new(StringComparer.Ordinal);

    /// <summary>Whether the run is a mirror sync (<see cref="LegacyImportOptions.Mirror"/>).</summary>
    public bool Mirror => mirror;

    /// <summary>A 4CSQL row of <paramref name="kind"/> with the key <paramref name="legacyRef"/> was read.</summary>
    public void Seen(string kind, string legacyRef)
    {
        if (!_seen.TryGetValue(kind, out var refs)) _seen[kind] = refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        refs.Add(legacyRef);
    }

    /// <summary>A surplus child row of <paramref name="kind"/> (a CMX entity) a pass found; the Remove stage removes it. Ignored unless mirroring.</summary>
    public void Doomed(string kind, object row)
    {
        if (!mirror) return;
        if (!_doomed.TryGetValue(kind, out var rows)) _doomed[kind] = rows = [];
        rows.Add(row);
    }

    /// <summary>
    /// A pass compared <paramref name="rows"/> CMX rows of a kind without a 4CSQL key (a work order's assignees, direct costs…) with 4CSQL:
    /// the guard's count of what CMX has of that kind, as the Remove stage can't tell which of those rows came from 4CSQL.
    /// </summary>
    public void Managed(string kind, int rows) => _managed[kind] = _managed.GetValueOrDefault(kind) + rows;

    /// <summary>How many CMX rows of <paramref name="kind"/> the passes compared (<see cref="Managed"/>).</summary>
    public int ManagedCount(string kind) => _managed.GetValueOrDefault(kind);

    /// <summary>The refs of <paramref name="kind"/> read in this run.</summary>
    public IReadOnlySet<string> SeenOf(string kind) => _seen.TryGetValue(kind, out var refs) ? refs : NoRefs;

    /// <summary>How many distinct 4CSQL keys of <paramref name="kind"/> this run read.</summary>
    public int SourceCount(string kind) => SeenOf(kind).Count;

    /// <summary>The rows of <paramref name="kind"/> marked <see cref="Doomed"/>.</summary>
    public IReadOnlyList<object> DoomedOf(string kind) => _doomed.TryGetValue(kind, out var rows) ? rows : [];
}
