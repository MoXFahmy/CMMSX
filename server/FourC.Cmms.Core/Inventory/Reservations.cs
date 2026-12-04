using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Core.Inventory;

/// <summary>A planned line of an open work order, as the reservation rules see it.</summary>
/// <param name="StillReserved">Planned less net issued, never below 0 (see <see cref="Reservations.StillReserved"/>).</param>
/// <param name="Staged">What the store keeper has set aside for this line; only what is still reserved of it counts.</param>
public sealed record PlanLine(Guid LineId, Guid WorkOrderId, string WorkOrderNumber, DateOnly? DueDate, DateOnly? PlannedStart,
    decimal StillReserved, decimal Staged = 0);

/// <summary>A work order that a stock move would leave short, or more short, and by how much more.</summary>
public sealed record ShortfallChange(Guid WorkOrderId, string WorkOrderNumber, decimal MoreShort);

/// <summary>
/// Stock reserved for open work, per part and store, as the database view <c>StockReservations</c> sums it. Read-only:
/// the view applies <see cref="Reservations.StillReserved"/> in SQL, so the figure is always derived, never stored.
/// </summary>
public class StockReservation : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid PartId { get; set; }
    public Guid StoreId { get; set; }
    public decimal Reserved { get; set; }
}

/// <summary>The reservation rules — pure, no database access.</summary>
public static class Reservations
{
    public const string ViewName = "StockReservations";

    /// <summary>What a planned line still holds: planned less net issued, never below 0, and only while the work order is open.</summary>
    public static decimal StillReserved(decimal planned, decimal netIssued, WorkOrderStatus status) =>
        WorkOrderWorkflow.IsActive(status) ? Math.Max(planned - netIssued, 0m) : 0m;

    /// <summary>
    /// How short each line is when a store's on-hand stock goes to its open jobs: first each job's staged stock (never more than
    /// it still reserves), then what is left in order of need: due date, then planned start, then work order number (undated
    /// last). On hand below zero counts as none. With nothing staged, only the second step applies.
    /// </summary>
    public static IReadOnlyDictionary<Guid, decimal> Shortages(decimal onHand, IEnumerable<PlanLine> lines)
    {
        var left = Math.Max(onHand, 0m);
        var ordered = InOrderOfNeed(lines).ToList();
        var given = new Dictionary<Guid, decimal>();
        foreach (var l in ordered)
        {
            var staged = Math.Min(left, StagedOf(l));
            left -= staged;
            given[l.LineId] = staged;
        }
        var result = new Dictionary<Guid, decimal>();
        foreach (var l in ordered)
        {
            var covered = Math.Min(left, l.StillReserved - given[l.LineId]);
            left -= covered;
            result[l.LineId] = l.StillReserved - given[l.LineId] - covered;
        }
        return result;
    }

    /// <summary>
    /// How much more of a line can be staged now: what it still reserves, limited by the on-hand stock that the other lines'
    /// staged quantities have not already taken.
    /// </summary>
    public static decimal CanStage(decimal onHand, IReadOnlyList<PlanLine> lines, Guid lineId)
    {
        var line = lines.First(l => l.LineId == lineId);
        var others = lines.Where(l => l.LineId != lineId).Sum(StagedOf);
        return Math.Min(line.StillReserved, Math.Max(Math.Max(onHand, 0m) - others, 0m));
    }

    private static decimal StagedOf(PlanLine l) => Math.Min(l.Staged, l.StillReserved);

    /// <summary>
    /// The other work orders that taking <paramref name="quantity"/> out of the store would leave short or more short.
    /// A move to a work order uses that work order's own still-reserved quantity first.
    /// </summary>
    public static IReadOnlyList<ShortfallChange> WouldShort(decimal onHand, IReadOnlyList<PlanLine> lines, decimal quantity, Guid? toWorkOrderId)
    {
        var before = ShortByWorkOrder(Shortages(onHand, lines), lines);
        var own = quantity;
        var after = lines.Select(l =>
        {
            if (l.WorkOrderId != toWorkOrderId || own <= 0) return l;
            var used = Math.Min(own, l.StillReserved);
            own -= used;
            return l with { StillReserved = l.StillReserved - used, Staged = Math.Max(l.Staged - used, 0m) };
        }).ToList();
        var now = ShortByWorkOrder(Shortages(onHand - quantity, after), after);
        return lines.Where(l => l.WorkOrderId != toWorkOrderId).DistinctBy(l => l.WorkOrderId)
            .Select(l => new ShortfallChange(l.WorkOrderId, l.WorkOrderNumber, now.GetValueOrDefault(l.WorkOrderId) - before.GetValueOrDefault(l.WorkOrderId)))
            .Where(c => c.MoreShort > 0).ToList();
    }

    /// <summary>Lines in the order stock goes to them: due date, then planned start, then work order number (undated last).</summary>
    public static IEnumerable<PlanLine> InOrderOfNeed(IEnumerable<PlanLine> lines) =>
        lines.OrderBy(l => l.DueDate ?? DateOnly.MaxValue).ThenBy(l => l.PlannedStart ?? DateOnly.MaxValue).ThenBy(l => l.WorkOrderNumber, StringComparer.Ordinal);

    private static Dictionary<Guid, decimal> ShortByWorkOrder(IReadOnlyDictionary<Guid, decimal> shortages, IEnumerable<PlanLine> lines) =>
        lines.GroupBy(l => l.WorkOrderId).ToDictionary(g => g.Key, g => g.Sum(l => shortages.GetValueOrDefault(l.LineId)));
}
