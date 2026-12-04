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

/// <summary>Shipment rules that need no database (0.34.0). The texts are English message keys: the API's translator puts them into the reader's language.</summary>
public static class Shipments
{
    /// <summary>Why a part with stock on the road can't become serial-tracked or a shelf-life item: what arrives would not match its units or batches.</summary>
    public const string InTransitSwitch = "{0} has stock in transit: receive or close its shipments first.";

    /// <summary>What is still on the road: sent, and not yet received, sent back or written off.</summary>
    public static decimal InTransit(ShipmentLine l) => l.Quantity - l.Received - l.SentBack - l.Lost;

    /// <summary>
    /// A shipment's status from its lines. Anything still on the road: partly received once something arrived, else in transit. Nothing on the road:
    /// received when every line arrived in full, returned when nothing arrived and nothing was lost (all sent back), else closed.
    /// </summary>
    public static ShipmentStatus StatusOf(IReadOnlyList<ShipmentLine> lines)
    {
        if (lines.Any(l => InTransit(l) > 0)) return lines.Any(l => l.Received > 0) ? ShipmentStatus.PartlyReceived : ShipmentStatus.InTransit;
        if (lines.All(l => l.Received == l.Quantity)) return ShipmentStatus.Received;
        if (lines.All(l => l.Received == 0 && l.Lost == 0)) return ShipmentStatus.Returned;
        return ShipmentStatus.Closed;
    }
}
