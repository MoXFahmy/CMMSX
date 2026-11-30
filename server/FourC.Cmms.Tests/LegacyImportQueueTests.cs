using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static FourC.Cmms.Api.Features.LegacyImportTexts;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>The import machine, faked: it records what it was asked to start and stop, and answers a task ARN made from the job's id.</summary>
public sealed class FakeImportMachine : IImportMachine
{
    private readonly object _gate = new();
    private readonly List<Guid> _started = [];
    private readonly List<string> _stopped = [];

    public static string ArnOf(Guid job) => $"arn:aws:ecs:eu-west-2:111122223333:task/cmms/{job:N}";

    public int StartsOf(Guid job) { lock (_gate) return _started.Count(j => j == job); }
    public bool WasStopped(string arn) { lock (_gate) return _stopped.Contains(arn); }

    /// <summary>When set, every start fails with it (and starts nothing).</summary>
    public Exception? FailStarts { get; set; }

    public Task<string?> StartAsync(Guid jobId, CancellationToken ct)
    {
        if (FailStarts is { } e) return Task.FromException<string?>(e);
        lock (_gate) _started.Add(jobId);
        return Task.FromResult<string?>(ArnOf(jobId));
    }

    public Task StopAsync(string taskArn, CancellationToken ct)
    {
        lock (_gate) _stopped.Add(taskArn);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The fake machine, and a night window (in UTC) that opens three hours after the class starts and lasts an hour: an import queued while
/// these tests run is always outside it.
/// </summary>
public sealed class LegacyImportFixture : ApiFixture
{
    public FakeImportMachine Machine { get; } = new();
    public DateTimeOffset Created { get; } = DateTimeOffset.UtcNow;
    public string NightStart => Created.AddHours(3).ToString("HH:mm", CultureInfo.InvariantCulture);

    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Import:NightTimeZone", "UTC");
        b.UseSetting("Import:NightStart", NightStart);
        b.UseSetting("Import:NightEnd", Created.AddHours(4).ToString("HH:mm", CultureInfo.InvariantCulture));
        b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IImportMachine>();
            s.AddSingleton<IImportMachine>(Machine);
        });
    }
}

/// <summary>
/// Queuing 4CSQL checks and imports from the console, and the scheduler that starts them one at a time, waits for the night with large
/// imports, and watches the machine (0.29.7, spec 6.1 and 6.5; Review Focus 3 and 5).
/// </summary>
public class LegacyImportQueueTests(LegacyImportFixture fx) : IClassFixture<LegacyImportFixture>
{
    private const string Name = "Loop Co"; // what OrgAsync calls every organization

    private static string Base(Guid client) => $"/api/operator/clients/{client}/data-import";

    private LegacyImportScheduler Scheduler => fx.Factory!.Services.GetRequiredService<LegacyImportScheduler>();
    private FakeImportMachine Machine => fx.Machine;

    private async Task<HttpClient> ConsoleAsync(OperatorRole role = OperatorRole.Owner) => await SignedInAsync(fx, await OperatorAsync(fx, role));

