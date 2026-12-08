using System.Globalization;
using System.Security.Authentication;
using FourC.Cmms.Migration;
using Microsoft.Data.SqlClient;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// What a test of the live link found (0.45.0), the job's report: SQL Server's version and edition, the database's name and size (its files, in
/// MB), the 4CSQL version it holds (null when it doesn't say) and whether snapshot isolation is on (the run reads under a snapshot only then). Never
/// the server, the login or the password.
/// </summary>
public sealed record LinkFacts(string SqlVersion, string Edition, string Database, long SizeMb, string? LegacyVersion, bool Snapshot);

/// <summary>Why opening or probing a client's live 4CSQL link failed, in the few ways CMX tells the operator about (D12).</summary>
public enum LinkFailure { Unreachable, LoginFailed, Tls }

/// <summary>
/// How CMX opens a client's live 4CSQL link (0.45.0, D12 to D14): a connection string that keeps any detail as one value and only ever reads, a
/// probe that refuses a login that could change the database, and fixed words for every failure to open. What SQL Server or the network said is
/// never shown or logged: it can name the server, the login or the database.
/// </summary>
public static class LinkConnection
{
    /// <summary>SQL Server's "login failed" error number.</summary>
    private const int LoginFailedNumber = 18456;

    /// <summary>
    /// The link's connection string (D14): <c>{Server},{Port}</c>, encrypted (the server's own certificate is trusted, over the private network),
    /// read-only intent, no pooling (a pooled connection would outlive the run), a 15 second connect. Made by
    /// <see cref="SqlConnectionStringBuilder"/>, which quotes every value, so a detail that holds <c>;</c>, <c>=</c> or a quote stays one value and
    /// can't switch another setting.
    /// </summary>
    public static string Build(LegacyLinkDetails d) => new SqlConnectionStringBuilder
    {
        DataSource = string.Create(CultureInfo.InvariantCulture, $"{d.Server},{d.Port}"),
        InitialCatalog = d.Database,
        UserID = d.Login,
        Password = d.Password,
        IntegratedSecurity = false,
        Encrypt = SqlConnectionEncryptOption.Mandatory,
        TrustServerCertificate = true,
        ApplicationIntent = ApplicationIntent.ReadOnly,
        ApplicationName = "CMX shadow sync",
        ConnectTimeout = 15,
        Pooling = false,
    }.ConnectionString;

    /// <summary>The server's check that the login can only read (D13), answering 1 for each thing the login may do.</summary>
    private const string CanWriteSql =
        "SELECT IS_SRVROLEMEMBER('sysadmin'), HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'INSERT'), HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'UPDATE'), HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'DELETE')";

    /// <summary>The same table check the backup path makes: the two tables every 4CSQL database has.</summary>
    private const string Is4CsqlSql = "SELECT CASE WHEN OBJECT_ID(N'workorders', N'U') IS NOT NULL AND OBJECT_ID(N'assets', N'U') IS NOT NULL THEN 1 ELSE 0 END";

