using System.Globalization;
using System.IO.Compression;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// A full copy of one organization's data (0.29.4), for its administrators (also while read-only) and CWorks owners (also while suspended,
/// and before a client is deleted): one zip with a read-me, <c>data/Organization.json</c>, one JSON file per kind of record (every table of
/// <see cref="OrganizationTables.Discover"/>, deleted records included: it is a full copy) and every attached file and the logo under
/// <c>files/</c>. A background worker builds it (<see cref="OrganizationExportWorker"/>), one export per organization at a time; it is kept
/// privately under the organization's own files (<c>{tenant}/exports/{id}.zip</c>, so purging an organization's files covers it) and can be
/// downloaded for <see cref="LinkLife"/>. Its <see cref="OrganizationExport.StorageKey"/> is recorded before anything is written, so a file
/// left behind by a build that failed or stopped is still found and removed (<see cref="SweepAsync"/>). Secrets never go in: password
/// hashes, sign-in stamps, devices' sign-ins and push tokens, password links, token hashes, API key hashes, the texts of e-mails (they can
/// hold sign-in links), Identity's stored tokens and the exports themselves.
/// </summary>
public static class OrganizationExports
{
    /// <summary>How long a finished export can be downloaded.</summary>
    public static readonly TimeSpan LinkLife = TimeSpan.FromDays(7);

    /// <summary>A running export whose heartbeat is older than this was left behind by a server that stopped.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);

    /// <summary>How often a build says it is still working (<c>Export:HeartbeatMilliseconds</c>, 15 seconds by default).</summary>
    private static TimeSpan BeatEvery(IConfiguration config) => TimeSpan.FromMilliseconds(Math.Max(10, config.GetValue("Export:HeartbeatMilliseconds", 15_000)));

    /// <summary>Who asked, for a copy made on the 1st of the month by <see cref="MonthlyExports"/> (the one whose ready e-mail goes to the administrators).</summary>
    public const string MonthlyBy = "Monthly";

    /// <summary>The object tag every export zip carries; <c>dr.yml</c>'s rule <c>expire-export-copies-after-30-days</c> matches it.</summary>
    public static readonly IReadOnlyDictionary<string, string> ExportTags = new Dictionary<string, string> { ["cmx-kind"] = "export" };

    /// <summary>Who asked, as the client sees it, when CWorks asked from the console (the operator's own name is in the operator log).</summary>
    public const string CWorks = "CWorks";

    public const string NotFoundText = "Export not found.";
    public const string ExpiredText = "This export has expired. Start a new one to download the data.";
    public const string NotReadyText = "This export isn't ready yet.";
    public const string BrokeText = "Something went wrong while preparing this export. Start a new one.";
    public const string RestartedText = "The server restarted while preparing this export. Start a new one.";

    /// <summary>The zip's place in the file storage: under the organization's own files.</summary>
    public static string KeyOf(Guid tenantId, Guid exportId) => $"{tenantId:N}/exports/{exportId:N}.zip";

    /// <summary>
    /// Whether <paramref name="key"/> is inside the organization's own exports folder. Clean-up only ever removes such files: a recorded key
    /// that points anywhere else (another organization's, an attachment) is never touched.
    /// </summary>
    public static bool IsOwnFile(Guid tenantId, string key) =>
        key.StartsWith($"{tenantId:N}/exports/", StringComparison.Ordinal) && !key.Contains('\\') && !key.Split('/').Contains("..");

    // ---------------- What goes in ----------------

    /// <summary>
    /// Tables left out whole: password history and links, devices' sign-ins, the exports, Identity's stored tokens, the people's passkeys (R12,
    /// 0.30.0: sign-in credentials never leave CMX; the table's owned data, the public keys and attestations, would otherwise be silently dropped
    /// while the ids went out), and (0.29.7) CWorks' own
    /// records of moving the client's data from 4CSQL: its checks and imports (a check's report never reaches the client; the rows carry operator
    /// ids, the machine's task, raw errors) and its uploaded backups (storage keys, upload ids), and (0.30.1) the support visits (CWorks' operators' names and sessions; the client's own
    /// activity log carries the visits), and (0.38.0) the recommended stock levels, which are worked out again and are not history, and (0.45.0) the live 4CSQL link (its row names the secret that holds the server, login
    /// and password: the link is never exported). The hidden support account's row is left out of <c>AppUser.json</c> too. A deletion still removes them: they stay in
    /// <see cref="OrganizationTables.Discover"/>.
    /// </summary>
    private static readonly HashSet<Type> LeftOutTables =
        [typeof(PasswordHistory), typeof(PasswordLink), typeof(UserSession), typeof(KnownDevice), typeof(OrganizationExport), typeof(IdentityUserToken<Guid>),
            typeof(IdentityUserPasskey<Guid>), typeof(LegacyImportJob), typeof(LegacyBackup), typeof(LegacyLink), typeof(SupportVisit),
            typeof(OutboundEmailAttachment), // report files sent by e-mail: the e-mail line is exported, its file is not
            typeof(FourC.Cmms.Core.Inventory.StockRecommendation)]; // 0.38.0: recalculated, not history (changes to levels and their lines are exported)

