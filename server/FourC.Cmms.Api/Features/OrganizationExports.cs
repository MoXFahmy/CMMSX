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
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// A full copy of one organization's data (0.29.4), for its administrators (also while read-only) and CWorks owners (also while suspended,
/// and before a client is deleted): one zip with a read-me, <c>data/Organization.json</c>, one JSON file per kind of record (every table of
/// <see cref="OrganizationTables.Discover"/>) and every attached file and the logo under <c>files/</c>. A background worker builds it
/// (<see cref="OrganizationExportWorker"/>), one export per organization at a time; it is kept privately under the organization's own files
/// (<c>{tenant}/exports/{id}.zip</c>, so purging an organization's files covers it) and can be downloaded for <see cref="LinkLife"/>.
/// Secrets never go in: password hashes, sign-in stamps, devices' sign-ins and push tokens, password links, token hashes, API key hashes,
/// the texts of e-mails (they can hold sign-in links), Identity's stored tokens and the exports themselves.
/// </summary>
public static class OrganizationExports
{
    /// <summary>How long a finished export can be downloaded.</summary>
    public static readonly TimeSpan LinkLife = TimeSpan.FromDays(7);

    /// <summary>A running export whose heartbeat is older than this was left behind by a server that stopped.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan BeatEvery = TimeSpan.FromSeconds(15);

    /// <summary>Who asked, as the client sees it, when CWorks asked from the console (the operator's own name is in the operator log).</summary>
    public const string CWorks = "CWorks";

    public const string NotFoundText = "Export not found.";
    public const string ExpiredText = "This export has expired. Start a new one to download the data.";
    public const string NotReadyText = "This export isn't ready yet.";
    public const string BrokeText = "Something went wrong while preparing this export. Start a new one.";
    public const string RestartedText = "The server restarted while preparing this export. Start a new one.";

    /// <summary>The zip's place in the file storage: under the organization's own files.</summary>
    public static string KeyOf(Guid tenantId, Guid exportId) => $"{tenantId:N}/exports/{exportId:N}.zip";

    // ---------------- What goes in ----------------

