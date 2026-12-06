using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Dashboards;

/// <summary>A report's choices as asked for (0.36.0; 0.41.0 adds a trade and "show ended", which a saved report without them reads as all trades and yes). <paramref name="Preset"/>, when given, wins over From/To.</summary>
public sealed record ReportChoices(string? Preset, DateOnly? From, DateOnly? To, Guid? SiteId, string? GroupBy, int? Days, Guid? AssetId, int? Year, bool? Components,
    Guid? CostCentreId, Guid? AssetGroupId, Guid? CategoryId = null, Guid? TradeId = null, bool? ShowEnded = null);

/// <summary>
/// A report saved under a name (0.36.0): the report, its choices (a period preset rather than dates, so it means the same next week), the
/// columns to show, and who may open it. It has no site of its own: a run applies the viewer's sites, so a shared report never shows anyone
/// more than the report itself would.
/// </summary>
public class SavedReport : TenantEntity
{
    public required string Name { get; set; }
    public required string ReportKey { get; set; }
    public required ReportChoices Choices { get; set; }
    /// <summary>Column keys in the order shown; null means every column, as the report gives them.</summary>
    public List<string>? Columns { get; set; }
    public Guid OwnerUserId { get; set; }
    /// <summary>People in these roles see it too; empty means only the owner.</summary>
    public List<Guid> SharedRoleIds { get; set; } = [];
}
