using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.45.0: the live link, a job's one source, and the shadow and practice fields (4CSQL shadow sync, model only).</summary>
public class ShadowModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static LegacyImportJob Job(Guid tenant, Guid? backup, Guid? link, LegacyJobKind kind, LegacyJobStatus status = LegacyJobStatus.Done) => new()
    {
        TenantId = tenant, BackupId = backup, LinkId = link, Kind = kind, Status = status, StartedBy = "Op", CreatedAt = DateTimeOffset.UtcNow,
    };

    private static LegacyLink Link(Guid tenant) => new() { TenantId = tenant, SecretName = $"cmms/legacy-link/{tenant}", SavedBy = "Op", SavedAt = DateTimeOffset.UtcNow };

    [SkippableFact]
    public async Task A_job_has_one_source()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        // Both a backup and a link: refused by the database.
        await Assert.ThrowsAsync<DbUpdateException>(() => DbAsync(fx, db =>
        {
            db.LegacyImportJobs.Add(Job(org.Tenant, Guid.NewGuid(), Guid.NewGuid(), LegacyJobKind.Check));
            return db.SaveChangesAsync();
        }));
        // Neither.
        await Assert.ThrowsAsync<DbUpdateException>(() => DbAsync(fx, db =>
        {
            db.LegacyImportJobs.Add(Job(org.Tenant, null, null, LegacyJobKind.Check));
            return db.SaveChangesAsync();
        }));
        // Only a link, and a sync: saved, and the kind is stored as its word.
        var job = Job(org.Tenant, null, Guid.NewGuid(), LegacyJobKind.Sync);
        await DbAsync(fx, db =>
        {
            db.LegacyImportJobs.Add(job);
            return db.SaveChangesAsync();
        });
        var back = await DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AsNoTracking().SingleAsync(j => j.Id == job.Id));
        Assert.Null(back.BackupId);
        Assert.Equal(job.LinkId, back.LinkId);
        Assert.False(back.ApplyRemovals);
        Assert.False(back.Final);
        var kind = await DbAsync(fx, db => db.Database.SqlQuery<string>($"SELECT [Kind] AS [Value] FROM LegacyImportJobs WHERE Id = {job.Id}").ToListAsync());
        Assert.Equal(["Sync"], kind);
    }

    [SkippableFact]
    public async Task One_link_per_client()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await DbAsync(fx, db =>
        {
            db.LegacyLinks.Add(Link(org.Tenant));
            return db.SaveChangesAsync();
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => DbAsync(fx, db =>
        {
            db.LegacyLinks.Add(Link(org.Tenant));
            return db.SaveChangesAsync();
        }));
    }

    [SkippableFact]
    public async Task New_fields_start_empty()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var tenant = await DbAsync(fx, db => db.Tenants.AsNoTracking().SingleAsync(t => t.Id == org.Tenant));
        Assert.Null(tenant.ShadowSince);
        Assert.False(tenant.Practice);
    }
}