    /// <summary>Tables left out whole: password history and links, devices' sign-ins, the exports, and Identity's stored tokens.</summary>
    private static readonly HashSet<Type> LeftOutTables =
        [typeof(PasswordHistory), typeof(PasswordLink), typeof(UserSession), typeof(OrganizationExport), typeof(IdentityUserToken<Guid>)];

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
            tables.Add(new Table(t, FileNameOf(t.ClrType), columns));
        }
        if (tables.GroupBy(t => t.FileName, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same)
            throw new InvalidOperationException($"Two tables would both be written to data/{same.Key}.json.");
        return tables.OrderBy(t => t.FileName, StringComparer.Ordinal).ToList();
    }

    /// <summary>"Asset", or "IdentityUserClaim" for <c>IdentityUserClaim&lt;Guid&gt;</c>.</summary>
    private static string FileNameOf(Type type) => type.IsGenericType ? type.Name[..type.Name.IndexOf('`')] : type.Name;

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

    /// <summary>
    /// Queues an export of the organization <paramref name="db"/> is bound to, or returns the one already queued or being built (one at a
    /// time). The organization's row is held while it looks, so two requests at the same moment start one export. A new one goes in the
    /// organization's activity log, as whoever <paramref name="db"/> acts for; <paramref name="created"/> can add more to the same save.
    /// </summary>
    public static Task<OrganizationExport> RequestAsync(CmmsDbContext db, string requestedBy, CancellationToken ct, Action<OrganizationExport>? created = null)
    {
        var tenantId = db.CurrentTenantId ?? throw new InvalidOperationException("No organization in context.");
        return db.InTransactionAsync(async tk =>
        {
            await db.Database.ExecuteSqlAsync($"SELECT [Id] FROM [Tenants] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {tenantId}", tk);
            var open = await db.OrganizationExports.Where(e => e.TenantId == tenantId && (e.Status == ExportStatus.Queued || e.Status == ExportStatus.Running))
                .OrderByDescending(e => e.RequestedAt).FirstOrDefaultAsync(tk);
            if (open is not null) return open;
            var name = requestedBy.Trim();
            var export = new OrganizationExport { TenantId = tenantId, RequestedAt = DateTimeOffset.UtcNow, RequestedBy = name.Length > 200 ? name[..200] : name };
            db.OrganizationExports.Add(export);
            AuditLog.Event(db, "OrganizationExport", export.Id, "ExportRequested");
            created?.Invoke(export);
            await db.SaveChangesAsync(tk);
            return export;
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
    /// Builds a claimed (running) export: the zip in a temporary file, then into the file storage, then the export is Ready for
    /// <see cref="LinkLife"/>. A failure marks it Failed with a short message (no details: they can carry the database's address) and is
    /// logged by the export's id and the exception's type only. One marked failed meanwhile, or whose organization was deleted, keeps no file.
    /// </summary>
    public static async Task BuildAsync(IServiceProvider sp, Guid exportId, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var storage = sp.GetRequiredService<IFileStorage>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(OrganizationExports));
        OrganizationExport? export;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            export = await root.OrganizationExports.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(e => e.Id == exportId, ct);
        if (export is not { Status: ExportStatus.Running }) return;

        var key = KeyOf(export.TenantId, export.Id);
        using var beating = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeat = BeatAsync(options, export.Id, beating.Token);
        long size = 0;
        string? error = null;
        try { size = await WriteAsync(options, storage, export, key, ct); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogError("Organization export {ExportId} failed ({Error})", export.Id, e.GetType().Name);
            error = BrokeText;
        }
        finally
        {
            await beating.CancelAsync();
            try { await heartbeat; } catch (OperationCanceledException) { }
        }

        var now = DateTimeOffset.UtcNow;
        int marked;
        await using (var done = new CmmsDbContext(options, new FixedTenantContext(null)))
        {
            var mine = done.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == export.Id && e.Status == ExportStatus.Running);
            marked = error is null
                ? await mine.ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Ready).SetProperty(e => e.StorageKey, key).SetProperty(e => e.Size, size)
                    .SetProperty(e => e.ReadyAt, now).SetProperty(e => e.ExpiresAt, now + LinkLife).SetProperty(e => e.Error, (string?)null), CancellationToken.None)
                : await mine.ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Failed).SetProperty(e => e.Error, error), CancellationToken.None);
        }
        // A failed build may have left part of a file; a finished one nobody is waiting for any more is no one's.
        if (error is not null || marked == 0) await DeleteFileAsync(storage, key, log, export.Id);
    }

    /// <summary>Tells other servers this export is still being built, every 15 seconds.</summary>
    private static async Task BeatAsync(DbContextOptions<CmmsDbContext> options, Guid exportId, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(BeatEvery);
        while (await timer.WaitForNextTickAsync(ct))
        {
            await using var db = new CmmsDbContext(options, new FixedTenantContext(null));
            await db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == exportId && e.Status == ExportStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.HeartbeatAt, DateTimeOffset.UtcNow), ct);
        }
    }

    /// <summary>
    /// Writes the zip to a temporary file (deleted when closed, whatever happens) and saves it to the file storage; its size. The data is read
    /// by a context bound to the organization, so its filters scope every table, through a connection that doesn't retry: a retrying one
    /// holds a whole query's rows in memory, where this streams each table.
    /// </summary>
    private static async Task<long> WriteAsync(DbContextOptions<CmmsDbContext> options, IFileStorage storage, OrganizationExport export, string key, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cmx-export-{export.Id:N}.zip");
        await using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        var streaming = new DbContextOptionsBuilder<CmmsDbContext>(options).UseSqlServer(sql => sql.ExecutionStrategy(d => new NonRetryingExecutionStrategy(d))).Options;
        await using (var db = new CmmsDbContext(streaming, new FixedTenantContext(export.TenantId, null, CWorks, "Export")))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            await WriteZipAsync(db, storage, export, zip, ct);
        file.Position = 0;
        await storage.SaveAsync(key, file, ct);
        return file.Length;
    }

    private static async Task WriteZipAsync(CmmsDbContext db, IFileStorage storage, OrganizationExport export, ZipArchive zip, CancellationToken ct)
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

        // The files: every attachment's, and the logo.
        var keys = await db.Attachments.AsNoTracking().Where(a => a.TenantId == export.TenantId).Select(a => a.StorageKey).Distinct().ToListAsync(ct);
        if (tenant.Settings.LogoVersion is not null) keys.Add(Logos.Key(tenant.Id));
        var (files, missing) = (0, 0);
        foreach (var fileKey in keys.Order(StringComparer.Ordinal))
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
        var rows = InKeyOrder(OrganizationTables.RowsOf<T>(db, table.Type, tenantId), table.Type).AsNoTracking();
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
            .AppendLine($"files/: {Translator.T("every attached file and the logo; an attachment record's storage key is its file's path in this folder")}")
            .AppendLine()
            .AppendLine(Translator.T("Records"));
        foreach (var (file, rows) in counts) text.AppendLine(CultureInfo.InvariantCulture, $"data/{file}.json: {rows}");
        text.AppendLine().AppendLine(Translator.T($"Files: {files}"));
        if (missing > 0) text.AppendLine(Translator.T($"{missing} attached files couldn't be found, so they aren't included."));
        return text.AppendLine()
            .AppendLine(Translator.T("Left out on purpose"))
            .AppendLine(Translator.T("Passwords, sign-in stamps, signed-in devices, password and feedback links, API key codes and the texts of e-mails (they can hold sign-in links). Deleted records aren't included either."))
            .ToString();
    }

    private static async Task DeleteFileAsync(IFileStorage storage, string key, ILogger log, Guid exportId)
    {
        try { await storage.DeleteAsync(key, CancellationToken.None); }
        catch (Exception e) { log.LogWarning("Couldn't remove the file of organization export {ExportId} ({Error})", exportId, e.GetType().Name); }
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
    /// Daily: every organization's ready exports past their <see cref="LinkLife"/> lose their file and become Expired. A file that can't be
    /// deleted is logged by the export's id and tried again the next day; the others carry on.
    /// </summary>
    public static async Task ExpireAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var storage = sp.GetRequiredService<IFileStorage>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(OrganizationExports));
        await using var root = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
        var due = await root.OrganizationExports.IgnoreQueryFilters().AsNoTracking().Where(e => e.Status == ExportStatus.Ready && e.ExpiresAt <= now)
            .Select(e => new { e.Id, e.StorageKey }).ToListAsync(ct);
        foreach (var e in due)
        {
            try { if (e.StorageKey is not null) await storage.DeleteAsync(e.StorageKey, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Couldn't remove the file of expired organization export {ExportId} ({Error})", e.Id, ex.GetType().Name);
                continue;
            }
            await root.OrganizationExports.IgnoreQueryFilters().Where(x => x.Id == e.Id && x.Status == ExportStatus.Ready)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ExportStatus.Expired).SetProperty(x => x.StorageKey, (string?)null), ct);
        }
    }
}
