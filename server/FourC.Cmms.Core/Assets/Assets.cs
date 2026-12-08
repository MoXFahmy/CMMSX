using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Maps;

namespace FourC.Cmms.Core.Assets;

public enum AssetStatus { Active = 1, Inactive = 2, InStorage = 3, UnderRepair = 4, Disposed = 5 }

public enum WarrantyType { None = 0, Warranty = 1, ServiceContract = 2 }

public class AssetCategory : TenantEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    /// <summary>0.28.0: the name in Arabic; empty = the main name for everyone.</summary>
    public string? NameAr { get; set; }
    public string? Description { get; set; }
    public string? Color { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>What an hour of downtime costs for assets of this category that have no cost of their own (0.14.0).</summary>
    public decimal? DowntimeCostPerHour { get; set; }
    /// <summary>0.37.0: how long assets of this category are expected to last; used by asset health.</summary>
    public decimal? ExpectedLifeYears { get; set; }
}

public class Asset : TenantEntity
{
    public required string AssetNumber { get; set; }
    public required string Name { get; set; }
    /// <summary>0.28.0: the name in Arabic; empty = the main name for everyone.</summary>
    public string? NameAr { get; set; }
    public string? Description { get; set; }
    public Guid? CategoryId { get; set; }
    public AssetCategory? Category { get; set; }
    public Guid SiteId { get; set; }
    public Site? Site { get; set; }
    public Guid? LocationId { get; set; }
    public Location? Location { get; set; }
    public Guid? ParentAssetId { get; set; }
    public Asset? ParentAsset { get; set; }
    public AssetStatus Status { get; set; } = AssetStatus.Active;
    public Criticality Criticality { get; set; } = Criticality.Medium;

    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    /// <summary>0.21.0: the brand and model picked from the lists; <see cref="Manufacturer"/> and <see cref="Model"/> keep their names.</summary>
    public Guid? BrandId { get; set; }
    public Guid? ModelId { get; set; }
    /// <summary>The asset's cost centre (0.20.0); none = its parent asset's, else its location's.</summary>
    public Guid? CostCentreId { get; set; }
    public string? SerialNumber { get; set; }
    /// <summary>Set on a serial unit (0.24.0): the part it is a piece of.</summary>
    public Guid? PartId { get; set; }
    /// <summary>A serial unit's store while it is in stock.</summary>
    public Guid? StoreId { get; set; }
    /// <summary>A serial unit's end of operating life.</summary>
    public DateOnly? EndOfLifeOn { get; set; }
    /// <summary>0.34.0: a serial unit's condition; null on assets that are not units.</summary>
    public Inventory.UnitCondition? Condition { get; set; }
    public string? Barcode { get; set; }
    /// <summary>Legacy "Op No" – operation/position number on a line.</summary>
    public string? OperationNumber { get; set; }

    public DateOnly? CommissionedOn { get; set; }
    public DateOnly? DisposedOn { get; set; }
    public decimal? PurchasePrice { get; set; }
    public decimal? CurrentValue { get; set; }
    public decimal? SalvageValue { get; set; }
    public decimal? ExpectedLifeYears { get; set; }
    public decimal? DowntimeCostPerHour { get; set; }

    // 0.37.0: the criticality assessment (1-5 each) and the health inputs. An assessed asset (a likelihood and at least one consequence) has its Criticality derived from the matrix.
    public byte? SafetyConsequence { get; set; }
    public byte? ProductionConsequence { get; set; }
    public byte? CostConsequence { get; set; }
    public byte? EnvironmentConsequence { get; set; }
    public byte? FailureLikelihood { get; set; }
    /// <summary>What replacing the asset would cost; used for the maintenance cost ratio.</summary>
    public decimal? ReplacementCost { get; set; }
    /// <summary>Years added to (or taken off) the asset's age, for example -3 after an overhaul.</summary>
    public decimal? AgeAdjustYears { get; set; }

    public WarrantyType WarrantyType { get; set; }
    public DateOnly? WarrantyExpiresOn { get; set; }
    public string? WarrantyNotes { get; set; }

