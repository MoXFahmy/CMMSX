using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Inventory;

public enum ShipmentStatus { InTransit = 1, PartlyReceived = 2, Received = 3, Returned = 4, Closed = 5 }

/// <summary>0.34.0: parts sent from one store to a store at another site, received (or sent back, or written off) line by line.</summary>
public class Shipment : TenantEntity
{
    public required string Number { get; set; }
    public Guid FromStoreId { get; set; }
    public Guid ToStoreId { get; set; }
    public Guid FromSiteId { get; set; }
    public Guid ToSiteId { get; set; }
    public DateOnly ShippedOn { get; set; }
    public Guid? ShippedById { get; set; }
    public string? ShippedByName { get; set; }
    public string? Note { get; set; }
    public ShipmentStatus Status { get; set; } = ShipmentStatus.InTransit;
    public List<ShipmentLine> Lines { get; set; } = [];
}

/// <summary>One part on a shipment: what was sent, the TransferOut entry that took it out, and what came of it at the other end.</summary>
public class ShipmentLine : TenantEntity
{
    public Guid ShipmentId { get; set; }
    public Guid PartId { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public string? BatchNumber { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public Guid TransferOutId { get; set; }
    public decimal Received { get; set; }
    public decimal SentBack { get; set; }
    public decimal Lost { get; set; }
    public string? LossReason { get; set; }
}
