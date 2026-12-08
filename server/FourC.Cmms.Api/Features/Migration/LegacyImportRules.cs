using System.Globalization;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>What decides whether a 4CSQL import may start for one client (<see cref="LegacyImportRules.CanImport"/>).</summary>
/// <param name="CheckPassed">The newest check of the backup to import finished (<see cref="LegacyJobStatus.Done"/>).</param>
/// <param name="HasWorkData">The organization holds work data (<see cref="LegacyImportRules.HasWorkDataAsync"/>), deleted records included.</param>
/// <param name="DatabaseMb">The data the whole database holds now (<see cref="DatabaseSize.CurrentMbAsync"/>).</param>
/// <param name="MeasuredMb">The data the check measured the import adds.</param>
/// <param name="LimitMb">The most data an import may take the database to (<c>Import:DatabaseLimitMb</c>).</param>
public sealed record LegacyImportFacts(bool CheckPassed, bool IsActive, SubscriptionState State, DateTimeOffset? SetupSince, DateTimeOffset? WentLiveAt,
    bool HasWorkData, long DatabaseMb, long? MeasuredMb, long LimitMb);

/// <summary>Where a 4CSQL job reads (0.45.0): an uploaded backup, or the client's live link. Exactly one is set, as on the job (D3).</summary>
public readonly record struct LegacySource(Guid? BackupId, Guid? LinkId)
{
    public static LegacySource Of(LegacyImportJob job) => new(job.BackupId, job.LinkId);
}

/// <summary>What decides whether a sync of the live link may run (<see cref="LegacyImportRules.CanSync"/>, 0.45.0).</summary>
/// <param name="ShadowSince">When shadow sync was started; null while it is off.</param>
/// <param name="LinkSaved">The client has a live link (its own, or a practice copy's shared one).</param>
/// <param name="UsedMb">The data the whole database holds now (<see cref="DatabaseSize.CurrentMbAsync"/>).</param>
/// <param name="LimitMb">The most data an import may take the database to (<c>Import:DatabaseLimitMb</c>).</param>
/// <param name="LastCheckMb">What the newest passed check of the link measured; 0 when none did.</param>
public sealed record LegacySyncFacts(bool Active, SubscriptionState State, DateTimeOffset? WentLiveAt, DateTimeOffset? ShadowSince, bool LinkSaved, long UsedMb,
    long LimitMb, long LastCheckMb);

/// <summary>
/// The night window large imports wait for: from <paramref name="Start"/> up to (not including) <paramref name="End"/>, in
/// <paramref name="TimeZone"/>; across midnight when End comes before Start. A window whose Start equals its End is always open.
/// </summary>
/// <param name="LargeMb">A check measuring more than this makes the import large.</param>
public sealed record ImportWindow(TimeOnly Start, TimeOnly End, string TimeZone, long LargeMb)
{
    /// <summary>The window when the settings don't say: 22:00 to 06:00 Cairo time, 200 MB.</summary>
    public static ImportWindow Default { get; } = new(new TimeOnly(22, 0), new TimeOnly(6, 0), "Africa/Cairo", 200);

    /// <summary><c>Import:NightStart</c>, <c>Import:NightEnd</c> (HH:mm), <c>Import:NightTimeZone</c> and <c>Import:LargeImportMb</c>, else <see cref="Default"/>.</summary>
    public static ImportWindow From(IConfiguration config) => new(
        Time(config["Import:NightStart"], Default.Start), Time(config["Import:NightEnd"], Default.End),
        config["Import:NightTimeZone"] is { Length: > 0 } zone ? zone : Default.TimeZone, config.GetValue("Import:LargeImportMb", Default.LargeMb));

