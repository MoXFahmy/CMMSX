namespace FourC.Cmms.Core.Services;

/// <summary>
/// Maps (0.42.0): every existing organization's settings get an explicit <c>maps</c> block, with the switch and check-in off and the check-in
/// distance at 200 m (camelCase, as <c>CmmsDbContext.Json</c> stores settings). Nothing else in the settings is touched. A server without a
/// map style keeps maps off whatever the block says.
/// </summary>
public static class MapsMigrationSql
{
    public const string Sql = """
        UPDATE Tenants SET Settings = JSON_MODIFY(Settings, '$.maps', JSON_QUERY('{"on":false,"checkIn":false,"checkInRadiusM":200}')) WHERE ISJSON(Settings) = 1
        """;
}
