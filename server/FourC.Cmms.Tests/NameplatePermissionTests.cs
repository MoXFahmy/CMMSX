using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.32.0: "Record nameplates" (assets.nameplate) lets a person read nameplates and save the proposed values.</summary>
public class NameplatePermissionTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string[] DefaultsOf(string role) => TenantProvisioning.DefaultRoles.First(r => r.Name == role).Permissions;

    [SkippableFact]
    public async Task New_technician_role_has_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var roles = (await Ok(await org.Admin.GetAsync("/api/roles"))).EnumerateArray().ToList();
        foreach (var name in new[] { "Technician", "Maintenance Manager" })
        {
            var perms = roles.First(r => r.GetProperty("name").GetString() == name).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).ToList();
            Assert.Contains(Permissions.AssetsNameplate, perms);
        }
        Assert.Contains(Permissions.AssetsNameplate, Permissions.All.Select(p => p.Code));
    }

    [Fact]
    public void Technician_with_it_is_a_technician_seat()
    {
        Assert.Contains(Permissions.AssetsNameplate, DefaultsOf("Technician"));
        Assert.Equal(UserType.Technician, Seats.Classify(DefaultsOf("Technician")));
    }

    [SkippableFact]
    public async Task Append_sql_adds_once_to_existing_roles()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var tenant = org.Tenant;
        await DbAsync(fx, async db =>
        {
            foreach (var r in await db.Roles.IgnoreQueryFilters().Where(r => r.TenantId == tenant && (r.Name == "Technician" || r.Name == "Maintenance Manager")).ToListAsync())
                r.Permissions = [.. r.Permissions.Where(p => p != Permissions.AssetsNameplate)];
            db.Roles.Add(new Role { TenantId = tenant, Name = "Store", Permissions = [Permissions.AssetsView] });
            await db.SaveChangesAsync();
            return 0;
        });

        for (var i = 0; i < 2; i++) await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(NameplatePermission.AppendSql));

        var roles = await DbAsync(fx, db => db.Roles.IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == tenant).ToListAsync());
        foreach (var name in new[] { "Technician", "Maintenance Manager" })
            Assert.Equal(1, roles.First(r => r.Name == name).Permissions.Count(p => p == Permissions.AssetsNameplate));
        Assert.Equal([Permissions.AssetsView], roles.First(r => r.Name == "Store").Permissions);
    }
}
