using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Work;

public enum PartRequestStatus { Open = 1, Cancelled = 2, Done = 3 }

/// <summary>0.34.0: a technician asks the store for more of a part on a work order, for a day it is needed by.</summary>
public class PartRequest : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public Guid PartId { get; set; }
    public Guid StoreId { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>The work order's planned quantity of the part once this request is done.</summary>
    public decimal PlannedAfter { get; set; }
    public Guid RequestedById { get; set; }
    public required string RequestedByName { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateOnly NeededBy { get; set; }
    public PartRequestStatus Status { get; set; } = PartRequestStatus.Open;
    /// <summary>The phone's own id for the request, so a retried upload does not make a second one.</summary>
    public string? ClientId { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
}
