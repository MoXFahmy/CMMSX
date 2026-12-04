using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Locations;

namespace FourC.Cmms.Core.Assets;

/// <summary>0.37.0: how one asset relates to another. "A feeds B" and "A drives B": B stops when A fails. "A backs up B": A takes over when B fails.</summary>
public enum AssetLinkKind { Feeds = 1, Drives = 2, BacksUp = 3 }

/// <summary>A link between two assets (0.37.0), recorded in the history log like any asset edit.</summary>
public class AssetLink : TenantEntity
{
    public Guid FromAssetId { get; set; }
    public Guid ToAssetId { get; set; }
    public AssetLinkKind Kind { get; set; }
    public string? Note { get; set; }
}

/// <summary>The current health trace of one asset (0.37.0): one row per scored asset, replaced by each calculation.</summary>
public class AssetHealth : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid AssetId { get; set; }
    /// <summary>The organization's day of the calculation.</summary>
    public DateOnly Day { get; set; }
    public DateTimeOffset CalculatedAt { get; set; }
    /// <summary>0-100; null when no contributor has data.</summary>
    public byte? Health { get; set; }
    /// <summary>1-5, from the health band; null with no health.</summary>
    public byte? Likelihood { get; set; }
    /// <summary>1-5, the worst credible consequence.</summary>
    public byte Consequence { get; set; }
    /// <summary>Consequence times likelihood (1-25); null with no health.</summary>
    public byte? Risk { get; set; }
    /// <summary>The asset's level at the time.</summary>
    public Criticality Criticality { get; set; }
    public byte? AgeScore { get; set; }
    public byte? PmScore { get; set; }
    public byte? BreakdownsScore { get; set; }
    public byte? ReadingsScore { get; set; }
    public byte? BacklogScore { get; set; }
    public byte? DowntimeScore { get; set; }
    public byte? CostScore { get; set; }
    public byte? StepsScore { get; set; }
    /// <summary>The weights used, as "3,2,3,2,1,2,1,1".</summary>
    public string Weights { get; set; } = "";
    /// <summary>JSON: the facts behind each score.</summary>
    public string Facts { get; set; } = "{}";
    /// <summary>Maintenance cost to replacement cost ratio, percent.</summary>
    public decimal? Mrr { get; set; }
}

/// <summary>One asset's health on one day (0.37.0), kept 1,100 days for the trend.</summary>
public class AssetHealthDay : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid AssetId { get; set; }
    public DateOnly Day { get; set; }
    public byte? Health { get; set; }
    public byte? Likelihood { get; set; }
    public byte Consequence { get; set; }
    public byte? Risk { get; set; }
}

/// <summary>The criticality matrix (0.37.0): index = (likelihood - 1) * 5 + (consequence - 1).</summary>
public static partial class CriticalityMatrix
{
    /// <summary>The 25 cells by their product p = consequence x likelihood: up to 4 Low, 5-9 Medium, 10-14 High, 15 and over Critical.</summary>
    public static List<Criticality> BuildDefault()
    {
        var cells = new List<Criticality>(25);
        for (var likelihood = 1; likelihood <= 5; likelihood++)
            for (var consequence = 1; consequence <= 5; consequence++)
            {
                var p = consequence * likelihood;
                cells.Add(p <= 4 ? Criticality.Low : p <= 9 ? Criticality.Medium : p <= 14 ? Criticality.High : Criticality.Critical);
            }
        return cells;
    }
}
