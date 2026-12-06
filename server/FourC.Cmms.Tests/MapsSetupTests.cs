using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FourC.Cmms.Api.Features.Maps;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Configuration;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>A host with a map style (0.42.0): maps are available on this server (organizations still switch them on).</summary>
public sealed class MapsFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Maps:StyleUrl", MapsSetupTests.Liberty);
        b.UseSetting("Maps:Hosts", MapsSetupTests.Hosts);
    }
}

/// <summary>The same, with the imports bucket set too: its address follows the map hosts in <c>connect-src</c>.</summary>
public sealed class MapsBucketFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Maps:StyleUrl", MapsSetupTests.Liberty);
        b.UseSetting("Maps:Hosts", MapsSetupTests.Hosts);
        b.UseSetting("Import:Bucket", "cmx-imports-test");
        b.UseSetting("Storage:Region", "eu-west-2");
    }
}

/// <summary>Map options, the policy they add to every page, the static file types and the switch helper (0.42.0); no database.</summary>
public class MapsSetupTests
{
    public const string Liberty = "https://tiles.openfreemap.org/styles/liberty";
    public const string Hosts = "https://tiles.openfreemap.org";

    /// <summary>The policy with maps available and no bucket, exactly.</summary>
    public const string WithMaps = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob: https://tiles.openfreemap.org; font-src 'self' data:; connect-src 'self' https://tiles.openfreemap.org; media-src 'self' blob:; worker-src 'self'; frame-ancestors 'none'; object-src 'none'; base-uri 'self'; form-action 'self'";

    public static string WithMapsAndBucket => WithMaps.Replace("connect-src 'self' https://tiles.openfreemap.org;", "connect-src 'self' https://tiles.openfreemap.org https://cmx-imports-test.s3.eu-west-2.amazonaws.com;");

