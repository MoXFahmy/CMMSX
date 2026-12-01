using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>The size of the database's data files (0.29.0), logged once a day so an alarm can watch it against the Express edition's 10 GB cap.</summary>
public static class DatabaseSize
{
    /// <summary>Data files only (the log file isn't counted by the cap), in megabytes. Logs <c>DatabaseSize mb={mb}</c>; null, and no line, on any provider but SQL Server.</summary>
    public static async Task<long?> MeasureAsync(CmmsDbContext db, ILogger log, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return null;
        // Pages of 8 KB.
        var mb = (await db.Database.SqlQuery<long?>($"SELECT SUM(CAST(size AS bigint)) * 8 / 1024 AS Value FROM sys.database_files WHERE type = 0").ToListAsync(ct)).FirstOrDefault();
        if (mb == null) return null;
        log.LogInformation("DatabaseSize mb={Mb}", mb.Value);
        return mb;
    }

    /// <summary>
    /// The data the database holds now, in megabytes, and no log line (0.29.7: the room a 4CSQL import has under <c>Import:DatabaseLimitMb</c>, and
    /// the console's "database: 1.2 of 9 GB"). The pages in use in the data files, not the files' size: a file keeps the room deleted or
    /// compressed data left behind and fills it again before it grows, and a check measures what it adds the same way. Null on any provider
    /// but SQL Server.
    /// </summary>
    public static async Task<long?> CurrentMbAsync(CmmsDbContext db, CancellationToken ct) =>
        await UsedPagesAsync(db, ct) is { } pages ? pages * 8 / 1024 : null;

    /// <summary>
    /// The pages of 8 KB in use in the database's data files (what <see cref="CurrentMbAsync"/> counts): the import machine measures a check's size as
    /// the pages in use after the import less those before (0.29.7). Null on any provider but SQL Server.
    /// </summary>
    public static async Task<long?> UsedPagesAsync(CmmsDbContext db, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return null;
        return (await db.Database.SqlQuery<long?>(
            $"SELECT SUM(CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint)) AS Value FROM sys.database_files WHERE type = 0").ToListAsync(ct)).FirstOrDefault();
    }
}
