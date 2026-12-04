using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.36.0: "dashboards.manage" and "bulletin.manage" go to Maintenance Manager (new and existing organizations); keys read the new areas but never change them.</summary>
public class DashboardPermissionTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string[] DefaultsOf(string role) => TenantProvisioning.DefaultRoles.First(r => r.Name == role).Permissions;
    private static readonly string[] Codes = [Permissions.DashboardsManage, Permissions.BulletinManage];

    [Fact]
    public void Both_codes_are_listed_in_the_Dashboards_group()
    {
        Assert.Equal("dashboards.manage", Permissions.DashboardsManage);
        Assert.Equal("bulletin.manage", Permissions.BulletinManage);
        var listed = Permissions.All.Where(p => Codes.Contains(p.Code)).ToList();
        Assert.Equal(2, listed.Count);
        Assert.All(listed, p => Assert.Equal("Dashboards", p.Group));
        Assert.Equal(Permissions.All.Count, Permissions.All.Select(p => p.Code).Distinct().Count());
    }

    [Fact]
    public void Maintenance_Manager_defaults_have_them_and_Technician_does_not()
    {
        foreach (var code in Codes)
        {
            Assert.Contains(code, DefaultsOf("Maintenance Manager"));
            Assert.Contains(code, DefaultsOf("Administrator"));
            Assert.DoesNotContain(code, DefaultsOf("Technician"));
            Assert.DoesNotContain(code, DefaultsOf("Viewer"));
            Assert.DoesNotContain(code, DefaultsOf("Requester"));
        }
    }

    [SkippableFact]
    public async Task New_organization_roles_have_them()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var roles = (await Ok(await org.Admin.GetAsync("/api/roles"))).EnumerateArray().ToList();
        string[] PermsOf(string name) => roles.First(r => r.GetProperty("name").GetString() == name).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToArray();
        foreach (var code in Codes)
        {
            Assert.Contains(code, PermsOf("Maintenance Manager"));
            Assert.DoesNotContain(code, PermsOf("Technician"));
        }
        var listed = (await Ok(await org.Admin.GetAsync("/api/roles/permissions"))).EnumerateArray().Select(p => p.GetProperty("code").GetString()).ToList();
        Assert.All(Codes, c => Assert.Contains(c, listed));
    }

    [SkippableFact]
    public async Task Append_sql_adds_both_once_to_the_role_named_Maintenance_Manager()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tenant = org.Tenant;
        await DbAsync(fx, async db =>
        {
            foreach (var r in await db.Roles.IgnoreQueryFilters().Where(r => r.TenantId == tenant && (r.Name == "Maintenance Manager" || r.Name == "Technician")).ToListAsync())
                r.Permissions = [.. r.Permissions.Where(p => !Codes.Contains(p))];
            db.Roles.Add(new Role { TenantId = tenant, Name = "Maintenance Manager (copy)", Permissions = [Permissions.ReportsView] });
            db.Roles.Add(new Role { TenantId = tenant, Name = "Store", Permissions = [Permissions.AssetsView] });
            await db.SaveChangesAsync();
            return 0;
        });

        for (var i = 0; i < 2; i++) await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(DashboardPermissions.AppendSql));

        var roles = await DbAsync(fx, db => db.Roles.IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == tenant).ToListAsync());
        foreach (var code in Codes) Assert.Equal(1, roles.First(r => r.Name == "Maintenance Manager").Permissions.Count(p => p == code));
        // Only the exact name: a renamed or custom role gets nothing, and Technician stays without them.
        Assert.Equal([Permissions.ReportsView], roles.First(r => r.Name == "Maintenance Manager (copy)").Permissions);
        Assert.Equal([Permissions.AssetsView], roles.First(r => r.Name == "Store").Permissions);
        Assert.DoesNotContain(roles.First(r => r.Name == "Technician").Permissions, p => Codes.Contains(p));
    }

    [Theory]
    [InlineData("GET", "/api/saved-reports", false)]
    [InlineData("GET", "/api/saved-reports/abc/run", false)]
    [InlineData("POST", "/api/saved-reports", true)]
    [InlineData("PUT", "/api/saved-reports/abc", true)]
    [InlineData("DELETE", "/api/saved-reports/abc", true)]
    [InlineData("GET", "/api/dashboards", false)]
    [InlineData("POST", "/api/dashboards", true)]
    [InlineData("DELETE", "/api/dashboards/abc", true)]
    [InlineData("GET", "/api/bulletin", false)]
    [InlineData("POST", "/api/bulletin", true)]
    [InlineData("PUT", "/api/bulletin/abc", true)]
    [InlineData("GET", "/api/report-schedules", true)]
    [InlineData("POST", "/api/report-schedules", true)]
    public void Keys_read_saved_reports_dashboards_and_the_bulletin_but_never_touch_schedules(string method, string path, bool blocked) =>
        Assert.Equal(blocked, ApiKeyRules.Blocked(method, new PathString(path)));
}
