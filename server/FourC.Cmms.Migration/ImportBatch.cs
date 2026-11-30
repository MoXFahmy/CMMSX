using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>
/// The most rows one save of the importer should hold (0.29.7): well under SQL Server's lock-escalation point (about 5,000 rows),
/// so an import never locks a whole table while other clients work. <see cref="LegacyImportOptions.BatchSize"/> defaults to it.
/// </summary>
public static class ImportBatch
{
    public const int Size = 2000;
}

/// <summary>
/// Saves an import's changes in batches of at most <see cref="Size"/> rows (0.29.7). The importer tells it every row it adds, changes or
/// removes, and it saves once a batch is full, so no save holds more. A row the import still needs tracked afterwards (a site, an asset,
/// a part: looked up and sometimes changed again later in its stage) is kept; any other row is let go once it is saved, so a big import never
/// fills the change tracker. At the end of a stage everything is let go: the next stage loads what it needs, and tracks again (attaches) a
/// record it got from an earlier stage before it changes it. Each save reports progress and checks for a stop.
/// </summary>
internal sealed class ImportBatcher(CmmsDbContext db, ImportProgress run, int size, CancellationToken ct, Action<string>? warn = null)
{
    private readonly List<object> _release = [];
    private int _rows;
    private bool _together;

    public int Size { get; } = size >= 1 ? size : throw new ArgumentOutOfRangeException(nameof(size), "The batch size must be at least 1.");

    /// <summary>The import's stop.</summary>
    public CancellationToken Token => ct;

    /// <summary>Saves first when <paramref name="rows"/> more wouldn't fit in this batch (the most a record about to be added can bring).</summary>
    public Task RoomForAsync(int rows) => _rows > 0 && _rows + rows > Size ? FlushAsync() : Task.CompletedTask;

    /// <summary>
    /// Starts a record whose <paramref name="rows"/> rows must be saved in one save, because a re-run takes a record that has any of them
    /// to have them all (<paramref name="what"/>: a work order's direct costs, a round work order's assets…). They go into a batch with
    /// room for them. When they are more than a batch holds, they are saved by themselves in one save, bigger than a batch, and the
    /// report says so (kind and size only). Call <see cref="EndGroupAsync"/> once they are added.
    /// </summary>
    public async Task StartGroupAsync(int rows, string what)
    {
        await RoomForAsync(rows);
        if (rows <= Size) return;
        _together = true;
        warn?.Invoke($"{what}: {rows} rows, more than one save's {Size}, were saved together.");
    }

    /// <summary>The end of a group: a group bigger than a batch is saved now, in one save.</summary>
    public async Task EndGroupAsync()
    {
        if (!_together) return;
        _together = false;
        await FlushAsync();
    }

    /// <summary><paramref name="rows"/> rows added, changed or removed that stay tracked after their save; saves when the batch is full.</summary>
    public Task KeepAsync(int rows = 1)
    {
        _rows += rows;
        return !_together && _rows >= Size ? FlushAsync() : Task.CompletedTask;
    }

    /// <summary>A row added or changed that is let go once it is saved; saves when the batch is full.</summary>
    public Task ReleaseAsync(object row)
    {
        _release.Add(row);
        return KeepAsync();
    }

    /// <summary>Saves the batch, lets go of its released rows and reports progress.</summary>
    public async Task FlushAsync()
    {
        await db.SaveChangesAsync(ct);
        foreach (var row in _release) db.Entry(row).State = EntityState.Detached;
        _release.Clear();
        _rows = 0;
        run.Batch();
    }

    /// <summary>The end of a stage: saves what is left and lets go of everything.</summary>
    public async Task EndAsync()
    {
        await FlushAsync();
        db.ChangeTracker.Clear();
    }

    /// <summary>Tracks <paramref name="row"/> again (unchanged) when a batch or a stage has let go of it, so the changes about to be made to it are saved.</summary>
    public void Track(object row)
    {
        if (db.Entry(row).State == EntityState.Detached) db.Attach(row);
    }
}
