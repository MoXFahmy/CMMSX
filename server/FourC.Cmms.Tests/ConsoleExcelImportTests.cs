using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static FourC.Cmms.Tests.ImportFiles;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>The Excel workbook import started from the console for a client (0.29.7, spec 6.10): the same queue and worker, started by CWorks.</summary>
public class ConsoleExcelImportTests(ManualImportFixture fx) : IClassFixture<ManualImportFixture>
{
    private static readonly string[] Lookup = ["Code", "Name"];

    private ImportWorker Worker => fx.Factory!.Services.GetRequiredService<ImportWorker>();

    private async Task DrainAsync() { while (await Worker.RunNextAsync(default)) { } }

    private static string Base(Guid client) => $"/api/operator/clients/{client}/data-import/excel";

    private async Task<HttpClient> ConsoleAsync(OperatorRole role = OperatorRole.Owner) => await SignedInAsync(fx, await OperatorAsync(fx, role));

    private static byte[] Symptoms(params string[] codes) => Book(new Sheet("Symptoms", Lookup, codes.Select(c => new object?[] { c, $"Name of {c}" }).ToArray()));

    private static async Task<Guid> QueuedAsync(HttpClient console, Guid client, string action, byte[] file)
    {
        var r = await PostAsync(console, $"{Base(client)}/{action}", file);
        Assert.True(r.StatusCode == HttpStatusCode.Accepted, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private void ForgetGate(Guid tenant) => SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<IMemoryCache>(), tenant);

    private Task<ImportJob> JobRowAsync(Guid id) => DbAsync(fx, db => db.ImportJobs.IgnoreQueryFilters().AsNoTracking().FirstAsync(j => j.Id == id));

    [SkippableFact]
    public async Task Console_excel_import_runs_for_the_client()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await DrainAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var console = await ConsoleAsync();

        var check = await QueuedAsync(console, org.Tenant, "check", Symptoms("LEAK", "NOISE"));
        await DrainAsync();
        Assert.DoesNotContain((await Ok(await org.Admin.GetAsync("/api/symptoms"))).EnumerateArray(), s => s.GetProperty("code").GetString() == "LEAK");
        var checked_ = await Ok(await console.GetAsync($"{Base(org.Tenant)}/jobs/{check}"));
        Assert.Equal(("Done", false), (checked_.GetProperty("status").GetString(), checked_.GetProperty("save").GetBoolean()));

        var run = await QueuedAsync(console, org.Tenant, "run", Symptoms("LEAK", "NOISE"));
        var waiting = await Ok(await console.GetAsync($"{Base(org.Tenant)}/jobs/{run}"));
        Assert.Equal("Queued", waiting.GetProperty("status").GetString());
        await DrainAsync();

        var job = await Ok(await console.GetAsync($"{Base(org.Tenant)}/jobs/{run}"));
        Assert.Equal("Done", job.GetProperty("status").GetString());
        Assert.Equal("CWorks (Owner Person)", job.GetProperty("userName").GetString());
        Assert.Equal(2, Count(SheetOf(job.GetProperty("result"), "Symptoms"), "new"));
        var row = await JobRowAsync(run);
        Assert.Equal((org.Tenant, null, "en"), (row.TenantId, row.UserId, row.Language));
        Assert.Contains((await Ok(await org.Admin.GetAsync("/api/symptoms"))).EnumerateArray(), s => s.GetProperty("code").GetString() == "LEAK");

        var log = await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == org.Tenant).Select(e => e.Action).ToListAsync());
        Assert.Contains("ExcelCheckQueued", log);
        Assert.Contains("ExcelImportQueued", log);
    }

    [SkippableFact]
    public async Task The_template_and_the_problems_workbook_download()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await DrainAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var console = await ConsoleAsync();
        var template = await console.GetAsync($"{Base(org.Tenant)}/template");
        Assert.True(template.IsSuccessStatusCode, $"{(int)template.StatusCode}");
        Assert.NotEmpty(SpreadsheetReader.Read(new MemoryStream(await template.Content.ReadAsByteArrayAsync()), "t.xlsx").Sheets);

        var id = await QueuedAsync(console, org.Tenant, "check", Book(new Sheet("Symptoms", Lookup, ["LEAK", "Leaking"], ["BAD", null])));
        await DrainAsync();
        var r = await console.GetAsync($"{Base(org.Tenant)}/jobs/{id}/problems");
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}");
        var sheet = SpreadsheetReader.Read(new MemoryStream(await r.Content.ReadAsByteArrayAsync()), "p.xlsx").Sheets.Single(s => s.Name == "Symptoms");
        Assert.Equal("BAD", sheet.Rows[1][0]);
        // Another client's job isn't found through this client.
        var other = await OrgAsync(fx, emailOn: false);
        Assert.Equal(HttpStatusCode.NotFound, (await console.GetAsync($"{Base(other.Tenant)}/jobs/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await console.GetAsync($"{Base(other.Tenant)}/jobs/{id}/problems")).StatusCode);
    }

    [SkippableFact]
    public async Task Allowed_during_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await DrainAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow)));
        ForgetGate(org.Tenant);
        // The client's own import is closed during setup; the console's isn't.
        Assert.Equal((HttpStatusCode)423, (await PostAsync(org.Admin, "/api/import/run", Symptoms("OWN"))).StatusCode);
        var console = await ConsoleAsync();
        var id = await QueuedAsync(console, org.Tenant, "run", Symptoms("SETUP"));
        await DrainAsync();
        Assert.Equal("Done", (await Ok(await console.GetAsync($"{Base(org.Tenant)}/jobs/{id}"))).GetProperty("status").GetString());
        Assert.Contains((await Ok(await org.Admin.GetAsync("/api/symptoms"))).EnumerateArray(), s => s.GetProperty("code").GetString() == "SETUP");
    }

    [SkippableFact]
    public async Task Refused_when_read_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var console = await ConsoleAsync();
        var readOnly = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == readOnly.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.State, SubscriptionState.ReadOnly)));
        ForgetGate(readOnly.Tenant);
        var suspended = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == suspended.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false)));
        ForgetGate(suspended.Tenant);
        foreach (var org in new[] { readOnly, suspended })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await console.GetAsync($"{Base(org.Tenant)}/template")).StatusCode);
                foreach (var action in new[] { "check", "run" })
                {
                var r = await PostAsync(console, $"{Base(org.Tenant)}/{action}", Symptoms("NO"));
                Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
                Assert.Equal(LegacyImportTexts.NotWritable, JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
                }
            }
        Assert.Empty(await DbAsync(fx, db => db.ImportJobs.IgnoreQueryFilters().Where(j => j.TenantId == readOnly.Tenant || j.TenantId == suspended.Tenant).ToListAsync()));
    }

    [SkippableFact]
    public async Task Refused_for_a_shadow_client()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await DrainAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.ShadowSince, DateTimeOffset.UtcNow)));
        ForgetGate(org.Tenant);
        var console = await ConsoleAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await console.GetAsync($"{Base(org.Tenant)}/template")).StatusCode);
        foreach (var action in new[] { "check", "run" })
        {
            var r = await PostAsync(console, $"{Base(org.Tenant)}/{action}", Symptoms("NO"));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Equal(LegacyImportTexts.ShadowNoExcel, JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        }
        Assert.Empty(await DbAsync(fx, db => db.ImportJobs.IgnoreQueryFilters().Where(j => j.TenantId == org.Tenant).ToListAsync()));
    }

    [SkippableFact]
    public async Task The_client_sees_the_run_in_its_history()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await DrainAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var id = await QueuedAsync(await ConsoleAsync(), org.Tenant, "run", Symptoms("HIST"));
        await DrainAsync();
        var history = (await Ok(await org.Admin.GetAsync("/api/import/jobs"))).EnumerateArray().ToList();
        var line = Assert.Single(history, j => Id(j) == id);
        Assert.Equal(("Done", "CWorks (Owner Person)"), (line.GetProperty("status").GetString(), line.GetProperty("userName").GetString()));
    }

    [SkippableFact]
    public async Task The_console_reads_only_jobs_it_started()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await DrainAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var console = await ConsoleAsync();
        var theirs = Id(await Ok(await org.Admin.PostAsync("/api/import/check", Form(Symptoms("THEIRS")))));
        var ours = await QueuedAsync(console, org.Tenant, "check", Symptoms("OURS"));
        await DrainAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await console.GetAsync($"{Base(org.Tenant)}/jobs/{theirs}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await console.GetAsync($"{Base(org.Tenant)}/jobs/{theirs}/problems")).StatusCode);
        Assert.Equal("Done", (await Ok(await console.GetAsync($"{Base(org.Tenant)}/jobs/{ours}"))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await console.GetAsync($"{Base(org.Tenant)}/jobs/{ours}/problems")).StatusCode);
    }

    [SkippableFact]
    public async Task No_email_for_console_runs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await DrainAsync();
        var org = await OrgAsync(fx, emailOn: true);
        var before = (await RowsAsync(fx, org.AdminEmail)).Count;
        // A run that waited more than a minute for the worker would e-mail the person who started it: here a client's own run does, a console run does not.
        var own = Id(await Ok(await org.Admin.PostAsync("/api/import/run", Form(Symptoms("OWN")))));
        var console = await QueuedAsync(await ConsoleAsync(), org.Tenant, "run", Symptoms("CONSOLE"));
        await DbAsync(fx, db => db.ImportJobs.IgnoreQueryFilters().Where(j => j.Id == own || j.Id == console)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-5))));
        await DrainAsync();
        Assert.Equal("Done", (await JobRowAsync(console)).Status.ToString());
        var mails = (await RowsAsync(fx, org.AdminEmail)).Skip(before).ToList();
        Assert.Single(mails);
        Assert.Contains(own.ToString(), mails[0].TextBody);
    }

    [SkippableFact]
    public async Task Support_cannot_run()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await DrainAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var owner = await ConsoleAsync();
        var id = await QueuedAsync(owner, org.Tenant, "check", Symptoms("SEE"));
        await DrainAsync();
        var support = await ConsoleAsync(OperatorRole.Support);
        foreach (var action in new[] { "check", "run" })
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(support, $"{Base(org.Tenant)}/{action}", Symptoms("NO"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync($"{Base(org.Tenant)}/template")).StatusCode);
        // Reading is for any operator.
        Assert.Equal("Done", (await Ok(await support.GetAsync($"{Base(org.Tenant)}/jobs/{id}"))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync($"{Base(org.Tenant)}/jobs/{id}/problems")).StatusCode);
        Assert.Single(await DbAsync(fx, db => db.ImportJobs.IgnoreQueryFilters().Where(j => j.TenantId == org.Tenant).ToListAsync()));
    }

    private static MultipartFormDataContent Form(byte[] file)
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(file), "file", "data.xlsx");
        return form;
    }
}

