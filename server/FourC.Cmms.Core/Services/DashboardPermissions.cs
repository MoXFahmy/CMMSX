namespace FourC.Cmms.Core.Services;

/// <summary>
/// "Build, share and schedule dashboards and saved reports" and "Post on the bulletin board" (0.36.0): new organizations' Maintenance Manager role has them
/// from its default rule (every permission but users and settings); the migration gives them to existing organizations' roles named exactly that
/// (a renamed or custom role gets nothing, as in 0.32.0), and the test runs the same statements. Each is added once.
/// </summary>
public static class DashboardPermissions
{
    public const string AppendSql = """
        UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'dashboards.manage')
        WHERE Name = 'Maintenance Manager'
          AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'dashboards.manage');
        UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'bulletin.manage')
        WHERE Name = 'Maintenance Manager'
          AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'bulletin.manage')
        """;
}
