using FourC.Cmms.Core.Tenancy;

namespace FourC.Cmms.Core.Inventory;

/// <summary>0.34.0: what a serial unit's condition is worth (pure). A unit with no condition recorded reads as New.</summary>
public static class UnitConditions
{
    public const string TurnOnFirst = "Turn on unit conditions in Settings › Inventory first.";

    /// <summary>The share of cost a unit in this condition is valued at: one when conditions are off or the unit is New.</summary>
    public static decimal Rate(UnitCondition? c, InventorySettings s) =>
        !s.TrackUnitCondition ? 1m : (c ?? UnitCondition.New) switch
        {
            UnitCondition.Refurbished => s.RefurbishedRate / 100m,
            UnitCondition.Used => s.UsedRate / 100m,
            _ => 1m,
        };

    /// <summary>The part's average cost at the unit's condition, to four places.</summary>
    public static decimal Value(decimal averageCost, UnitCondition? c, InventorySettings s) => Math.Round(averageCost * Rate(c, s), 4);

    /// <summary>The condition named in a request ("New", "Refurbished", "Used"), or null.</summary>
    public static UnitCondition? Parse(string? text) =>
        Enum.TryParse<UnitCondition>(text?.Trim(), ignoreCase: true, out var c) && Enum.IsDefined(c) && !int.TryParse(text, out _) ? c : null;
}
