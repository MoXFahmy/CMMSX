namespace FourC.Cmms.Core.Services;

/// <summary>
/// "Manage failure modes and strategies" (0.39.0): new organizations' Administrator and Maintenance Manager roles have it from their default rules; the
/// migration gives it to existing organizations' roles named exactly that (a renamed or custom role gets nothing, as in 0.32.0), and the test runs the same
/// statement. It is added once.
/// </summary>
public static class FmeaPermission
{
    public const string AppendSql = """
        UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'fmea.manage')
        WHERE Name IN (N'Administrator', N'Maintenance Manager')
          AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'fmea.manage');
        """;
}