    private static IConfiguration Config(params (string, string)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.ToDictionary(p => p.Item1, p => (string?)p.Item2)).Build();

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("", "https://nowhere.example", null)]
    [InlineData("  ", "http://bad", null)]
    [InlineData(Liberty, Hosts, null)]
    [InlineData(Liberty, "https://TILES.openfreemap.org", null)]
    [InlineData(Liberty, "https://a.example https://tiles.openfreemap.org", null)]
    [InlineData(Liberty, "http://tiles.openfreemap.org", MapOptions.BadHosts)]
    [InlineData(Liberty, "https://tiles.openfreemap.org/x", MapOptions.BadHosts)]
    [InlineData(Liberty, "https://tiles.openfreemap.org/", MapOptions.BadHosts)]
    [InlineData(Liberty, "https://*.openfreemap.org", MapOptions.BadHosts)]
    [InlineData(Liberty, "https://tiles.openfreemap.org https://*.example", MapOptions.BadHosts)]
    [InlineData(Liberty, "", MapOptions.BadHosts)]
    [InlineData(Liberty, null, MapOptions.BadHosts)]
    [InlineData("https://other.example/s", Hosts, MapOptions.BadHosts)]
    [InlineData("http://tiles.openfreemap.org/styles/liberty", Hosts, MapOptions.BadHosts)]
    [InlineData("/styles/liberty", Hosts, MapOptions.BadHosts)]
    public void Options_problem(string? style, string? hosts, string? expected) => Assert.Equal(expected, MapOptions.Problem(style, hosts));

    [Fact]
    public void Options_read_from_configuration()
    {
        var o = MapOptions.From(Config(("Maps:StyleUrl", Liberty), ("Maps:Hosts", "https://a.example   https://tiles.openfreemap.org")));
        Assert.True(o.Available);
        Assert.Equal(["https://a.example", "https://tiles.openfreemap.org"], o.HostList);
        Assert.False(MapOptions.From(Config()).Available);
        Assert.Empty(MapOptions.From(Config()).HostList);
    }

    [Fact]
    public void Policy_with_maps_is_the_specified_one()
    {
        Assert.Equal(WithMaps, SecurityHeaders.PolicyFor(Config(("Maps:StyleUrl", Liberty), ("Maps:Hosts", Hosts))));
        Assert.Equal(WithMapsAndBucket, SecurityHeaders.PolicyFor(Config(("Maps:StyleUrl", Liberty), ("Maps:Hosts", Hosts), ("Import:Bucket", "cmx-imports-test"), ("Storage:Region", "eu-west-2"))));
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, SecurityHeaders.PolicyFor(Config()));
        // Hosts without a style change nothing: maps are not set up.
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, SecurityHeaders.PolicyFor(Config(("Maps:Hosts", Hosts))));
        // The bucket alone is what it was before maps.
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy.Replace("connect-src 'self';", "connect-src 'self' https://cmx-imports-test.s3.eu-west-2.amazonaws.com;"),
            SecurityHeaders.PolicyFor(Config(("Import:Bucket", "cmx-imports-test"), ("Storage:Region", "eu-west-2"))));
    }

    [Fact]
    public void The_nonce_policy_is_not_widened_by_maps()
    {
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy.Replace("script-src 'self';", "script-src 'self' 'nonce-abc';"), SecurityHeaders.ContentSecurityPolicyWithScriptNonce("abc"));
    }

    [Fact]
    public void Glyph_files_are_served_as_protobuf_and_other_types_stay()
    {
        var ours = StaticFileTypes.Provider();
        var framework = new FileExtensionContentTypeProvider();
        Assert.True(ours.TryGetContentType("/map-glyphs/Noto Sans Regular/0-255.pbf", out var pbf));
        Assert.Equal("application/x-protobuf", pbf);
        foreach (var name in new[] { "app.js", "worker.mjs", "site.css", "index.html", "icon.svg", "font.woff2" })
        {
            Assert.True(framework.TryGetContentType(name, out var expected), name);
            Assert.True(ours.TryGetContentType(name, out var actual), name);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData("/api/map/assets", true)]
    [InlineData("/api/map", true)]
    [InlineData("/API/MAP/work", true)]
    [InlineData("/api/tech/map", true)]
    [InlineData("/api/tech/map/", true)]
    [InlineData("/api/mapping", false)]
    [InlineData("/api/tech/maps", false)]
    [InlineData("/api/tech/bundle", false)]
    [InlineData("/api/auth/me", false)]
    [InlineData("/map", false)]
    public void Only_map_answers_are_compressed(string path, bool expected) =>
        Assert.Equal(expected, MapSwitch.Compressed(new DefaultHttpContext { Request = { Path = path } }));

    [Fact]
    public void Maps_are_on_only_with_a_server_style_and_the_organizations_switch()
    {
        var withStyle = new MapOptions { StyleUrl = Liberty, Hosts = Hosts };
        var without = new MapOptions();
        var on = new TenantSettings { Maps = { On = true } };
        var off = new TenantSettings();
        Assert.True(MapSwitch.IsOn(withStyle, on));
        Assert.False(MapSwitch.IsOn(withStyle, off));
        Assert.False(MapSwitch.IsOn(without, on));
        Assert.False(MapSwitch.IsOn(without, off));
    }
}

/// <summary>The map hosts on every page, the startup check and <c>/auth/me</c>, on a host that has a style.</summary>
public class MapsHeaderTests(MapsFixture fx) : IClassFixture<MapsFixture>
{
    [SkippableFact]
    public async Task Pages_carry_the_map_hosts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var c = fx.Client();
        foreach (var path in new[] { "/", "/api/health" })
        {
            var r = await c.GetAsync(path);
            Assert.True(r.Headers.TryGetValues("Content-Security-Policy", out var v), path);
            Assert.Equal(MapsSetupTests.WithMaps, string.Join(",", v!));
        }
    }

    [SkippableFact]
    public void A_bad_host_stops_startup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var e = Record.Exception(() => fx.Factory!.WithWebHostBuilder(b => b.UseSetting("Maps:Hosts", "https://other.example")).CreateClient());
        Assert.NotNull(e);
        Assert.Contains(MapOptions.BadHosts, e!.ToString());
    }

    [SkippableFact]
    public async Task Me_carries_maps()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var me = await Ok(await org.Admin.GetAsync("/api/auth/me"));
        Assert.Equal(MapsSetupTests.Liberty, me.GetProperty("maps").GetProperty("styleUrl").GetString());
        Assert.Equal(200, me.GetProperty("tenant").GetProperty("settings").GetProperty("maps").GetProperty("checkInRadiusM").GetInt32());
    }
}