    /// <summary>Columns left out of every table.</summary>
    private static readonly HashSet<string> SecretNames = new(StringComparer.Ordinal)
        { "PasswordHash", "SecurityStamp", "ConcurrencyStamp", "Hash", "TokenHash", "PushToken", "SignUpTokenHash", "FeedbackTokenHash" };

    /// <summary>Columns left out of one table: an e-mail's texts can hold a live invitation, reset, confirmation or feedback link.</summary>
    private static readonly HashSet<(Type, string)> LeftOutColumns =
        [(typeof(OutboundEmail), nameof(OutboundEmail.HtmlBody)), (typeof(OutboundEmail), nameof(OutboundEmail.TextBody))];

    /// <summary>
    /// A column never exported: the named secrets, and anything named like one (a hash, a secret, a stamp, or text holding a token or
    /// password), so a secret column added later stays out without anyone remembering this list.
    /// </summary>
    public static bool IsSecret(IProperty p) =>
        SecretNames.Contains(p.Name) || p.Name.EndsWith("Hash", StringComparison.Ordinal) || p.Name.EndsWith("Hashes", StringComparison.Ordinal)
        || p.Name.Contains("Secret", StringComparison.Ordinal) || p.Name.EndsWith("Stamp", StringComparison.Ordinal)
        || (p.ClrType == typeof(string) && (p.Name.Contains("Token", StringComparison.Ordinal) || p.Name.Contains("Password", StringComparison.Ordinal)));

    /// <summary>One exported column: the model's property, its camelCase name, and how to read it from a row.</summary>
    public sealed record Column(IProperty Property, string Name, Func<object, object?> Read);

    /// <summary>One exported table: <c>data/{FileName}.json</c> and its columns.</summary>
    public sealed record Table(IEntityType Type, string FileName, IReadOnlyList<Column> Columns);

