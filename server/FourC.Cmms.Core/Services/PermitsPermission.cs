namespace FourC.Cmms.Core.Services;

/// <summary>
/// Permits and safety (0.40.0): new organizations' Administrator and Maintenance Manager roles have <c>permits.manage</c>, <c>permits.approve</c>
/// and <c>permits.issue</c> from their default rules; the migration gives them to existing organizations' roles named exactly that (a renamed or
/// custom role gets nothing, as in 0.32.0). Each code is added once.
/// </summary>
public static class PermitsPermission
{
    public const string AppendSql = """
        UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'permits.manage')
        WHERE Name IN (N'Administrator', N'Maintenance Manager')
          AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'permits.manage');
        UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'permits.approve')
        WHERE Name IN (N'Administrator', N'Maintenance Manager')
          AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'permits.approve');
        UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'permits.issue')
        WHERE Name IN (N'Administrator', N'Maintenance Manager')
          AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'permits.issue');
        """;
}
