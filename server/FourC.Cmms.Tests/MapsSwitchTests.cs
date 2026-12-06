using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>The organization's "Show maps" switch (0.42.0): on for self sign-up, off for every other way an organization is made, validated on save.</summary>
public class MapsSwitchTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string NotSetUp = "Maps aren't set up on this server.";
    private const string RadiusText = "Check-in distance must be between 50 and 2,000 m.";

    private static async Task<JsonElement> MapsOf(HttpClient c) =>
        JsonDocument.Parse(await c.GetStringAsync("/api/settings")).RootElement.GetProperty("settings").GetProperty("maps").Clone();

    [SkippableFact]
    public async Task Sign_up_turns_maps_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var maps = await MapsOf(org.Admin);
        Assert.True(maps.GetProperty("on").GetBoolean());
        Assert.False(maps.GetProperty("checkIn").GetBoolean());
        Assert.Equal(200, maps.GetProperty("checkInRadiusM").GetInt32());
    }

    [SkippableFact]
    public async Task Provisioning_defaults_to_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var tenantId = Guid.CreateVersion7();
        var email = Addr("owner");
        using var scope = fx.Factory!.Services.CreateScope();
        var opts = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>();
        await using var db = new CmmsDbContext(opts, new FixedTenantContext(tenantId, source: "Web"));
        var (tenant, _) = await TenantProvisioning.CreateAsync(db, hasher, tenantId, "Plain Co", "Admin", email, "Passw0rd!x");
        Assert.False(tenant.Settings.Maps.On);
        var stored = await DbAsync(fx, d => d.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Settings).SingleAsync());
        Assert.False(stored.Maps.On);
    }

    [SkippableFact]
    public async Task Turning_on_needs_a_server_style()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["on"] = false);
        var refused = await TestSettings.TrySetSettingsAsync(org.Admin, s => s["maps"]!["on"] = true);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains(NotSetUp, await refused.Content.ReadAsStringAsync());
        Assert.False((await MapsOf(org.Admin)).GetProperty("on").GetBoolean());
        // With maps off, the rest of the block still saves.
        await TestSettings.SetSettingsAsync(org.Admin, s => { s["maps"]!["on"] = false; s["maps"]!["checkInRadiusM"] = 300; });
        Assert.Equal(300, (await MapsOf(org.Admin)).GetProperty("checkInRadiusM").GetInt32());
    }

    [SkippableFact]
    public async Task An_organization_already_on_stays_saveable_without_a_style()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx); // on from sign-up; this server has no style
        await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["checkInRadiusM"] = 250);
        var maps = await MapsOf(org.Admin);
        Assert.True(maps.GetProperty("on").GetBoolean());
        Assert.Equal(250, maps.GetProperty("checkInRadiusM").GetInt32());
    }

    [SkippableFact]
    public async Task Radius_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        foreach (var bad in new[] { 49, 2001 })
        {
            var r = await TestSettings.TrySetSettingsAsync(org.Admin, s => s["maps"]!["checkInRadiusM"] = bad);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains(RadiusText, await r.Content.ReadAsStringAsync());
        }
        foreach (var good in new[] { 50, 2000 })
        {
            await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["checkInRadiusM"] = good);
            Assert.Equal(good, (await MapsOf(org.Admin)).GetProperty("checkInRadiusM").GetInt32());
        }
    }

    [SkippableFact]
    public async Task A_settings_body_without_maps_saves_maps_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        Assert.True((await MapsOf(org.Admin)).GetProperty("on").GetBoolean());
        // An older client that doesn't know the block: it is treated as the defaults, which are off.
        await TestSettings.SetSettingsAsync(org.Admin, s => s.Remove("maps"));
        var maps = await MapsOf(org.Admin);
        Assert.False(maps.GetProperty("on").GetBoolean());
        Assert.Equal(200, maps.GetProperty("checkInRadiusM").GetInt32());
    }
}

/// <summary>The same switch on a server that has a map style.</summary>
public class MapsSwitchOnTests(MapsFixture fx) : IClassFixture<MapsFixture>
{
    [SkippableFact]
    public async Task Turning_on_works_with_a_style()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["on"] = false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["maps"]!["on"] = true);
        var maps = JsonDocument.Parse(await org.Admin.GetStringAsync("/api/settings")).RootElement.GetProperty("settings").GetProperty("maps");
        Assert.True(maps.GetProperty("on").GetBoolean());
    }
}
