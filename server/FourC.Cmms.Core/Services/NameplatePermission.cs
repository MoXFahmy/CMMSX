namespace FourC.Cmms.Core.Services;

/// <summary>"Record nameplates" (0.32.0): the migration gives the built-in roles that new organizations get it in, and the test runs the same statement.</summary>
public static class NameplatePermission
{
    public const string AppendSql = """
        UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'assets.nameplate')
        WHERE Name IN ('Technician','Maintenance Manager')
          AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'assets.nameplate')
        """;
}
