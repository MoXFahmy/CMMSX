using System.Linq.Expressions;
using System.Reflection;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The tables an organization's rows live in, read from the model itself (0.29.0, shared since 0.29.4): removing an unconfirmed sign-up,
/// exporting an organization and deleting a client all work from the same list, so a table added later is covered by all three.
/// </summary>
public static class OrganizationTables
{
    /// <summary>The column that places a row in an organization.</summary>
    public const string TenantId = "TenantId";

    /// <summary>
    /// Every table with a TenantId (people included), and every table without one whose rows hang off them (a person's roles and
    /// sign-in records, an order's lines, a schedule's assets...), in an order that lists rows before the rows they point at, so deleting
    /// in this order never breaks a link. A table whose rows point at rows of the same table (locations, assets and cost centres in trees)
    /// is one entry, which a delete handles in one statement. Throws when the model holds something these rules can't place safely.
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

    private static MethodCallExpression Property(ParameterExpression e, IProperty property) =>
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
