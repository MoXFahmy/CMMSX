using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Locations;

namespace FourC.Cmms.Core.Inventory;

/// <summary>0.34.0: KitOut takes a kit's components out of a store when the kit is made up; KitIn puts the kit's pieces in.</summary>
public enum StockTransactionType { Receipt = 1, Issue = 2, Return = 3, Adjustment = 4, TransferOut = 5, TransferIn = 6, KitOut = 7, KitIn = 8 }

/// <summary>0.34.0: how much of a store's stock value a part makes up (A the most, C the least).</summary>
public enum AbcClass { A = 1, B = 2, C = 3 }

/// <summary>Store / warehouse within a site (legacy substore).</summary>
public class Store : TenantEntity, ICodeLookup
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public Guid SiteId { get; set; }
    public Site? Site { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>0.34.0: the bin parts for work orders are put in before pickup; null = none.</summary>
    public string? StagingBin { get; set; }
}

/// <summary>Part grouping (legacy "Attribute Group": Electrical, Mechanical, Consumables...).</summary>
public class PartGroup : TenantEntity, ICodeLookup
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Stock item (legacy stockcode).</summary>
public class Part : TenantEntity
{
    public required string PartNumber { get; set; }
    public required string Name { get; set; }
    /// <summary>0.28.0: the name in Arabic; empty = the main name for everyone.</summary>
    public string? NameAr { get; set; }
    public string? Specification { get; set; }
    public string? Manufacturer { get; set; }
    public string? ManufacturerPartNumber { get; set; }
    public required string UnitOfMeasure { get; set; }
    public Guid? GroupId { get; set; }
    public PartGroup? Group { get; set; }
    public decimal StandardPrice { get; set; }
    /// <summary>Weighted average cost, recalculated on every receipt (4CSQL formula).</summary>
    public decimal AverageCost { get; set; }
    public decimal? LastPurchasePrice { get; set; }
    public int? LeadTimeDays { get; set; }
    public bool IsCritical { get; set; }
    /// <summary>Shelf-life item: receipts need a batch and expiry date; expired batches cannot be issued.</summary>
    public bool IsShelfItem { get; set; }
    /// <summary>Tracked unit by unit (0.24.0): each piece is an asset with a serial number; stock moves only through its units.</summary>
    public bool IsSerialTracked { get; set; }
    /// <summary>0.34.0: made up of other parts (its <see cref="KitComponent"/> rows) and held in stock as a piece of its own.</summary>
    public bool IsKit { get; set; }
    /// <summary>0.41.0: a serial-tracked part whose units are lent out of the crib by the hour (checked out and returned, never fitted).</summary>
    public bool IsTool { get; set; }
    /// <summary>0.41.0: the hourly charge of a tool unit while it is out on a job; empty = no charge.</summary>
    public decimal? ToolRate { get; set; }
    /// <summary>The default operating life of its units, in months: a unit's end of life is its receipt date plus this.</summary>
    public int? UnitLifeMonths { get; set; }
    public bool AllowNegativeStock { get; set; }
    public Guid? PreferredSupplierId { get; set; }
    public string? Barcode { get; set; }
    public List<Guid> AlternatePartIds { get; set; } = [];
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>A part's presence in a store: bin, re-order levels and the running balance.</summary>
public class StockLevel : Entity, ITenantOwned, ILegacyKeyed
{
    public Guid TenantId { get; set; }
    public Guid PartId { get; set; }
    public Part? Part { get; set; }
    public Guid StoreId { get; set; }
    public Store? Store { get; set; }
    public string? Bin { get; set; }
    public decimal MinLevel { get; set; }
    public decimal ReorderLevel { get; set; }
    public decimal MaxLevel { get; set; }
    /// <summary>0 excludes the part from purchase proposals (as in 4CSQL).</summary>
    public decimal ReorderQuantity { get; set; }
    public decimal QuantityOnHand { get; set; }
    /// <summary>0.34.0: the part's class in this store, the value it was ranked on, and when; a pinned class is not re-ranked.</summary>
    public AbcClass? AbcClass { get; set; }
    public decimal? AbcValue { get; set; }
    public DateTimeOffset? AbcSetAt { get; set; }
    public bool AbcPinned { get; set; }
    /// <summary>0.34.0: cycle counting: the last day the part was counted here, and the day it is next due.</summary>
    public DateOnly? LastCountedOn { get; set; }
    public DateOnly? NextCountOn { get; set; }
    public string? LegacyRef { get; set; }
}

/// <summary>Immutable stock ledger entry. Quantity is signed: positive into the store, negative out of it.</summary>
public class StockTransaction : Entity, ITenantOwned, ILegacyKeyed
{
    public Guid TenantId { get; set; }
    public StockTransactionType Type { get; set; }
    public Guid PartId { get; set; }
    public Part? Part { get; set; }
    public Guid StoreId { get; set; }
    public Store? Store { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public DateOnly Date { get; set; }
    public Guid? WorkOrderId { get; set; }
    public Guid? LocationId { get; set; }
    public Guid? SupplierId { get; set; }
    /// <summary>Parts issued to or returned from a location without a work order (0.20.0): whose cost they are.</summary>
    public Guid? CostCentreId { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public Guid? PurchaseOrderLineId { get; set; }
    /// <summary>PO / delivery note / GRN reference.</summary>
    public string? Reference { get; set; }
    public string? BatchNumber { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public string? Notes { get; set; }
    public Guid? RelatedTransactionId { get; set; }
    /// <summary>0.34.0: the kit a KitOut / KitIn entry belongs to.</summary>
    public Guid? KitPartId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedById { get; set; }
    public string? CreatedByName { get; set; }
    public string? LegacyRef { get; set; }
}
