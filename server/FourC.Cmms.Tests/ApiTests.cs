using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FourC.Cmms.Tests;

/// <summary>Spins up the real API against a throwaway SQL Server database (CMMS_TEST_SQL = server connection string).</summary>
public class ApiFixture : IAsyncLifetime
{
    public WebApplicationFactory<Program>? Factory { get; private set; }
    private string? _db;
    private string? _server;
    public bool Enabled => Factory is not null;
    /// <summary>The master key every test host runs with: fake, 40 characters.</summary>
    public const string TestMasterKey = "test-only-master-key-not-a-secret-0123456789";
    /// <summary>The key recovery-code hashes are made with in this host.</summary>
    public byte[] RecoveryKey => Factory!.Services.GetRequiredService<FourC.Cmms.Api.Infrastructure.SecurityKeys>().RecoveryCodeKey;
    /// <summary>Every e-mail the app sends in this fixture (the app's mail service is replaced by a recorder).</summary>
    public RecordingEmailSender Emails { get; } = new();
    public RecordingPushTransport Pushes { get; } = new();
    /// <summary>Claude, faked (0.15.0): tests never reach Anthropic.</summary>
    public FakeAiClient Ai { get; } = new();

    public Task InitializeAsync()
    {
        _server = Environment.GetEnvironmentVariable("CMMS_TEST_SQL");
        if (string.IsNullOrWhiteSpace(_server)) return Task.CompletedTask;
        _db = $"CmmsTest_{Guid.NewGuid():N}";
        var cs = new SqlConnectionStringBuilder(_server) { InitialCatalog = _db }.ConnectionString;
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Import:PollMilliseconds", "200"); // background imports (0.26.0) are picked up at once in tests
            b.UseSetting("Export:PollMilliseconds", "200"); // and organization exports (0.29.4), in the fixtures that turn the worker on
            // The export worker polls every 200 ms, so it is off unless a fixture needs a real build (a poller in every host starved the shared SQL server).
            b.UseSetting("Export:AutoRun", ExportWorker ? "true" : "false");
            b.UseSetting("Security:MasterKey", TestMasterKey); // a fixed, obviously fake master key (0.30.0), so recovery-code hashes are the same in every run
            b.UseSetting("Abuse:Enabled", "false"); // per-address limits (0.29.0) are off in every test but AbuseLimitTests (set before Configure, so it can turn them on)
            b.UseSetting("Auth:RequireEmailConfirmation", "false"); // sign-up waits for an e-mail link (0.29.0) only in SignUpConfirmationTests
            b.UseSetting("Email:AllowedOrganizations", "*"); // sign-up is open in tests; the operator allows every organization (set before Configure, so a fixture can narrow it)
            b.UseSetting("Platform:JobsAutoRun", "false"); // the platform jobs (0.29.0: unconfirmed sign-ups, backups) run only when a test calls them
            b.UseSetting("Deletion:AutoRun", "false"); // client deletions (0.29.7) finish when a test runs ClientDeletionWorker.RunOnceAsync
            b.UseSetting("Import:SchedulerAutoRun", "false"); // 4CSQL checks and imports (0.29.7) start when a test runs LegacyImportScheduler.RunOnceAsync
            b.UseSetting("CodeCheck:AutoRun", "false"); // past code check runs (0.31.0) are done when a test runs CodeCheckRunWorker.RunNextAsync
            b.UseSetting("Nameplate:AutoRun", "false"); // nameplate readings (0.32.0) are read when a test runs NameplateReadingWorker.RunNextAsync
            b.UseSetting("Fmea:AutoRun", "false"); // FMEA proposals (0.39.0) are made when a test runs FmeaProposalWorker.RunNextAsync
            // Public sign-up has been closed by default since 0.29.4 (CWorks creates every organization); the tests create theirs through it,
            // so it is open here (set before Configure, so a fixture can close it again).
            if (OpenSignUp) b.UseSetting("Auth:AllowRegistration", "true");
            Configure(b);
            b.UseSetting("ConnectionStrings:Cmms", cs);
            b.UseSetting("Storage:Path", Path.Combine(Path.GetTempPath(), _db));
            b.UseSetting("Import:LocalDir", Path.Combine(Path.GetTempPath(), _db, "imports")); // uploaded 4CSQL backups (0.29.7) when no imports bucket is set
            // E-mail is "set up" (so it gets queued); tests send the queue themselves with EmailSenderService.RunOnceAsync.
            b.UseSetting("Email:Provider", "Smtp");
            b.UseSetting("Email:From", "noreply@cmms.test");
            b.UseSetting("Email:AutoSend", "false");
            b.UseSetting("App:PublicUrl", "https://cmms.test");
            b.UseSetting("Email:OverdueAutoRun", "false"); // tests run the overdue pass themselves
            b.UseSetting("Contracts:AutoRun", "false"); // and the contract renewal and alert pass
            b.UseSetting("Permits:SweepAutoRun", "false"); // and the permit expiry sweep (0.40.0)
            b.UseSetting("Reminders:AutoRun", "false"); // and the qualification reminders and overdue tool notices (0.41.0)
            b.UseSetting("Push:ServiceAccountJson", "{\"project_id\":\"cmx-test\"}"); // push "set up"; the transport is a recorder
            b.UseSetting("Push:AutoSend", "false");
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<FourC.Cmms.Api.Infrastructure.IEmailSender>(); s.AddSingleton<FourC.Cmms.Api.Infrastructure.IEmailSender>(Emails);
                s.RemoveAll<FourC.Cmms.Api.Features.IPushTransport>(); s.AddSingleton<FourC.Cmms.Api.Features.IPushTransport>(Pushes);
                s.RemoveAll<FourC.Cmms.Api.Features.Ai.IAiClient>(); s.AddSingleton<FourC.Cmms.Api.Features.Ai.IAiClient>(Ai);
            });
        });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (Factory is null) return;
        await Factory.DisposeAsync();
        SqlConnection.ClearAllPools();
        // Dropping the class's own database is clean-up (0.29.2): on a slow server (CI under load) it is retried with longer waits,
        // and a database that still can't be dropped is left behind with a warning instead of failing a run whose tests all passed.
        var cs = new SqlConnectionStringBuilder(_server) { ConnectTimeout = 60 }.ConnectionString;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var c = new SqlConnection(cs);
                await c.OpenAsync();
                await using var cmd = new SqlCommand(
                    $"IF DB_ID(N'{_db}') IS NOT NULL BEGIN ALTER DATABASE [{_db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_db}]; END", c)
                    { CommandTimeout = 120 };
                await cmd.ExecuteNonQueryAsync();
                return;
            }
            catch (SqlException) when (attempt < 3)
            {
                SqlConnection.ClearAllPools();
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt));
            }
            catch (SqlException e)
            {
                Console.Error.WriteLine($"Test database {_db} was left behind after 3 tries: {e.Message}");
                return;
            }
        }
    }

    public HttpClient Client() => Factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

    /// <summary>Whether sign-up is open here; a fixture that tests the default (closed) returns false and the setting is never given.</summary>
    protected virtual bool OpenSignUp => true;

    /// <summary>Whether the background export worker runs here; only the classes that wait for a real export build turn it on.</summary>
    protected virtual bool ExportWorker => false;

    /// <summary>Settings a test class needs on top of these (its own fixture type derives from this one).</summary>
    protected virtual void Configure(IWebHostBuilder b) { }
}

