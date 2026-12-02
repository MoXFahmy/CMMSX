using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Platform;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// A tab that belongs to another sign-in (0.30.1, spec §10, ruling R22): the client app says which visit it loaded (<c>X-Expected-Visit</c>: the
/// visit's id, or <c>none</c>), and a request whose sign-in is now another is refused with 409 <c>visit-changed</c> before anything runs, so
/// an old tab never saves into the wrong organization. No header, anonymous requests and the console pass untouched.
/// </summary>
public class SupportVisitGuardTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Expected = "X-Expected-Visit";
    private const string ExpectedUser = FourC.Cmms.Api.Features.Support.SupportVisitGuard.ExpectedUserHeader;

    private static Task<HttpResponseMessage> OpenAsync(HttpClient console, Guid client) =>
        console.PostAsJsonAsync($"/api/operator/clients/{client}/open", new { reason = (string?)null });

    private static async Task<HttpClient> ConsoleAsync(ApiFixture f) => await SignedInAsync(f, await OperatorAsync(f, OperatorRole.Owner));

    private static Task<Guid> OpenVisitAsync(ApiFixture f, Guid tenant) =>
        DbAsync(f, db => db.SupportVisits.IgnoreQueryFilters().Where(v => v.TenantId == tenant && v.EndedAt == null).Select(v => v.Id).SingleAsync());

    /// <summary>A request the client app would send: a new asset (a change), with the header when one is given.</summary>
    private static Task<HttpResponseMessage> CreateAsync(HttpClient c, Loop.Org org, string name, string? expected, string? user = null)
    {
        var m = new HttpRequestMessage(HttpMethod.Post, "/api/assets")
        {
            Content = JsonContent.Create(new { name, siteId = org.Site, locationId = org.Location, status = "Active", criticality = "High", warrantyType = "None" }),
        };
        if (expected is not null) m.Headers.TryAddWithoutValidation(Expected, expected);
        if (user is not null) m.Headers.TryAddWithoutValidation(ExpectedUser, user);
        return c.SendAsync(m);
    }

    private static Task<HttpResponseMessage> GetAsync(HttpClient c, string path, string? expected, string? user = null)
    {
        var m = new HttpRequestMessage(HttpMethod.Get, path);
        if (expected is not null) m.Headers.TryAddWithoutValidation(Expected, expected);
        if (user is not null) m.Headers.TryAddWithoutValidation(ExpectedUser, user);
        return c.SendAsync(m);
    }

    /// <summary>The person id the cookie of <paramref name="c"/> answers for, as the client app reads it from /auth/me.</summary>
    private static async Task<string> MeAsync(HttpClient c) =>
        (await Ok(await c.GetAsync("/api/auth/me"))).GetProperty("user").GetProperty("id").GetGuid().ToString();

    private static Task<int> AssetsNamedAsync(ApiFixture f, Guid tenant, string name) =>
        DbAsync(f, db => db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == tenant && a.Name == name));

    private static async Task Refused(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.Conflict, $"expected 409, got {(int)r.StatusCode}: {body}");
        var problem = JsonDocument.Parse(body).RootElement;
        Assert.Equal("visit-changed", problem.GetProperty("code").GetString());
        Assert.Equal("This tab belongs to another sign-in. It will reload.", problem.GetProperty("title").GetString());
    }

    [SkippableFact]
    public async Task A_visit_tab_that_expected_no_visit_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx);
        await Ok(await OpenAsync(c, org.Tenant));

        await Refused(await CreateAsync(c, org, "Pump from an ordinary tab", "none"));
        Assert.Equal(0, await AssetsNamedAsync(fx, org.Tenant, "Pump from an ordinary tab"));
        // A value that is neither "none" nor an id can't be this visit either.
        await Refused(await CreateAsync(c, org, "Pump with a broken header", "not-a-visit"));
        Assert.Equal(0, await AssetsNamedAsync(fx, org.Tenant, "Pump with a broken header"));
    }

    [SkippableFact]
    public async Task The_visits_own_id_passes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx);
        await Ok(await OpenAsync(c, org.Tenant));
        var visit = await OpenVisitAsync(fx, org.Tenant);

        await Ok(await CreateAsync(c, org, "Pump in this visit", visit.ToString()));
        await Ok(await GetAsync(c, "/api/auth/me", visit.ToString()));

        Assert.Equal(1, await AssetsNamedAsync(fx, org.Tenant, "Pump in this visit"));
    }

    [SkippableFact]
    public async Task An_ordinary_tab_that_expected_a_visit_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx);
        await Ok(await OpenAsync(c, other.Tenant));
        var visit = await OpenVisitAsync(fx, other.Tenant);

        await Refused(await CreateAsync(org.Admin, org, "Pump from a visit tab", visit.ToString()));
        await Refused(await CreateAsync(org.Admin, org, "Pump from a visit tab", Guid.NewGuid().ToString()));
        await Refused(await CreateAsync(org.Admin, org, "Pump from a visit tab", "garbage"));
        Assert.Equal(0, await AssetsNamedAsync(fx, org.Tenant, "Pump from a visit tab"));

        await Ok(await CreateAsync(org.Admin, org, "Pump from my own tab", "none"));
        Assert.Equal(1, await AssetsNamedAsync(fx, org.Tenant, "Pump from my own tab"));
    }

    [SkippableFact]
    public async Task No_header_passes_for_both()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx);
        await Ok(await OpenAsync(c, org.Tenant));

        await Ok(await CreateAsync(c, org, "Pump before me loaded (visit)", null));
        await Ok(await CreateAsync(org.Admin, org, "Pump before me loaded (person)", null));
        // No visit header and no user header: nothing to compare. (The user header alone is checked: see Empty_or_garbage_user_header.)
        await Ok(await CreateAsync(org.Admin, org, "Pump before me loaded (neither)", null, null));
        // Anyone not signed in passes too, whatever the header says.
        await Ok(await GetAsync(fx.Client(), "/api/health", "garbage"));

        Assert.Equal(1, await AssetsNamedAsync(fx, org.Tenant, "Pump before me loaded (visit)"));
        Assert.Equal(1, await AssetsNamedAsync(fx, org.Tenant, "Pump before me loaded (person)"));
        Assert.Equal(1, await AssetsNamedAsync(fx, org.Tenant, "Pump before me loaded (neither)"));
    }

    [SkippableFact]
    public async Task A_tab_of_the_first_client_is_refused_after_opening_another()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var a = await OrgAsync(fx, emailOn: false);
        var b = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx);
        await Ok(await OpenAsync(c, a.Tenant));
        var first = await OpenVisitAsync(fx, a.Tenant);
        await Ok(await OpenAsync(c, b.Tenant));
        var second = await OpenVisitAsync(fx, b.Tenant);

        // The old tab still shows A and sends A's visit: the cookie is B's now, so nothing runs in B.
        await Refused(await CreateAsync(c, b, "Pump meant for A", first.ToString()));
        await Refused(await GetAsync(c, "/api/auth/me", first.ToString()));
        Assert.Equal(0, await AssetsNamedAsync(fx, b.Tenant, "Pump meant for A"));
        Assert.Equal(0, await AssetsNamedAsync(fx, a.Tenant, "Pump meant for A"));

        await Ok(await CreateAsync(c, b, "Pump meant for B", second.ToString()));
        Assert.Equal(1, await AssetsNamedAsync(fx, b.Tenant, "Pump meant for B"));
    }

    [SkippableFact]
    public async Task The_console_is_not_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx);
        await Ok(await OpenAsync(c, org.Tenant));

        // The console's own requests carry the client cookie too (one browser), but never answer for a tab of the client app.
        foreach (var header in new[] { "none", Guid.NewGuid().ToString(), "garbage" })
            await Ok(await GetAsync(c, $"/api/operator/clients/{org.Tenant}", header, Guid.NewGuid().ToString()));
        var m = new HttpRequestMessage(HttpMethod.Post, $"/api/operator/clients/{org.Tenant}/open") { Content = JsonContent.Create(new { reason = (string?)null }) };
        m.Headers.TryAddWithoutValidation(Expected, "none");
        m.Headers.TryAddWithoutValidation(ExpectedUser, Guid.NewGuid().ToString());
        await Ok(await c.SendAsync(m));
    }

    [SkippableFact]
    public async Task Another_persons_tab_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await UserAsync(fx, org.Admin, "Technician");

        await Refused(await CreateAsync(org.Admin, org, "Pump from another person's tab", "none", other.Id.ToString()));
        await Refused(await GetAsync(org.Admin, "/api/auth/me", "none", other.Id.ToString()));
        Assert.Equal(0, await AssetsNamedAsync(fx, org.Tenant, "Pump from another person's tab"));

        // The technician view's own request shape: the person alone, no visit header.
        await Refused(await GetAsync(org.Admin, "/api/auth/me", null, other.Id.ToString()));
        await Ok(await GetAsync(org.Admin, "/api/auth/me", null, org.AdminId.ToString()));
    }

    [SkippableFact]
    public async Task The_persons_own_id_passes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        await Ok(await CreateAsync(org.Admin, org, "Pump from my own tab (person)", "none", org.AdminId.ToString()));
        // Compared as text, whatever the case.
        await Ok(await GetAsync(org.Admin, "/api/auth/me", "none", org.AdminId.ToString().ToUpperInvariant()));
        Assert.Equal(1, await AssetsNamedAsync(fx, org.Tenant, "Pump from my own tab (person)"));
    }

    [SkippableFact]
    public async Task Same_person_new_session_passes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var user = await UserAsync(fx, org.Admin, "Technician");
        // The same person signs in again (another tab): a new session and cookie, the same person.
        var again = fx.Client();
        await Ok(await again.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = Password, rememberMe = false }));
        var id = await MeAsync(again);
        Assert.Equal(user.Id.ToString(), id, ignoreCase: true);

        // The first tab still names the person, not the session: nothing reloads.
        await Ok(await GetAsync(user.Client, "/api/auth/me", "none", id));
        await Ok(await GetAsync(again, "/api/auth/me", "none", id));
    }

    [SkippableFact]
    public async Task Empty_or_garbage_user_header()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        await Ok(await CreateAsync(org.Admin, org, "Pump with an empty user header", "none", ""));
        Assert.Equal(1, await AssetsNamedAsync(fx, org.Tenant, "Pump with an empty user header"));
        await Refused(await CreateAsync(org.Admin, org, "Pump with a garbage user header", "none", "not-a-guid"));
        Assert.Equal(0, await AssetsNamedAsync(fx, org.Tenant, "Pump with a garbage user header"));
    }

    [SkippableFact]
    public async Task Both_headers_are_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await UserAsync(fx, org.Admin, "Technician");
        var me = org.AdminId.ToString();

        await Refused(await GetAsync(org.Admin, "/api/auth/me", "none", other.Id.ToString())); // right visit, wrong person
        await Refused(await GetAsync(org.Admin, "/api/auth/me", Guid.NewGuid().ToString(), me)); // right person, wrong visit
        await Ok(await GetAsync(org.Admin, "/api/auth/me", "none", me));
    }

    [SkippableFact]
    public async Task A_visit_names_the_support_account()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        var c = await SignedInAsync(fx, op);
        await Ok(await OpenAsync(c, org.Tenant));
        var visit = (await OpenVisitAsync(fx, org.Tenant)).ToString();
        var support = await MeAsync(c); // the hidden support account the visit signs in as
        var consoleId = op.Id.ToString();

        await Ok(await GetAsync(c, "/api/auth/me", visit, support));
        await Refused(await GetAsync(c, "/api/auth/me", visit, consoleId));
    }
}