public class MapsBucketHeaderTests(MapsBucketFixture fx) : IClassFixture<MapsBucketFixture>
{
    [SkippableFact]
    public async Task The_bucket_follows_the_map_hosts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await fx.Client().GetAsync("/");
        Assert.True(r.Headers.TryGetValues("Content-Security-Policy", out var v));
        Assert.Equal(MapsSetupTests.WithMapsAndBucket, string.Join(",", v!));
        Assert.Contains("connect-src 'self' https://tiles.openfreemap.org https://cmx-imports-test.s3.eu-west-2.amazonaws.com;", MapsSetupTests.WithMapsAndBucket);
    }
}

/// <summary>A host with no style (every other test host): <c>/auth/me</c> differs only by <c>maps</c>, and nothing outside the map answers is compressed.</summary>
public class MapsOffSetupTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    /// <summary>The top-level keys of <c>/api/auth/me</c> before 0.42.0, in the order they are written.</summary>
    private static readonly string[] MeBefore = ["user", "employeeId", "tenant", "subscription", "permissions", "access", "home", "twoStep", "support", "supportVisits", "toolParts"];

    /// <summary>The keys of <c>tenant.settings</c> before 0.42.0.</summary>
    private static readonly string[] SettingsBefore =
    [
        "health", "stock", "inventory", "shipmentNumberPrefix", "monthlyExport", "security", "terminology", "terminologyArabic", "listLabels", "defaultLanguage",
        "assetNumberPrefix", "assetNumberPadding", "autoNumberAssets", "workOrderNumberPrefix", "workRequestNumberPrefix", "restartNumbersYearly",
        "requireCompletionNotes", "requireLaborToComplete", "requireAllTasksDone", "requireReadingSteps", "followUpDefault", "followUpTemplateId", "logoVersion",
        "logoContentType", "aiEnabled", "aiMonthlyLimit", "aiNameplateLimit", "aiManualLimit", "mainsFrequency", "requireFailureCodeForBreakdowns", "requiredCodes",
        "codeCheckEnabled", "autoStartWork", "autoGeneratePm", "purchaseOrderNumberPrefix", "purchaseRequestNumberPrefix", "purchaseRequestRecipientIds",
        "contractAlertRecipientIds", "defaultTaxPercent", "currency", "dateFormat", "timeZone", "emailEnabled", "disabledEmails", "emailRecipients",
        "commentRequiredFor", "pmSkipAssetStatuses", "pmNonWorkingDays", "pmNoStacking", "slaTargets", "dailyCapacityHours", "workingHours",
    ];

    private static string[] Names(JsonElement e) => e.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    [SkippableFact]
    public async Task Me_without_a_style_has_null_maps()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var me = await Ok(await org.Admin.GetAsync("/api/auth/me"));
        Assert.Equal(JsonValueKind.Null, me.GetProperty("maps").ValueKind);
    }

    [SkippableFact]
    public async Task Me_adds_only_maps()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var me = await Ok(await org.Admin.GetAsync("/api/auth/me"));
        Assert.Equal(MeBefore.Append("maps").Order(StringComparer.Ordinal), Names(me));
        Assert.Equal(SettingsBefore.Append("maps").Order(StringComparer.Ordinal), Names(me.GetProperty("tenant").GetProperty("settings")));
    }

    [SkippableFact]
    public async Task Nothing_is_compressed_outside_maps()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var tech = await UserAsync(fx, org.Admin, "Technician", siteIds: [org.Site]);
        await EmployeeAsync(org.Admin, "T1", userId: tech.Id); // the phone's bundle is for people linked to an employee record
        foreach (var (client, path) in new[] { (org.Admin, "/api/auth/me"), (tech.Client, "/api/tech/bundle") })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            var r = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Empty(r.Content.Headers.ContentEncoding);
        }
    }
}
