using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Migration;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The 4CSQL import machine's work (0.29.7, spec 6.5 and 6.8): one check or import. On AWS the machine is a Fargate task, the app's own image
/// started with <c>legacy-import --job &lt;id&gt;</c> beside a SQL Server 2022 Express container of its own; locally the compose import service
/// polls for jobs (<see cref="LegacyImportCommand"/>). It reports through the job's row in the live database, in this order:
/// <list type="number">
/// <item>It claims the job: only a <c>Starting</c> job becomes <c>Running</c> (a conditional update), so a job the scheduler has already
/// stopped or failed, or another machine took, is left alone. From then on it beats every 30 s (<see cref="HeartbeatEvery"/>, or
/// <c>Import:HeartbeatSeconds</c>), writing where it is (stage, step, rows done of the stage's total). A beat that fails is logged and the next one
/// tried, so an outage of the live database doesn't end a run that doesn't need it.</item>
/// <item>An import checks the rules again first (<see cref="LegacyImportRules.CanImport"/>): a client can be suspended, deleted or set live while
/// its large import waits for the night. A refusal fails the job with the rule's words and nothing is written.</item>
/// <item>It downloads the backup to <c>Import:WorkDir</c>, checks that it is a SQL Server backup (it starts with <c>TAPE</c>), restores it on
/// <c>Import:MachineSql</c> as <see cref="LegacyDatabase"/> (the newest full backup when the file holds several; SQL Server reads it from
/// <c>Import:SqlWorkDir</c>, the same folder as SQL Server
/// sees it) and checks that it is 4CSQL (it has <c>workorders</c> and <c>assets</c>).</item>
/// <item>A <b>check</b> imports into an empty CMX database on the machine's SQL Server (<see cref="CheckDatabase"/>, migrated, with an organization
/// of the client's name) and measures the room the import takes there: the pages in use after it less those before
/// (<see cref="DatabaseSize.UsedPagesAsync"/>). It writes nothing to the live database but its job's row.</item>
/// <item>An <b>import</b> checks the rules once more (the restore took a while), puts the client into setup if it isn't yet, and imports into
/// the live organization as "CWorks (operator)".</item>
/// <item>The report goes into the job's row and the job is <c>Done</c>.</item>
/// </list>
/// A job of the client's live link (0.45.0, <see cref="LegacyImportJob.LinkId"/>) opens the link instead of downloading and restoring: the link
/// and its secret are read (gone: <see cref="LegacyImportTexts.LinkGone"/>), the link is opened read-only (<see cref="LinkConnection.Build"/>) and
/// its login probed (D13), every failure a fixed text (D12). Then a test reports what the server and the database are (<see cref="LinkFacts"/>), a
/// check and an import run as for a backup, and a sync is an import that mirrors (it removes what 4CSQL no longer has, D7). A link lost later in
/// the run ends the job with <see cref="LegacyImportTexts.LinkUnreachable"/>, before the Remove stage; once the link is open, no error's own words
/// reach the job's row (they can name the link's server or login).
/// It ends as soon as the row says the job isn't running any more: it reads the row at every batch the importer saves (its progress callback)
/// and at every beat, and a job the console is stopping ends <c>Stopped</c>; whatever was saved stays (6.8). Its last word (Done, Failed) is
/// written only while the job is still <c>Running</c>, so it never overwrites what the console or the scheduler decided. Whatever happens, it
/// drops both temporary databases and deletes the download. Its log lines carry the job's id, stages, timings and counts only.
/// </summary>
public static class ImportMachineWork
{
    /// <summary>The machine's own stages before the importer's (<see cref="LegacyImporter.Stages"/>); they report step 0.</summary>
    public const string DownloadStage = "Downloading the backup";
    public const string RestoreStage = "Restoring the backup";
    public const string PrepareStage = "Preparing the check";
    /// <summary>0.45.0: a job of the live link opens it and checks its login here, instead of the download and the restore.</summary>
    public const string ConnectStage = "Connecting to the live link";

    /// <summary>How often the machine writes where it is (the scheduler fails a job silent for 10 minutes), unless <c>Import:HeartbeatSeconds</c> says.</summary>
    public static readonly TimeSpan HeartbeatEvery = TimeSpan.FromSeconds(30);

    /// <summary>
    /// EF interceptors registered under this key (keyed services) are added to the machine's connection to the live database. Nothing registers any
    /// in the app; the tests make that connection fail there.
    /// </summary>
    public const string LiveInterceptorsKey = "import-machine-live";

    /// <summary>The restored 4CSQL database of one job, on the machine's SQL Server.</summary>
    public static string LegacyDatabase(Guid jobId) => $"Legacy_{jobId:N}";

    /// <summary>The empty CMX database a check imports into, on the machine's SQL Server.</summary>
    public static string CheckDatabase(Guid jobId) => $"CmxCheck_{jobId:N}";

