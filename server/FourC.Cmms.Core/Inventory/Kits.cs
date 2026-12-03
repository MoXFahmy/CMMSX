using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Inventory;

/// <summary>0.34.0: one component of a kit and how many of it go into one kit.</summary>
public class KitComponent : TenantEntity
{
    public Guid KitPartId { get; set; }
    public Part? KitPart { get; set; }
    public Guid ComponentPartId { get; set; }
    public Part? ComponentPart { get; set; }
    public decimal QuantityPerKit { get; set; }
}
