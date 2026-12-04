using FourC.Cmms.Api.Features;
using Microsoft.Extensions.Configuration;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.29.7: the setup stage, the 4CSQL backup and job tables and the page compression of the big history tables.</summary>
public class ClientDataImportModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [Fact]
    public void Writable_leaves_out_organizations_being_set_up()
    {
        Tenant T(string slug, DateTimeOffset? setupSince = null) => new() { Name = slug, Slug = slug, SetupSince = setupSince };
        var all = new[] { T("live"), T("setup", DateTimeOffset.UtcNow) };
        Assert.Equal(["live"], all.AsQueryable().Writable().Select(t => t.Slug).ToArray());
        Assert.Null(T("x").WentLiveAt);
    }

    [SkippableFact]
    public async Task Only_one_open_legacy_job_per_client()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var now = DateTimeOffset.UtcNow;
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        LegacyImportJob Job(LegacyJobStatus status, Guid backup) => new() { TenantId = org.Tenant, BackupId = backup, Kind = LegacyJobKind.Check, Status = status, StartedBy = "Op", CreatedAt = now };
        var backup = new LegacyBackup { TenantId = org.Tenant, StorageKey = "k", FileName = "a.bak", Bytes = 15_000_000_000L, UploadedBy = "Op", StartedAt = now, Status = LegacyBackupStatus.Ready };
        await using (var db = new CmmsDbContext(options, new FixedTenantContext(org.Tenant)))
        {
            db.Add(backup);
            db.Add(Job(LegacyJobStatus.Done, backup.Id)); db.Add(Job(LegacyJobStatus.Failed, backup.Id)); db.Add(Job(LegacyJobStatus.Stopped, backup.Id));
            db.Add(Job(LegacyJobStatus.Queued, backup.Id));
            await db.SaveChangesAsync();
        }
        await using (var db = new CmmsDbContext(options, new FixedTenantContext(org.Tenant)))
        {
            db.Add(Job(LegacyJobStatus.Running, backup.Id));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        await using (var db = new CmmsDbContext(options, new FixedTenantContext(org.Tenant)))
        {
            var stored = await db.LegacyImportJobs.AsNoTracking().FirstAsync(j => j.Status == LegacyJobStatus.Queued);
            Assert.Equal(LegacyJobKind.Check, stored.Kind);
            var raw = await db.Database.SqlQuery<string>($"SELECT [Status] AS [Value] FROM LegacyImportJobs WHERE TenantId = {org.Tenant} AND Status = 'Queued'").ToListAsync();
            Assert.Single(raw);
        }
    }

    [SkippableFact]
    public async Task Big_tables_are_page_compressed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        Assert.Equal(10, CmmsDbContext.CompressedTables.Count);
        var rows = await DbAsync(fx, async db =>
        {
            var names = string.Join(",", CmmsDbContext.CompressedTables.Select(t => $"'{t}'"));
            return await db.Database.SqlQueryRaw<string>(
                $"SELECT CONVERT(nvarchar(200), o.name) + N':' + CONVERT(nvarchar(20), p.data_compression_desc) COLLATE DATABASE_DEFAULT AS [Value] FROM sys.partitions p JOIN sys.objects o ON o.object_id = p.object_id WHERE o.name IN ({names}) AND p.index_id >= 0").ToListAsync();
        });
        foreach (var table in CmmsDbContext.CompressedTables)
            Assert.Contains(rows, r => r.StartsWith(table + ":"));
        Assert.All(rows, r => Assert.EndsWith(":PAGE", r));
    }

    [SkippableFact]
    public async Task Organization_tables_include_the_new_tables()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var names = await DbAsync(fx, db => Task.FromResult(OrganizationTables.Discover(db.Model).Select(OrganizationTables.NameOf).ToList()));
        Assert.Contains("LegacyBackup", names);
        Assert.Contains("LegacyImportJob", names);
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("45", 45)]
    [InlineData("0", 30)]
    public async Task Startup_migration_gets_a_long_command_timeout(string? setting, int minutes)
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(setting is null ? [] : new Dictionary<string, string?> { ["Database:MigrationTimeoutMinutes"] = setting }).Build();
        var options = new DbContextOptionsBuilder<CmmsDbContext>().UseSqlServer("Server=.;Database=x").Options;
        await using var db = new CmmsDbContext(options, new FixedTenantContext(null));
        Assert.Equal(TimeSpan.FromMinutes(minutes), FourC.Cmms.Core.Services.DatabaseSettings.UseMigrationTimeout(db, config));
        Assert.Equal((int)TimeSpan.FromMinutes(minutes).TotalSeconds, db.Database.GetCommandTimeout());
    }
}
