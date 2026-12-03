using FourC.Cmms.Core.Inventory;

namespace FourC.Cmms.Tests;

/// <summary>
/// A verbatim copy of the shortage algorithm as it was before staging (CMX 0.33): stock goes to open jobs in order of need.
/// Kept on purpose as the regression oracle for "with nothing staged, exactly as today"; do not "improve" it.
/// </summary>
internal static class ShortagesOracle
{
    public static IReadOnlyDictionary<Guid, decimal> Shortages(decimal onHand, IEnumerable<PlanLine> lines)
    {
        var left = Math.Max(onHand, 0m);
        var result = new Dictionary<Guid, decimal>();
        foreach (var l in lines.OrderBy(l => l.DueDate ?? DateOnly.MaxValue).ThenBy(l => l.PlannedStart ?? DateOnly.MaxValue).ThenBy(l => l.WorkOrderNumber, StringComparer.Ordinal))
        {
            var covered = Math.Min(left, l.StillReserved);
            left -= covered;
            result[l.LineId] = l.StillReserved - covered;
        }
        return result;
    }
}