/// <summary>Imports run when a test says (as <see cref="ManualImportFixture"/>), and the file storage runs <see cref="AfterSave"/> after each save.</summary>
public sealed class ConsoleExcelRaceFixture : ApiFixture
{
    /// <summary>Run after a file is saved, with its key; null: nothing.</summary>
    public Func<string, Task>? AfterSave { get; set; }

    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Import:RunInBackground", "false");
        b.ConfigureTestServices(s =>
        {
            s.AddSingleton<LocalFileStorage>();
            s.Replace(ServiceDescriptor.Singleton<IFileStorage>(sp => new HookedStorage(sp.GetRequiredService<LocalFileStorage>(), this)));
        });
    }

    private sealed class HookedStorage(IFileStorage inner, ConsoleExcelRaceFixture fx) : IFileStorage
    {
        public async Task SaveAsync(string key, Stream content, CancellationToken ct = default)
        {
            await inner.SaveAsync(key, content, ct);
            if (fx.AfterSave is { } after) await after(key);
        }

        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);
    }
}

/// <summary>A console Excel run racing the client's deletion (0.29.7): nothing of it is left behind.</summary>
public class ConsoleExcelDeletionRaceTests(ConsoleExcelRaceFixture fx) : IClassFixture<ConsoleExcelRaceFixture>
{
    [SkippableFact]
    public async Task A_workbook_queued_while_the_client_is_deleted_leaves_nothing_behind()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var console = await SignedInAsync(fx, await OperatorAsync(fx));
        var storage = fx.Factory!.Services.GetRequiredService<IFileStorage>();
        string? kept = null;
        // The deletion starts while the workbook is being kept: after the console read the client, before the run is recorded (so the
        // deletion's list of files, taken when it started, can't hold the workbook).
        fx.AfterSave = async key =>
        {
            kept = key;
            await DbAsync(fx, db =>
            {
                db.ClientDeletions.Add(new ClientDeletion { ClientId = org.Tenant, ClientName = "Loop Co", Slug = "loop", DeletedAt = DateTimeOffset.UtcNow, DeletedBy = "Owner Person", Counts = "{}" });
                return db.SaveChangesAsync();
            });
        };
        HttpResponseMessage answer;
        try
        {
            answer = await PostAsync(console, $"/api/operator/clients/{org.Tenant}/data-import/excel/run",
                Book(new Sheet("Symptoms", ["Code", "Name"], [new object?[] { "RACE", "Race" }])));
        }
        finally { fx.AfterSave = null; }

        Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        Assert.NotNull(kept);
        Assert.StartsWith($"{org.Tenant}/imports/", kept);
        // The workbook and the job are gone; nothing went in the operator log.
        await using (var file = await storage.OpenReadAsync(kept!)) Assert.Null(file);
        Assert.Empty(await DbAsync(fx, db => db.ImportJobs.IgnoreQueryFilters().Where(j => j.TenantId == org.Tenant).ToListAsync()));
        Assert.DoesNotContain(await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == org.Tenant).Select(e => e.Action).ToListAsync()),
            a => a == "ExcelImportQueued");
    }
}
