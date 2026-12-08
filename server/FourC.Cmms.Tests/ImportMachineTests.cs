using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Migration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Api.Features.LegacyImportTexts;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// The import machine's settings for the tests: the test SQL Server is its SQL Server too. The restore tests need a folder both the test runner
/// and SQL Server see (spec 6.5, ruling R6): <c>CMMS_TEST_IMPORT_DIR</c> is the folder as the runner sees it, <c>CMMS_TEST_IMPORT_SQL_DIR</c> the same
/// folder as SQL Server sees it (locally <c>cmx-test-import</c> sets both; CI mounts one into the SQL service). Without them those tests are skipped
/// and the others download into a folder of the class's own.
/// </summary>
public sealed class ImportMachineFixture : ApiFixture
{
    public static string? SharedDir => Setting("CMMS_TEST_IMPORT_DIR");
    public static string? SqlDir => Setting("CMMS_TEST_IMPORT_SQL_DIR");
    public static string Sql => Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!;

    private static string? Setting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    /// <summary>Where the machine downloads backups.</summary>
    public string WorkDir { get; } = SharedDir ?? Path.Combine(Path.GetTempPath(), $"cmx-import-work-{Guid.NewGuid():N}");

    /// <summary>A backup can be restored here: SQL Server and the tests share a folder.</summary>
    public bool CanRestore => Enabled && SharedDir is not null && SqlDir is not null;

    /// <summary>Fails the machine's live connection on demand, as a database that is down does.</summary>
    public LiveOutage Outage { get; } = new();

