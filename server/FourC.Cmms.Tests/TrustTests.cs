using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using Microsoft.AspNetCore.Hosting;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>A host with the trust page published and a security contact set (the owner's two settings, 0.30.0).</summary>
public sealed class TrustPublishedFixture : ApiFixture
{
    internal const string Contact = "security-team@trust-test.example";
    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Trust:Published", "true");
        b.UseSetting("Trust:SecurityContact", Contact);
    }
}

/// <summary>A contact is set but the page is not published (D9): security.txt answers, without a line pointing at the hidden page.</summary>
public sealed class TrustContactOnlyFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b) => b.UseSetting("Trust:SecurityContact", "https://security.trust-test.example/report");
}

public class TrustContactOnlyTests(TrustContactOnlyFixture fx) : IClassFixture<TrustContactOnlyFixture>
{
    [SkippableFact]
    public async Task Security_txt_has_no_policy_line_while_the_page_is_hidden()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var text = await (await fx.Client().GetAsync("/.well-known/security.txt")).Content.ReadAsStringAsync();
        Assert.Contains("Contact: https://security.trust-test.example/report", text);
        Assert.Contains("Canonical: https://cmms.test/.well-known/security.txt", text);
        Assert.DoesNotContain("Policy:", text);
    }
}

/// <summary>Which contacts count (no host needed).</summary>
public class TrustContactTests
{
    [Theory]
    [InlineData("team@trust-test.example", "mailto:team@trust-test.example")]
    [InlineData("  team@trust-test.example ", "mailto:team@trust-test.example")]
    [InlineData("mailto:team@trust-test.example", "mailto:team@trust-test.example")]
    [InlineData("MAILTO:team@trust-test.example", "MAILTO:team@trust-test.example")]
    [InlineData("https://security.trust-test.example/report", "https://security.trust-test.example/report")]
    [InlineData("tel:+20 100", null)]
    [InlineData("tel:+20100000000", "tel:+20100000000")]
    public void A_usable_contact_becomes_a_link(string raw, string? expected) => Assert.Equal(expected, TrustEndpoints.ContactUri(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://insecure.trust-test.example")]
    [InlineData("ftp://x.example/a")]
    [InlineData("team@trust-test.example\nPolicy: https://evil.example")]
    [InlineData("team@trust\u0007test.example")]
    [InlineData("two words@trust-test.example")]
    [InlineData("not a contact")]
    public void Anything_else_is_no_contact(string? raw) => Assert.Null(TrustEndpoints.ContactUri(raw));

    [Fact]
    public void An_existing_mailto_is_not_doubled() => Assert.DoesNotContain("mailto:mailto:", TrustEndpoints.ContactUri("mailto:team@trust-test.example"));
}

/// <summary>The public trust page's two facts and /.well-known/security.txt (0.30.0). Nothing is set up: the page is hidden and there is no contact (D9, D10).</summary>
public class TrustTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [SkippableFact]
    public async Task Trust_info_is_anonymous()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await fx.Client().GetAsync("/api/trust/info");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("no-store", r.Headers.CacheControl?.ToString());
        var info = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(JsonValueKind.Null, info.GetProperty("securityContact").ValueKind);
    }

    [SkippableFact]
    public async Task Trust_page_unpublished_by_default()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var info = await Ok(await fx.Client().GetAsync("/api/trust/info"));
        Assert.False(info.GetProperty("published").GetBoolean());
    }

    [SkippableFact]
    public async Task Security_txt_404_without_contact()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client().GetAsync("/.well-known/security.txt")).StatusCode);
    }

    [SkippableFact]
    public async Task Verify_works_while_the_page_is_unpublished()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        // A code nobody holds: the server's own "not found", not a "page is hidden" refusal (R59).
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client().GetAsync($"/api/trust/verify?code={FourC.Cmms.Api.Infrastructure.VerificationCodes.New()}")).StatusCode);
    }
}

public class TrustPublishedTests(TrustPublishedFixture fx) : IClassFixture<TrustPublishedFixture>
{
    [SkippableFact]
    public async Task Trust_info_carries_published_and_the_contact()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var info = await Ok(await fx.Client().GetAsync("/api/trust/info"));
        Assert.True(info.GetProperty("published").GetBoolean());
        Assert.Equal(TrustPublishedFixture.Contact, info.GetProperty("securityContact").GetString());
    }

    [SkippableFact]
    public async Task Security_txt_lists_contact_and_expiry()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var r = await fx.Client().GetAsync("/.well-known/security.txt");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/plain", r.Content.Headers.ContentType?.MediaType);
        var lines = (await r.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains($"Contact: mailto:{TrustPublishedFixture.Contact}", lines);
        Assert.Contains("Preferred-Languages: en, ar", lines);
        Assert.Contains("Canonical: https://cmms.test/.well-known/security.txt", lines);
        Assert.Contains("Policy: https://cmms.test/trust", lines); // the page is published in this host
        var expires = lines.Single(l => l.StartsWith("Expires: ", StringComparison.Ordinal))["Expires: ".Length..];
        Assert.EndsWith("Z", expires);
        var at = DateTimeOffset.Parse(expires, CultureInfo.InvariantCulture);
        Assert.InRange((at - DateTimeOffset.UtcNow).TotalDays, 364.9, 365.1);
    }
}
