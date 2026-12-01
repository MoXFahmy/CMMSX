using System.Reflection;
using Microsoft.Data.SqlClient;

namespace FourC.Cmms.Tests;

/// <summary>
/// A small, made-up 4CSQL database for the importer's tests (0.29.7): every table and column the importer reads, with no customer
/// data. Built from <c>Legacy/synthetic-4csql.sql</c> (an embedded resource) on the test SQL Server.
/// </summary>
public static class Synthetic4Csql
{
    /// <summary>Creates a new, uniquely named database on <paramref name="serverConnectionString"/>'s server and returns its connection string.</summary>
    public static async Task<string> CreateAsync(string serverConnectionString)
    {
        var name = $"Synthetic4Csql_{Guid.NewGuid():N}";
        await using (var server = new SqlConnection(new SqlConnectionStringBuilder(serverConnectionString) { InitialCatalog = "master" }.ConnectionString))
        {
            await server.OpenAsync();
            await using var create = new SqlCommand($"CREATE DATABASE [{name}]", server) { CommandTimeout = 120 };
            await create.ExecuteNonQueryAsync();
        }
        var cs = new SqlConnectionStringBuilder(serverConnectionString) { InitialCatalog = name }.ConnectionString;
        await using var db = new SqlConnection(cs);
        await db.OpenAsync();
        await using var script = new SqlCommand(Script(), db) { CommandTimeout = 300 };
        await script.ExecuteNonQueryAsync();
        return cs;
    }

    /// <summary>Drops the database a <see cref="CreateAsync"/> made (its connection string).</summary>
    public static async Task DropAsync(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        var name = builder.InitialCatalog;
        await using (var pooled = new SqlConnection(connectionString)) SqlConnection.ClearPool(pooled);
        builder.InitialCatalog = "master";
        await using var server = new SqlConnection(builder.ConnectionString);
        await server.OpenAsync();
        await using var drop = new SqlCommand(
            $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END", server)
            { CommandTimeout = 120 };
        await drop.ExecuteNonQueryAsync();
    }

    private static string Script()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("synthetic-4csql.sql")
            ?? throw new InvalidOperationException("The embedded resource synthetic-4csql.sql is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