    /// <summary>
    /// The report's first warning for a file holding <paramref name="sets"/> backups, the newest full one (taken <paramref name="taken"/>) restored:
    /// when <paramref name="later"/> differential or log backups follow it in the file, it says they were not applied (only the full backup is
    /// restored, so changes after it are missing) and asks for a full backup taken after the last change.
    /// </summary>
    public static string SeveralBackupsNote(int sets, DateTime? taken, int later)
    {
        var when = taken?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "unknown";
        return later > 0
            ? string.Format(CultureInfo.InvariantCulture, LegacyImportTexts.SeveralBackupsLaterLeftOut, sets, when, later)
            : string.Format(CultureInfo.InvariantCulture, LegacyImportTexts.SeveralBackups, sets, when);
    }

    /// <summary>
    /// The machine's SQL Server: <c>Import:MachineSql</c>, with <c>Import:MachineSqlPassword</c> as its password when that is set (on AWS the
    /// password comes from a secret, so it is never written into the connection string).
    /// </summary>
    public static string MachineSql(IConfiguration config)
    {
        var cs = config["Import:MachineSql"] is { Length: > 0 } s ? s : throw new InvalidOperationException("Import:MachineSql isn't set, so the import machine has no SQL Server.");
        return config["Import:MachineSqlPassword"] is { Length: > 0 } password ? new SqlConnectionStringBuilder(cs) { Password = password }.ConnectionString : cs;
    }

    /// <summary>Whether the file is a SQL Server backup: it starts with the Microsoft Tape Format's <c>TAPE</c>.</summary>
    public static async Task<bool> IsSqlServerBackupAsync(string path, CancellationToken ct)
    {
        var head = new byte[4];
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        var read = await file.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        return read == head.Length && head.AsSpan().SequenceEqual("TAPE"u8);
    }

    /// <summary>Runs the job <paramref name="jobId"/> if it is starting (see the class); returns when it has ended, or at once.</summary>
    public static Task RunJobAsync(IServiceProvider sp, Guid jobId, CancellationToken ct) => RunJobAsync(sp, jobId, observe: null, ct);

