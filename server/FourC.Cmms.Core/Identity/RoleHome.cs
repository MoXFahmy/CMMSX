namespace FourC.Cmms.Core.Identity;

/// <summary>One card on a role's home page (0.22.0). Only the shortcuts card has tiles.</summary>
public sealed class HomeCard
{
    public required string Type { get; set; }
    public List<HomeTile>? Tiles { get; set; }
    /// <summary>The dashboard a "dashboard" card shows (0.36.0); null on every other card.</summary>
    public Guid? DashboardId { get; set; }
}

/// <summary>A coloured tile on the shortcuts card: a label (and its Arabic wording) and a CMX address.</summary>
public sealed class HomeTile
{
    public required string Label { get; set; }
    public string? LabelAr { get; set; }
    public required string Color { get; set; }
    public required string To { get; set; }
}

/// <summary>The cards a role's home page can hold, in catalogue order, and their limits.</summary>
public static class HomeCardTypes
{
    public const string Shortcuts = "shortcuts";
    public const string Dashboard = "dashboard";
    public const string Bulletin = "bulletin";
    public const int MaxCards = 20, MaxTiles = 12, MaxLabel = 40, MaxLink = 300;

    public static readonly IReadOnlyList<string> All =
    [
        "work-summary", "work-by-site", "urgent-work", "asset-summary", "assets-by-status", "assets-by-category", "assets-by-site",
        "warranty-soon", "recent-assets", "my-work", "unassigned-work", "late-work", "assets-down", "low-stock", "my-approvals",
        "quick-request", "location-tree", Dashboard, Bulletin, Shortcuts,
    ];

    /// <summary>
    /// What a person needs to use a card (0.36.0): every inner list must be met, by any one of its permissions. The web keeps the same table
    /// (CARD_INFO in pages/home/cards.ts). A dashboard widget of type "card" is checked with it. Bulletin and shortcuts need nothing.
    /// </summary>
    public static IReadOnlyList<string[]> NeedsOf(string type)
    {
        string[] dash = [Permissions.DashboardView], wo = [Permissions.WorkOrdersView];
        return type switch
        {
            "work-summary" or "work-by-site" or "urgent-work" => [dash, wo],
            "asset-summary" or "assets-by-status" or "assets-by-category" or "assets-by-site" or "warranty-soon" or "recent-assets" => [dash],
            "my-work" or "unassigned-work" or "late-work" => [wo],
            "assets-down" => [[Permissions.AssetsView]],
            "low-stock" => [[Permissions.InventoryView]],
            "my-approvals" => [[Permissions.PurchasingApprove, Permissions.PurchasingApproveRequests, Permissions.InventoryApproveLevels]],
            "quick-request" => [[Permissions.RequestsCreate]],
            "location-tree" => [[Permissions.LocationsView]],
            Dashboard => [dash],
            _ => [],
        };
    }

    public static readonly IReadOnlyList<string> Colors = ["blue", "teal", "green", "orange", "red", "grape", "indigo", "gray"];
}

/// <summary>
/// The menu items a role can hide, each with the permissions that show it (any one is enough). Home and Settings can't be
/// hidden. The web menu keeps the same list; tests on both sides pin them to one literal.
/// </summary>
public static class MenuModules
{
    public static readonly IReadOnlyList<(string Key, string[] AnyOf)> All =
    [
        ("locations", [Permissions.LocationsView]),
        ("assets", [Permissions.AssetsView]),
        ("work-requests", [Permissions.RequestsCreate]),
        ("work-orders", [Permissions.WorkOrdersView]),
        ("work-groups", [Permissions.WorkOrdersView]),
        ("planning", [Permissions.WorkOrdersView]),
        ("availability", [Permissions.WorkOrdersView]),
        ("timesheet", [Permissions.WorkOrdersView]),
        ("pm", [Permissions.PmView]),
        ("contracts", [Permissions.ContractsView]),
        ("inventory", [Permissions.InventoryView]),
        ("purchasing", [Permissions.PurchasingView, Permissions.PurchasingRequest, Permissions.PurchasingApproveRequests]),
        ("approvals", [Permissions.PurchasingApprove, Permissions.PurchasingApproveRequests, Permissions.InventoryApproveLevels]),
        ("reports", [Permissions.ReportsView]),
        ("dashboards", [Permissions.DashboardView]),
        ("budgets", [Permissions.ReportsView]),
        ("people", [Permissions.PeopleView]),
    ];

    public static bool IsValid(string? key) => key is not null && All.Any(m => m.Key == key);
}