/// <summary>Background imports driven by the test itself (0.26.0): the worker's loop is off; tests call it.</summary>
public sealed class ManualImportFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b) => b.UseSetting("Import:RunInBackground", "false");
}

public class ApiTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<HttpClient> NewTenantAsync(string org)
    {
        var c = fx.Client();
        var r = await c.PostAsJsonAsync("/api/auth/register", new { organizationName = org, fullName = "Admin", email = $"{Guid.NewGuid():N}@test.local", password = "Passw0rd!x" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return c;
    }

    private static async Task<JsonElement> Json200(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<Guid> CreateSiteAsync(HttpClient c, string code) =>
        (await Json200(await c.PostAsJsonAsync("/api/sites", new { code, name = $"Site {code}", isActive = true }))).GetProperty("id").GetGuid();

    private static async Task<Guid> CreateLocationAsync(HttpClient c, Guid site, Guid? parent, string code) =>
        (await Json200(await c.PostAsJsonAsync("/api/locations", new { siteId = site, parentId = parent, code, name = code, type = "Room", criticality = "Medium", isActive = true }))).GetProperty("id").GetGuid();

    private static async Task<JsonElement> CreateAssetAsync(HttpClient c, Guid site, Guid? loc, string? number = null) =>
        await Json200(await c.PostAsJsonAsync("/api/assets", new { assetNumber = number, name = "Pump", siteId = site, locationId = loc, status = "Active", criticality = "High", warrantyType = "None" }));

    [SkippableFact]
    public async Task Tenants_cannot_see_each_others_data()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var a = await NewTenantAsync("Tenant A");
        var b = await NewTenantAsync("Tenant B");
        var site = await CreateSiteAsync(a, "A1");
        var asset = await CreateAssetAsync(a, site, null);
        var id = asset.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/api/assets/{id}")).StatusCode);
        Assert.Equal(0, (await Json200(await b.GetAsync("/api/assets"))).GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await b.PutAsJsonAsync($"/api/sites/{site}", new { code = "X", name = "Hijack", isActive = true })).StatusCode);
        // Same codes are allowed in different tenants.
        await CreateSiteAsync(b, "A1");
    }

    [SkippableFact]
    public async Task Anonymous_and_unprivileged_requests_are_rejected()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Client().GetAsync("/api/assets")).StatusCode);
        var admin = await NewTenantAsync("Perm Co");
        var roles = await Json200(await admin.GetAsync("/api/roles"));
        var viewer = roles.EnumerateArray().First(r => r.GetProperty("name").GetString() == "Viewer").GetProperty("id").GetGuid();
        var email = $"{Guid.NewGuid():N}@test.local";
        await Json200(await admin.PostAsJsonAsync("/api/users", new { fullName = "Viewer", email, isActive = true, roleIds = new[] { viewer }, password = "Passw0rd!v" }));
        var v = fx.Client();
        await Json200(await v.PostAsJsonAsync("/api/auth/login", new { email, password = "Passw0rd!v", rememberMe = false }));
        Assert.Equal(HttpStatusCode.OK, (await v.GetAsync("/api/assets")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await v.PostAsJsonAsync("/api/sites", new { code = "V", name = "V" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await v.GetAsync("/api/users")).StatusCode);
    }

    [SkippableFact]
    public async Task Moving_a_location_rewrites_the_subtree_and_blocks_cycles()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var c = await NewTenantAsync("Tree Co");
        var site = await CreateSiteAsync(c, "S");
        var building = await CreateLocationAsync(c, site, null, "B1");
        var floor = await CreateLocationAsync(c, site, building, "F1");
        var room = await CreateLocationAsync(c, site, floor, "R1");
        var other = await CreateLocationAsync(c, site, null, "B2");
        await CreateAssetAsync(c, site, room);

        var b = await Json200(await c.GetAsync($"/api/locations/{building}"));
        var cycle = await c.PutAsJsonAsync($"/api/locations/{building}", new { siteId = site, parentId = room, code = "B1", name = "B1", type = "Building", criticality = "Medium", isActive = true, rowVersion = b.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.BadRequest, cycle.StatusCode);

        var f = await Json200(await c.GetAsync($"/api/locations/{floor}"));
        await Json200(await c.PutAsJsonAsync($"/api/locations/{floor}", new { siteId = site, parentId = other, code = "F1", name = "F1", type = "Floor", criticality = "Medium", isActive = true, rowVersion = f.GetProperty("rowVersion").GetString() }));
        var r = await Json200(await c.GetAsync($"/api/locations/{room}"));
        Assert.Equal(["B2", "F1"], r.GetProperty("ancestors").EnumerateArray().Select(x => x.GetProperty("code").GetString()!).ToArray());
        Assert.Equal(1, (await Json200(await c.GetAsync($"/api/locations/{other}"))).GetProperty("subtreeAssetCount").GetInt32());
        Assert.Equal(0, (await Json200(await c.GetAsync($"/api/locations/{building}"))).GetProperty("subtreeAssetCount").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.DeleteAsync($"/api/locations/{other}")).StatusCode);
    }

    [SkippableFact]
    public async Task Asset_numbers_skip_past_manual_numbers_and_edits_detect_conflicts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var c = await NewTenantAsync("Numbers Co");
        var site = await CreateSiteAsync(c, "N");
        await CreateAssetAsync(c, site, null, "AST-00001");
        await CreateAssetAsync(c, site, null, "AST-00002");
        var auto = await CreateAssetAsync(c, site, null);
        Assert.Equal("AST-00003", auto.GetProperty("assetNumber").GetString());

        var id = auto.GetProperty("id").GetGuid();
        var detail = await Json200(await c.GetAsync($"/api/assets/{id}"));
        var version = detail.GetProperty("rowVersion").GetString();
        object Body(string name) => new { assetNumber = "AST-00003", name, siteId = site, status = "Active", criticality = "Low", warrantyType = "None", rowVersion = version };
        await Json200(await c.PutAsJsonAsync($"/api/assets/{id}", Body("First edit")));
        Assert.Equal(HttpStatusCode.Conflict, (await c.PutAsJsonAsync($"/api/assets/{id}", Body("Stale edit"))).StatusCode);

        var history = await Json200(await c.GetAsync($"/api/audit?entityType=Asset&entityId={id}"));
        Assert.Contains(history.EnumerateArray(), h => h.GetProperty("action").GetString() == "Updated" && h.GetProperty("changes").GetString()!.Contains("First edit"));
    }
}
