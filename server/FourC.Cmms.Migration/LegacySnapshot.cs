using System.Data;
using Microsoft.Data.SqlClient;

namespace FourC.Cmms.Migration;

/// <summary>
/// One consistent read of a 4CSQL database (0.45.0, D11). It only starts a snapshot transaction when the database already allows
/// snapshot isolation: CMX never changes a 4CSQL database's settings. The transaction starts by T-SQL text on the connection, so the
/// importer's commands need no <c>Transaction</c> property.
/// </summary>
public static class LegacySnapshot
{
    /// <summary>Starts the snapshot when the database allows it; returns whether it did.</summary>
    public static async Task<bool> BeginAsync(SqlConnection c, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "IF EXISTS (SELECT 1 FROM sys.databases WHERE database_id = DB_ID() AND snapshot_isolation_state = 1) " +
            "BEGIN SET TRANSACTION ISOLATION LEVEL SNAPSHOT; BEGIN TRAN; SELECT CAST(1 AS bit); END " +
            "ELSE SELECT CAST(0 AS bit);", c) { CommandTimeout = 120 };
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>Ends the snapshot (a rollback: nothing was written). A connection that is gone has nothing left to end.</summary>
    public static async Task EndAsync(SqlConnection c, CancellationToken ct)
    {
        if (c.State != ConnectionState.Open) return;
        try
        {
            await using var cmd = new SqlCommand("IF @@TRANCOUNT > 0 ROLLBACK; SET TRANSACTION ISOLATION LEVEL READ COMMITTED;", c) { CommandTimeout = 120 };
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException) { } // the link broke while ending: its transaction ends with it
    }
}