    /// <summary>
    /// The same, with <paramref name="observe"/> seeing where the job is each time the machine reports it (its own stages, and every report of the
    /// importer), just before the machine reads the job's row again: the tests stop a job there.
    /// </summary>
    public static async Task RunJobAsync(IServiceProvider sp, Guid jobId, Action<LegacyProgress>? observe, CancellationToken ct)
    {
        var config = sp.GetRequiredService<IConfiguration>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ImportMachineWork).FullName!);
        var live = LiveOptions(config, sp.GetKeyedServices<IInterceptor>(LiveInterceptorsKey));
        var now = DateTimeOffset.UtcNow;
        LegacyImportJob job;
        await using (var db = Root(live))
        {
            if (await Jobs(db).Where(j => j.Id == jobId && j.Status == LegacyJobStatus.Starting)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Running).SetProperty(j => j.HeartbeatAt, now)
                        .SetProperty(j => j.Step, 0).SetProperty(j => j.Steps, LegacyImporter.Stages.Count)
                        .SetProperty(j => j.Done, 0L).SetProperty(j => j.Total, 0L), ct) == 0)
            {
                log.LogInformation("4CSQL job {JobId} isn't starting, so this machine leaves it", jobId);
                return;
            }
            job = await Jobs(db).AsNoTracking().SingleAsync(j => j.Id == jobId, ct);
        }
        log.LogInformation("4CSQL job {JobId} ({Kind}) running", job.Id, job.Kind);
        using var machineRun = new MachineRun(job, config, sp.GetRequiredService<IBackupStore>(), sp.GetRequiredService<ILegacyLinkSecrets>(), live, log, observe, ct);
        await machineRun.RunAsync();
    }

    /// <summary>
    /// The live database, as the app reaches it (<see cref="DatabaseConnection.Build"/>), with the command line's longer command timeout: the
    /// importer's set-based statements can take longer than a web request's.
    /// </summary>
    internal static DbContextOptions<CmmsDbContext> LiveOptions(IConfiguration config, IEnumerable<IInterceptor>? interceptors = null)
    {
        var options = new DbContextOptionsBuilder<CmmsDbContext>().UseSqlServer(DatabaseConnection.Build(config),
            sql => sql.EnableRetryOnFailure(3).UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery).CommandTimeout(300));
        if (interceptors?.ToList() is { Count: > 0 } added) options.AddInterceptors(added);
        return options.Options;
    }

    /// <summary>A context bound to no organization, for the job rows (every query names its job).</summary>
    internal static CmmsDbContext Root(DbContextOptions<CmmsDbContext> options) => new(options, new FixedTenantContext(null, source: "Import"));

    internal static IQueryable<LegacyImportJob> Jobs(CmmsDbContext db) => db.LegacyImportJobs.IgnoreQueryFilters();

    /// <summary>A refusal the operator reads as the job's error (the words are the console's, from <see cref="LegacyImportTexts"/>).</summary>
    private sealed class Refusal(string reason, string message) : Exception(message)
    {
        /// <summary>For the log: which refusal, never its words (a restore error carries SQL Server's).</summary>
        public string Reason { get; } = reason;
    }

    /// <summary>One claimed job, from the download to the clean-up. Its progress callback is the importer's.</summary>
    private sealed class MachineRun : IProgress<LegacyProgress>, IDisposable
    {
        private readonly LegacyImportJob _job;
        private readonly IConfiguration _config;
        private readonly IBackupStore _store;
        private readonly ILegacyLinkSecrets _secrets;
        private readonly DbContextOptions<CmmsDbContext> _live;
        private readonly ILogger _log;
        private readonly Action<LegacyProgress>? _observe;
        /// <summary>Cancelled when the job's row isn't running any more, or the machine is shutting down.</summary>
        private readonly CancellationTokenSource _stop;
        private readonly CancellationTokenSource _beats = new();
        private readonly Lock _gate = new();
        private readonly string _workFile, _sqlFile, _master, _legacyCs, _checkCs;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private LegacyProgress _at;
        private string? _logged;
        /// <summary>The run has opened (or is opening) the client's live link: from then on no error's own words are shown (D12).</summary>
        private bool _onLink;
        /// <summary>For the report, when the backup file held several backups: which one was restored.</summary>
        private string? _restoreNote;

        public MachineRun(LegacyImportJob job, IConfiguration config, IBackupStore store, ILegacyLinkSecrets secrets, DbContextOptions<CmmsDbContext> live, ILogger log,
            Action<LegacyProgress>? observe, CancellationToken ct)
        {
            (_job, _config, _store, _secrets, _live, _log, _observe) = (job, config, store, secrets, live, log, observe);
            _at = new LegacyProgress(job.LinkId is null ? DownloadStage : ConnectStage, 0, LegacyImporter.Stages.Count, 0, 0);
            _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var workDir = config["Import:WorkDir"] is { Length: > 0 } w ? w : Path.Combine(Path.GetTempPath(), "cmx-import");
            var sqlDir = config["Import:SqlWorkDir"] is { Length: > 0 } q ? q : workDir;
            var file = $"{job.Id:N}.bak";
            _workFile = Path.Combine(workDir, file);
            _sqlFile = $"{sqlDir.TrimEnd('/', '\\')}/{file}";
            // Read lazily, so a machine without Import:MachineSql still fails its job with words instead of leaving it to the watch.
            _master = _legacyCs = _checkCs = "";
            try
            {
                var machine = MachineSql(config);
                _master = new SqlConnectionStringBuilder(machine) { InitialCatalog = "master" }.ConnectionString;
                _legacyCs = new SqlConnectionStringBuilder(machine) { InitialCatalog = LegacyDatabase(job.Id) }.ConnectionString;
                _checkCs = new SqlConnectionStringBuilder(machine) { InitialCatalog = CheckDatabase(job.Id) }.ConnectionString;
            }
            catch (InvalidOperationException) { }
        }

        private CancellationToken Token => _stop.Token;
        private string Actor => $"CWorks ({_job.StartedBy})";

        public async Task RunAsync()
        {
            var beating = BeatEveryAsync();
            try
            {
                await WorkAsync();
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                // The row moved on (the console's Stop, or the scheduler's watch), or the machine is being shut down: a job being stopped is now
                // stopped, anything else stays as the console or the scheduler left it.
                await EndStoppedAsync();
            }
            catch (Refusal r)
            {
                _log.LogWarning("4CSQL job {JobId} failed: {Reason}", _job.Id, r.Reason);
                await FailAsync(r.Message);
            }
            catch (Exception e)
            {
                // The type and the stack trace only: a database error's message can carry a server's address. The operator reads the message, but
                // only its type once the live link is open: SQL Server's words can name the link's server or login (D12).
                _log.LogError("4CSQL job {JobId} failed ({Error}) {StackTrace}", _job.Id, e.GetType().Name, e.StackTrace);
                await FailAsync(string.Format(LegacyImportTexts.MachineError, _onLink ? e.GetType().Name : Words(e.GetBaseException().Message)));
            }
            finally
            {
                await _beats.CancelAsync();
                await beating;
                await CleanUpAsync();
            }
        }

        private async Task WorkAsync()
        {
            // A large import waits for the night, and the client may have been suspended, deleted or set live meanwhile (or, for a sync, shadow
            // sync stopped): nothing is downloaded or read then.
            if (_job.Kind is LegacyJobKind.Import or LegacyJobKind.Sync) await RulesAsync();
            if (_job.LinkId is not null)
            {
                await LinkWorkAsync();
                return;
            }

            await StageAsync(DownloadStage);
            if (_master.Length == 0) MachineSql(_config); // throws, with what is missing
            LegacyBackup? backup;
            await using (var db = Root(_live))
                backup = await db.LegacyBackups.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(b => b.Id == _job.BackupId && b.TenantId == _job.TenantId && b.Status == LegacyBackupStatus.Ready, Token);
            // The imports bucket deletes a backup 7 days after its upload, while its row still says Ready.
            if (backup is null || await _store.SizeAsync(backup.StorageKey, Token) is null) throw new Refusal("backup gone", LegacyImportTexts.BackupNotFound);
            Directory.CreateDirectory(Path.GetDirectoryName(_workFile)!);
            await _store.DownloadAsync(backup.StorageKey, _workFile, Token);
            if (!await IsSqlServerBackupAsync(_workFile, Token)) throw new Refusal("not a backup", LegacyImportTexts.NotABackup);

            await StageAsync(RestoreStage);
            await RestoreAsync();
            await using var legacy = new SqlConnection(_legacyCs);
            await legacy.OpenAsync(Token);
            await using (var probe = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'workorders', N'U') IS NOT NULL AND OBJECT_ID(N'assets', N'U') IS NOT NULL THEN 1 ELSE 0 END", legacy))
                if ((int)(await probe.ExecuteScalarAsync(Token))! != 1) throw new Refusal("not 4CSQL", LegacyImportTexts.Not4Csql);

            await ReadAsync(legacy);
        }

        /// <summary>What the job does with 4CSQL once it is open, the restored backup or the live link alike.</summary>
        private Task ReadAsync(SqlConnection legacy) => _job.Kind switch
        {
            LegacyJobKind.TestLink => TestLinkAsync(legacy),
            LegacyJobKind.Check => CheckAsync(legacy),
            _ => ImportAsync(legacy), // an import, or a sync (an import that mirrors)
        };

        /// <summary>
        /// The live link, in place of the download and the restore (0.45.0): the link and its secret are read (a link removed since the job was
        /// queued, or its secret, is <see cref="LegacyImportTexts.LinkGone"/>), the link is opened and its login probed (D13; a failure to open is
        /// one of D12's fixed texts), then 4CSQL is read as a restored backup is. A failure of the link later in the run is
        /// <see cref="LegacyImportTexts.LinkUnreachable"/>: the run ends there, so a sync never reaches its Remove stage after a partial read.
        /// </summary>
        private async Task LinkWorkAsync()
        {
            await StageAsync(ConnectStage);
            if (_job.Kind == LegacyJobKind.Check && _master.Length == 0) MachineSql(_config); // a check needs the machine's SQL Server: throws, with what is missing
            LegacyLink? link;
            await using (var db = Root(_live))
                link = await db.LegacyLinks.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(l => l.Id == _job.LinkId && l.TenantId == _job.TenantId, Token);
            if (link is null) throw new Refusal("link gone", LegacyImportTexts.LinkGone);
            LegacyLinkDetails? read;
            try
            {
                read = await _secrets.ReadAsync(link.SecretName, Token);
            }
            catch (Exception e) when (!Token.IsCancellationRequested)
            {
                // M9-5: the store's words (an AWS error names the secret, the role and the account) go to the server log only; the operator reads
                // a fixed text. The store never puts the details themselves in an exception (FromJson returns null rather than throw).
                _log.LogWarning("4CSQL job {JobId}: the link's secret couldn't be read ({Error}: {Message})", _job.Id, e.GetType().Name, e.Message);
                throw new Refusal("link secret unreadable", LegacyImportTexts.LinkUnreadable);
            }
            if (read is not { } details) throw new Refusal("link gone", LegacyImportTexts.LinkGone);

            _onLink = true;
            await using var legacy = new SqlConnection(LinkConnection.Build(details));
            string? refused;
            try
            {
                await legacy.OpenAsync(Token);
                refused = await LinkConnection.ProbeAsync(legacy, Token);
            }
            catch (Exception e) when (!Token.IsCancellationRequested)
            {
                throw LinkFailed(LinkConnection.CodeOf(LinkConnection.SqlNumber(e), e), e);
            }
            if (refused is not null) throw new Refusal("link refused by its probe", refused);

            try
            {
                await ReadAsync(legacy);
            }
            catch (Exception e) when (!Token.IsCancellationRequested && e is not Refusal && FromLink(legacy, e))
            {
                throw LinkFailed(LinkFailure.Unreachable, e);
            }
        }

        /// <summary>
        /// Whether <paramref name="e"/> is the link's: the link is no longer open (lost, or closed by SQL Server's error; <c>Legacy.Try</c> rethrows
        /// such an error instead of skipping the table), or a SQL error inside it came over the link's connection. Anything else (the live database,
        /// the machine's own SQL Server, the importer) is not the link's.
        /// </summary>
        private static bool FromLink(SqlConnection link, Exception e)
        {
            if (link.State != ConnectionState.Open) return true;
            var id = link.ClientConnectionId;
            return SqlErrors(e).Any(x => x.ClientConnectionId == id);
        }

        private static IEnumerable<SqlException> SqlErrors(Exception? e)
        {
            for (var depth = 0; e is not null && depth < 8; depth++, e = e.InnerException)
            {
                if (e is SqlException sql) yield return sql;
                if (e is AggregateException many)
                    foreach (var inner in many.InnerExceptions.SelectMany(SqlErrors)) yield return inner;
            }
        }

        /// <summary>A failure of the link: D12's fixed text for the job, and its log line (the code and SQL Server's error number, never its words).</summary>
        private static Refusal LinkFailed(LinkFailure failure, Exception e) =>
            new($"link failed: {LinkConnection.CodeName(failure)} (SQL error {LinkConnection.SqlNumber(e)?.ToString(CultureInfo.InvariantCulture) ?? "none"})",
                LinkConnection.TextOf(failure));

        /// <summary>A test of the link: what the server and the database are (<see cref="LinkFacts"/>), as the job's report. Nothing else is read.</summary>
        private async Task TestLinkAsync(SqlConnection legacy)
        {
            var facts = await LinkConnection.FactsAsync(legacy, Token);
            if (await SaveDoneAsync(JsonSerializer.Serialize(facts, FactsJson), measuredMb: null))
                _log.LogInformation("4CSQL job {JobId} ({Kind}) done in {Seconds} s", _job.Id, _job.Kind, Math.Round(_clock.Elapsed.TotalSeconds));
        }

        /// <summary>
        /// The rules for an import (<see cref="LegacyImportRules.CanImport"/>) or a sync (<see cref="LegacyImportRules.CanSync"/>), checked again now; a
        /// refusal ends the job with the rule's words. An import from the link counts only a check of it since it was last saved (D5).
        /// </summary>
        private async Task RulesAsync()
        {
            await using var db = new CmmsDbContext(_live, new FixedTenantContext(_job.TenantId, source: "Import"));
            var limitMb = LegacyImportRules.LimitMb(_config);
            if (_job.Kind == LegacyJobKind.Sync)
            {
                if (LegacyImportRules.CanSync(await LegacyImportRules.SyncFactsAsync(db, limitMb, Token)) is { } no) throw new Refusal("refused by the sync rules", no);
                return;
            }
            var source = LegacySource.Of(_job);
            DateTimeOffset? since = null;
            if (source.LinkId is { } linkId)
                since = await db.LegacyLinks.AsNoTracking().Where(l => l.Id == linkId).Select(l => (DateTimeOffset?)l.SavedAt).FirstOrDefaultAsync(Token)
                    ?? throw new Refusal("link gone", LegacyImportTexts.LinkGone);
            var check = await LegacyImportRules.LastCheckAsync(db, source, since, Token);
            var facts = await LegacyImportRules.FactsAsync(db, limitMb, check, Token);
            if (LegacyImportRules.CanImport(facts, source) is { } refusal) throw new Refusal("refused by the import rules", refusal);
        }

        /// <summary>
        /// RESTORE HEADERONLY (which backup in the file), RESTORE FILELISTONLY, then RESTORE DATABASE with every file moved to the server's own folders.
        /// Any error is SQL Server's words.
        /// </summary>
        private async Task RestoreAsync()
        {
            try
            {
                await using var c = new SqlConnection(_master);
                await c.OpenAsync(Token);
                // One file can hold several backups (SQL Server Management Studio appends to an existing file by default): the newest full database
                // backup in it is the one restored, and the report says so, and says when differential or log backups after it were left out (only
                // the full backup is restored). Without a full one, the first is tried and SQL Server says what's wrong.
                int sets = 0, newest = 0;
                DateTime? taken = null;
                var positions = new List<int>();
                await using (var head = new SqlCommand("RESTORE HEADERONLY FROM DISK = @disk", c) { CommandTimeout = 0 })
                {
                    head.Parameters.Add(new SqlParameter("@disk", SqlDbType.NVarChar, 4000) { Value = _sqlFile });
                    await using var r = await head.ExecuteReaderAsync(Token);
                    int type = r.GetOrdinal("BackupType"), position = r.GetOrdinal("Position"), finished = r.GetOrdinal("BackupFinishDate");
                    while (await r.ReadAsync(Token))
                    {
                        sets++;
                        var at = Convert.ToInt32(r.GetValue(position));
                        positions.Add(at);
                        if (Convert.ToInt32(r.GetValue(type)) != 1 || at <= newest) continue; // 1: a full database backup
                        newest = at;
                        taken = r.IsDBNull(finished) ? null : r.GetDateTime(finished);
                    }
                }
                var file = newest > 0 ? newest : 1;
                if (sets > 1 && newest > 0)
                {
                    // Every set after the newest full one is a differential or log backup (or a file one), which isn't applied.
                    var later = positions.Count(p => p > newest);
                    _restoreNote = SeveralBackupsNote(sets, taken, later);
                    _log.LogInformation("4CSQL job {JobId}: the backup file holds {Sets} backups; number {File} is restored, {Later} after it are not", _job.Id, sets, file, later);
                }
                var files = new List<(string Logical, string Type, long FileId)>();
                await using (var list = new SqlCommand("RESTORE FILELISTONLY FROM DISK = @disk WITH FILE = @file", c) { CommandTimeout = 0 })
                {
                    list.Parameters.Add(new SqlParameter("@disk", SqlDbType.NVarChar, 4000) { Value = _sqlFile });
                    list.Parameters.Add(new SqlParameter("@file", SqlDbType.Int) { Value = file });
                    await using var r = await list.ExecuteReaderAsync(Token);
                    int name = r.GetOrdinal("LogicalName"), type = r.GetOrdinal("Type"), id = r.GetOrdinal("FileId");
                    while (await r.ReadAsync(Token)) files.Add((r.GetString(name), r.GetString(type).Trim(), Convert.ToInt64(r.GetValue(id))));
                }
                string dataDir, logDir;
                await using (var paths = new SqlCommand(
                    "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000)), CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(4000))", c))
                await using (var r = await paths.ExecuteReaderAsync(Token))
                {
                    await r.ReadAsync(Token);
                    dataDir = Folder(r.GetString(0));
                    logDir = Folder(r.IsDBNull(1) ? r.GetString(0) : r.GetString(1));
                }
                var db = LegacyDatabase(_job.Id);
                var sql = new StringBuilder("RESTORE DATABASE @db FROM DISK = @disk WITH FILE = @file, RECOVERY");
                await using var restore = new SqlCommand { Connection = c, CommandTimeout = 0 };
                restore.Parameters.Add(new SqlParameter("@db", SqlDbType.NVarChar, 128) { Value = db });
                restore.Parameters.Add(new SqlParameter("@disk", SqlDbType.NVarChar, 4000) { Value = _sqlFile });
                restore.Parameters.Add(new SqlParameter("@file", SqlDbType.Int) { Value = file });
                for (var i = 0; i < files.Count; i++)
                {
                    var (logical, type, fileId) = files[i];
                    var target = type switch
                    {
                        "L" => $"{logDir}{db}_{fileId}.ldf",
                        "D" => $"{dataDir}{db}_{fileId}.{(fileId == 1 ? "mdf" : "ndf")}",
                        _ => $"{dataDir}{db}_{fileId}", // full-text catalogs and FILESTREAM containers are folders
                    };
                    sql.Append($", MOVE @l{i} TO @f{i}");
                    restore.Parameters.Add(new SqlParameter($"@l{i}", SqlDbType.NVarChar, 128) { Value = logical });
                    restore.Parameters.Add(new SqlParameter($"@f{i}", SqlDbType.NVarChar, 4000) { Value = target });
                }
                restore.CommandText = sql.ToString();
                await restore.ExecuteNonQueryAsync(Token);
            }
            catch (SqlException e) when (!Token.IsCancellationRequested)
            {
                throw new Refusal("restore failed", string.Format(LegacyImportTexts.RestoreFailed, Words(e.Message)));
            }
        }

        private static string Folder(string path) => path.EndsWith('/') || path.EndsWith('\\') ? path : path + (path.Contains('\\') ? "\\" : "/");

        /// <summary>The check: into an empty CMX database on the machine's SQL Server, measuring what the import added there.</summary>
        private async Task CheckAsync(SqlConnection legacy)
        {
            await StageAsync(PrepareStage);
            var options = new DbContextOptionsBuilder<CmmsDbContext>()
                .UseSqlServer(_checkCs, sql => sql.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery).CommandTimeout(300)).Options;
            await using (var db = Root(options))
            {
                DatabaseSettings.UseMigrationTimeout(db, _config);
                await db.Database.MigrateAsync(Token);
            }
            string name;
            await using (var db = Root(_live))
                name = await db.Tenants.AsNoTracking().Where(t => t.Id == _job.TenantId).Select(t => t.Name).FirstAsync(Token);
            await using (var db = new CmmsDbContext(options, new FixedTenantContext(_job.TenantId, source: "Import")))
                await TenantProvisioning.CreateAsync(db, new PasswordHasher<AppUser>(), _job.TenantId, name, "CWorks", $"check-{_job.Id:N}@cmx.invalid", adminPassword: null,
                    seedCategories: false, ct: Token);

            var before = await PagesAsync(options);
            var report = await LegacyImporter.RunAsync(legacy, options, _job.TenantId, new LegacyImportOptions(Actor), this, Token);
            var after = await PagesAsync(options);
            // Pages of 8 KB; any page added counts (a small import still takes room).
            var measured = (Math.Max(0, after - before) * 8 + 1023) / 1024;
            await DoneAsync(report, measured);
        }

        private async Task<long> PagesAsync(DbContextOptions<CmmsDbContext> options)
        {
            await using var db = Root(options);
            return await DatabaseSize.UsedPagesAsync(db, Token) ?? 0;
        }

        /// <summary>
        /// The import: into the live organization, which goes into setup first if it isn't being set up yet. A sync (0.45.0) is an import that mirrors:
        /// it also removes what 4CSQL no longer has, in its last stage, behind the removal guard (past it this once when the job says so, D7).
        /// </summary>
        private async Task ImportAsync(SqlConnection legacy)
        {
            // Again, now that the backup is restored (a large restore takes a while) or the link is open.
            await RulesAsync();
            // The machine can't reach the app's memory cache: the write gate's cached standing expires within 30 s, and the organization holds no work
            // data at this point (a first import is allowed only into one that holds none).
            await using (var db = Root(_live))
                await db.Tenants.Where(t => t.Id == _job.TenantId && t.SetupSince == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow), Token);
            var options = _job.Kind == LegacyJobKind.Sync ? new LegacyImportOptions(Actor, Mirror: true, ApplyRemovals: _job.ApplyRemovals) : new LegacyImportOptions(Actor);
            var report = await LegacyImporter.RunAsync(legacy, _live, _job.TenantId, options, this, Token);
            await DoneAsync(report, measuredMb: null);
        }

        // ---------------- The job's row ----------------

        /// <summary>The importer's progress (at each stage and each saved batch): kept for the next beat, then the row is read again.</summary>
        public void Report(LegacyProgress value)
        {
            lock (_gate) _at = value;
            if (value.Stage != _logged)
            {
                _logged = value.Stage;
                _log.LogInformation("4CSQL job {JobId}: {Stage}", _job.Id, value.Stage);
            }
            _observe?.Invoke(value);
            if (!StillRunning()) _stop.Cancel();
        }

        /// <summary>
        /// Whether the job's row still says Running. Called on the importer's own thread between its batches, so it waits for the answer (one
        /// lookup by key). A live database that can't be reached counts as running, whatever the error (an outage longer than the retries is EF's
        /// <c>RetryLimitExceededException</c>): a check never needs it but for its row, so the beats and the scheduler's watch decide then.
        /// </summary>
        private bool StillRunning()
        {
            try
            {
                using var db = Root(_live);
                return Jobs(db).Where(j => j.Id == _job.Id).Select(j => j.Status).FirstOrDefault() == LegacyJobStatus.Running;
            }
            catch (Exception e)
            {
                _log.LogWarning("4CSQL job {JobId}: its row couldn't be read ({Error})", _job.Id, e.GetType().Name);
                return true;
            }
        }

        /// <summary>One of the machine's own stages: reported at once, and the machine ends there if the job isn't running any more.</summary>
        private async Task StageAsync(string stage)
        {
            var at = new LegacyProgress(stage, 0, LegacyImporter.Stages.Count, 0, 0);
            lock (_gate) _at = at;
            _logged = stage;
            _log.LogInformation("4CSQL job {JobId}: {Stage}", _job.Id, stage);
            _observe?.Invoke(at);
            await BeatAsync(Token);
            Token.ThrowIfCancellationRequested();
        }

        /// <summary>Beats until the run ends, whatever a beat meets. Never throws: the run's end and its clean-up don't wait on a beat that went wrong.</summary>
        private async Task BeatEveryAsync()
        {
            var every = _config.GetValue("Import:HeartbeatSeconds", HeartbeatEvery.TotalSeconds) is var seconds and > 0 ? TimeSpan.FromSeconds(seconds) : HeartbeatEvery;
            using var timer = new PeriodicTimer(every);
            try
            {
                while (await timer.WaitForNextTickAsync(_beats.Token))
                {
                    // A beat that fails is logged and the next one tried: an outage of the live database doesn't end the beats.
                    try { await BeatAsync(_beats.Token); }
                    catch (Exception e) when (!_beats.IsCancellationRequested)
                    {
                        _log.LogWarning("4CSQL job {JobId}: a heartbeat failed ({Error})", _job.Id, e.GetType().Name);
                    }
                }
            }
            catch (Exception) when (_beats.IsCancellationRequested) { } // a beat cut short as the run ended (SqlClient may say so with a SqlException)
        }

        /// <summary>The heartbeat: where the job is, written while it is running; a row that isn't running any more stops the machine.</summary>
        private async Task BeatAsync(CancellationToken ct)
        {
            LegacyProgress at;
            lock (_gate) at = _at;
            try
            {
                await using var db = Root(_live);
                var stage = at.Stage.Length <= 100 ? at.Stage : at.Stage[..100];
                if (await Jobs(db).Where(j => j.Id == _job.Id && j.Status == LegacyJobStatus.Running)
                        .ExecuteUpdateAsync(s => s.SetProperty(j => j.HeartbeatAt, DateTimeOffset.UtcNow).SetProperty(j => j.Stage, stage)
                            .SetProperty(j => j.Step, at.Step).SetProperty(j => j.Steps, at.Steps).SetProperty(j => j.Done, at.Done).SetProperty(j => j.Total, at.Total), ct) == 0)
                    await _stop.CancelAsync();
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // Any error, an outage longer than the retries included (RetryLimitExceededException): the next beat tries again.
                _log.LogWarning("4CSQL job {JobId}: its heartbeat couldn't be written ({Error})", _job.Id, e.GetType().Name);
            }
        }

        /// <summary>Done, with the report (and a check's measured size), while the job is still running; a Stop that came at the very end wins.</summary>
        private async Task DoneAsync(LegacyReport report, long? measuredMb)
        {
            if (_restoreNote is { } note) report.Warnings.Insert(0, note); // first: it says which backup the rest is about
            if (!await SaveDoneAsync(JsonSerializer.Serialize(report), measuredMb)) return;
            _log.LogInformation("4CSQL job {JobId} ({Kind}) done in {Seconds} s: {Records} records, {Warnings} warnings, {MeasuredMb} MB measured",
                _job.Id, _job.Kind, Math.Round(_clock.Elapsed.TotalSeconds), report.Counts.Values.Sum(c => c.Created + c.Updated), report.Warnings.Count, measuredMb);
        }

        /// <summary>The job's row says Done with <paramref name="json"/> as its report, while it is still running; false when a Stop at the very end won.</summary>
        private async Task<bool> SaveDoneAsync(string json, long? measuredMb)
        {
            LegacyProgress at;
            lock (_gate) at = _at;
            var now = DateTimeOffset.UtcNow;
            await using var db = Root(_live);
            if (await Jobs(db).Where(j => j.Id == _job.Id && j.Status == LegacyJobStatus.Running)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Done).SetProperty(j => j.FinishedAt, now).SetProperty(j => j.HeartbeatAt, now)
                        .SetProperty(j => j.ReportJson, json).SetProperty(j => j.MeasuredMb, measuredMb).SetProperty(j => j.Error, (string?)null)
                        .SetProperty(j => j.Stage, at.Stage).SetProperty(j => j.Step, at.Step).SetProperty(j => j.Done, at.Done).SetProperty(j => j.Total, at.Total),
                        CancellationToken.None) == 0)
            {
                await EndStoppedAsync();
                return false;
            }
            return true;
        }

        /// <summary>Failed with <paramref name="error"/>, while the job is still running (not over a Stop or the scheduler's own verdict).</summary>
        private async Task FailAsync(string error)
        {
            var text = error.Length <= 1000 ? error : error[..999] + "…";
            var now = DateTimeOffset.UtcNow;
            await using var db = Root(_live);
            await Jobs(db).Where(j => j.Id == _job.Id && j.Status == LegacyJobStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Failed).SetProperty(j => j.Error, text)
                    .SetProperty(j => j.FinishedAt, now).SetProperty(j => j.HeartbeatAt, now), CancellationToken.None);
        }

        /// <summary>A job the console is stopping is now stopped (as the scheduler would mark it); a row in any other state is left alone.</summary>
        private async Task EndStoppedAsync()
        {
            await using var db = Root(_live);
            if (await Jobs(db).Where(j => j.Id == _job.Id && j.Status == LegacyJobStatus.Stopping)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Stopped).SetProperty(j => j.FinishedAt, DateTimeOffset.UtcNow), CancellationToken.None) == 1)
                _log.LogInformation("4CSQL job {JobId} stopped", _job.Id);
            else _log.LogInformation("4CSQL job {JobId} ended early, as its row or the machine's shutdown asked", _job.Id);
        }

        /// <summary>Drops both temporary databases and deletes the download, whatever happened; a failure is logged by its type.</summary>
        private async Task CleanUpAsync()
        {
            if (_master.Length > 0)
            {
                foreach (var cs in new[] { _legacyCs, _checkCs })
                {
                    using var pooled = new SqlConnection(cs);
                    SqlConnection.ClearPool(pooled);
                }
                foreach (var name in new[] { LegacyDatabase(_job.Id), CheckDatabase(_job.Id) })
                {
                    try
                    {
                        await using var c = new SqlConnection(_master);
                        await c.OpenAsync();
                        // Our own names (a prefix and the job's id), so they can be written into the statement. A restore that failed half-way
                        // leaves the database restoring, which takes no ALTER but drops all the same.
                        await using var drop = new SqlCommand(
                            $"IF DB_ID(N'{name}') IS NOT NULL BEGIN IF DATABASEPROPERTYEX(N'{name}', 'Status') = 'ONLINE' " +
                            $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END", c) { CommandTimeout = 300 };
                        await drop.ExecuteNonQueryAsync();
                    }
                    catch (SqlException e)
                    {
                        _log.LogWarning("4CSQL job {JobId}: a temporary database couldn't be dropped ({Error})", _job.Id, e.GetType().Name);
                    }
                }
            }
            if (_job.BackupId is null) return; // a job of the live link downloads nothing
            try { File.Delete(_workFile); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("4CSQL job {JobId}: its download couldn't be deleted ({Error})", _job.Id, e.GetType().Name);
            }
        }

        public void Dispose()
        {
            _stop.Dispose();
            _beats.Dispose();
        }
    }

    /// <summary>A test's facts as the console reads them (camelCase, as every answer of the app).</summary>
    private static readonly JsonSerializerOptions FactsJson = new(JsonSerializerDefaults.Web);

    /// <summary>A message on one line: SQL Server's words come over several.</summary>
    private static string Words(string message) => Regex.Replace(message, @"\s+", " ").Trim();
}