    private static async Task<string> Title(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;

    private static async Task<string> Refused(HttpResponseMessage r, HttpStatusCode status)
    {
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await Title(r);
    }

    private Task<Guid> BackupAsync(Guid tenant) => DbAsync(fx, async db =>
    {
        var now = DateTimeOffset.UtcNow;
        var b = new LegacyBackup
        {
            TenantId = tenant, StorageKey = "", FileName = "MEG.bak", Bytes = 2_600_000_000, Status = LegacyBackupStatus.Ready, UploadedBy = "Owner Person",
            StartedAt = now.AddMinutes(-10), ReadyAt = now.AddMinutes(-5),
        };
        b.StorageKey = BackupLimits.KeyOf(tenant, b.Id);
        db.LegacyBackups.Add(b);
        await db.SaveChangesAsync();
        return b.Id;
    });

    /// <summary>A client being set up (its own work data doesn't stop an import), with a ready backup.</summary>
    private async Task<(Guid Tenant, Guid Backup)> ClientAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow)));
        return (org.Tenant, await BackupAsync(org.Tenant));
    }

    /// <summary>A new organization with nothing in it: registered, no site or location added.</summary>
    private async Task<Guid> BareClientAsync()
    {
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/register", new { organizationName = Name, fullName = "Admin", email = Addr("bare"), password = "Passw0rd!x" }));
        return (await Ok(await c.GetAsync("/api/auth/me"))).GetProperty("tenant").GetProperty("id").GetGuid();
    }

    private Task<Guid> JobAsync(Guid tenant, LegacyJobKind kind, LegacyJobStatus status, Action<LegacyImportJob>? set = null) => DbAsync(fx, async db =>
    {
        var j = new LegacyImportJob { TenantId = tenant, BackupId = Guid.NewGuid(), Kind = kind, Status = status, StartedBy = "Owner Person", CreatedAt = DateTimeOffset.UtcNow };
        set?.Invoke(j);
        db.LegacyImportJobs.Add(j);
        await db.SaveChangesAsync();
        return j.Id;
    });

    private const string Report = """{"Counts":{"Asset":{"Created":120,"Updated":0},"Work order":{"Created":340,"Updated":0}},"Warnings":["Asset 7 has no site.","Work order 12 has no asset."],"LegacyVersion":"6.2","Seconds":1440}""";

    /// <summary>A check of the backup that passed, measuring <paramref name="mb"/>.</summary>
    private Task<Guid> PassedCheckAsync(Guid tenant, Guid backup, long mb) => JobAsync(tenant, LegacyJobKind.Check, LegacyJobStatus.Done, j =>
    {
        j.BackupId = backup;
        j.MeasuredMb = mb;
        j.ReportJson = Report;
        j.StartedAt = DateTimeOffset.UtcNow.AddMinutes(-30);
        j.FinishedAt = j.NotifiedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
    });

    private Task<LegacyImportJob> JobRowAsync(Guid id) => DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AsNoTracking().SingleAsync(j => j.Id == id));

    private Task SetAsync(Guid id, LegacyJobStatus status, DateTimeOffset? heartbeat = null) => DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().Where(j => j.Id == id)
        .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, status).SetProperty(j => j.HeartbeatAt, heartbeat)));

    private Task<List<OperatorLogEntry>> LogAsync(Guid tenant) =>
        DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == tenant).OrderBy(e => e.At).ToListAsync());

    /// <summary>
    /// The scheduler works across every client, so each scheduler test starts with nothing waiting or running: what earlier tests left is
    /// ended and counted as announced.
    /// </summary>
    private Task QuietAsync() => DbAsync(fx, async db =>
    {
        var now = DateTimeOffset.UtcNow;
        await db.LegacyImportJobs.IgnoreQueryFilters().Where(j => LegacyImportRules.OpenStatuses.Contains(j.Status))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Failed).SetProperty(j => j.FinishedAt, now));
        return await db.LegacyImportJobs.IgnoreQueryFilters().Where(j => j.NotifiedAt == null).ExecuteUpdateAsync(s => s.SetProperty(j => j.NotifiedAt, now));
    });

    // ---------------- Queuing ----------------

    private async Task OneQueuedAsync(HttpResponseMessage[] answers, Guid tenant, LegacyJobKind kind, string action)
    {
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Equal(AlreadyQueued, await Refused(answers.Single(a => a.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict));
        var job = Assert.Single(await DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AsNoTracking()
            .Where(j => j.TenantId == tenant && j.Kind == kind && j.Status != LegacyJobStatus.Done).ToListAsync()));
        Assert.Equal("Owner Person", job.StartedBy);
        Assert.Single(await LogAsync(tenant), e => e.Action == action);
    }

    [SkippableFact]
    public async Task Double_import_queues_one()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();

        // Two Owners pressing Check at the same moment, or one double-click: one check is queued.
        var (checking, checkedBackup) = await ClientAsync();
        var checks = await Task.WhenAll(owner.PostAsync($"{Base(checking)}/check", null), owner.PostAsync($"{Base(checking)}/check", null));
        await OneQueuedAsync(checks, checking, LegacyJobKind.Check, "LegacyCheckQueued");
        var check = await JobRowAsync(Id(await Ok(checks.Single(a => a.IsSuccessStatusCode))));
        Assert.Equal(checkedBackup, check.BackupId);
        Assert.Equal(LegacyJobStatus.Queued, check.Status);
        Assert.Null(check.NotBefore);

        // The same with Import.
        var (importing, backup) = await ClientAsync();
        await PassedCheckAsync(importing, backup, 50);
        var imports = await Task.WhenAll(owner.PostAsync($"{Base(importing)}/import", null), owner.PostAsync($"{Base(importing)}/import", null));
        await OneQueuedAsync(imports, importing, LegacyJobKind.Import, "LegacyImportQueued");

        // And one waiting already holds the client back.
        Assert.Equal(AlreadyQueued, await Refused(await owner.PostAsync($"{Base(importing)}/check", null), HttpStatusCode.Conflict));
    }

    [SkippableFact]
    public async Task Large_import_waits_for_the_night()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var owner = await ConsoleAsync();

        // A small import (what the check measured is not over 200 MB) starts at once.
        var (small, smallBackup) = await ClientAsync();
        await PassedCheckAsync(small, smallBackup, 200);
        var smallJob = await JobRowAsync(Id(await Ok(await owner.PostAsync($"{Base(small)}/import", null))));
        Assert.Equal(LegacyJobStatus.Queued, smallJob.Status);
        Assert.Equal(smallJob.CreatedAt, smallJob.NotBefore);
        await Ok(await owner.PostAsync($"{Base(small)}/jobs/{smallJob.Id}/stop", null)); // out of the way

        // A large one waits for the night window, which opens about three hours from now.
        var (large, largeBackup) = await ClientAsync();
        await PassedCheckAsync(large, largeBackup, 500);
        var answer = await Ok(await owner.PostAsync($"{Base(large)}/import", null));
        Assert.Equal("Waiting", answer.GetProperty("status").GetString());
        var job = await JobRowAsync(Id(answer));
        Assert.Equal(LegacyJobStatus.Waiting, job.Status);
        var window = ImportWindow.From(fx.Factory!.Services.GetRequiredService<IConfiguration>());
        Assert.Equal(LegacyImportRules.NextStart(job.CreatedAt, 500, window), job.NotBefore);
        Assert.Equal(fx.NightStart, job.NotBefore!.Value.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture));
        Assert.True(job.NotBefore > job.CreatedAt.AddHours(2.5), $"starts at {job.NotBefore:O}");
        Assert.Equal(job.NotBefore, answer.GetProperty("notBefore").GetDateTimeOffset());
        var line = Assert.Single(await LogAsync(large), e => e.Action == "LegacyImportQueued");
        Assert.Contains("notBefore", line.Changes);

        // The scheduler leaves it until the window opens, then starts it.
        await Scheduler.RunOnceAsync(job.NotBefore.Value.AddMinutes(-1), default);
        Assert.Equal(0, Machine.StartsOf(job.Id));
        Assert.Equal(LegacyJobStatus.Waiting, (await JobRowAsync(job.Id)).Status);
        await Scheduler.RunOnceAsync(job.NotBefore.Value, default);
        Assert.Equal(1, Machine.StartsOf(job.Id));
        Assert.Equal(LegacyJobStatus.Starting, (await JobRowAsync(job.Id)).Status);
    }

    [SkippableFact]
    public async Task A_large_import_that_missed_the_night_waits_for_the_next()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var window = ImportWindow.From(fx.Factory!.Services.GetRequiredService<IConfiguration>());
        var open = LegacyImportRules.NextStart(DateTimeOffset.UtcNow, 500, window); // the window opens in about three hours, for an hour
        var (client, backup) = await ClientAsync();
        var waiting = await JobAsync(client, LegacyJobKind.Import, LegacyJobStatus.Waiting, j => { j.BackupId = backup; j.NotBefore = open; });
        // Another client's run keeps the queue busy through the night.
        var busy = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Check, LegacyJobStatus.Running, j =>
        {
            j.StartedAt = open; j.HeartbeatAt = open.AddMinutes(30); j.TaskArn = FakeImportMachine.ArnOf(j.Id);
        });

        // Inside the window it keeps its turn.
        await Scheduler.RunOnceAsync(open.AddMinutes(35), default);
        var kept = await JobRowAsync(waiting);
        Assert.Equal((LegacyJobStatus.Waiting, (DateTimeOffset?)open), (kept.Status, kept.NotBefore));

        // The run ends after the window has closed: the large import doesn't start in the day, it waits for the next night.
        await SetAsync(busy, LegacyJobStatus.Done);
        var late = open.AddHours(1).AddMinutes(5);
        await Scheduler.RunOnceAsync(late, default);
        var moved = await JobRowAsync(waiting);
        Assert.Equal(LegacyJobStatus.Waiting, moved.Status);
        Assert.Equal(0, Machine.StartsOf(waiting));
        Assert.Equal(open.AddDays(1), moved.NotBefore);
        Assert.Equal(LegacyImportRules.NextStart(late, 500, window), moved.NotBefore);

        // That night it starts.
        await Scheduler.RunOnceAsync(open.AddDays(1).AddMinutes(-1), default);
        Assert.Equal(0, Machine.StartsOf(waiting));
        await Scheduler.RunOnceAsync(open.AddDays(1), default);
        Assert.Equal(1, Machine.StartsOf(waiting));
        Assert.Equal(LegacyJobStatus.Starting, (await JobRowAsync(waiting)).Status);
    }

    [SkippableFact]
    public async Task Import_follows_the_rules()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();

        // The backup hasn't passed a check (none yet, then one that failed, then one of an earlier backup).
        var (client, backup) = await ClientAsync();
        Assert.Equal(CheckFirst, await Refused(await owner.PostAsync($"{Base(client)}/import", null), HttpStatusCode.BadRequest));
        await JobAsync(client, LegacyJobKind.Check, LegacyJobStatus.Failed, j => { j.BackupId = backup; j.NotifiedAt = DateTimeOffset.UtcNow; });
        Assert.Equal(CheckFirst, await Refused(await owner.PostAsync($"{Base(client)}/import", null), HttpStatusCode.BadRequest));
        var newer = await BackupAsync(client); // a second ready backup, uploaded later: the newest is the one to import
        await PassedCheckAsync(client, backup, 50);
        Assert.Equal(CheckFirst, await Refused(await owner.PostAsync($"{Base(client)}/import", null), HttpStatusCode.BadRequest));
        await PassedCheckAsync(client, newer, 50);
        var queued = await JobRowAsync(Id(await Ok(await owner.PostAsync($"{Base(client)}/import", null))));
        Assert.Equal(newer, queued.BackupId);

        // A client not being set up that holds work data can't take an import, even when that data is deleted: here its one location.
        var used = await OrgAsync(fx, emailOn: false);
        await Ok(await used.Admin.DeleteAsync($"/api/locations/{used.Location}"));
        Assert.True(await DbAsync(fx, db => db.Locations.IgnoreQueryFilters().AnyAsync(l => l.Id == used.Location && l.IsDeleted)));
        await PassedCheckAsync(used.Tenant, await BackupAsync(used.Tenant), 50);
        Assert.Equal(HasWorkData, await Refused(await owner.PostAsync($"{Base(used.Tenant)}/import", null), HttpStatusCode.BadRequest));

        // A new organization with nothing in it may (its first import puts it in setup).
        var bare = await BareClientAsync();
        await PassedCheckAsync(bare, await BackupAsync(bare), 50);
        await Ok(await owner.PostAsync($"{Base(bare)}/import", null));

        // Not while it is suspended.
        var (suspended, suspendedBackup) = await ClientAsync();
        await PassedCheckAsync(suspended, suspendedBackup, 50);
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{suspended}/suspend", new { reason = "Contract ended" }));
        Assert.Equal(NotWritable, await Refused(await owner.PostAsync($"{Base(suspended)}/import", null), HttpStatusCode.BadRequest));

        // With no backup, neither a check nor an import.
        var empty = await BareClientAsync();
        Assert.Equal(BackupNotFound, await Refused(await owner.PostAsync($"{Base(empty)}/check", null), HttpStatusCode.NotFound));
        Assert.Equal(BackupNotFound, await Refused(await owner.PostAsync($"{Base(empty)}/import", null), HttpStatusCode.NotFound));
    }

    // ---------------- The scheduler ----------------

    [SkippableFact]
    public async Task Scheduler_starts_one_at_a_time()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var now = DateTimeOffset.UtcNow;
        var firstClient = (await OrgAsync(fx, emailOn: false)).Tenant;
        var first = await JobAsync(firstClient, LegacyJobKind.Check, LegacyJobStatus.Queued, j => j.CreatedAt = now.AddMinutes(-2));
        var second = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Import, LegacyJobStatus.Queued, j => j.CreatedAt = now.AddMinutes(-1));

        await Scheduler.RunOnceAsync(now, default);

        var started = await JobRowAsync(first);
        Assert.Equal(LegacyJobStatus.Starting, started.Status);
        Assert.Equal(now, started.StartedAt);
        Assert.Equal(FakeImportMachine.ArnOf(first), started.TaskArn);
        Assert.Equal(1, Machine.StartsOf(first));
        Assert.Equal(LegacyJobStatus.Queued, (await JobRowAsync(second)).Status);
        Assert.Equal(0, Machine.StartsOf(second));
        var line = Assert.Single(await LogAsync(firstClient), e => e.Action == LegacyImportScheduler.StartedAction);
        Assert.Equal("Owner Person", line.OperatorName);
        Assert.Equal(Name, line.ClientName);

        // While the first runs, the second waits.
        await SetAsync(first, LegacyJobStatus.Running, heartbeat: now.AddMinutes(1));
        await Scheduler.RunOnceAsync(now.AddMinutes(1), default);
        Assert.Equal(LegacyJobStatus.Queued, (await JobRowAsync(second)).Status);

        // Its turn comes when the first is done.
        await SetAsync(first, LegacyJobStatus.Done);
        await Scheduler.RunOnceAsync(now.AddMinutes(2), default);
        Assert.Equal(LegacyJobStatus.Starting, (await JobRowAsync(second)).Status);
        Assert.Equal(1, Machine.StartsOf(second));
    }

    [SkippableFact]
    public async Task Scheduler_does_not_restart_a_starting_job()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var now = DateTimeOffset.UtcNow;
        var job = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Import, LegacyJobStatus.Queued);

        await Scheduler.RunOnceAsync(now, default);
        await Scheduler.RunOnceAsync(now.AddMinutes(1), default);
        // The app restarts (a deploy): a new scheduler finds the job starting, then running, and leaves it to its machine.
        var restarted = ActivatorUtilities.CreateInstance<LegacyImportScheduler>(fx.Factory!.Services);
        await restarted.RunOnceAsync(now.AddMinutes(2), default);
        Assert.Equal(1, Machine.StartsOf(job));
        Assert.Equal(LegacyJobStatus.Starting, (await JobRowAsync(job)).Status);

        await SetAsync(job, LegacyJobStatus.Running, heartbeat: now.AddMinutes(3));
        await restarted.RunOnceAsync(now.AddMinutes(4), default);
        Assert.Equal(1, Machine.StartsOf(job));
        Assert.Equal(LegacyJobStatus.Running, (await JobRowAsync(job)).Status);
    }

    [SkippableFact]
    public async Task Silent_machine_fails()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var now = DateTimeOffset.UtcNow;
        var silent = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Import, LegacyJobStatus.Running, j =>
        {
            j.StartedAt = now.AddHours(-1); j.HeartbeatAt = now.AddMinutes(-10); j.TaskArn = FakeImportMachine.ArnOf(j.Id);
        });
        var alive = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Import, LegacyJobStatus.Running, j =>
        {
            j.StartedAt = now.AddHours(-1); j.HeartbeatAt = now.AddMinutes(-9);
        });

        await Scheduler.RunOnceAsync(now, default);

        var failed = await JobRowAsync(silent);
        Assert.Equal(LegacyJobStatus.Failed, failed.Status);
        Assert.Equal(MachineSilent, failed.Error);
        Assert.Equal(now, failed.FinishedAt);
        Assert.True(Machine.WasStopped(FakeImportMachine.ArnOf(silent)), "a machine that may still run is told to stop");
        Assert.Equal(LegacyJobStatus.Running, (await JobRowAsync(alive)).Status);
    }

    [SkippableFact]
    public async Task Slow_start_fails()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var now = DateTimeOffset.UtcNow;
        var slow = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Check, LegacyJobStatus.Starting, j => j.StartedAt = now.AddMinutes(-15));
        var starting = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Check, LegacyJobStatus.Starting, j => j.StartedAt = now.AddMinutes(-14));

        await Scheduler.RunOnceAsync(now, default);

        var failed = await JobRowAsync(slow);
        Assert.Equal(LegacyJobStatus.Failed, failed.Status);
        Assert.Equal(MachineNoStart, failed.Error);
        Assert.Equal(now, failed.FinishedAt);
        Assert.Equal(LegacyJobStatus.Starting, (await JobRowAsync(starting)).Status);
    }

    [SkippableFact]
    public async Task Eight_hours_stops()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var now = DateTimeOffset.UtcNow;
        var tooLong = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Import, LegacyJobStatus.Running, j =>
        {
            j.StartedAt = now.AddHours(-8); j.HeartbeatAt = now.AddSeconds(-30); j.TaskArn = FakeImportMachine.ArnOf(j.Id);
        });
        var inTime = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Import, LegacyJobStatus.Running, j =>
        {
            j.StartedAt = now.AddHours(-8).AddMinutes(1); j.HeartbeatAt = now.AddSeconds(-30); j.TaskArn = FakeImportMachine.ArnOf(j.Id);
        });

        await Scheduler.RunOnceAsync(now, default);

        Assert.True(Machine.WasStopped(FakeImportMachine.ArnOf(tooLong)));
        var failed = await JobRowAsync(tooLong);
        Assert.Equal(LegacyJobStatus.Failed, failed.Status);
        Assert.Equal(TooLong, failed.Error);
        Assert.Equal(now, failed.FinishedAt);
        Assert.False(Machine.WasStopped(FakeImportMachine.ArnOf(inTime)));
        Assert.Equal(LegacyJobStatus.Running, (await JobRowAsync(inTime)).Status);
    }

    [SkippableFact]
    public async Task Stop_marks_stopped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var owner = await ConsoleAsync();

        // A check still queued is stopped at once, and never starts.
        var (client, _) = await ClientAsync();
        var queued = Id(await Ok(await owner.PostAsync($"{Base(client)}/check", null)));
        await Ok(await owner.PostAsync($"{Base(client)}/jobs/{queued}/stop", null));
        var stopped = await JobRowAsync(queued);
        Assert.Equal(LegacyJobStatus.Stopped, stopped.Status);
        Assert.NotNull(stopped.FinishedAt);
        await Scheduler.RunOnceAsync(DateTimeOffset.UtcNow, default);
        Assert.Equal(0, Machine.StartsOf(queued));

        // A running import is Stopping until the scheduler has stopped its machine.
        var (other, _) = await ClientAsync();
        var now = DateTimeOffset.UtcNow;
        var running = await JobAsync(other, LegacyJobKind.Import, LegacyJobStatus.Running, j =>
        {
            j.StartedAt = now.AddMinutes(-5); j.HeartbeatAt = now; j.TaskArn = FakeImportMachine.ArnOf(j.Id);
        });
        // Not through another client's page.
        Assert.Equal(JobNotFound, await Refused(await owner.PostAsync($"{Base(client)}/jobs/{running}/stop", null), HttpStatusCode.NotFound));
        await Ok(await owner.PostAsync($"{Base(other)}/jobs/{running}/stop", null));
        Assert.Equal(LegacyJobStatus.Stopping, (await JobRowAsync(running)).Status);
        await Scheduler.RunOnceAsync(now, default);
        Assert.True(Machine.WasStopped(FakeImportMachine.ArnOf(running)));
        var ended = await JobRowAsync(running);
        Assert.Equal(LegacyJobStatus.Stopped, ended.Status);
        Assert.Equal(now, ended.FinishedAt);

        // An ended job can't be stopped again; each stop went in the operator log.
        Assert.Equal(JobEnded, await Refused(await owner.PostAsync($"{Base(other)}/jobs/{running}/stop", null), HttpStatusCode.BadRequest));
        Assert.Single(await LogAsync(client), e => e.Action == "LegacyJobStopped");
        Assert.Single(await LogAsync(other), e => e.Action == "LegacyJobStopped");
    }

    [SkippableFact]
    public async Task Owner_gets_an_email_when_a_job_ends()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        var (client, _) = await ClientAsync();
        var now = DateTimeOffset.UtcNow;
        var done = await JobAsync(client, LegacyJobKind.Import, LegacyJobStatus.Done, j =>
        {
            j.OperatorId = op.Id; j.StartedAt = now.AddMinutes(-52); j.FinishedAt = now; j.ReportJson = Report;
        });

        await Scheduler.RunOnceAsync(now, default);

        var mail = Assert.Single(await RowsAsync(fx, op.Email));
        Assert.Equal("4CSQL import finished: Loop Co", mail.Subject);
        Assert.Contains($"https://cmms.test/operator/clients/{client}", mail.TextBody);
        Assert.Equal(now, (await JobRowAsync(done)).NotifiedAt);
        var line = Assert.Single(await LogAsync(client), e => e.Action == LegacyImportScheduler.EndedAction);
        Assert.Contains("\"status\":\"Done\"", line.Changes);
        Assert.Equal("Owner Person", line.OperatorName);

        // Once only.
        await Scheduler.RunOnceAsync(now.AddMinutes(1), default);
        Assert.Single(await RowsAsync(fx, op.Email));

        // A check that failed points to the client's page for the reason: the error is SQL Server's own words, which can name a client's record.
        var error = string.Format(MachineError, "Violation of PRIMARY KEY constraint. The duplicate key value is (qzrecord).");
        await JobAsync(client, LegacyJobKind.Check, LegacyJobStatus.Failed, j => { j.OperatorId = op.Id; j.Error = error; j.FinishedAt = now; });
        await Scheduler.RunOnceAsync(now.AddMinutes(2), default);
        var failed = Assert.Single(await RowsAsync(fx, op.Email), m => m.Id != mail.Id);
        Assert.Equal("4CSQL check failed: Loop Co", failed.Subject);
        Assert.Contains("The reason is on the client's page in the console.", failed.TextBody);
        Assert.DoesNotContain("qzrecord", failed.TextBody);
        Assert.DoesNotContain("qzrecord", failed.HtmlBody);
        // The console's operator log still has it, for CWorks.
        Assert.Contains(await LogAsync(client), e => e.Action == LegacyImportScheduler.EndedAction && e.Changes!.Contains("qzrecord"));
    }

    [SkippableFact]
    public async Task A_machine_that_fails_to_start_says_why()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var now = DateTimeOffset.UtcNow;
        var job = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Check, LegacyJobStatus.Queued);

        // ECS's reason (it names no client data) goes in the job's error beside the usual words.
        Machine.FailStarts = new ImportMachineStartException("RESOURCE:MEMORY");
        try { await Scheduler.RunOnceAsync(now, default); }
        finally { Machine.FailStarts = null; }

        var failed = await JobRowAsync(job);
        Assert.Equal(LegacyJobStatus.Failed, failed.Status);
        Assert.Equal($"{MachineNoStart} AWS said: RESOURCE:MEMORY", failed.Error);
        Assert.Equal(now, failed.FinishedAt);

        // Any other failure keeps to the usual words: its message could say anything.
        var other = await JobAsync((await OrgAsync(fx, emailOn: false)).Tenant, LegacyJobKind.Check, LegacyJobStatus.Queued);
        Machine.FailStarts = new HttpRequestException("qzhost can't be reached");
        try { await Scheduler.RunOnceAsync(now.AddMinutes(1), default); }
        finally { Machine.FailStarts = null; }
        Assert.Equal((LegacyJobStatus.Failed, MachineNoStart), ((await JobRowAsync(other)).Status, (await JobRowAsync(other)).Error));
    }

    // ---------------- Who may do what ----------------

    [SkippableFact]
    public async Task Support_can_view_not_start()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var support = await ConsoleAsync(OperatorRole.Support);
        var (client, backup) = await ClientAsync();
        var check = await PassedCheckAsync(client, backup, 120);

        var view = await Ok(await support.GetAsync(Base(client)));
        Assert.Equal(backup, view.GetProperty("backup").GetProperty("id").GetGuid());
        Assert.Equal("MEG.bak", view.GetProperty("backup").GetProperty("fileName").GetString());
        var last = view.GetProperty("lastCheck");
        Assert.Equal(check, last.GetProperty("id").GetGuid());
        Assert.Equal("Done", last.GetProperty("status").GetString());
        Assert.Equal(120, last.GetProperty("measuredMb").GetInt64());
        Assert.Equal(2, last.GetProperty("warnings").GetInt32());
        Assert.Equal(check, Id(Assert.Single(view.GetProperty("jobs").EnumerateArray())));
        Assert.True(view.GetProperty("databaseMb").GetInt64() > 0);
        Assert.Equal(9216, view.GetProperty("limitMb").GetInt64());
        Assert.Equal(fx.NightStart, view.GetProperty("nightStart").GetString());
        Assert.Equal("UTC", view.GetProperty("nightTimeZone").GetString());
        Assert.Equal(200, view.GetProperty("largeMb").GetInt64());
        Assert.NotEqual(JsonValueKind.Null, view.GetProperty("setupSince").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("wentLiveAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("importBlocker").ValueKind); // every rule met

        // The full report.
        var detail = await Ok(await support.GetAsync($"{Base(client)}/jobs/{check}"));
        Assert.Equal(check, Id(detail));
        var report = detail.GetProperty("report");
        Assert.Equal(120, report.GetProperty("counts").GetProperty("Asset").GetProperty("created").GetInt32());
        Assert.Equal(["Asset 7 has no site.", "Work order 12 has no asset."], report.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        Assert.Equal("6.2", report.GetProperty("legacyVersion").GetString());

        // Support starts and stops nothing.
        foreach (var path in new[] { "check", "import", $"jobs/{check}/stop" })
            Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"{Base(client)}/{path}", null)).StatusCode);
        Assert.Equal(check, Id(Assert.Single((await Ok(await support.GetAsync(Base(client)))).GetProperty("jobs").EnumerateArray())));
    }

    // ---------------- Nothing pulls the backup or the client from under a job ----------------

    [SkippableFact]
    public async Task Delete_waits_for_an_open_import()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Contract ended" }));
        var job = await JobAsync(org.Tenant, LegacyJobKind.Check, LegacyJobStatus.Queued);
        HttpRequestMessage Delete() => new(HttpMethod.Delete, $"/api/operator/clients/{org.Tenant}") { Content = JsonContent.Create(new { confirmName = Name, skipExportReason = "Trial only" }) };

        // A queued job could wait all day: the refusal says what to do rather than to wait.
        Assert.Equal(StopBeforeDelete, await Refused(await owner.SendAsync(Delete()), HttpStatusCode.BadRequest));
        Assert.False(await DbAsync(fx, db => db.ClientDeletions.AnyAsync(d => d.ClientId == org.Tenant)));
        Assert.DoesNotContain(await LogAsync(org.Tenant), e => e.Action == ClientDeletionWorker.StartedAction);
        await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}")); // still a client the console works on

        // Once it has ended, the client can be deleted.
        await SetAsync(job, LegacyJobStatus.Stopped);
        Assert.Equal(HttpStatusCode.Accepted, (await owner.SendAsync(Delete())).StatusCode);
    }

    [SkippableFact]
    public async Task Deleting_a_client_right_after_its_import_ended_still_announces_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        var owner = await SignedInAsync(fx, op);
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        // The import ended a moment ago; the scheduler hasn't announced it yet (it looks once a minute).
        var done = await JobAsync(org.Tenant, LegacyJobKind.Import, LegacyJobStatus.Done, j =>
        {
            j.OperatorId = op.Id; j.StartedAt = now.AddMinutes(-52); j.FinishedAt = now; j.ReportJson = Report;
        });
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Rehearsal over" }));
        var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/operator/clients/{org.Tenant}") { Content = JsonContent.Create(new { confirmName = Name, skipExportReason = "rehearsal" }) };
        Assert.Equal(HttpStatusCode.Accepted, (await owner.SendAsync(delete)).StatusCode);

        // The deletion announces it before the job's row goes with the client.
        Assert.Equal(1, await fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>().RunOnceAsync(CancellationToken.None));
        Assert.False(await DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AnyAsync(j => j.Id == done)));
        var line = Assert.Single(await LogAsync(org.Tenant), e => e.Action == LegacyImportScheduler.EndedAction);
        Assert.Contains("\"status\":\"Done\"", line.Changes);
        Assert.Equal((Name, "Owner Person"), (line.ClientName, line.OperatorName));
        var mail = Assert.Single(await RowsAsync(fx, op.Email));
        Assert.Equal("4CSQL import finished: Loop Co", mail.Subject);
        // The client's page is gone: the link opens the deletions instead.
        Assert.Contains("https://cmms.test/operator/deletions", mail.TextBody);
        Assert.DoesNotContain($"/operator/clients/{org.Tenant}", mail.TextBody);

        // The scheduler's next pass adds nothing: once only.
        await Scheduler.RunOnceAsync(now.AddMinutes(1), default);
        Assert.Single(await LogAsync(org.Tenant), e => e.Action == LegacyImportScheduler.EndedAction);
        Assert.Single(await RowsAsync(fx, op.Email));
    }

    [SkippableFact]
    public async Task Completing_an_upload_waits_for_an_open_check()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var (client, ready) = await ClientAsync();
        // A newer backup is being uploaded when a check of the ready one is queued.
        var data = new byte[4096];
        new Random(3).NextBytes(data);
        var upload = (await Ok(await owner.PostAsJsonAsync($"{Base(client)}/backup", new { fileName = "Newer.bak", bytes = data.Length }))).GetProperty("backupId").GetGuid();
        var url = (await Ok(await owner.PostAsJsonAsync($"{Base(client)}/backup/{upload}/parts", new { numbers = new[] { 1 } }))).GetProperty("urls")[0].GetString()!;
        var etag = (await Ok(await owner.PutAsync(url, new ByteArrayContent(data)))).GetProperty("etag").GetString();
        var check = Id(await Ok(await owner.PostAsync($"{Base(client)}/check", null)));
        HttpRequestMessage Complete() => new(HttpMethod.Post, $"{Base(client)}/backup/{upload}/complete") { Content = JsonContent.Create(new { parts = new[] { new { number = 1, etag } } }) };

        // Completing it would remove the backup the check reads.
        Assert.Equal(WaitForImport, await Refused(await owner.SendAsync(Complete()), HttpStatusCode.BadRequest));
        var rows = await DbAsync(fx, db => db.LegacyBackups.IgnoreQueryFilters().AsNoTracking().Where(b => b.TenantId == client).ToDictionaryAsync(b => b.Id, b => b.Status));
        Assert.Equal(LegacyBackupStatus.Ready, rows[ready]);
        Assert.Equal(LegacyBackupStatus.Uploading, rows[upload]);

        // After the check, it completes and replaces the ready one.
        await SetAsync(check, LegacyJobStatus.Done);
        await Ok(await owner.SendAsync(Complete()));
        Assert.Equal(LegacyBackupStatus.Removed, (await DbAsync(fx, db => db.LegacyBackups.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == ready))).Status);
    }
}
