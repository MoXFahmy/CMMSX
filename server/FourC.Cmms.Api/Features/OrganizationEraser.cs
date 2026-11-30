using System.Linq.Expressions;
using System.Reflection;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The tables an organization's rows live in, read from the model itself (0.29.0, shared since 0.29.4): removing an unconfirmed sign-up,
/// exporting an organization and deleting a client all work from the same list and the same rows (<see cref="RowsOf{T}"/>), so a table added
/// later is covered by all three.
/// </summary>
public static class OrganizationTables
{
    /// <summary>The column that places a row in an organization.</summary>
    public const string TenantId = "TenantId";

    /// <summary>
    /// Every table with a TenantId (people included), and every table without one whose rows hang off them (a person's roles and
    /// sign-in records, an order's lines, a schedule's assets...), in an order that lists rows before the rows they point at, so deleting
    /// in this order never breaks a link. A table whose rows point at rows of the same table (locations, assets and cost centres in trees)
    /// is one entry, which a delete handles in one statement (or, in batches, once those links are cleared: <see cref="OrganizationEraser.EraseInBatchesAsync"/>).
    /// Throws when the model holds something these rules can't place safely.
    /// </summary>
    public static IReadOnlyList<IEntityType> Discover(IModel model)
    {
        var tables = model.GetEntityTypes().Where(t => t.BaseType is null && !t.IsOwned() && t.GetTableName() is not null && t.FindPrimaryKey() is not null).ToList();
        var owned = tables.Where(HasTenantId).ToHashSet();
        foreach (var t in owned)
            if (t.FindProperty(TenantId)!.ClrType != typeof(Guid))
                throw new InvalidOperationException($"{t.DisplayName()}.TenantId isn't a Guid; an organization's tables can't be worked out safely.");

        // Tables without a TenantId whose rows point at an organization's rows (directly, or through another such table).
        var children = new HashSet<IEntityType>();
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var t in tables.Where(t => !owned.Contains(t) && !children.Contains(t)))
                if (t.GetForeignKeys().Any(fk => owned.Contains(fk.PrincipalEntityType.GetRootType()) || children.Contains(fk.PrincipalEntityType.GetRootType())))
                    grew |= children.Add(t);
        }
        // Each one is found through its links to tables with a TenantId: one linked only to other such tables couldn't be placed.
        foreach (var t in children)
            if (Links(t).Count == 0)
                throw new InvalidOperationException($"{t.DisplayName()} only points at tables without a TenantId; an organization's tables can't be worked out safely.");
        return Ordered(owned.Concat(children).ToHashSet());
    }

    /// <summary>A table's name in an export's files and a deletion record's counts: "Asset", or "IdentityUserClaim" for <c>IdentityUserClaim&lt;Guid&gt;</c>.</summary>
    public static string NameOf(IEntityType table) =>
        table.ClrType.IsGenericType ? table.ClrType.Name[..table.ClrType.Name.IndexOf('`')] : table.ClrType.Name;

    /// <summary>Whether the table's rows carry a TenantId of their own.</summary>
    public static bool HasTenantId(IEntityType table) => table.FindProperty(TenantId) is not null;

    /// <summary>A table's links to tables with a TenantId: a row any of them places in an organization belongs to it.</summary>
    public static IReadOnlyList<IForeignKey> Links(IEntityType table) =>
        table.GetForeignKeys().Where(fk => HasTenantId(fk.PrincipalEntityType.GetRootType())).ToList();

    /// <summary>
    /// Every row the organization has in one of <see cref="Discover"/>'s tables, deleted records included (past the filters, so the
    /// TenantId alone places a row): by TenantId, or, for a table without one, the rows any of its links places in the organization (through
    /// that table's rows, deleted ones included), each row once.
    /// </summary>
    public static IQueryable<T> RowsOf<T>(CmmsDbContext db, IEntityType table, Guid tenantId) where T : class
    {
        if (HasTenantId(table)) return OwnedRows<T>(db, tenantId);
        // c => parentsA.Any(p => p.Key == c.Fk) || parentsB.Any(...)
        var c = Expression.Parameter(typeof(T), "c");
        Expression? anyLink = null;
        foreach (var fk in Links(table))
        {
            var parentType = fk.PrincipalEntityType.GetRootType().ClrType;
            var parents = (IQueryable)OwnedRowsMethod.MakeGenericMethod(parentType).Invoke(null, [db, tenantId])!;
            var p = Expression.Parameter(parentType, "p");
            Expression? match = null;
            for (var i = 0; i < fk.Properties.Count; i++)
            {
                var (key, value) = Lift(Property(p, fk.PrincipalKey.Properties[i]), Property(c, fk.Properties[i]));
                var equal = Expression.Equal(key, value);
                match = match is null ? equal : Expression.AndAlso(match, equal);
            }
            var any = Expression.Call(typeof(Queryable), nameof(Queryable.Any), [parentType], parents.Expression, Expression.Quote(Expression.Lambda(match!, p)));
            anyLink = anyLink is null ? any : Expression.OrElse(anyLink, any);
        }
        return db.Set<T>().IgnoreQueryFilters().Where(Expression.Lambda<Func<T, bool>>(anyLink!, c));
    }

    private static readonly MethodInfo OwnedRowsMethod = typeof(OrganizationTables).GetMethod(nameof(OwnedRows), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static IQueryable<T> OwnedRows<T>(CmmsDbContext db, Guid tenantId) where T : class =>
        db.Set<T>().IgnoreQueryFilters().Where(e => EF.Property<Guid>(e, TenantId) == tenantId);

    internal static MethodCallExpression Property(ParameterExpression e, IProperty property) =>
        Expression.Call(typeof(EF), nameof(EF.Property), [property.ClrType], e, Expression.Constant(property.Name));

    /// <summary>A key and a nullable foreign key compare as nullable.</summary>
    private static (Expression, Expression) Lift(Expression a, Expression b)
    {
        if (a.Type == b.Type) return (a, b);
        if (Nullable.GetUnderlyingType(b.Type) == a.Type) return (Expression.Convert(a, b.Type), b);
        if (Nullable.GetUnderlyingType(a.Type) == b.Type) return (a, Expression.Convert(b, a.Type));
        throw new InvalidOperationException($"Can't compare a {a.Type.Name} key with a {b.Type.Name} foreign key.");
    }

    /// <summary>Dependents before the rows they point at: Kahn's sort over the model's foreign keys, by name within a round for a fixed order.</summary>
    private static List<IEntityType> Ordered(HashSet<IEntityType> nodes)
    {
        // pointedAtBy[p]: the tables whose rows point at p's, which go first.
        var pointedAtBy = nodes.ToDictionary(n => n, _ => new HashSet<IEntityType>());
        foreach (var d in nodes)
            foreach (var fk in d.GetForeignKeys())
                if (fk.PrincipalEntityType.GetRootType() is var p && p != d && nodes.Contains(p))
                    pointedAtBy[p].Add(d);
        var order = new List<IEntityType>();
        var left = nodes.ToHashSet();
        while (left.Count > 0)
        {
            var ready = left.Where(n => !pointedAtBy[n].Overlaps(left)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
            if (ready.Count == 0)
                throw new InvalidOperationException("These tables point at each other in a loop, so an organization's tables can't be worked out safely: "
                    + string.Join(", ", left.Select(n => n.DisplayName()).Order(StringComparer.Ordinal)));
            foreach (var n in ready) { order.Add(n); left.Remove(n); }
        }
        return order;
    }
}

/// <summary>
/// Removes an organization for good: every row it has in every table of <see cref="OrganizationTables.Discover"/>, deleted records included, then
/// the organization itself. An unconfirmed sign-up (0.29.0) goes in one transaction (<see cref="EraseAsync"/>); a client CWorks deletes goes in
/// small batches in the background (0.29.7: <see cref="EraseInBatchesAsync"/>, run by <see cref="ClientDeletionWorker"/>), so a large one never
/// holds locks other organizations wait for. What it had can be counted first (<see cref="CountsAsync"/>) and its files listed
/// (<see cref="StorageKeysAsync"/>); the files are removed after the rows (<see cref="DeleteFilesAsync"/>), since a file storage can't take part
/// in a transaction.
/// </summary>
public static class OrganizationEraser
{
    /// <summary>How many files are removed at once.</summary>
    private const int FilesAtOnce = 8;

    /// <summary>
    /// In one transaction: <paramref name="claim"/> first, which holds the organization's row (by writing it) while it checks that the organization
    /// may still go, and stops everything by returning false; then every table's rows in <see cref="OrganizationTables.Discover"/>'s order (rows
    /// before the rows they point at), one statement per table, each row placed in the organization exactly as <see cref="OrganizationTables.RowsOf{T}"/>
    /// places it (past the filters, so deleted records go too); then the organization's row; then <paramref name="finish"/>, which can save more in
    /// the same transaction. Anything that fails leaves everything as it was. True when the organization was removed, false when the claim stopped
    /// it. Run again as a whole after a dropped connection, claim included.
    /// </summary>
    public static Task<bool> EraseAsync(CmmsDbContext db, Guid tenantId, Func<CancellationToken, Task<bool>> claim, CancellationToken ct,
        Func<CancellationToken, Task>? finish = null)
    {
        var tables = OrganizationTables.Discover(db.Model);
        return db.InTransactionAsync(async tk =>
        {
            if (!await claim(tk)) return false;
            foreach (var table in tables)
                await (Task<int>)DeleteRowsMethod.MakeGenericMethod(table.ClrType).Invoke(null, [db, table, tenantId, tk])!;
            await db.Tenants.Where(t => t.Id == tenantId).ExecuteDeleteAsync(tk);
            if (finish is not null) await finish(tk);
            return true;
        }, ct);
    }

    /// <summary>How many times <see cref="EraseInBatchesAsync"/> goes through the tables before it gives up on rows that keep appearing.</summary>
    private const int MaxRounds = 3;

    /// <summary>
    /// Removes an organization in small steps (0.29.7, a client deletion): every table's rows in <see cref="OrganizationTables.Discover"/>'s order,
    /// each row placed in the organization exactly as <see cref="OrganizationTables.RowsOf{T}"/> places it, <paramref name="batchSize"/> rows per
    /// statement in the order of their keys, each statement its own transaction: no lock is held from one statement to the next, and none grows
    /// into a lock on a whole table. A table whose rows point at rows of the same table (a tree) first has those links set to null, in batches
    /// too, so a batch never removes a parent whose child is still there. <paramref name="deleted"/> hears how many rows each statement removed,
    /// once that statement is saved. Then the organization's row: in one transaction, under its row lock (a request that holds it, an export
    /// being asked for, finishes first; one that comes later finds a deletion under way or the row gone), and only once no table holds a row of
    /// the organization any more; a row written meanwhile by something that doesn't take that lock sends the work round again, up to
    /// <see cref="MaxRounds"/> times. Safe to run again after an interruption at any point: it carries on with whatever is left, and with nothing
    /// left it only removes the organization's row, if still there.
    /// </summary>
    public static async Task EraseInBatchesAsync(CmmsDbContext db, Guid tenantId, int batchSize, Func<long, Task> deleted, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var tables = OrganizationTables.Discover(db.Model);
        var links = tables.ToDictionary(t => t, SelfLinks);
        for (var round = 1; ; round++)
        {
            foreach (var table in tables)
            {
                foreach (var link in links[table])
                    while (await (Task<int>)ClearLinkMethod.MakeGenericMethod(table.ClrType, link.ClrType).Invoke(null, [db, table, tenantId, link, batchSize, ct])! > 0) { }
                for (int n; (n = await (Task<int>)DeleteBatchMethod.MakeGenericMethod(table.ClrType).Invoke(null, [db, table, tenantId, batchSize, ct])!) > 0;)
                    await deleted(n);
            }
            var gone = await db.InTransactionAsync(async tk =>
            {
                await db.Database.SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [Tenants] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {tenantId}").ToListAsync(tk);
                foreach (var table in tables)
                    if (await (Task<bool>)AnyRowsMethod.MakeGenericMethod(table.ClrType).Invoke(null, [db, table, tenantId, tk])!) return false;
                await db.Tenants.Where(t => t.Id == tenantId).ExecuteDeleteAsync(tk);
                return true;
            }, ct);
            if (gone) return;
            if (round == MaxRounds)
                throw new InvalidOperationException($"Rows of the organization kept appearing while it was deleted ({MaxRounds} rounds); it is tried again later.");
        }
    }

    /// <summary>
    /// The table's links to rows of the same table (an asset's parent asset, a location's parent...). Each one is a single column that can be
    /// null; anything else can't be cleared before a batch, so it throws.
    /// </summary>
    private static List<IProperty> SelfLinks(IEntityType table) => table.GetForeignKeys()
        .Where(fk => fk.PrincipalEntityType.GetRootType() == table.GetRootType())
        .Select(fk => fk.Properties is [{ IsNullable: true } column] ? column
            : throw new InvalidOperationException($"{table.DisplayName()} points at its own rows through a link that can't be set to null; its rows can't be deleted in batches safely."))
        .ToList();

    private static readonly MethodInfo DeleteBatchMethod = typeof(OrganizationEraser).GetMethod(nameof(DeleteBatchAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo ClearLinkMethod = typeof(OrganizationEraser).GetMethod(nameof(ClearLinkAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo AnyRowsMethod = typeof(OrganizationEraser).GetMethod(nameof(AnyRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static Task<int> DeleteBatchAsync<T>(CmmsDbContext db, IEntityType table, Guid tenantId, int batchSize, CancellationToken ct) where T : class =>
        ByKey(OrganizationTables.RowsOf<T>(db, table, tenantId), table).Take(batchSize).ExecuteDeleteAsync(ct);

    /// <summary>Sets <paramref name="link"/> to null on up to <paramref name="batchSize"/> of the organization's rows that still have it; how many.</summary>
    private static Task<int> ClearLinkAsync<T, TValue>(CmmsDbContext db, IEntityType table, Guid tenantId, IProperty link, int batchSize, CancellationToken ct) where T : class
    {
        var e = Expression.Parameter(typeof(T), "e");
        var value = OrganizationTables.Property(e, link);
        var linked = Expression.Lambda<Func<T, bool>>(Expression.NotEqual(value, Expression.Constant(null, typeof(TValue))), e);
        var column = Expression.Lambda<Func<T, TValue>>(value, e);
        return ByKey(OrganizationTables.RowsOf<T>(db, table, tenantId).Where(linked), table).Take(batchSize)
            .ExecuteUpdateAsync(s => s.SetProperty(column, default(TValue)!), ct);
    }

    private static Task<bool> AnyRowsAsync<T>(CmmsDbContext db, IEntityType table, Guid tenantId, CancellationToken ct) where T : class =>
        OrganizationTables.RowsOf<T>(db, table, tenantId).AnyAsync(ct);

    /// <summary>The rows in the order of their key (each column of it in turn), so batches go in a fixed order.</summary>
    private static IQueryable<T> ByKey<T>(IQueryable<T> rows, IEntityType table)
    {
        var first = true;
        foreach (var key in table.FindPrimaryKey()!.Properties)
        {
            var e = Expression.Parameter(typeof(T), "e");
            rows = rows.Provider.CreateQuery<T>(Expression.Call(typeof(Queryable), first ? nameof(Queryable.OrderBy) : nameof(Queryable.ThenBy), [typeof(T), key.ClrType],
                rows.Expression, Expression.Quote(Expression.Lambda(OrganizationTables.Property(e, key), e))));
            first = false;
        }
        return rows;
    }

    /// <summary>How many rows the organization has, by table (<see cref="OrganizationTables.NameOf"/>), deleted records included; tables with rows only.</summary>
    public static async Task<Dictionary<string, int>> CountsAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var table in OrganizationTables.Discover(db.Model))
        {
            var rows = await (Task<int>)CountRowsMethod.MakeGenericMethod(table.ClrType).Invoke(null, [db, table, tenantId, ct])!;
            var name = OrganizationTables.NameOf(table);
            if (rows > 0) counts[name] = counts.GetValueOrDefault(name) + rows;
        }
        return new Dictionary<string, int>(counts);
    }

    /// <summary>
    /// Every place the organization keeps a file in the file storage, each once: every attachment's (deleted ones included), every import's upload
    /// still kept, every export's zip whatever its state (a build records its file's place before writing it; a queued, failed or expired one's place
    /// follows from its id), and the logo's (set or not: a file that isn't there is removed as easily).
    /// </summary>
    public static async Task<List<string>> StorageKeysAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)
    {
        var keys = await db.Attachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == tenantId).Select(a => a.StorageKey).ToListAsync(ct);
        keys.AddRange(await db.ImportJobs.IgnoreQueryFilters().AsNoTracking().Where(j => j.TenantId == tenantId && j.StorageKey != null).Select(j => j.StorageKey!).ToListAsync(ct));
        foreach (var e in await db.OrganizationExports.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == tenantId).Select(e => new { e.Id, e.StorageKey }).ToListAsync(ct))
        {
            keys.Add(OrganizationExports.KeyOf(tenantId, e.Id));
            if (e.StorageKey is not null) keys.Add(e.StorageKey);
        }
        keys.Add(Logos.Key(tenantId));
        return keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Removes the organization's files once its rows are gone, a few at a time: only those under its own folders (its id without dashes, or
    /// with them, as imports name theirs), and never a key with a <c>..</c> segment or a backslash, so a record pointing into another
    /// organization's files (directly, or by climbing out of its own folder) can't remove them. Never throws: a file the
    /// storage refuses is logged by the organization's id and the exception's type (never the key, which can hold an uploaded file's name) and
    /// counted. How many couldn't be removed.
    /// </summary>
    public static async Task<int> DeleteFilesAsync(IFileStorage storage, Guid tenantId, IReadOnlyCollection<string> keys, ILogger log)
    {
        string[] folders = [$"{tenantId:N}/", $"{tenantId:D}/"];
        var own = keys.Where(k => folders.Any(f => k.StartsWith(f, StringComparison.Ordinal)) && !k.Contains('\\') && !k.Split('/').Contains("..")).ToList();
        if (own.Count < keys.Count)
            log.LogWarning("Organization {TenantId}: {Count} file keys outside its folders were left alone", tenantId, keys.Count - own.Count);
        var failed = 0;
        await Parallel.ForEachAsync(own, new ParallelOptions { MaxDegreeOfParallelism = FilesAtOnce }, async (key, _) =>
        {
            try { await storage.DeleteAsync(key, CancellationToken.None); }
            catch (Exception e)
            {
                Interlocked.Increment(ref failed);
                log.LogWarning("Organization {TenantId}: a file couldn't be deleted ({Error})", tenantId, e.GetType().Name);
            }
        });
        return failed;
    }

    private static readonly MethodInfo DeleteRowsMethod = typeof(OrganizationEraser).GetMethod(nameof(DeleteRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo CountRowsMethod = typeof(OrganizationEraser).GetMethod(nameof(CountRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static Task<int> DeleteRowsAsync<T>(CmmsDbContext db, IEntityType table, Guid tenantId, CancellationToken ct) where T : class =>
        OrganizationTables.RowsOf<T>(db, table, tenantId).ExecuteDeleteAsync(ct);

    private static Task<int> CountRowsAsync<T>(CmmsDbContext db, IEntityType table, Guid tenantId, CancellationToken ct) where T : class =>
        OrganizationTables.RowsOf<T>(db, table, tenantId).CountAsync(ct);
}
