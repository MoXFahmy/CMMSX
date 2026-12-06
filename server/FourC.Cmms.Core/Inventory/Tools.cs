using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Inventory;

// Tools (0.41.0): serial-tracked parts that are lent out of the crib by the hour rather than fitted or used up.

/// <summary>0.41.0: a tool a work template plans for every work order made from it.</summary>
public class PmTaskTool : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid PmTaskId { get; set; }
    public Guid PartId { get; set; }
    /// <summary>How many of the tool (1–10, kept by the database).</summary>
    public int Quantity { get; set; } = 1;
    /// <summary>Hours planned per tool (0–1,000, kept by the database).</summary>
    public decimal? PlannedHours { get; set; }
    public int Sequence { get; set; }
}

/// <summary>0.41.0: a tool a work order plans (a copy of its template's, or added by hand), with the store it would come from.</summary>
public class WorkOrderTool : Entity, ITenantOwned, IAuditable
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public Guid PartId { get; set; }
    public Guid? StoreId { get; set; }
    /// <summary>How many of the tool (1–10, kept by the database).</summary>
    public int Quantity { get; set; } = 1;
    /// <summary>Hours planned per tool (0–1,000, kept by the database).</summary>
    public decimal? PlannedHours { get; set; }
    public string? Notes { get; set; }
    public int Sequence { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedById { get; set; }
}

/// <summary>
/// 0.41.0: one lending of one tool unit, to a person, a job or both (kept by the database). A unit has at most one open checkout (not returned,
/// not lost): a filtered unique index. <see cref="Rate"/> is the part's hourly charge when it went out; the charge is written when it is returned.
/// </summary>
public class ToolCheckout : TenantEntity
{
    /// <summary>The unit (an asset with a serial number).</summary>
    public Guid UnitId { get; set; }
    public Guid PartId { get; set; }
    public Guid StoreId { get; set; }
    /// <summary>The site of the store the unit came from.</summary>
    public Guid SiteId { get; set; }
    public Guid? EmployeeId { get; set; }
    public Guid? WorkOrderId { get; set; }
    public DateTimeOffset OutAt { get; set; }
    public Guid? OutById { get; set; }
    public required string OutByName { get; set; }
    public DateTimeOffset DueBackAt { get; set; }
    public DateTimeOffset? ReturnedAt { get; set; }
    public Guid? ReturnedById { get; set; }
    public string? ReturnedByName { get; set; }
    /// <summary>Hours used, in steps of a quarter hour; set when the tool is returned or lost.</summary>
    public decimal? Hours { get; set; }
    public decimal Rate { get; set; }
    public DateTimeOffset? LostAt { get; set; }
    public DateTimeOffset? OverdueNotifiedAt { get; set; }
    public string? Notes { get; set; }
}