    /// <summary>
    /// Checks an open link before anything is read (D13): a login that can change the database (a sysadmin, or one that may insert, update or
    /// delete in it) is refused with <see cref="LegacyImportTexts.LinkCanWrite"/>, a database without the 4CSQL tables with
    /// <see cref="LegacyImportTexts.Not4Csql"/>; null when it is fine. A SQL error is not caught here: the caller maps it with <see cref="Refusal"/>.
    /// </summary>
    public static async Task<string?> ProbeAsync(SqlConnection c, CancellationToken ct)
    {
        await using (var write = new SqlCommand(CanWriteSql, c))
        await using (var r = await write.ExecuteReaderAsync(ct))
        {
            if (await r.ReadAsync(ct))
                for (var i = 0; i < r.FieldCount; i++)
                    if (!await r.IsDBNullAsync(i, ct) && Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture) == 1)
                        return LegacyImportTexts.LinkCanWrite;
        }
        await using var tables = new SqlCommand(Is4CsqlSql, c);
        return Convert.ToInt32(await tables.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) == 1 ? null : LegacyImportTexts.Not4Csql;
    }

    /// <summary>What a test reads of the server and the database, in one batch; nothing of the client's data.</summary>
    private const string FactsSql =
        "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)), CAST(SERVERPROPERTY('Edition') AS nvarchar(128)), DB_NAME(), " +
        "(SELECT CAST(SUM(CAST(size AS bigint)) * 8 / 1024 AS bigint) FROM sys.database_files), " +
        "(SELECT CAST(snapshot_isolation_state AS int) FROM sys.databases WHERE database_id = DB_ID())";

    /// <summary>The facts of an open, probed link (<see cref="LinkFacts"/>). A SQL error is not caught here, as for <see cref="ProbeAsync"/>.</summary>
    public static async Task<LinkFacts> FactsAsync(SqlConnection c, CancellationToken ct)
    {
        string version, edition, database;
        long sizeMb;
        bool snapshot;
        await using (var facts = new SqlCommand(FactsSql, c))
        await using (var r = await facts.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            version = r.IsDBNull(0) ? "" : r.GetString(0);
            edition = r.IsDBNull(1) ? "" : r.GetString(1);
            database = r.IsDBNull(2) ? "" : r.GetString(2);
            sizeMb = r.IsDBNull(3) ? 0 : r.GetInt64(3);
            snapshot = !r.IsDBNull(4) && r.GetInt32(4) == 1;
        }
        return new LinkFacts(version, edition, database, sizeMb, await Legacy.VersionAsync(c, ct: ct), snapshot);
    }

    /// <summary>The fixed text for a failure to open (or read) the link: what went wrong, never in the error's own words.</summary>
    public static string Refusal(Exception e) => TextOf(CodeOf(SqlNumber(e), e));

    /// <summary>The SQL error number of <paramref name="e"/> or of the error inside it; null when there is none. For the machine's log line.</summary>
    public static int? SqlNumber(Exception? e)
    {
        for (var depth = 0; e is not null && depth < 8; depth++, e = e.InnerException)
        {
            if (e is SqlException sql) return sql.Number;
            if (e is AggregateException { InnerExceptions.Count: > 0 } many) return many.InnerExceptions.Select(x => SqlNumber(x)).FirstOrDefault(n => n is not null);
        }
        return null;
    }

    /// <summary>
    /// Which failure it is (D12): login failed (SQL error 18456) first; then anything about encryption, an <see cref="AuthenticationException"/>
    /// anywhere inside or "SSL Provider" or "TLS" in the words; else the server didn't answer. The words are read only to decide, never repeated.
    /// </summary>
    public static LinkFailure CodeOf(int? sqlNumber, Exception e)
    {
        if (sqlNumber == LoginFailedNumber) return LinkFailure.LoginFailed;
        var depth = 0;
        for (Exception? x = e; x is not null && depth < 8; x = x.InnerException, depth++)
            if (x is AuthenticationException || x.Message.Contains("SSL Provider", StringComparison.Ordinal) || x.Message.Contains("TLS", StringComparison.Ordinal))
                return LinkFailure.Tls;
        return LinkFailure.Unreachable;
    }

    public static string TextOf(LinkFailure failure) => failure switch
    {
        LinkFailure.LoginFailed => LegacyImportTexts.LinkLoginFailed,
        LinkFailure.Tls => LegacyImportTexts.LinkTls,
        _ => LegacyImportTexts.LinkUnreachable,
    };

    /// <summary>The code's name as the machine's log line writes it: <c>LinkUnreachable</c>, <c>LinkLoginFailed</c> or <c>LinkTls</c>.</summary>
    public static string CodeName(LinkFailure failure) => failure switch
    {
        LinkFailure.LoginFailed => nameof(LegacyImportTexts.LinkLoginFailed),
        LinkFailure.Tls => nameof(LegacyImportTexts.LinkTls),
        _ => nameof(LegacyImportTexts.LinkUnreachable),
    };
}
