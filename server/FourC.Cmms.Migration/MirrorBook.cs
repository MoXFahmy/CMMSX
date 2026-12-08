namespace FourC.Cmms.Migration;

/// <summary>
/// What one import read from 4CSQL, by kind (0.45.0 shadow sync; the kind is the report's, see <see cref="LegacyReport.Counts"/>). Every pass
/// records the <c>LegacyRef</c> of each 4CSQL row as soon as it reads the row, before any rule that might skip it, so a row the importer
/// leaves alone is still seen. The book is kept on every run (Task 7's comparison reads its counts); only a mirror sync acts on it: its Remove
/// stage removes the records CMX has that the book has not seen, and the surplus child rows a pass marked <see cref="Doomed"/>, then writes
/// the rows a pass staged to add (<see cref="Pending"/>), unless the guard holds the kind. Refs match case-insensitively, as the importer
/// matches them.
/// </summary>
internal sealed class MirrorBook(bool mirror)
{
    private static readonly IReadOnlySet<string> NoRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<object>> _doomed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _managed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<MirrorChange>> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _made = new(StringComparer.Ordinal);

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

    /// <summary>
    /// The rows a pass would add (or re-order) for one parent of a kind without a 4CSQL key (a work order's assignees, direct costs, a round's
    /// assets; R15): <paramref name="rows"/> of them, written by <paramref name="apply"/>. They wait here next to the doomed rows, and the Remove
    /// stage applies them only when the guard lets the kind through, so a held kind keeps CMX exactly as it was. Mirror syncs only: an import
    /// adds its rows straight away.
    /// </summary>
    public void Pending(string kind, int rows, Func<Task> apply)
    {
        if (!mirror) throw new InvalidOperationException($"Only a mirror sync stages rows for the Remove stage ({kind}).");
        if (!_pending.TryGetValue(kind, out var changes)) _pending[kind] = changes = [];
        changes.Add(new MirrorChange(rows, apply));
    }

    /// <summary>The changes of <paramref name="kind"/> staged by <see cref="Pending"/>, in the order the passes made them.</summary>
    public IReadOnlyList<MirrorChange> PendingOf(string kind) => _pending.TryGetValue(kind, out var changes) ? changes : [];

    /// <summary>The refs of <paramref name="kind"/> read in this run.</summary>
    public IReadOnlySet<string> SeenOf(string kind) => _seen.TryGetValue(kind, out var refs) ? refs : NoRefs;

    /// <summary>How many distinct 4CSQL keys of <paramref name="kind"/> this run read.</summary>
    public int SourceCount(string kind) => SeenOf(kind).Count;

    /// <summary>
    /// A 4CSQL row of <paramref name="kind"/> became (or already was) the CMX record with the key <paramref name="legacyRef"/>. Kinds whose
    /// rows are <see cref="Seen"/> before a rule that may skip them (a PM without its task, an order without its supplier) count what they
    /// make here, so the comparison of Task 7 sets 4CSQL's rows against the records the importer makes of them, not against the rows it left out.
    /// </summary>
    public void Made(string kind, string legacyRef)
    {
        if (!_made.TryGetValue(kind, out var refs)) _made[kind] = refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        refs.Add(legacyRef);
    }

    /// <summary>How many distinct CMX records of <paramref name="kind"/> this run made from 4CSQL rows (<see cref="Made"/>).</summary>
    public int MadeCount(string kind) => _made.TryGetValue(kind, out var refs) ? refs.Count : 0;

    /// <summary>The rows of <paramref name="kind"/> marked <see cref="Doomed"/>.</summary>
    public IReadOnlyList<object> DoomedOf(string kind) => _doomed.TryGetValue(kind, out var rows) ? rows : [];
}

/// <summary>A staged change of a mirror sync (<see cref="MirrorBook.Pending"/>): <paramref name="Rows"/> rows that <paramref name="Apply"/> writes.</summary>
internal sealed record MirrorChange(int Rows, Func<Task> Apply);