    public string? Notes { get; set; }
    /// <summary>0.32.0 "Also on the plate": the nameplate's other lines (IP rating, class, made in...), as read or typed. Null = nothing.</summary>
    public string? NameplateText { get; set; }
    public string? NotesToTechnician { get; set; }
    public string? NotesToTechnicianAr { get; set; }
    /// <summary>Maintenance only while the asset is stopped; copied to its requests, work orders and PMs.</summary>
    public bool OnlyWhenStopped { get; set; }
    public Dictionary<string, string?> CustomFields { get; set; } = [];

    /// <summary>How many hours a day the asset is meant to run (0.5–24), for availability.</summary>
    public decimal RunsHoursPerDay { get; set; } = 24;
    /// <summary>The weekdays the asset is meant to run.</summary>
    public List<DayOfWeek> RunsOn { get; set; } = [.. Enum.GetValues<DayOfWeek>()];

    // 0.42.0 maps: the asset's own position (WGS 84; both halves or neither), how it was set, and (linear assets) its chainage range and line.
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public PositionSource? PositionSource { get; set; }
    /// <summary>Metres; kept only for a position taken from the phone's GPS.</summary>
    public short? PositionAccuracyM { get; set; }
    public DateTimeOffset? PositionSetAt { get; set; }
    /// <summary>Kilometres along the line; both ends or neither. An asset with both is linear.</summary>
    public decimal? StartChainageKm { get; set; }
    public decimal? EndChainageKm { get; set; }
    /// <summary>A linear asset's line as JSON <c>[[lat,lng],…]</c>, 2 to 1,000 points.</summary>
    public string? LinePoints { get; set; }
}

/// <summary>A spare part an asset takes, with how many (its spare-parts list).</summary>
public class AssetPart : TenantEntity
{
    public Guid AssetId { get; set; }
    public Asset? Asset { get; set; }
    public Guid PartId { get; set; }
    public Part? Part { get; set; }
    public decimal Quantity { get; set; }
    public string? Note { get; set; }
}

/// <summary>History of asset moves between sites/locations (legacy assetstransfer).</summary>
public class AssetTransfer : Entity, ITenantOwned, ILegacyKeyed
{
    public Guid TenantId { get; set; }
    public Guid AssetId { get; set; }
    public Guid? FromSiteId { get; set; }
    public Guid? FromLocationId { get; set; }
    public Guid ToSiteId { get; set; }
    public Guid? ToLocationId { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset TransferredAt { get; set; }
    public Guid? TransferredById { get; set; }
    public string? LegacyRef { get; set; }
}

public enum CustomFieldType { Text = 1, Number = 2, Date = 3, Select = 4, Boolean = 5, LongText = 6 }

/// <summary>Tenant-defined extra fields (replaces legacy NameplateInfo1..30 and per-customer show/hide flags).</summary>
public class CustomFieldDefinition : TenantEntity
{
    /// <summary>Entity the field applies to, e.g. "Asset".</summary>
    public required string EntityType { get; set; }
    public required string Key { get; set; }
    public required string Label { get; set; }
    public CustomFieldType DataType { get; set; } = CustomFieldType.Text;
    public List<string> Options { get; set; } = [];
    public bool IsRequired { get; set; }
    public int SortOrder { get; set; }
    /// <summary>Restrict to asset categories; empty = all categories.</summary>
    public List<Guid> CategoryIds { get; set; } = [];
    public bool ShowInList { get; set; }
    /// <summary>0.32.0: a specification: a number (a single value, a pair "400/690" or a range "380..415") with a unit and a usual range, shown on the asset's plate.</summary>
    public bool IsSpecification { get; set; }
    /// <summary>The unit's symbol ("kW"); numbers only.</summary>
    public string? Unit { get; set; }
    /// <summary>The usual range for this specification; a value outside it is flagged. Numbers only.</summary>
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    /// <summary>The label in Arabic; empty = the main label for everyone.</summary>
    public string? LabelAr { get; set; }
    /// <summary>Set when a starter attached the field (never from input); lets a later starter know the field is its own.</summary>
    public string? StarterKey { get; set; }
}
