using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Migration;

/// <summary>
/// The kinds of record a mirror sync removes when 4CSQL no longer has them (0.45.0), in the order its Remove stage goes through them:
/// children before parents (D9).
/// </summary>
internal static class MirrorKinds
{
    /// <summary>
    /// One kind: <paramref name="Kind"/> is the report's name for it (the key of <see cref="LegacyReport.Counts"/> and of the
    /// <see cref="MirrorBook"/>), <paramref name="Entity"/> the CMX entity, and <paramref name="SourceTables"/> the 4CSQL tables it is read from
    /// (lower case, as in the <c>Skipped</c> sets): when one was skipped, the kind is never removed. <paramref name="Prefixes"/> are the refs of
    /// the kind (<c>"loc:"</c>), needed when another kind shares the entity (departments and locations are both locations); without them every
    /// ref on the entity is the kind's.
    /// </summary>
    public sealed record MirrorKind(string Kind, Type Entity, string[] SourceTables, string[]? Prefixes = null)
    {
        /// <summary>Whether <paramref name="legacyRef"/> belongs to this kind.</summary>
        public bool Owns(string legacyRef) => Prefixes is null || Prefixes.Any(p => legacyRef.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Whether its records keep their 4CSQL key (<see cref="ILegacyKeyed"/>): the Remove stage removes those it did not see. A work order's
        /// assignees, direct costs, notes comment and round assets have no key: they count as seen through their work order, and only the rows
        /// a pass marked doomed (<see cref="MirrorBook.Doomed"/>) are removed.
        /// </summary>
        public bool Keyed => typeof(ILegacyKeyed).IsAssignableFrom(Entity);
    }

    public static IReadOnlyList<MirrorKind> All { get; } = Checked(
    [
        new("Transfer", typeof(AssetTransfer), ["assetstransfer"], ["transfer:"]),
        // A work order's details, before the work orders, employees and assets they point to (Task 5). The keyless ones also name the
        // workorders table: a work order 4CSQL no longer has dooms them all.
        new("Labour entry", typeof(WorkOrderLabor), ["workorderlabor"], ["labor:"]),
        new("Task", typeof(WorkOrderTask), ["jobtask"], ["jobtask:"]),
        new("Step result", typeof(WorkOrderTask), ["workorderelements"], ["step:"]),
        new("Status change", typeof(WorkOrderStatusChange), ["wostatusaudit"], ["woaudit:"]),
        new("Assignee", typeof(WorkOrderAssignee), ["assigntoworkorder", "workorders"]),
        new("Direct cost", typeof(WorkOrderCost), ["direct", "workorders"]),
        new("Notes", typeof(WorkOrderComment), ["workorders"]),
        new("Round asset", typeof(WorkOrderAsset), ["workorderelements", "pmscheduleassets", "pmschedule.ismultipleasset", "workorders"]),
        new("Work order", typeof(WorkOrder), ["workorders"], ["wo:"]),
        new("Work request", typeof(WorkRequest), ["worequest"], ["wr:"]),
        new("Employee", typeof(Employee), ["employees"], ["employee:"]),
        new("Failure code", typeof(FailureCode), ["failurecause"], ["failure:"]),
        new("Trade", typeof(Trade), ["worktrade"], ["trade:"]),
        new("Asset", typeof(Asset), ["assets"], ["asset:"]),
        new("Category", typeof(AssetCategory), ["assetcategories"], ["cat:"]),
        new("Location", typeof(Location), ["location"], ["loc:"]),
        new("Department", typeof(Location), ["department"], ["dept:"]),
        new("Site", typeof(Site), ["site"], ["site:"]),
    ]);

    /// <summary>
    /// Refs no 4CSQL row produces, which are never removed (D8): the site made for records without one when 4CSQL has no site, every nameplate
    /// field definition, and the store made for the stock ledger when 4CSQL has no sub-store at all.
    /// </summary>
    public static bool Never(string legacyRef) =>
        legacyRef.Equals("site:LEGACY", StringComparison.OrdinalIgnoreCase)
        || legacyRef.StartsWith("nameplate:", StringComparison.OrdinalIgnoreCase)
        || legacyRef.Equals("store:MAIN", StringComparison.OrdinalIgnoreCase);

    /// <summary>Two kinds on one entity must each say which refs are theirs, or each would take the other's records for removals.</summary>
    private static IReadOnlyList<MirrorKind> Checked(MirrorKind[] kinds)
    {
        foreach (var shared in kinds.GroupBy(k => k.Entity).Where(g => g.Count() > 1))
            if (shared.Any(k => k.Prefixes is not { Length: > 0 }))
                throw new InvalidOperationException($"Mirror kinds {string.Join(", ", shared.Select(k => k.Kind))} share {shared.Key.Name}: each needs its ref prefixes.");
        if (kinds.GroupBy(k => k.Kind, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidOperationException($"Mirror kind {twice.Key} is listed twice.");
        return kinds;
    }
}
