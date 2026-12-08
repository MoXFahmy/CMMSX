using System.Security.Cryptography;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Migration;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Tests;

/// <summary>Shared helpers of the tests that run the 4CSQL importer against the synthetic 4CSQL database (0.45.0).</summary>
public static class LegacyKit
{
    public const string AdminPassword = "Passw0rd!x";

    /// <summary>A new, empty organization to import into, made the way the command line's --create-tenant makes one.</summary>
    public static async Task<Guid> TenantAsync(DbContextOptions<CmmsDbContext> options, string? adminEmail = null)
    {
        var tenantId = Guid.CreateVersion7();
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        await TenantProvisioning.CreateAsync(db, new PasswordHasher<AppUser>(), tenantId, "Synthetic Co", "Admin", adminEmail ?? Loop.Addr("admin"), AdminPassword, seedCategories: false);
        // Into setup, as the import machine puts an organization before it imports: the test server's automatic jobs (PM generation, notices)
        // leave it alone, so only the import writes to it (on CI the PM job once ran mid-test and added 83 activity lines).
        await db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow));
        return tenantId;
    }

    /// <summary>One import of the 4CSQL database at <paramref name="source"/> into <paramref name="tenantId"/>.</summary>
    public static async Task<LegacyReport> ImportAsync(string source, DbContextOptions<CmmsDbContext> options, Guid tenantId, LegacyImportOptions? o = null,
        IProgress<LegacyProgress>? progress = null, CancellationToken ct = default)
    {
        await using var legacy = new SqlConnection(source);
        await legacy.OpenAsync(ct);
        return await LegacyImporter.RunAsync(legacy, options, tenantId, o ?? new LegacyImportOptions("Test import"), progress, ct);
    }

    /// <summary>Runs <paramref name="sql"/> on the synthetic database at <paramref name="source"/>.</summary>
    public static async Task ExecAsync(string source, string sql)
    {
        await using var c = new SqlConnection(source);
        await c.OpenAsync();
        await using var cmd = new SqlCommand(sql, c) { CommandTimeout = 120 };
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Makes a login that can only read the synthetic database (db_datareader) and returns its connection string. The login lives at
    /// server level: <see cref="Synthetic4Csql.DropAsync"/> drops it with the database. The password is random and is never printed.
    /// </summary>
    public static async Task<string> ReaderAsync(string source)
    {
        var builder = new SqlConnectionStringBuilder(source);
        var database = builder.InitialCatalog;
        var login = $"cmx_ro_{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}";
        var password = "Aa1!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await using (var server = new SqlConnection(new SqlConnectionStringBuilder(source) { InitialCatalog = "master" }.ConnectionString))
        {
            await server.OpenAsync();
            await using var create = new SqlCommand($"CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF", server);
            await create.ExecuteNonQueryAsync();
        }
        Synthetic4Csql.RememberLogin(database, login);
        await ExecAsync(source, $"CREATE USER [{login}] FOR LOGIN [{login}]; ALTER ROLE db_datareader ADD MEMBER [{login}];");
        return new SqlConnectionStringBuilder(source)
        {
            IntegratedSecurity = false, UserID = login, Password = password, TrustServerCertificate = true,
        }.ConnectionString;
    }
}
