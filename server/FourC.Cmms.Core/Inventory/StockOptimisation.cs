using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Locations;

namespace FourC.Cmms.Core.Inventory;

/// <summary>0.38.0: how a part moves in a store, which decides how its levels are worked out.</summary>
public enum StockKind { Regular = 1, Sporadic = 2, CriticalInsurance = 3, New = 4, NotEnoughHistory = 5, SlowMoving = 6, Obsolete = 7, NoUse = 8 }

/// <summary>0.38.0: where a recommendation's lead time came from: received orders, the supplier catalogue, the part, or the organization's default.</summary>
public enum LeadTimeSource { Actual = 1, Catalogue = 2, Part = 3, Default = 4 }

/// <summary>0.38.0: where a proposed change to store levels stands.</summary>
public enum StockLevelChangeStatus { Proposed = 1, Applied = 2, Rejected = 3, Withdrawn = 4 }

/// <summary>0.38.0: what became of one line when its change was decided: applied, or skipped because the level was changed meanwhile or is gone.</summary>
public enum StockLevelChangeResult { Pending = 1, Applied = 2, SkippedChanged = 3, SkippedGone = 4 }

/// <summary>
/// 0.38.0: the recommended levels of one part in one store, with the figures they rest on. One per store level, replaced at
/// each recalculation (so not history: not audited and not in the organization export); it goes with its level.
/// </summary>
public class StockRecommendation : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid StockLevelId { get; set; }
    public Guid PartId { get; set; }
    public Guid StoreId { get; set; }
    public DateOnly CalculatedOn { get; set; }
    public StockKind Kind { get; set; }
    /// <summary>The class the service level was taken from (the part's, or the setting for parts linked to no asset).</summary>
    public Criticality Class { get; set; }
    /// <summary>Percent, e.g. 97.5.</summary>
    public decimal ServiceLevel { get; set; }
    /// <summary>Average use a day over the history, and its spread (standard deviation).</summary>
    public decimal DailyUse { get; set; }
    public decimal DailySpread { get; set; }
    public decimal LeadTimeDays { get; set; }
    public decimal LeadTimeSpread { get; set; }
    public LeadTimeSource LeadTimeSource { get; set; }
    /// <summary>How many received orders the lead time was measured on.</summary>
    public int LeadTimeSamples { get; set; }
    /// <summary>The recommended levels; null when the part's kind gives no recommendation.</summary>
    public decimal? MinLevel { get; set; }
    public decimal? ReorderLevel { get; set; }
    public decimal? MaxLevel { get; set; }
    public decimal? ReorderQuantity { get; set; }
    /// <summary>The average stock value with today's levels and with the recommended ones, and the stock value above the recommended maximum.</summary>
    public decimal ValueBefore { get; set; }
    public decimal ValueAfter { get; set; }
    public decimal ExcessValue { get; set; }
    /// <summary>Expected stock-outs a year with today's levels and with the recommended ones.</summary>
    public decimal? StockoutsBefore { get; set; }
    public decimal? StockoutsAfter { get; set; }
    public DateOnly? LastUseOn { get; set; }
    public DateOnly? HistoryStart { get; set; }
    public bool IsCriticalSpare { get; set; }
    /// <summary>A critical spare's level in a store on one of its covered sites (where it must be held): only these get the insurance rule.</summary>
    public bool IsCovered { get; set; }
    /// <summary>The working, as JSON, for the "why these levels" panel.</summary>
    public string Facts { get; set; } = "{}";
    /// <summary>Claude's explanation, the language it was written in, and when.</summary>
    public string? AiText { get; set; }
    public string? AiLanguage { get; set; }
    public DateTimeOffset? AiAt { get; set; }
}

/// <summary>0.38.0: a proposed change to the levels of one or more store levels (SLC-000001), applied once approved.</summary>
public class StockLevelChange : TenantEntity
{
    public string Number { get; set; } = "";
    public StockLevelChangeStatus Status { get; set; } = StockLevelChangeStatus.Proposed;
    public Guid ProposedById { get; set; }
    public string ProposedByName { get; set; } = "";
    public DateTimeOffset ProposedAt { get; set; }
    public Guid? DecidedById { get; set; }
    public string? DecidedByName { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? Note { get; set; }
    public string? RejectReason { get; set; }
    public int LineCount { get; set; }
    public List<StockLevelChangeLine> Lines { get; set; } = [];
}

/// <summary>
/// 0.38.0: one store level's old and new levels in a change. It has no foreign key to the level, so it outlives a removed
/// level and the change's approval marks it SkippedGone.
/// </summary>
public class StockLevelChangeLine : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid ChangeId { get; set; }
    public Guid StockLevelId { get; set; }
    public Guid PartId { get; set; }
    public Guid StoreId { get; set; }
    public decimal OldMin { get; set; }
    public decimal OldReorder { get; set; }
    public decimal OldMax { get; set; }
    public decimal OldReorderQuantity { get; set; }
    public decimal NewMin { get; set; }
    public decimal NewReorder { get; set; }
    public decimal NewMax { get; set; }
    public decimal NewReorderQuantity { get; set; }
    public StockLevelChangeResult Result { get; set; } = StockLevelChangeResult.Pending;
    public decimal ValueBefore { get; set; }
    public decimal ValueAfter { get; set; }
    public decimal? StockoutsBefore { get; set; }
    public decimal? StockoutsAfter { get; set; }
}
