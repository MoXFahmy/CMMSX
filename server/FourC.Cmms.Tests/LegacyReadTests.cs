using FourC.Cmms.Migration;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.LegacyKit;

namespace FourC.Cmms.Tests;

/// <summary>What the 4CSQL importer knows about what it could not read, and its snapshot read (0.45.0).</summary>
public class LegacyReadTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string Sql => Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!;

    private static DbContextOptions<FourC.Cmms.Core.Data.CmmsDbContext> Options(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<DbContextOptions<FourC.Cmms.Core.Data.CmmsDbContext>>();

    [SkippableFact]
    public async Task A_table_that_fails_is_named_as_skipped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await ExecAsync(source, "DROP TABLE workorderlabor");
            await using var c = new SqlConnection(source);
            await c.OpenAsync();
            var work = await Legacy.LoadWorkAsync(c);
            Assert.Equal(["workorderlabor"], work.Skipped);
            Assert.Empty((await Legacy.LoadAsync(c)).Skipped);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task A_closed_connection_is_not_a_skipped_table()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await using var c = new SqlConnection(source);
            await c.OpenAsync();
            await c.CloseAsync();
            var ex = await Record.ExceptionAsync(() => Legacy.LoadWorkAsync(c));
            Assert.True(ex is InvalidOperationException or SqlException, $"Expected a thrown error, got {ex?.GetType().Name ?? "none"}.");
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task A_reader_login_can_import()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var reader = await ReaderAsync(source);
            var withSa = await ImportAsync(source, options, await TenantAsync(options));
            var withReader = await ImportAsync(reader, options, await TenantAsync(options));
            Assert.NotEmpty(withSa.Counts);
            Assert.Equal(withSa.Counts, withReader.Counts);
            Assert.Equal(withSa.Warnings, withReader.Warnings);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task Snapshot_is_used_only_when_the_database_allows_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            Assert.False((await ImportAsync(source, options, await TenantAsync(options))).Snapshot);

            var name = new SqlConnectionStringBuilder(source).InitialCatalog;
            await ExecAsync(source, $"ALTER DATABASE [{name}] SET ALLOW_SNAPSHOT_ISOLATION ON");
            await using var legacy = new SqlConnection(source);
            await legacy.OpenAsync();
            var report = await LegacyImporter.RunAsync(legacy, options, await TenantAsync(options), new LegacyImportOptions("Test import"), null, default);
            Assert.True(report.Snapshot);
            await using var count = new SqlCommand("SELECT @@TRANCOUNT", legacy);
            Assert.Equal(0, (int)(await count.ExecuteScalarAsync())!);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }
}