    /// <summary>
    /// The tables and columns an export writes, by file name: every table of the organization but the ones left out, every column but the
    /// secrets. Throws when the model holds something an export would silently lose (a column with no property to read it from) or two tables
    /// that would share a file.
    /// </summary>
    public static IReadOnlyList<Table> Plan(IModel model)
    {
        var tables = new List<Table>();
        foreach (var t in OrganizationTables.Discover(model).Where(t => !LeftOutTables.Contains(t.ClrType)))
        {
            var columns = new List<Column>();
            foreach (var p in t.GetProperties().Where(p => !IsSecret(p) && !LeftOutColumns.Contains((t.ClrType, p.Name))))
            {
                var member = (MemberInfo?)p.PropertyInfo ?? p.FieldInfo
                    ?? throw new InvalidOperationException($"{t.DisplayName()}.{p.Name} has no property to read it from, so an export would leave it out.");
                columns.Add(new Column(p, JsonNamingPolicy.CamelCase.ConvertName(p.Name), Getter(t.ClrType, member)));
            }
            tables.Add(new Table(t, OrganizationTables.NameOf(t), columns));
        }
        if (tables.GroupBy(t => t.FileName, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same)
            throw new InvalidOperationException($"Two tables would both be written to data/{same.Key}.json.");
        return tables.OrderBy(t => t.FileName, StringComparer.Ordinal).ToList();
    }

    /// <summary>row => (object?)((TRow)row).Member, compiled once per column.</summary>
    private static Func<object, object?> Getter(Type rowType, MemberInfo member)
    {
        var row = Expression.Parameter(typeof(object), "row");
        var read = Expression.Convert(Expression.MakeMemberAccess(Expression.Convert(row, rowType), member), typeof(object));
        return Expression.Lambda<Func<object, object?>>(read, row).Compile();
    }

    /// <summary>Readable JSON: camelCase, enums as words, Arabic and other text as it is (the files are never put into a web page).</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true,
    };

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = true };

    // ---------------- Requesting ----------------

    /// <summary>The refusal when the organization already has a copy from the last 24 hours (the <c>{0}</c> is the time the next one can be asked for).</summary>
    public const string CooldownText = "A copy was prepared in the last 24 hours. You can prepare another one after {0}.";
    public const string CooldownCode = "export-cooldown";

    /// <summary>One copy per organization in this time (a failed one doesn't count): copies are kept, and replicated, until the organization is deleted and purged.</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);

    /// <summary>
    /// What a request for an export came to: the <paramref name="Export"/> (new, or the one already queued or being built), or null with
    /// <paramref name="WaitUntil"/> set when a copy from the last 24 hours holds a new one back, or null with neither when the organization is gone.
    /// </summary>
    public sealed record Requested(OrganizationExport? Export, DateTimeOffset? WaitUntil = null)
    {
        /// <summary>The refusal's words, in the current language, with the time in the organization's own time zone.</summary>
        public string Words(string? timeZone)
        {
            var local = TimeZoneInfo.ConvertTime(WaitUntil ?? DateTimeOffset.UtcNow, Sla.Zone(timeZone));
            var time = $"{Translator.Date(DateOnly.FromDateTime(local.DateTime))} {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
            return Translator.T(string.Format(CultureInfo.InvariantCulture, CooldownText, time));
        }
    }

    /// <summary>
    /// Queues an export of the organization <paramref name="db"/> is bound to, or returns the one already queued or being built (one at a
    /// time). Otherwise, a new one is refused while the organization has one requested in the last <see cref="Cooldown"/> that did not
    /// fail (<see cref="Requested.WaitUntil"/>). The organization's row is held while it looks, so two requests at the same moment start one
    /// export. A new one goes in the organization's activity log, as whoever <paramref name="db"/> acts for; <paramref name="created"/> can
    /// add more to the same save. A null <see cref="Requested.Export"/> with nothing saved and no wait means the organization is gone, or its
    /// deletion has started (0.29.7: its row stays while its rows go in the background), perhaps while the request waited for its row:
    /// nothing goes in under its id.
    /// </summary>
    public static Task<Requested> RequestAsync(CmmsDbContext db, string requestedBy, CancellationToken ct, Action<OrganizationExport>? created = null)
    {
        var tenantId = db.CurrentTenantId ?? throw new InvalidOperationException("No organization in context.");
        var tracked = db.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        return db.InTransactionAsync<Requested>(async tk =>
        {
            // A retry (after a dropped connection) starts again from what was tracked before: rows added by the attempt that failed would
            // otherwise be inserted alongside the new ones.
            foreach (var entry in db.ChangeTracker.Entries().Where(e => !tracked.Contains(e.Entity)).ToList()) entry.State = EntityState.Detached;
            var held = await db.Database.SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [Tenants] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {tenantId}").ToListAsync(tk);
            if (held.Count == 0) return new Requested(null);
            // A statement of its own, after the lock, so it sees a deletion started while this request waited for the row.
            if (await db.ClientDeletions.AnyAsync(d => d.ClientId == tenantId, tk)) return new Requested(null);
            var open = await db.OrganizationExports.Where(e => e.TenantId == tenantId && (e.Status == ExportStatus.Queued || e.Status == ExportStatus.Running))
                .OrderByDescending(e => e.RequestedAt).FirstOrDefaultAsync(tk);
            if (open is not null) return new Requested(open);
            var now = DateTimeOffset.UtcNow;
            var since = now - Cooldown;
            var last = await db.OrganizationExports.AsNoTracking().Where(e => e.TenantId == tenantId && e.Status != ExportStatus.Failed && e.RequestedAt > since)
                .OrderByDescending(e => e.RequestedAt).Select(e => (DateTimeOffset?)e.RequestedAt).FirstOrDefaultAsync(tk);
            if (last is { } at) return new Requested(null, at + Cooldown);
            var name = requestedBy.Trim();
            var export = new OrganizationExport { TenantId = tenantId, RequestedAt = now, RequestedBy = name.Length > 200 ? name[..200] : name };
            db.OrganizationExports.Add(export);
            AuditLog.Event(db, "OrganizationExport", export.Id, "ExportRequested");
            created?.Invoke(export);
            await db.SaveChangesAsync(tk);
            return new Requested(export);
        }, ct);
    }

    /// <summary>An export as the client's settings page and the API show it.</summary>
    public static object Shape(OrganizationExport e) => new
    {
        e.Id, e.RequestedAt, e.RequestedBy, e.Status, e.Size, e.ReadyAt, e.ExpiresAt, e.DownloadedAt, Error = e.Error is null ? null : Translator.T(e.Error),
    };

    // ---------------- Building ----------------

    /// <summary>
    /// Takes the oldest queued export of an organization that still exists (any state: read-only and suspended ones are exactly the ones that
    /// need it) for this server: exactly one server gets each.
    /// </summary>
    public static async Task<Guid?> ClaimNextAsync(CmmsDbContext root, DateTimeOffset now, CancellationToken ct)
    {
        var ids = await root.Database.SqlQuery<Guid>($"""
            WITH next AS (SELECT TOP (1) * FROM [OrganizationExports] WITH (UPDLOCK, READPAST, ROWLOCK) WHERE [Status] = N'Queued'
                AND [TenantId] IN (SELECT [Id] FROM [Tenants]) ORDER BY [RequestedAt])
            UPDATE next SET [Status] = N'Running', [HeartbeatAt] = {now} OUTPUT inserted.[Id] AS [Value]
            """).ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    /// <summary>Running exports nobody has heard from for <see cref="Stale"/>: their server stopped, so they failed (and another can start).</summary>
    public static Task<int> FailStaleAsync(CmmsDbContext root, DateTimeOffset now, CancellationToken ct)
    {
        var before = now - Stale;
        return root.OrganizationExports.IgnoreQueryFilters()
            .Where(e => e.Status == ExportStatus.Running && (e.HeartbeatAt == null || e.HeartbeatAt < before))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Failed).SetProperty(e => e.Error, RestartedText), ct);
    }

    /// <summary>
    /// Builds a claimed (running) export: its file's place is recorded, the zip is written to a temporary file and then into the file storage,
    /// and the export is Ready for <see cref="LinkLife"/>. A failure leaves it Failed with a short message (no details: they can carry the
    /// database's address) and its file removed; failures are logged by the export's id, the exception's type and its stack trace. A heartbeat
    /// that fails now and then doesn't stop the build. Whatever a crash leaves (a Running export, a recorded file) is finished by
    /// <see cref="FailStaleAsync"/> and <see cref="SweepAsync"/>.
    /// </summary>
    public static async Task BuildAsync(IServiceProvider sp, Guid exportId, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var storage = sp.GetRequiredService<IFileStorage>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(OrganizationExports));
        OrganizationExport? export;
        await using (var root = Root(options))
            export = await root.OrganizationExports.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(e => e.Id == exportId, ct);
        if (export is not { Status: ExportStatus.Running }) return;

        var key = KeyOf(export.TenantId, export.Id);
        using var beating = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeat = BeatAsync(options, export.Id, BeatEvery(sp.GetRequiredService<IConfiguration>()), log, beating.Token);
        long size = 0;
        string? error = null;
        try
        {
            // Where its file goes, recorded before anything is written there.
            await using (var db = Root(options))
                if (await Running(db, export.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.StorageKey, key), ct) == 0) return; // no longer running
            size = await WriteAsync(options, storage, export, key, log, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFailure(log, LogLevel.Error, "failed", export.Id, e);
            error = BrokeText;
        }
        finally
        {
            await beating.CancelAsync();
            try { await heartbeat; }
            catch (OperationCanceledException) { }
            catch (Exception e) { LogFailure(log, LogLevel.Warning, "its heartbeat stopped", export.Id, e); } // a backstop: BeatAsync keeps its own failures
        }
        var ready = await EndAsync(options, storage, log, export.Id, key, size, error);
        if (ready && export.RequestedBy == MonthlyBy && await MonthlyExports.MadeByTheJobAsync(options, log, export.TenantId, export.Id))
        {
            // A monthly copy tells the administrators; failing to tell never undoes a finished copy.
            try { await MonthlyExports.NotifyReadyAsync(sp, export.TenantId, export.Id, CancellationToken.None); }
            catch (Exception e) { LogFailure(log, LogLevel.Warning, "its ready e-mail couldn't be queued", export.Id, e); }
        }
    }

    private static CmmsDbContext Root(DbContextOptions<CmmsDbContext> options) => new(options, new FixedTenantContext(null));

    private static IQueryable<OrganizationExport> Running(CmmsDbContext root, Guid id) =>
        root.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == id && e.Status == ExportStatus.Running);

    /// <summary>
    /// The end of a build: Ready, or Failed with its file removed first (so a failed export is never seen still holding a copy of the data).
    /// When Ready can't be written, the export's state is read back: a retried update whose first try did land left it Ready, and its file
    /// stays; one no longer running (failed meanwhile, or its organization deleted) loses its file; one whose state can't be read is left for
    /// <see cref="FailStaleAsync"/> and <see cref="SweepAsync"/>. A step that fails is logged and the rest still runs. True when the export ended up Ready.
    /// </summary>
    private static async Task<bool> EndAsync(DbContextOptions<CmmsDbContext> options, IFileStorage storage, ILogger log, Guid id, string key, long size, string? error)
    {
        if (error is null)
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                await using var db = Root(options);
                if (await Running(db, id).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Ready).SetProperty(e => e.Size, size)
                        .SetProperty(e => e.ReadyAt, now).SetProperty(e => e.ExpiresAt, now + LinkLife).SetProperty(e => e.Error, (string?)null), CancellationToken.None) == 1)
                    return true;
            }
            catch (Exception e) { LogFailure(log, LogLevel.Error, "couldn't be marked ready", id, e); }
            var (read, status) = await StatusAsync(options, id, log);
            if (!read) return false;
            if (status == ExportStatus.Ready) return true;
            error = BrokeText;
        }
        var deleted = await DeleteFileAsync(storage, key, log, id);
        var left = deleted ? null : key;
        try
        {
            await using var db = Root(options);
            await Running(db, id).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Failed).SetProperty(e => e.Error, error)
                .SetProperty(e => e.StorageKey, left), CancellationToken.None);
        }
        catch (Exception e) { LogFailure(log, LogLevel.Error, "couldn't be marked failed", id, e); }
        if (deleted) await ForgetFileAsync(options, id, key, log); // also when it was failed meanwhile with its file still recorded
        else await RecordFileAsync(options, id, key, log); // failed meanwhile (so the update above found nothing): the sweep must still find the file
        return false;
    }

    /// <summary>A file that couldn't be removed stays recorded on its export, in any state but Ready, so <see cref="SweepAsync"/> finds it.</summary>
    private static async Task RecordFileAsync(DbContextOptions<CmmsDbContext> options, Guid id, string key, ILogger log)
    {
        try
        {
            await using var db = Root(options);
            await db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == id && e.Status != ExportStatus.Ready)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.StorageKey, key), CancellationToken.None);
        }
        catch (Exception e) { LogFailure(log, LogLevel.Error, "its file couldn't be recorded for removal", id, e); }
    }

    /// <summary>The export's state now (null when it is gone with its organization); not read when the database can't be reached.</summary>
    private static async Task<(bool Read, ExportStatus? Status)> StatusAsync(DbContextOptions<CmmsDbContext> options, Guid id, ILogger log)
    {
        try
        {
            await using var db = Root(options);
            var status = await db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == id).Select(e => (ExportStatus?)e.Status).FirstOrDefaultAsync(CancellationToken.None);
            return (true, status);
        }
        catch (Exception e)
        {
            LogFailure(log, LogLevel.Error, "its state couldn't be read", id, e);
            return (false, null);
        }
    }

    /// <summary>Its file is gone: the export no longer records it (a ready one keeps it).</summary>
    private static async Task ForgetFileAsync(DbContextOptions<CmmsDbContext> options, Guid id, string key, ILogger log)
    {
        try
        {
            await using var db = Root(options);
            await db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == id && e.Status != ExportStatus.Ready && e.StorageKey == key)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.StorageKey, (string?)null), CancellationToken.None);
        }
        catch (Exception e) { LogFailure(log, LogLevel.Warning, "couldn't forget its removed file", id, e); }
    }

    /// <summary>
    /// Tells other servers this export is still being built, every <c>Export:HeartbeatMilliseconds</c>. A beat that fails (a passing database
    /// hiccup) is logged and the next one tries again; only the build's end stops it.
    /// </summary>
    private static async Task BeatAsync(DbContextOptions<CmmsDbContext> options, Guid exportId, TimeSpan every, ILogger log, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(every);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var db = Root(options);
                await Running(db, exportId).ExecuteUpdateAsync(s => s.SetProperty(e => e.HeartbeatAt, DateTimeOffset.UtcNow), ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                LogFailure(log, LogLevel.Warning, "a heartbeat failed", exportId, e);
            }
        }
    }

    /// <summary>
    /// Failed exports that still record a file (a build that stopped part-way, or whose clean-up failed): each file is removed, then no longer
    /// recorded. One that can't be removed is logged and tried again next time. How many were cleared.
    /// </summary>
    public static async Task<int> SweepAsync(CmmsDbContext root, IFileStorage storage, ILogger log, CancellationToken ct)
    {
        var left = await root.OrganizationExports.IgnoreQueryFilters().AsNoTracking().Where(e => e.Status == ExportStatus.Failed && e.StorageKey != null)
            .Select(e => new { e.Id, e.TenantId, e.StorageKey }).ToListAsync(ct);
        var cleared = 0;
        var skipped = 0;
        foreach (var e in left)
        {
            if (!IsOwnFile(e.TenantId, e.StorageKey!)) { skipped++; log.LogWarning("Organization export {ExportId}: its recorded file isn't in its organization's exports folder, so it is left alone", e.Id); continue; }
            if (!await DeleteFileAsync(storage, e.StorageKey!, log, e.Id)) continue;
            cleared += await root.OrganizationExports.IgnoreQueryFilters().Where(x => x.Id == e.Id && x.Status == ExportStatus.Failed && x.StorageKey == e.StorageKey)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.StorageKey, (string?)null), ct);
        }
        if (skipped > 0) log.LogWarning("Organization exports: {Skipped} recorded file(s) outside their organization's exports folder were left alone", skipped);
        return cleared;
    }

    /// <summary>Logs a failure by the export's id, the exception's type, the innermost one's type (the real cause) and the stack trace; never a message, which can carry data or addresses.</summary>
    internal static void LogFailure(ILogger log, LogLevel level, string what, Guid exportId, Exception e)
    {
        var inner = e;
        while (inner.InnerException is { } next) inner = next;
        log.Log(level, "Organization export {ExportId}: {What} ({Error}, caused by {Cause}) {StackTrace}", exportId, what, e.GetType().Name, inner.GetType().Name, e.StackTrace);
    }

    /// <summary>
    /// Writes the zip to a temporary file (deleted when closed, whatever happens) and saves it to the file storage; its size. The data is read
    /// by a context bound to the organization, every row pinned to it by TenantId (or through a row that is), deleted ones included, through a
    /// connection that doesn't retry: a retrying one holds a whole query's rows in memory, where this streams each table.
    /// </summary>
    private static async Task<long> WriteAsync(DbContextOptions<CmmsDbContext> options, IFileStorage storage, OrganizationExport export, string key, ILogger log, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cmx-export-{export.Id:N}.zip");
        await using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        var streaming = new DbContextOptionsBuilder<CmmsDbContext>(options).UseSqlServer(sql => sql.ExecutionStrategy(d => new NonRetryingExecutionStrategy(d))).Options;
        await using (var db = new CmmsDbContext(streaming, new FixedTenantContext(export.TenantId, null, CWorks, "Export")))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            await WriteZipAsync(db, storage, export, zip, log, ct);
        file.Position = 0;
        // Tagged, so Ireland's lifecycle rule can expire the replica of an export zip (0.30.0); storage without tags just saves.
        await storage.SaveAsync(key, file, ExportTags, ct);
        return file.Length;
    }

    private static async Task WriteZipAsync(CmmsDbContext db, IFileStorage storage, OrganizationExport export, ZipArchive zip, ILogger log, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == export.TenantId, ct);
        await using (var s = zip.CreateEntry("data/Organization.json", CompressionLevel.Optimal).Open())
            await JsonSerializer.SerializeAsync(s, new { tenant.Id, tenant.Name, tenant.Slug, tenant.Kind, tenant.CreatedAt, tenant.StartsOn, tenant.EndsOn, tenant.Settings }, Json, ct);

        var counts = new List<(string File, int Rows)>();
        foreach (var table in Plan(db.Model))
        {
            await using var s = zip.CreateEntry($"data/{table.FileName}.json", CompressionLevel.Optimal).Open();
            var rows = await (Task<int>)WriteRowsMethod.MakeGenericMethod(table.Type.ClrType).Invoke(null, [db, export.TenantId, table, s, ct])!;
            counts.Add((table.FileName, rows));
        }

        // The files: every attachment's (whatever its record), and the logo; only from the organization's own folder.
        var keys = await db.Attachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == export.TenantId).Select(a => a.StorageKey).Distinct().ToListAsync(ct);
        if (tenant.Settings.LogoVersion is not null) keys.Add(Logos.Key(tenant.Id));
        var folder = $"{export.TenantId:N}/";
        var outside = keys.Count(k => !k.StartsWith(folder, StringComparison.Ordinal));
        if (outside > 0) log.LogWarning("Organization export {ExportId}: {Count} file keys outside the organization's folder were left out", export.Id, outside);
        var (files, missing) = (0, 0);
        foreach (var fileKey in keys.Where(k => k.StartsWith(folder, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var name = EntryName(fileKey);
            await using var content = name is null ? null : await storage.OpenReadAsync(fileKey, ct);
            if (content is null) { missing++; continue; }
            await using var s = zip.CreateEntry(name!, CompressionLevel.Fastest).Open();
            await content.CopyToAsync(s, ct);
            files++;
        }

        await using (var s = zip.CreateEntry("README.txt", CompressionLevel.Optimal).Open())
        await using (var w = new StreamWriter(s, new UTF8Encoding(false)))
            await w.WriteAsync(Readme(tenant, DateTimeOffset.UtcNow, counts, files, missing));
    }

    /// <summary><c>files/</c> and the storage key, when it is a plain relative path (keys are the server's own; anything else is left out).</summary>
    private static string? EntryName(string key)
    {
        var parts = key.Replace('\\', '/').Split('/');
        return parts.Any(p => p.Length == 0 || p is "." or "..") ? null : "files/" + string.Join('/', parts);
    }

    private static readonly MethodInfo WriteRowsMethod = typeof(OrganizationExports).GetMethod(nameof(WriteRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>One table's rows as a JSON array, in key order, read and written one at a time; how many there were.</summary>
    private static async Task<int> WriteRowsAsync<T>(CmmsDbContext db, Guid tenantId, Table table, Stream output, CancellationToken ct) where T : class
    {
        var source = OrganizationTables.RowsOf<T>(db, table.Type, tenantId);
        if (typeof(T) == typeof(AppUser)) source = (IQueryable<T>)((IQueryable<AppUser>)source).Where(u => !u.IsSupportAccount); // 0.30.1: CWorks' own hidden account is not the client's data
        var rows = InKeyOrder(source, table.Type).AsNoTracking();
        await using var w = new Utf8JsonWriter(output, WriterOptions);
        w.WriteStartArray();
        var count = 0;
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
        {
            w.WriteStartObject();
            foreach (var c in table.Columns)
            {
                w.WritePropertyName(c.Name);
                JsonSerializer.Serialize(w, c.Read(row), c.Property.ClrType, Json);
            }
            w.WriteEndObject();
            if (++count % 200 == 0) await w.FlushAsync(ct);
        }
        w.WriteEndArray();
        await w.FlushAsync(ct);
        return count;
    }

    /// <summary>Ordered by the table's key, so the same data always gives the same file.</summary>
    private static IQueryable<T> InKeyOrder<T>(IQueryable<T> rows, IEntityType table)
    {
        var first = true;
        foreach (var key in table.FindPrimaryKey()!.Properties)
        {
            var e = Expression.Parameter(typeof(T), "e");
            var read = Expression.Lambda(Expression.Call(typeof(EF), nameof(EF.Property), [key.ClrType], e, Expression.Constant(key.Name)), e);
            rows = rows.Provider.CreateQuery<T>(Expression.Call(typeof(Queryable), first ? nameof(Queryable.OrderBy) : nameof(Queryable.ThenBy), [typeof(T), key.ClrType],
                rows.Expression, Expression.Quote(read)));
            first = false;
        }
        return rows;
    }

    /// <summary>The read-me, in the organization's language: what is inside, when, for which organization, how many records and files, and what was left out.</summary>
    private static string Readme(Tenant tenant, DateTimeOffset at, IReadOnlyList<(string File, int Rows)> counts, int files, int missing)
    {
        using var _ = Translator.Use(tenant.Settings.DefaultLanguage);
        var when = at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var text = new StringBuilder()
            .AppendLine(Translator.T("CMX data export"))
            .AppendLine(Translator.T($"Organization: {tenant.Name}"))
            .AppendLine(Translator.T($"Prepared on {when} (UTC)."))
            .AppendLine()
            .AppendLine(Translator.T("What's inside"))
            .AppendLine($"data/Organization.json: {Translator.T("the organization's name, short name, settings, plan and dates")}")
            .AppendLine($"data/*.json: {Translator.T("one file for each kind of record, with every record of that kind; records refer to each other by their ids")}")
            .AppendLine(Translator.T("Records deleted in CMX are included too, marked as deleted."))
            .AppendLine($"files/: {Translator.T("every attached file and the logo; an attachment record's storage key is its file's path in this folder")}")
            .AppendLine()
            .AppendLine(Translator.T("Records"));
        foreach (var (file, rows) in counts) text.AppendLine(CultureInfo.InvariantCulture, $"data/{file}.json: {rows}");
        text.AppendLine().AppendLine(Translator.T($"Files: {files}"));
        if (missing > 0) text.AppendLine(Translator.T($"{missing} attached files couldn't be found, so they aren't included."));
        return text.AppendLine()
            .AppendLine(Translator.T("Left out on purpose"))
            .AppendLine(Translator.T("Passwords, sign-in stamps, two-step sign-in secrets and passkeys, signed-in devices, password and feedback links, API key codes and the texts of e-mails (they can hold sign-in links)."))
            .AppendLine(Translator.T("CWorks' own records of moving your data from 4CSQL: its checks, its imports and the backups it uploaded."))
            .ToString();
    }

    /// <summary>Removes an export's file (one that isn't there counts as removed); false, logged, when the storage refused.</summary>
    private static async Task<bool> DeleteFileAsync(IFileStorage storage, string key, ILogger log, Guid exportId)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
            return true;
        }
        catch (Exception e)
        {
            LogFailure(log, LogLevel.Warning, "its file couldn't be removed", exportId, e);
            return false;
        }
    }

    // ---------------- Downloading and expiring ----------------

    /// <summary>A download: the zip and its name, or why not (and the status to answer with).</summary>
    public sealed record Download(Stream? Content, string FileName, string? Refusal, int Status);

    /// <summary>
    /// Opens a ready export of the organization <paramref name="db"/> is bound to: 404 when it isn't one of its exports, 410 once its
    /// <see cref="LinkLife"/> has passed (before or after the daily clean-up) or its file is gone, 409 while it is still being built or after it
    /// failed. A download sets <see cref="OrganizationExport.DownloadedAt"/> and goes in the organization's activity log as whoever
    /// <paramref name="db"/> acts for; <paramref name="downloaded"/> can add more to the same save.
    /// </summary>
    public static async Task<Download> OpenAsync(CmmsDbContext db, IFileStorage storage, Guid exportId, DateTimeOffset now, CancellationToken ct,
        Action<OrganizationExport>? downloaded = null)
    {
        var tenantId = db.CurrentTenantId ?? throw new InvalidOperationException("No organization in context.");
        var e = await db.OrganizationExports.FirstOrDefaultAsync(x => x.Id == exportId && x.TenantId == tenantId, ct);
        if (e is null) return new Download(null, "", NotFoundText, StatusCodes.Status404NotFound);
        if (e.Status == ExportStatus.Expired || (e.Status == ExportStatus.Ready && e.ExpiresAt <= now)) return new Download(null, "", ExpiredText, StatusCodes.Status410Gone);
        if (e.Status != ExportStatus.Ready || e.StorageKey is null) return new Download(null, "", e.Error ?? NotReadyText, StatusCodes.Status409Conflict);
        var content = await storage.OpenReadAsync(e.StorageKey, ct);
        if (content is null) return new Download(null, "", ExpiredText, StatusCodes.Status410Gone);
        e.DownloadedAt = now;
        AuditLog.Event(db, "OrganizationExport", e.Id, "ExportDownloaded");
        downloaded?.Invoke(e);
        try { await db.SaveChangesAsync(ct); }
        catch { await content.DisposeAsync(); throw; }
        return new Download(content, $"CMX-export-{e.ReadyAt!.Value.UtcDateTime:yyyy-MM-dd}.zip", null, StatusCodes.Status200OK);
    }

    /// <summary>
    /// Daily: every organization's ready exports past their <see cref="LinkLife"/> lose their file and become Expired, and files failed exports
    /// left behind are swept (<see cref="SweepAsync"/>). A file that can't be deleted is logged by the export's id and tried again the next day;
    /// the others carry on.
    /// </summary>
    public static async Task ExpireAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var storage = sp.GetRequiredService<IFileStorage>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(OrganizationExports));
        await using var root = Root(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>());
        var due = await root.OrganizationExports.IgnoreQueryFilters().AsNoTracking().Where(e => e.Status == ExportStatus.Ready && e.ExpiresAt <= now)
            .Select(e => new { e.Id, e.TenantId, e.StorageKey }).ToListAsync(ct);
        var skipped = 0;
        foreach (var e in due)
        {
            if (e.StorageKey is not null && !IsOwnFile(e.TenantId, e.StorageKey)) { skipped++; log.LogWarning("Organization export {ExportId}: its recorded file isn't in its organization's exports folder, so it is left alone", e.Id); continue; }
            if (e.StorageKey is not null && !await DeleteFileAsync(storage, e.StorageKey, log, e.Id)) continue;
            await root.OrganizationExports.IgnoreQueryFilters().Where(x => x.Id == e.Id && x.Status == ExportStatus.Ready)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ExportStatus.Expired).SetProperty(x => x.StorageKey, (string?)null), ct);
        }
        if (skipped > 0) log.LogWarning("Organization exports: {Skipped} expiring file(s) outside their organization's exports folder were left alone", skipped);
        await SweepAsync(root, storage, log, ct);
    }
}