    private static TimeOnly Time(string? text, TimeOnly fallback) =>
        TimeOnly.TryParseExact(text, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : fallback;
}

/// <summary>
/// The rules for 4CSQL imports (0.29.7, spec 6.5). The console checks them when an import is queued; the import machine checks them again when
/// it starts (a large import waits for the night, and a client can be suspended or set live meanwhile), through the same
/// <see cref="FactsAsync"/> and <see cref="CanImport"/>.
/// </summary>
public static class LegacyImportRules
{
    /// <summary>A check or import in any of these states is still waiting or running.</summary>
    public static readonly LegacyJobStatus[] OpenStatuses =
        [LegacyJobStatus.Queued, LegacyJobStatus.Waiting, LegacyJobStatus.Starting, LegacyJobStatus.Running, LegacyJobStatus.Stopping];

    /// <summary>The data size an import may not take the database past, when <c>Import:DatabaseLimitMb</c> doesn't say (9 GB, under Express's 10 GB).</summary>
    public const long DefaultLimitMb = 9216;

    public static long LimitMb(IConfiguration config) => config.GetValue("Import:DatabaseLimitMb", DefaultLimitMb);

    /// <summary>
    /// Why the import can't start, as the console says it; null when it may. In this order: the backup's check must have passed; the client
    /// must be active and not read-only, suspended or due for deletion; it must not be live; unless it is being set up, it must hold no work
    /// data; and the database must have room for what the check measured under its limit.
    /// </summary>
    public static string? CanImport(LegacyImportFacts f)
    {
        if (!f.CheckPassed) return LegacyImportTexts.CheckFirst;
        if (!f.IsActive || f.State >= SubscriptionState.ReadOnly) return LegacyImportTexts.NotWritable;
        if (f.WentLiveAt is not null) return LegacyImportTexts.AlreadyLive;
        if (f.SetupSince is null && f.HasWorkData) return LegacyImportTexts.HasWorkData;
        var needs = f.MeasuredMb ?? 0;
        if (f.DatabaseMb + needs > f.LimitMb)
            return string.Format(CultureInfo.InvariantCulture, LegacyImportTexts.NoRoom, Gb(needs), Gb(Math.Max(0, f.LimitMb - f.DatabaseMb)));
        return null;
    }

    /// <summary>
    /// <see cref="CanImport"/> for an import from <paramref name="source"/>: an import from the live link that has no passed check since the link
    /// was saved is told to check the link (D5), not the backup.
    /// </summary>
    public static string? CanImport(LegacyImportFacts f, LegacySource source) =>
        CanImport(f) is var refusal && refusal == LegacyImportTexts.CheckFirst && source.LinkId is not null ? LegacyImportTexts.LinkNotChecked : refusal;

    /// <summary>
    /// Why a sync of the live link can't run, as the console says it; null when it may (0.45.0). In this order: the client must be active and not
    /// read-only, suspended or due for deletion; it must not be live; shadow sync must be on; the link must be saved; and the database must have room
    /// for the sync (D15, <see cref="ShadowRules.SyncRoomOk"/>), said in the import's words with what the sync needs.
    /// </summary>
    public static string? CanSync(LegacySyncFacts f)
    {
        if (!f.Active || f.State >= SubscriptionState.ReadOnly) return LegacyImportTexts.NotWritable;
        if (f.WentLiveAt is not null) return LegacyImportTexts.AlreadyLive;
        if (f.ShadowSince is null) return LegacyImportTexts.NotShadow;
        if (!f.LinkSaved) return LegacyImportTexts.NoLink;
        if (!ShadowRules.SyncRoomOk(f.UsedMb, f.LimitMb, f.LastCheckMb))
            return string.Format(CultureInfo.InvariantCulture, LegacyImportTexts.NoRoom, Gb(Math.Max(50, f.LastCheckMb / 10)), Gb(Math.Max(0, f.LimitMb - f.UsedMb)));
        return null;
    }

