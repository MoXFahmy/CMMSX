using System.Net;
using System.Text.Json;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Migration;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>What an organization sees of its own 4CSQL imports (0.29.7, spec 6.11): the ones that ended, never the checks, never another organization's.</summary>
public class ClientSeesImportsTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private Task AddAsync(Guid tenant, LegacyJobKind kind, LegacyJobStatus status, string who, DateTimeOffset at, LegacyReport? report) => DbAsync(fx, async db =>
    {
        db.LegacyImportJobs.Add(new LegacyImportJob
        {
            TenantId = tenant, BackupId = Guid.NewGuid(), Kind = kind, Status = status, StartedBy = who, CreatedAt = at, StartedAt = at, FinishedAt = status is LegacyJobStatus.Running ? null : at.AddMinutes(5),
            ReportJson = report is null ? null : JsonSerializer.Serialize(report),
        });
        await db.SaveChangesAsync();
        return 0;
    });

    private static LegacyReport Report(int created, params string[] warnings)
    {
        var r = new LegacyReport { LegacyVersion = "9.1" };
        for (var i = 0; i < created; i++) r.Created("Asset");
        r.Updated("Part");
        r.Warnings.AddRange(warnings);
        return r;
    }

    [SkippableFact]
    public async Task Legacy_imports_listed_checks_not()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        await AddAsync(org.Tenant, LegacyJobKind.Check, LegacyJobStatus.Done, "Owner Person", now.AddHours(-5), Report(3));
        await AddAsync(org.Tenant, LegacyJobKind.Import, LegacyJobStatus.Failed, "Owner Person", now.AddHours(-4), null);
        await AddAsync(org.Tenant, LegacyJobKind.Import, LegacyJobStatus.Done, "Sam Support", now.AddHours(-3), Report(2, "Part P-1 had no unit"));
        await AddAsync(org.Tenant, LegacyJobKind.Import, LegacyJobStatus.Stopped, "Sam Support", now.AddHours(-2), null);
        await AddAsync(org.Tenant, LegacyJobKind.Import, LegacyJobStatus.Running, "Sam Support", now.AddHours(-1), null);
        await AddAsync(other.Tenant, LegacyJobKind.Import, LegacyJobStatus.Done, "Elsewhere", now, Report(9));

        var list = (await Ok(await org.Admin.GetAsync("/api/import/legacy"))).GetProperty("jobs").EnumerateArray().ToList();

        Assert.Equal(["Stopped", "Done", "Failed"], list.Select(j => j.GetProperty("status").GetString()));
        Assert.All(list, j => Assert.NotEqual("Elsewhere", j.GetProperty("startedBy").GetString()));
        var done = list[1];
        Assert.Equal("CWorks (Sam Support)", done.GetProperty("startedBy").GetString());
        Assert.Equal(2, done.GetProperty("counts").GetProperty("Asset").GetProperty("created").GetInt32());
        Assert.Equal(1, done.GetProperty("counts").GetProperty("Part").GetProperty("updated").GetInt32());
        Assert.Equal(["Part P-1 had no unit"], done.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        Assert.Equal(1, done.GetProperty("warningCount").GetInt32());
        Assert.Empty(list[2].GetProperty("counts").EnumerateObject());
        Assert.Empty(list[2].GetProperty("warnings").EnumerateArray());
    }

    [SkippableFact]
    public async Task Legacy_imports_are_not_shown_to_a_site_limited_administrator()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await AddAsync(org.Tenant, LegacyJobKind.Import, LegacyJobStatus.Done, "Sam Support", DateTimeOffset.UtcNow, Report(2, "Asset A-7 at another site"));
        var limited = await UserAsync(fx, org.Admin, "Administrator", [org.Site]);

        Assert.Single((await Ok(await org.Admin.GetAsync("/api/import/legacy"))).GetProperty("jobs").EnumerateArray());
        Assert.Empty((await Ok(await limited.Client.GetAsync("/api/import/legacy"))).GetProperty("jobs").EnumerateArray());
    }

    [SkippableFact]
    public async Task Legacy_imports_need_the_settings_permission()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");

        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Factory!.CreateClient().GetAsync("/api/import/legacy")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.GetAsync("/api/import/legacy")).StatusCode);
    }
}
