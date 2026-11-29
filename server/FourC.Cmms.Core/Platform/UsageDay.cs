using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Platform;

/// <summary>One organization's numbers for one day (0.29.4), kept for the console's usage charts.</summary>
public class UsageDay : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public DateOnly Day { get; set; }
    public int OfficeUsers { get; set; }
    public int Technicians { get; set; }
    public int Requesters { get; set; }
    public int ActivePeople30 { get; set; }
    public long StorageBytes { get; set; }
    public int WorkOrders30 { get; set; }
    public int AiActionsMonth { get; set; }
    public decimal AiCostMonth { get; set; }
    public int Devices { get; set; }
}
