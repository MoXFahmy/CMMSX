using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Dashboards;

/// <summary>The kinds of widget a dashboard holds (0.36.0).</summary>
public static class WidgetTypes
{
    public const string Card = "card", Report = "report", SavedReport = "saved-report", KpiTrend = "kpi-trend", Queue = "queue", Link = "link", Bulletin = "bulletin";

    public static readonly IReadOnlyList<string> All = [Card, Report, SavedReport, KpiTrend, Queue, Link, Bulletin];

    /// <summary>The ones a scheduled e-mail can carry: they show figures. The others stay on the screen.</summary>
    public static readonly IReadOnlyList<string> Emailable = [Report, SavedReport, KpiTrend];

    public const string Half = "half", Full = "full";
    public static readonly IReadOnlyList<string> Widths = [Half, Full];
    public static readonly IReadOnlyList<string> Views = ["chart", "table", "summary"];
}

/// <summary>
/// One widget of a dashboard (0.36.0). The common fields are set on every widget; the settings are those of its <see cref="Type"/>, the rest
/// stay null: card = CardType; report = ReportKey, Choices, Columns, View; saved-report = SavedReportId, View; kpi-trend = KpiKeys, Months, SiteId;
/// queue = Query; link = Label, Url; bulletin = none.
/// </summary>
public sealed class DashboardWidget
{
    /// <summary>A short string, unique within the dashboard.</summary>
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Title { get; set; }
    /// <summary>"half" or "full".</summary>
    public string Width { get; set; } = WidgetTypes.Half;
    public string? CardType { get; set; }
    public string? ReportKey { get; set; }
    public ReportChoices? Choices { get; set; }
    public List<string>? Columns { get; set; }
    /// <summary>"chart", "table" or "summary".</summary>
    public string? View { get; set; }
    public Guid? SavedReportId { get; set; }
    public List<string>? KpiKeys { get; set; }
    public int? Months { get; set; }
    public Guid? SiteId { get; set; }
    /// <summary>A work order list's address parameters ("view=overdue&amp;siteId=…"), cleaned to the list's own.</summary>
    public string? Query { get; set; }
    public string? Label { get; set; }
    public string? Url { get; set; }
}

/// <summary>
/// A board of widgets kept under a name (0.36.0). Like a saved report it belongs to its owner, who may share it with roles; it has no site of its
/// own: every widget is worked out for the person looking, on their sites and permissions.
/// </summary>
public class Dashboard : TenantEntity
{
    public required string Name { get; set; }
    public List<DashboardWidget> Widgets { get; set; } = [];
    public Guid OwnerUserId { get; set; }
    /// <summary>People in these roles see it too; empty means only the owner.</summary>
    public List<Guid> SharedRoleIds { get; set; } = [];
}