    /// <summary>Everything the app and the machine log (0.45.0: the link tests look for what must never be there).</summary>
    public CapturedLogs Logs { get; } = new();

    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Import:MachineSql", Sql);
        b.UseSetting("Import:WorkDir", WorkDir);
        b.UseSetting("Import:SqlWorkDir", SqlDir ?? WorkDir);
        b.UseSetting("Import:HeartbeatSeconds", "1"); // the tests watch beats happen while a job runs
        b.ConfigureTestServices(s =>
        {
            s.AddKeyedSingleton<IInterceptor>(ImportMachineWork.LiveInterceptorsKey, Outage);
            s.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(Logs);
        });
    }

    private Task<byte[]>? _synthetic, _empty, _severalSets;

    /// <summary>A SQL Server backup of the synthetic 4CSQL database (made once for the class).</summary>
    public Task<byte[]> SyntheticBackupAsync() => _synthetic ??= SyntheticAsync();

    /// <summary>A SQL Server backup of an empty database: a real backup, but not of 4CSQL.</summary>
    public Task<byte[]> EmptyBackupAsync() => _empty ??= EmptyAsync();

    /// <summary>
    /// One file holding three backups of the synthetic database, as SQL Server Management Studio's default "append to the existing backup set" leaves
    /// it: a full backup as built, a newer full one with one more asset (A999), and after that a differential one with another (A998), which a
    /// restore of the newest full backup alone doesn't apply.
    /// </summary>
    public Task<byte[]> SeveralBackupsAsync() => _severalSets ??= SeveralSetsAsync();

    private static async Task<byte[]> SeveralSetsAsync()
    {
        var source = await Synthetic4Csql.CreateAsync(Sql);
        async Task AddAssetAsync(string number)
        {
            await using var db = new SqlConnection(source);
            await db.OpenAsync();
            await using var add = new SqlCommand(
                $"SELECT * INTO #a FROM assets WHERE AssetNumber = N'A001'; UPDATE #a SET AssetNumber = N'{number}'; INSERT INTO assets SELECT * FROM #a;", db);
            await add.ExecuteNonQueryAsync();
        }
        try
        {
            return await BackupBytesAsync(new SqlConnectionStringBuilder(source).InitialCatalog, async append =>
            {
                await AddAssetAsync("A999");
                await append("NOINIT"); // a full backup that isn't copy-only: the differential's base
                await AddAssetAsync("A998");
                await append("DIFFERENTIAL, NOINIT");
            });
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    private static async Task<byte[]> SyntheticAsync()
    {
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try { return await BackupBytesAsync(new SqlConnectionStringBuilder(source).InitialCatalog); }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    private static async Task<byte[]> EmptyAsync()
    {
        var name = $"Empty_{Guid.NewGuid():N}";
        await ExecAsync($"CREATE DATABASE [{name}]");
        try { return await BackupBytesAsync(name); }
        finally { await ExecAsync($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]"); }
    }

    public static string Master => new SqlConnectionStringBuilder(Sql) { InitialCatalog = "master" }.ConnectionString;

    public static async Task ExecAsync(string sql)
    {
        await using var c = new SqlConnection(Master);
        await c.OpenAsync();
        await using var cmd = new SqlCommand(sql, c) { CommandTimeout = 300 };
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// SQL Server backs the database up into the shared folder and hands the file's bytes back (OPENROWSET reads it as SQL Server, so the runner
    /// needs no right to SQL Server's files); the file is then removed.
    /// </summary>
    /// <param name="then">Runs after the first backup (copy-only), with a way to append another backup of the database to the same file, with these options.</param>
    private static async Task<byte[]> BackupBytesAsync(string database, Func<Func<string, Task>, Task>? then = null)
    {
        var file = $"{database}.bak";
        var sqlPath = $"{SqlDir!.TrimEnd('/')}/{file}";
        await using var c = new SqlConnection(Master);
        await c.OpenAsync();
        async Task BackupAsync(string with)
        {
            await using var backup = new SqlCommand($"BACKUP DATABASE @db TO DISK = @disk WITH {with}", c) { CommandTimeout = 300 };
            backup.Parameters.AddWithValue("@db", database);
            backup.Parameters.AddWithValue("@disk", sqlPath);
            await backup.ExecuteNonQueryAsync();
        }
        try
        {
            await BackupAsync("COPY_ONLY, INIT, FORMAT");
            if (then is not null) await then(BackupAsync);
            await using var read = new SqlCommand($"SELECT BulkColumn FROM OPENROWSET(BULK N'{sqlPath.Replace("'", "''")}', SINGLE_BLOB) AS b", c) { CommandTimeout = 300 };
            return (byte[])(await read.ExecuteScalarAsync())!;
        }
        finally
        {
            try { File.Delete(Path.Combine(SharedDir!, file)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

/// <summary>
/// The machine's live connection failing as a database that is down does: once <see cref="Arm"/>ed, the next reads and writes throw what EF's
/// retrying strategy throws when its retries run out (<see cref="RetryLimitExceededException"/>).
/// </summary>
public sealed class LiveOutage : DbCommandInterceptor
{
    private int _reads, _writes, _failed;

    public int Failed => Volatile.Read(ref _failed);

    /// <summary>The next <paramref name="reads"/> queries and <paramref name="writes"/> other statements fail.</summary>
    public void Arm(int reads, int writes)
    {
        Volatile.Write(ref _reads, reads);
        Volatile.Write(ref _writes, writes);
    }

    private void Fail(ref int left)
    {
        if (Interlocked.Decrement(ref left) < 0) return;
        Interlocked.Increment(ref _failed);
        throw new RetryLimitExceededException("The live database is down (a test).", new TimeoutException());
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Fail(ref _reads);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken ct = default)
    {
        Fail(ref _reads);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Fail(ref _writes);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken ct = default)
    {
        Fail(ref _writes);
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// The import machine (0.29.7, spec 6.5 and 6.8): it claims a starting job, downloads its backup, restores it into its own SQL Server, then checks it
/// into an empty CMX database there (measuring the room it takes) or imports it into the live organization, reporting through the job's row; it
/// ends as soon as the row says the job isn't running any more, and always cleans up after itself.
/// </summary>
public class ImportMachineTests(ImportMachineFixture fx) : IClassFixture<ImportMachineFixture>
{
    private const string NeedsSql = "Set CMMS_TEST_SQL to run integration tests.";
    private const string NeedsShared = "Set CMMS_TEST_IMPORT_DIR and CMMS_TEST_IMPORT_SQL_DIR (a folder SQL Server shares; cmx-test-import) to run the restore tests.";
    private const string StartedBy = "Owner Person";

    private IServiceProvider Services => fx.Factory!.Services;
    private string LocalDir => Services.GetRequiredService<IConfiguration>()["Import:LocalDir"]!;

    private Task RunAsync(Guid job, Action<LegacyProgress>? observe = null) => ImportMachineWork.RunJobAsync(Services, job, observe, CancellationToken.None);

    /// <summary>A Ready backup of <paramref name="tenant"/> holding <paramref name="content"/>, in the app's backup store.</summary>
    private async Task<Guid> BackupAsync(Guid tenant, byte[] content)
    {
        var id = await DbAsync(fx, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var b = new LegacyBackup
            {
                TenantId = tenant, StorageKey = "", FileName = "4CSQL.bak", Bytes = content.Length, Status = LegacyBackupStatus.Ready, UploadedBy = StartedBy,
                StartedAt = now.AddMinutes(-10), ReadyAt = now.AddMinutes(-5),
            };
            b.StorageKey = BackupLimits.KeyOf(tenant, b.Id);
            db.LegacyBackups.Add(b);
            await db.SaveChangesAsync();
            return b.Id;
        });
        var path = Path.Combine(LocalDir, BackupLimits.KeyOf(tenant, id));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content);
        return id;
    }

    private Task<Guid> JobAsync(Guid tenant, Guid backup, LegacyJobKind kind, LegacyJobStatus status = LegacyJobStatus.Starting, Action<LegacyImportJob>? set = null) =>
        DbAsync(fx, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var j = new LegacyImportJob { TenantId = tenant, BackupId = backup, Kind = kind, Status = status, StartedBy = StartedBy, CreatedAt = now.AddMinutes(-2), StartedAt = now };
            set?.Invoke(j);
            db.LegacyImportJobs.Add(j);
            await db.SaveChangesAsync();
            return j.Id;
        });

    /// <summary>A check of <paramref name="backup"/> that passed, measuring 1 MB.</summary>
    private Task<Guid> PassedCheckAsync(Guid tenant, Guid backup) => JobAsync(tenant, backup, LegacyJobKind.Check, LegacyJobStatus.Done, j =>
    {
        j.MeasuredMb = 1;
        j.StartedAt = DateTimeOffset.UtcNow.AddMinutes(-30);
        j.FinishedAt = j.NotifiedAt = DateTimeOffset.UtcNow.AddMinutes(-20);
    });

    private Task<LegacyImportJob> RowAsync(Guid id) => DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AsNoTracking().SingleAsync(j => j.Id == id));

    /// <summary>Sets a job's status from another connection, as the console's Stop or the scheduler does while the machine runs.</summary>
    private void SetStatus(Guid id, LegacyJobStatus status, string? error = null)
    {
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<FourC.Cmms.Core.Data.CmmsDbContext>().LegacyImportJobs.IgnoreQueryFilters().Where(j => j.Id == id)
            .ExecuteUpdate(s => s.SetProperty(j => j.Status, status).SetProperty(j => j.Error, error).SetProperty(j => j.FinishedAt, DateTimeOffset.UtcNow));
    }

    /// <summary>A new organization with nothing in it (registered only), not being set up.</summary>
    private async Task<Guid> BareClientAsync()
    {
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/register", new { organizationName = "Bare Co", fullName = "Admin", email = Addr("bare"), password = "Passw0rd!x" }));
        return (await Ok(await c.GetAsync("/api/auth/me"))).GetProperty("tenant").GetProperty("id").GetGuid();
    }

    private Task InSetupAsync(Guid tenant) =>
        DbAsync(fx, db => db.Tenants.Where(t => t.Id == tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow.AddDays(-1))));

    private string WorkFile(Guid job) => Path.Combine(fx.WorkDir, $"{job:N}.bak");

    private static async Task<int> DatabasesAsync(params string[] names)
    {
        await using var c = new SqlConnection(ImportMachineFixture.Master);
        await c.OpenAsync();
        await using var cmd = new SqlCommand($"SELECT COUNT(*) FROM sys.databases WHERE name IN ({string.Join(", ", names.Select((_, i) => $"@n{i}"))})", c);
        for (var i = 0; i < names.Length; i++) cmd.Parameters.AddWithValue($"@n{i}", names[i]);
        return (int)(await cmd.ExecuteScalarAsync())!;
    }

    private static int DatabasesNow(params string[] names) => DatabasesAsync(names).GetAwaiter().GetResult();

    /// <summary>The live database's own rows: what a check must never change.</summary>
    private Task<(int Audit, int WorkOrders, int Assets, int Tenants)> LiveAsync() => DbAsync(fx, async db => (
        await db.AuditEntries.IgnoreQueryFilters().CountAsync(), await db.WorkOrders.IgnoreQueryFilters().CountAsync(),
        await db.Assets.IgnoreQueryFilters().CountAsync(), await db.Tenants.CountAsync()));

    private Task<(int Assets, int WorkOrders, int Imported)> ClientRowsAsync(Guid tenant) => DbAsync(fx, async db => (
        await db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == tenant), await db.WorkOrders.IgnoreQueryFilters().CountAsync(w => w.TenantId == tenant),
        await db.AuditEntries.IgnoreQueryFilters().CountAsync(a => a.TenantId == tenant && a.Action == LegacyImporter.ImportedAction)));

    // ---------------- Pure parts: no shared folder needed ----------------

    [Fact]
    public void Machine_sql_takes_the_password_when_set()
    {
        const string server = "Server=localhost,1433;User Id=sa;TrustServerCertificate=True";
        var without = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Import:MachineSql"] = server }).Build();
        Assert.Equal("", new SqlConnectionStringBuilder(ImportMachineWork.MachineSql(without)).Password);
        Assert.Equal("sa", new SqlConnectionStringBuilder(ImportMachineWork.MachineSql(without)).UserID);
        var with = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Import:MachineSql"] = server, ["Import:MachineSqlPassword"] = "S3cret;Pass=word" }).Build();
        var built = new SqlConnectionStringBuilder(ImportMachineWork.MachineSql(with));
        Assert.Equal("S3cret;Pass=word", built.Password);
        Assert.Equal("localhost,1433", built.DataSource);
        Assert.Throws<InvalidOperationException>(() => ImportMachineWork.MachineSql(new ConfigurationBuilder().Build()));
    }

    [Fact]
    public async Task A_sql_server_backup_starts_with_TAPE()
    {
        var dir = Directory.CreateTempSubdirectory("cmx-tape-").FullName;
        try
        {
            async Task<bool> Is(byte[] content)
            {
                var path = Path.Combine(dir, $"{Guid.NewGuid():N}.bak");
                await File.WriteAllBytesAsync(path, content);
                return await ImportMachineWork.IsSqlServerBackupAsync(path, CancellationToken.None);
            }
            Assert.True(await Is([.. "TAPE"u8, 0, 0, 1, 2, 3]));
            Assert.False(await Is("Not a backup at all, just some text.\n"u8.ToArray()));
            Assert.False(await Is("TAP"u8.ToArray()));
            Assert.False(await Is([]));
            Assert.False(await Is("tape and more"u8.ToArray()));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task The_command_needs_a_job_or_poll()
    {
        Assert.Equal(2, await LegacyImportCommand.RunAsync(["legacy-import"]));
        Assert.Equal(2, await LegacyImportCommand.RunAsync(["legacy-import", "--job", "not-a-job"]));
        Assert.Equal(2, await LegacyImportCommand.RunAsync(["legacy-import", "--everything"]));
    }

    [SkippableFact]
    public async Task Not_a_backup()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var before = await LiveAsync();
        var job = await JobAsync(client, await BackupAsync(client, "This is a text file, not a backup.\n"u8.ToArray()), LegacyJobKind.Check);

        await RunAsync(job);

        var row = await RowAsync(job);
        Assert.Equal((LegacyJobStatus.Failed, NotABackup), (row.Status, row.Error));
        Assert.NotNull(row.FinishedAt);
        Assert.NotNull(row.HeartbeatAt);
        Assert.Null(row.ReportJson);
        Assert.Equal(before, await LiveAsync());
        Assert.False(File.Exists(WorkFile(job)));
    }

    [SkippableFact]
    public async Task A_backup_gone_from_the_store_fails_the_job()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        // The imports bucket deletes a backup 7 days after its upload, while its row still says Ready.
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var backup = await BackupAsync(client, "TAPE"u8.ToArray());
        File.Delete(Path.Combine(LocalDir, BackupLimits.KeyOf(client, backup)));
        var job = await JobAsync(client, backup, LegacyJobKind.Check);

        await RunAsync(job);

        var row = await RowAsync(job);
        Assert.Equal((LegacyJobStatus.Failed, BackupNotFound), (row.Status, row.Error));
        Assert.False(File.Exists(WorkFile(job)));
    }

    [SkippableFact]
    public async Task Import_refused_at_start_when_the_client_was_suspended_meanwhile()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        // Three clients whose large imports waited for the night, each with a passed check: one suspended meanwhile, one deleted (switched off),
        // one set live. At start the machine checks the rules again: each job fails with the rule's words, and nothing is written.
        async Task<(Guid Client, Guid Job)> WaitedAsync(Func<Guid, Task> meanwhile)
        {
            var client = await BareClientAsync();
            var backup = await BackupAsync(client, "TAPE: never read, the rules stop the job first"u8.ToArray());
            await PassedCheckAsync(client, backup);
            var job = await JobAsync(client, backup, LegacyJobKind.Import);
            await meanwhile(client);
            return (client, job);
        }
        var suspended = await WaitedAsync(c => DbAsync(fx, db => db.Tenants.Where(t => t.Id == c).ExecuteUpdateAsync(s => s.SetProperty(t => t.State, SubscriptionState.Suspended))));
        var deleted = await WaitedAsync(c => DbAsync(fx, db => db.Tenants.Where(t => t.Id == c).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false))));
        var live = await WaitedAsync(c => DbAsync(fx, db => db.Tenants.Where(t => t.Id == c)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, (DateTimeOffset?)null).SetProperty(t => t.WentLiveAt, DateTimeOffset.UtcNow))));
        var before = await LiveAsync();

        foreach (var (client, job, refusal) in new[] { (suspended.Client, suspended.Job, NotWritable), (deleted.Client, deleted.Job, NotWritable), (live.Client, live.Job, AlreadyLive) })
        {
            await RunAsync(job);
            var row = await RowAsync(job);
            Assert.Equal((LegacyJobStatus.Failed, refusal), (row.Status, row.Error));
            Assert.False(File.Exists(WorkFile(job)));
            Assert.Equal((0, 0, 0), await ClientRowsAsync(client));
        }
        Assert.Equal(before, await LiveAsync());
        // The suspended client wasn't put into setup either.
        Assert.Null(await DbAsync(fx, db => db.Tenants.Where(t => t.Id == suspended.Client).Select(t => t.SetupSince).SingleAsync()));
    }

    [SkippableFact]
    public async Task Only_a_starting_job_is_claimed()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var beat = DateTimeOffset.UtcNow.AddMinutes(-1);
        foreach (var status in new[] { LegacyJobStatus.Queued, LegacyJobStatus.Waiting, LegacyJobStatus.Running, LegacyJobStatus.Stopping, LegacyJobStatus.Done,
                     LegacyJobStatus.Failed, LegacyJobStatus.Stopped })
        {
            var client = (await OrgAsync(fx, emailOn: false)).Tenant;
            var job = await JobAsync(client, await BackupAsync(client, "TAPE"u8.ToArray()), LegacyJobKind.Check, status, j => j.HeartbeatAt = beat);
            var before = await RowAsync(job);

            await RunAsync(job);

            var after = await RowAsync(job);
            Assert.Equal((before.Status, before.HeartbeatAt, before.FinishedAt, before.Error, before.Stage), (after.Status, after.HeartbeatAt, after.FinishedAt, after.Error, after.Stage));
            Assert.False(File.Exists(WorkFile(job)));
        }
        // A job that doesn't exist: nothing to do, no error.
        await RunAsync(Guid.NewGuid());
    }

    [SkippableFact]
    public async Task A_job_no_longer_running_ends_as_the_console_or_scheduler_left_it()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        // The console's Stop while the machine downloads: the machine ends it as stopped, before anything is restored.
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var stop = await JobAsync(client, await BackupAsync(client, "TAPE"u8.ToArray()), LegacyJobKind.Check);
        await RunAsync(stop, p => { if (p.Stage == ImportMachineWork.DownloadStage) SetStatus(stop, LegacyJobStatus.Stopping); });
        var stopped = await RowAsync(stop);
        Assert.Equal(LegacyJobStatus.Stopped, stopped.Status);
        Assert.Null(stopped.Error);
        Assert.NotNull(stopped.FinishedAt);
        Assert.False(File.Exists(WorkFile(stop)));

        // The scheduler already marked it (a Poll job stopped, or a silent machine failed): the machine ends and leaves the row as it is.
        foreach (var (status, error) in new[] { (LegacyJobStatus.Stopped, (string?)null), (LegacyJobStatus.Failed, MachineSilent) })
        {
            var other = (await OrgAsync(fx, emailOn: false)).Tenant;
            var job = await JobAsync(other, await BackupAsync(other, "TAPE"u8.ToArray()), LegacyJobKind.Check);
            await RunAsync(job, p => { if (p.Stage == ImportMachineWork.DownloadStage) SetStatus(job, status, error); });
            var row = await RowAsync(job);
            Assert.Equal((status, error), (row.Status, row.Error));
            Assert.Null(row.ReportJson);
        }
    }

    [SkippableFact]
    public async Task A_failed_job_still_cleans_up()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var job = await JobAsync(client, await BackupAsync(client, "Plain text"u8.ToArray()), LegacyJobKind.Check);
        // Databases of this job left on the machine's SQL Server (a machine that died half-way locally): they go too.
        await ImportMachineFixture.ExecAsync($"CREATE DATABASE [{ImportMachineWork.LegacyDatabase(job)}]; CREATE DATABASE [{ImportMachineWork.CheckDatabase(job)}]");
        Assert.Equal(2, await DatabasesAsync(ImportMachineWork.LegacyDatabase(job), ImportMachineWork.CheckDatabase(job)));

        await RunAsync(job);

        Assert.Equal(NotABackup, (await RowAsync(job)).Error);
        Assert.Equal(0, await DatabasesAsync(ImportMachineWork.LegacyDatabase(job), ImportMachineWork.CheckDatabase(job)));
        Assert.False(File.Exists(WorkFile(job)));
    }

    // ---------------- Restores: SQL Server and the tests share a folder ----------------

    [SkippableFact]
    public async Task Check_reports_and_measures_without_touching_live()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        Skip.IfNot(fx.CanRestore, NeedsShared);
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var job = await JobAsync(client, await BackupAsync(client, await fx.SyntheticBackupAsync()), LegacyJobKind.Check);
        var before = await LiveAsync();
        var stages = new List<string>();
        LegacyImportJob? reading = null;

        await RunAsync(job, p =>
        {
            if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage);
            // As the import starts, the row says where the machine got to.
            if (p.Stage == LegacyImporter.Stages[0] && reading is null) reading = RowAsync(job).GetAwaiter().GetResult();
        });

        var row = await RowAsync(job);
        Assert.True(row.Status == LegacyJobStatus.Done, $"{row.Status}: {row.Error}");
        Assert.Null(row.Error);
        Assert.NotNull(row.FinishedAt);
        Assert.Equal((LegacyJobStatus.Running, 13), (reading!.Status, reading.Steps));
        // Its own last stage (step 0), or the import's first if a 30-second beat came in between.
        Assert.Contains((reading.Stage!, reading.Step), new[] { (ImportMachineWork.PrepareStage, 0), (LegacyImporter.Stages[0], 1) });
        Assert.True(reading.HeartbeatAt >= row.StartedAt, $"beat {reading.HeartbeatAt:O}, started {row.StartedAt:O}");
        Assert.Equal(("Lists", 12, 13), (row.Stage, row.Step, row.Steps)); // a check is no mirror sync: it ends before the Remove stage
        Assert.True(row.MeasuredMb > 0, $"measured {row.MeasuredMb} MB");
        var report = JsonSerializer.Deserialize<LegacyReport>(row.ReportJson!)!;
        Assert.Equal(120, report.Counts["Asset"].Created);
        Assert.Equal(300, report.Counts["Work order"].Created);
        Assert.Equal("6.108.1.1", report.LegacyVersion);
        Assert.DoesNotContain(report.Warnings, w => w.StartsWith("This backup file holds", StringComparison.Ordinal));
        // Nothing reached the live database but the job's own row.
        Assert.Equal(before, await LiveAsync());
        Assert.Equal((0, 0, 0), await ClientRowsAsync(client));
        // It went through the machine's own stages, then every stage of the import but a mirror sync's last one.
        Assert.Equal([ImportMachineWork.DownloadStage, ImportMachineWork.RestoreStage, ImportMachineWork.PrepareStage, .. LegacyImporter.Stages.SkipLast(1)], stages);
    }

    [SkippableFact]
    public async Task Import_puts_the_client_in_setup_and_imports()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        Skip.IfNot(fx.CanRestore, NeedsShared);
        var client = await BareClientAsync();
        var backup = await BackupAsync(client, await fx.SyntheticBackupAsync());
        await PassedCheckAsync(client, backup);
        var job = await JobAsync(client, backup, LegacyJobKind.Import);
        var started = DateTimeOffset.UtcNow;

        await RunAsync(job);

        var row = await RowAsync(job);
        Assert.True(row.Status == LegacyJobStatus.Done, $"{row.Status}: {row.Error}");
        Assert.Equal(120, JsonSerializer.Deserialize<LegacyReport>(row.ReportJson!)!.Counts["Asset"].Created);
        var setup = await DbAsync(fx, db => db.Tenants.Where(t => t.Id == client).Select(t => t.SetupSince).SingleAsync());
        Assert.True(setup >= started.AddSeconds(-1), $"setup since {setup:O}");
        Assert.Equal((120, 300, 1), await ClientRowsAsync(client));
        // One activity line, by CWorks for the Owner who started it.
        var line = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().SingleAsync(a => a.TenantId == client && a.Action == LegacyImporter.ImportedAction));
        Assert.Equal($"CWorks ({StartedBy})", line.UserName);
        Assert.False(File.Exists(WorkFile(job)));
        Assert.Equal(0, await DatabasesAsync(ImportMachineWork.LegacyDatabase(job), ImportMachineWork.CheckDatabase(job)));
    }

    [SkippableFact]
    public async Task Not_a_4csql_database()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        Skip.IfNot(fx.CanRestore, NeedsShared);
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var job = await JobAsync(client, await BackupAsync(client, await fx.EmptyBackupAsync()), LegacyJobKind.Check);

        await RunAsync(job);

        var row = await RowAsync(job);
        Assert.Equal((LegacyJobStatus.Failed, Not4Csql), (row.Status, row.Error));
        Assert.Equal(0, await DatabasesAsync(ImportMachineWork.LegacyDatabase(job), ImportMachineWork.CheckDatabase(job)));
    }

    [SkippableFact]
    public async Task Restore_error_is_reported()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        Skip.IfNot(fx.CanRestore, NeedsShared);
        // It starts like a backup, but SQL Server can't read it.
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var broken = Encoding.ASCII.GetBytes("TAPE").Concat(Enumerable.Range(0, 64 * 1024).Select(i => (byte)(i * 7))).ToArray();
        var job = await JobAsync(client, await BackupAsync(client, broken), LegacyJobKind.Check);

        await RunAsync(job);

        var row = await RowAsync(job);
        Assert.Equal(LegacyJobStatus.Failed, row.Status);
        var prefix = string.Format(RestoreFailed, "");
        Assert.StartsWith(prefix, row.Error);
        Assert.True(row.Error!.Length > prefix.Length + 10, row.Error); // SQL Server's own words follow
        Assert.True(row.Error.Length <= 1000);
        Assert.Equal(0, await DatabasesAsync(ImportMachineWork.LegacyDatabase(job), ImportMachineWork.CheckDatabase(job)));
        Assert.False(File.Exists(WorkFile(job)));
    }

    [SkippableFact]
    public async Task Stopping_between_batches_ends_stopped()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        Skip.IfNot(fx.CanRestore, NeedsShared);
        var client = await BareClientAsync();
        var backup = await BackupAsync(client, await fx.SyntheticBackupAsync());
        await PassedCheckAsync(client, backup);
        var job = await JobAsync(client, backup, LegacyJobKind.Import);

        // The console's Stop once the assets are saved.
        await RunAsync(job, p => { if (p.Stage == "Assets" && p.Done > 0) SetStatus(job, LegacyJobStatus.Stopping); });

        var row = await RowAsync(job);
        Assert.Equal(LegacyJobStatus.Stopped, row.Status);
        Assert.Null(row.Error);
        Assert.Null(row.ReportJson);
        // What was saved stays (the assets); nothing after the stop (no work orders, no activity line).
        var (assets, workOrders, imported) = await ClientRowsAsync(client);
        Assert.True(assets > 0, "the assets saved before the stop stay");
        Assert.Equal((0, 0), (workOrders, imported));
        Assert.Equal(0, await DatabasesAsync(ImportMachineWork.LegacyDatabase(job), ImportMachineWork.CheckDatabase(job)));
        Assert.False(File.Exists(WorkFile(job)));
    }

    [SkippableFact]
    public async Task Temporary_databases_are_dropped()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        Skip.IfNot(fx.CanRestore, NeedsShared);
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var job = await JobAsync(client, await BackupAsync(client, await fx.SyntheticBackupAsync()), LegacyJobKind.Check);
        var legacy = ImportMachineWork.LegacyDatabase(job);
        var check = ImportMachineWork.CheckDatabase(job);
        int? during = null;
        var downloaded = false;

        await RunAsync(job, p =>
        {
            if (p.Stage != "Assets" || during is not null) return;
            during = DatabasesNow(legacy, check);
            downloaded = File.Exists(WorkFile(job));
        });

        Assert.Equal(LegacyJobStatus.Done, (await RowAsync(job)).Status);
        // Both were there while it imported, and the download too; none is left.
        Assert.Equal(2, during);
        Assert.True(downloaded);
        Assert.Equal(0, await DatabasesAsync(legacy, check));
        Assert.False(File.Exists(WorkFile(job)));
    }

    [SkippableFact]
    public async Task A_file_with_several_backups_restores_the_newest()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        Skip.IfNot(fx.CanRestore, NeedsShared);
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var job = await JobAsync(client, await BackupAsync(client, await fx.SeveralBackupsAsync()), LegacyJobKind.Check);

        await RunAsync(job);

        var row = await RowAsync(job);
        Assert.True(row.Status == LegacyJobStatus.Done, $"{row.Status}: {row.Error}");
        var report = JsonSerializer.Deserialize<LegacyReport>(row.ReportJson!)!;
        // The newest full backup (with A999), not the first in the file; the differential after it (A998) isn't applied.
        Assert.Equal(121, report.Counts["Asset"].Created);
        // The report says so first, with when that backup was taken, and that a later change in the file was left out.
        Assert.Matches(new Regex(@"^This backup file holds 3 backups; the newest full backup \(taken \d{4}-\d{2}-\d{2} \d{2}:\d{2}\) was used\. "
            + @"Differential or log backups after it in the file were not applied \(1\): send a full backup taken after the last change\.$"), report.Warnings[0]);
    }

    /// <summary>No database needed: the note for a file with several backups, with and without later ones left out.</summary>
    [Fact]
    public void The_several_backups_note_says_what_was_left_out()
    {
        var at = new DateTime(2026, 11, 30, 21, 5, 0);
        Assert.Equal("This backup file holds 2 backups; the newest (taken 2026-11-30 21:05) was used.", ImportMachineWork.SeveralBackupsNote(2, at, 0));
        Assert.Equal("This backup file holds 4 backups; the newest full backup (taken 2026-11-30 21:05) was used. Differential or log backups after it "
            + "in the file were not applied (2): send a full backup taken after the last change.", ImportMachineWork.SeveralBackupsNote(4, at, 2));
        Assert.Equal("This backup file holds 2 backups; the newest (taken unknown) was used.", ImportMachineWork.SeveralBackupsNote(2, null, 0));
    }

    [SkippableFact]
    public async Task A_live_database_outage_doesnt_end_a_check()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        Skip.IfNot(fx.CanRestore, NeedsShared);
        var client = (await OrgAsync(fx, emailOn: false)).Tenant;
        var job = await JobAsync(client, await BackupAsync(client, await fx.SyntheticBackupAsync()), LegacyJobKind.Check);
        var failedBefore = fx.Outage.Failed;
        var armed = false;
        DateTimeOffset over = default;
        DateTimeOffset? beatAfter = null;

        await RunAsync(job, p =>
        {
            if (p.Stage == "Assets" && !armed)
            {
                // The live database goes away while the importer works on the machine's own SQL Server: two beats (one a second here) fail while the
                // importer waits, then the machine's read of its row.
                armed = true;
                fx.Outage.Arm(reads: 1, writes: 2);
                Thread.Sleep(2500);
            }
            else if (p.Stage == "Lists" && beatAfter is null)
            {
                // It's back: the machine still beats (only its beats write the row while the importer waits here).
                over = DateTimeOffset.UtcNow;
                Thread.Sleep(2500);
                beatAfter = RowAsync(job).GetAwaiter().GetResult().HeartbeatAt;
            }
        });

        Assert.Equal(3, fx.Outage.Failed - failedBefore);
        var row = await RowAsync(job);
        Assert.True(row.Status == LegacyJobStatus.Done, $"{row.Status}: {row.Error}");
        Assert.Equal(120, JsonSerializer.Deserialize<LegacyReport>(row.ReportJson!)!.Counts["Asset"].Created);
        Assert.True(beatAfter > over, $"last beat {beatAfter:O}, outage over at {over:O}");
    }
}