    /// <summary>Megabytes as gigabytes, one decimal (the console's numbers are English).</summary>
    private static string Gb(long mb) => (mb / 1024d).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>
    /// When an import queued at <paramref name="now"/> may start: at once, unless its check measured more than the window's large size and
    /// <paramref name="now"/> is outside the window; then when the window next opens. Nothing measured counts as small.
    /// </summary>
    public static DateTimeOffset NextStart(DateTimeOffset now, long? measuredMb, ImportWindow w) =>
        measuredMb is not { } mb || mb <= w.LargeMb ? now : NextNight(now, w);

    /// <summary>Whether the night window is open at <paramref name="now"/> (always, for a window whose start equals its end).</summary>
    public static bool InWindow(DateTimeOffset now, ImportWindow w)
    {
        if (w.Start == w.End) return true;
        var time = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Sla.Zone(w.TimeZone)).DateTime);
        return w.Start < w.End ? time >= w.Start && time < w.End : time >= w.Start || time < w.End;
    }

    /// <summary>
    /// <paramref name="now"/> while the night window is open, else when it next opens. The scheduler moves a large import that missed its night
    /// (the queue was busy until the window closed) to the next one with it.
    /// </summary>
    public static DateTimeOffset NextNight(DateTimeOffset now, ImportWindow w)
    {
        if (InWindow(now, w)) return now;
        var zone = Sla.Zone(w.TimeZone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var time = TimeOnly.FromDateTime(local.DateTime);
        // Outside: the window opens later today, or (a window within one day, already closed today) tomorrow.
        var day = DateOnly.FromDateTime(local.DateTime);
        if (time >= w.Start) day = day.AddDays(1);
        return At(day, w.Start, zone);
    }

    /// <summary>
    /// When the night window that is open at <paramref name="now"/> opened: today at its start once the start has passed, else yesterday's (a window
    /// across midnight opened the evening before). Meaningful only while <see cref="InWindow"/> holds.
    /// </summary>
    public static DateTimeOffset WindowOpenedAt(DateTimeOffset now, ImportWindow w)
    {
        var zone = Sla.Zone(w.TimeZone);
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var day = DateOnly.FromDateTime(local);
        if (TimeOnly.FromDateTime(local) < w.Start) day = day.AddDays(-1);
        return At(day, w.Start, zone);
    }

    /// <summary>A day's local time in a time zone, as an instant. A time skipped by a clock change moves on to the first that exists.</summary>
    private static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        for (var i = 0; i < 24 * 60 && zone.IsInvalidTime(local); i++) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    /// <summary>
    /// Whether the organization <paramref name="db"/> is bound to holds work data: any asset, location, work order, work request, PM schedule,
    /// part, stock transaction, purchase order or purchase request, deleted ones included (an import beside them would mix two histories).
    /// </summary>
    public static async Task<bool> HasWorkDataAsync(CmmsDbContext db, CancellationToken ct)
    {
        var tenantId = db.CurrentTenantId ?? throw new InvalidOperationException("No organization in context.");
        return await AnyAsync(db.Assets, tenantId, ct)
            || await AnyAsync(db.Locations, tenantId, ct)
            || await AnyAsync(db.WorkOrders, tenantId, ct)
            || await AnyAsync(db.WorkRequests, tenantId, ct)
            || await AnyAsync(db.PmSchedules, tenantId, ct)
            || await AnyAsync(db.Parts, tenantId, ct)
            || await AnyAsync(db.StockTransactions, tenantId, ct)
            || await AnyAsync(db.PurchaseOrders, tenantId, ct)
            || await AnyAsync(db.PurchaseRequests, tenantId, ct);
    }

    /// <summary>
    /// Any row of the organization in <paramref name="set"/>, deleted or not: the filters are lifted (the organization's, its soft delete and any site
    /// limit) and the organization is named again in the query itself.
    /// </summary>
    private static Task<bool> AnyAsync<T>(IQueryable<T> set, Guid tenantId, CancellationToken ct) where T : class, ITenantOwned =>
        set.IgnoreQueryFilters().AnyAsync(x => EF.Property<Guid>(x, nameof(ITenantOwned.TenantId)) == tenantId, ct);

    /// <summary>The client's backup an import reads: the newest that finished uploading and hasn't been removed; null when there is none.</summary>
    public static Task<LegacyBackup?> ReadyBackupAsync(CmmsDbContext clientDb, CancellationToken ct) =>
        clientDb.LegacyBackups.AsNoTracking().Where(b => b.Status == LegacyBackupStatus.Ready)
            .OrderByDescending(b => b.ReadyAt).ThenByDescending(b => b.StartedAt).FirstOrDefaultAsync(ct);

    /// <summary>
    /// The newest check of one backup or of the live link (<paramref name="source"/>), whatever became of it; null when there was none. With
    /// <paramref name="since"/>, only a check created then or later counts: a link saved again asks for a new check (D5).
    /// </summary>
    public static Task<LegacyImportJob?> LastCheckAsync(CmmsDbContext clientDb, LegacySource source, DateTimeOffset? since, CancellationToken ct)
    {
        var checks = clientDb.LegacyImportJobs.AsNoTracking().Where(j => j.Kind == LegacyJobKind.Check);
        checks = source.LinkId is { } link ? checks.Where(j => j.LinkId == link) : checks.Where(j => j.BackupId == source.BackupId && j.BackupId != null);
        if (since is { } from) checks = checks.Where(j => j.CreatedAt >= from);
        return checks.OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// The facts for <see cref="CanImport"/> about the organization <paramref name="clientDb"/> is bound to, now: its state and stage, its work data,
    /// the database's size, and <paramref name="check"/> (the newest check of the backup to import, or null).
    /// </summary>
    public static async Task<LegacyImportFacts> FactsAsync(CmmsDbContext clientDb, long limitMb, LegacyImportJob? check, CancellationToken ct)
    {
        var tenantId = clientDb.CurrentTenantId ?? throw new InvalidOperationException("No organization in context.");
        var t = await clientDb.Tenants.AsNoTracking().Where(x => x.Id == tenantId)
            .Select(x => new { x.IsActive, x.State, x.SetupSince, x.WentLiveAt }).FirstAsync(ct);
        return new LegacyImportFacts(check?.Status == LegacyJobStatus.Done, t.IsActive, t.State, t.SetupSince, t.WentLiveAt,
            await HasWorkDataAsync(clientDb, ct), await DatabaseSize.CurrentMbAsync(clientDb, ct) ?? 0, check?.MeasuredMb, limitMb);
    }

    /// <summary>
    /// The facts for <see cref="CanSync"/> about the organization <paramref name="clientDb"/> is bound to, now: its state and stage, whether shadow
    /// sync is on, its link, the database's size, and what the newest passed check of the link measured (D15).
    /// </summary>
    public static async Task<LegacySyncFacts> SyncFactsAsync(CmmsDbContext clientDb, long limitMb, CancellationToken ct)
    {
        var tenantId = clientDb.CurrentTenantId ?? throw new InvalidOperationException("No organization in context.");
        var t = await clientDb.Tenants.AsNoTracking().Where(x => x.Id == tenantId)
            .Select(x => new { x.IsActive, x.State, x.WentLiveAt, x.ShadowSince }).FirstAsync(ct);
        var link = await clientDb.LegacyLinks.AsNoTracking().Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        var lastCheckMb = link is null ? null : await clientDb.LegacyImportJobs.AsNoTracking()
            .Where(j => j.LinkId == link && j.Kind == LegacyJobKind.Check && j.Status == LegacyJobStatus.Done)
            .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).Select(j => j.MeasuredMb).FirstOrDefaultAsync(ct);
        return new LegacySyncFacts(t.IsActive, t.State, t.WentLiveAt, t.ShadowSince, link is not null,
            await DatabaseSize.CurrentMbAsync(clientDb, ct) ?? 0, limitMb, lastCheckMb ?? 0);
    }
}
