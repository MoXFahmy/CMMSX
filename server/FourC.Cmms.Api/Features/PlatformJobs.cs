using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The platform's own jobs (0.29.0), over every organization: once a day, unconfirmed sign-ups past their week are removed, push messages sent or failed over 30 days ago are deleted, each organization's usage is recorded for the console, exports past their 7 days lose their file (0.29.4), organizations that asked for a monthly copy get it on their 1st (hourly, 0.30.0), administrators are reminded when an access review falls due (0.30.0), nameplate readings left open 30 days are discarded (0.32.0) and CWorks support visits that are over get their end written (hourly, 0.30.1). Starts two
/// minutes after the server, then looks at the UTC date every hour; the last day it ran is kept in memory, so a restart runs that day's
/// work once more (each job is safe to repeat). One server runs it, like the PM scheduler. Off when <c>Platform:JobsAutoRun</c> is false.
/// </summary>
public sealed class PlatformJobs(IServiceScopeFactory scopes, IConfiguration config, ILogger<PlatformJobs> log) : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan Tick = TimeSpan.FromHours(1);

    /// <summary>The UTC date the daily work last ran on.</summary>
    private DateOnly? _lastDaily;

    /// <summary>The UTC date the weekly export last finished on; a failed export leaves it, so the next hourly look tries again that Sunday.</summary>
    private DateOnly? _lastExport;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Platform:JobsAutoRun", true)) return;
        try
        {
            await Task.Delay(StartDelay, stop);
            while (!stop.IsCancellationRequested)
            {
                try { await TickAsync(DateTimeOffset.UtcNow, stop); }
                catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "Platform jobs run failed"); }
                await Task.Delay(Tick, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    /// <summary>
    /// One look at the clock: the subscription cycle every time (a day starts on time in every time zone), then the support visits it or anything
    /// else ended (0.30.1), the daily work once per UTC date.
    /// </summary>
    private async Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        await RunHourlyAsync(now, ct);
        await RunServiceJobAsync("Closing ended support visits", sp => SupportVisits.CloseStaleAsync(sp, now, ct), ct);
        await RunMonthlyExportsAsync(now, ct);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (_lastDaily != today)
        {
            await RunDailyAsync(now, ct);
            _lastDaily = today;
        }
        await RunWeeklyAsync(now, ct);
    }

    /// <summary>The hourly work: moves every organization along its subscription cycle. Safe to repeat: it only acts when a state changes.</summary>
    public Task RunHourlyAsync(DateTimeOffset now, CancellationToken ct) =>
        RunServiceJobAsync("Subscription cycle", sp => Subscriptions.RunAsync(sp, now, ct), ct);

    /// <summary>The hourly look at the monthly exports (0.30.0): each organization's own 1st comes at its own time, so it can't wait for the daily work. Safe to repeat.</summary>
    public Task RunMonthlyExportsAsync(DateTimeOffset now, CancellationToken ct) =>
        RunServiceJobAsync("Monthly exports", sp => MonthlyExports.RunAsync(sp, now, ct), ct);

    /// <summary>The day's work, each job on its own: one that fails is logged and the others still run.</summary>
    public async Task RunDailyAsync(DateTimeOffset now, CancellationToken ct)
    {
        await RunJobAsync("Removing unconfirmed sign-ups", db => PendingSignUps.PurgeAsync(db, now, ct, log), ct);
        await RunJobAsync("Removing old push messages", db => Housekeeping.TrimPushAsync(db, now, ct), ct);
        await RunJobAsync("Clearing old e-mail files", db => Housekeeping.TrimEmailAttachmentsAsync(db, now, ct), ct);
        await RunJobAsync("Forgetting unused devices", db => Housekeeping.TrimKnownDevicesAsync(db, now, ct), ct);
        await RunJobAsync("Measuring the database", db => DatabaseSize.MeasureAsync(db, log, ct), ct);
        await RunServiceJobAsync("Recording usage", sp => ClientUsage.RecordDayAsync(sp, now, ct), ct);
        await RunServiceJobAsync("Expiring organization exports", sp => OrganizationExports.ExpireAsync(sp, now, ct), ct);
        await RunServiceJobAsync("Reminding about access reviews", sp => AccessReviews.RemindAsync(sp, now, ct), ct);
        await RunServiceJobAsync("Recalculating ABC classes", sp => AbcService.RunMonthlyAsync(sp, now, ct), ct);
        await RunServiceJobAsync("Calculating asset health", sp => AssetHealthService.RunDailyAsync(sp, now, ct), ct);
        await RunServiceJobAsync("Calculating stock levels", sp => StockOptimisationService.RunDailyAsync(sp, now, ct), ct);
        await RunServiceJobAsync("Discarding old nameplate readings", async sp =>
        {
            await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
            var discarded = await NameplateCleanup.RunAsync(db, sp.GetRequiredService<IFileStorage>(), now, ct, log);
            if (discarded > 0) log.LogInformation("Discarded {Count} nameplate readings left open 30 days", discarded);
        }, ct);
    }

    /// <summary>The weekly work, when due: the native export. Remembered as done only once it succeeds.</summary>
    public async Task RunWeeklyAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (!ExportDue(now, _lastExport)) return;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (await RunJobWithResultAsync("Weekly database export", db => NativeBackup.RunAsync(db, config, log, today, ct), ct)) _lastExport = today;
    }

    /// <summary>The weekly export is due on a Sunday from 02:00 UTC, once that Sunday (a server down all Sunday waits for the next one).</summary>
    public static bool ExportDue(DateTimeOffset nowUtc, DateOnly? lastExport)
    {
        var utc = nowUtc.UtcDateTime;
        return utc.DayOfWeek == DayOfWeek.Sunday && utc.TimeOfDay >= TimeSpan.FromHours(2) && lastExport != DateOnly.FromDateTime(utc);
    }

    /// <summary>A job that needs the scope's services (and makes its own database contexts); a failure is logged by type only.</summary>
    private async Task RunServiceJobAsync(string job, Func<IServiceProvider, Task> work, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await work(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogError("Platform job failed: {Job} ({Error})", job, ex.GetType().Name);
        }
    }

    /// <summary>A job on a database context of its own, bound to no organization: the job says which rows it works on.</summary>
    private Task RunJobAsync(string job, Func<CmmsDbContext, Task> work, CancellationToken ct)
        => RunJobWithResultAsync(job, async db => { await work(db); return true; }, ct);

    /// <summary>Like <see cref="RunJobAsync"/>, saying whether the job finished: false when it reported failure or threw (logged).</summary>
    private async Task<bool> RunJobWithResultAsync(string job, Func<CmmsDbContext, Task<bool>> work, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
            return await work(db);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The type only: a database failure's message can carry the server's address.
            log.LogError("Platform job failed: {Job} ({Error})", job, ex.GetType().Name);
            return false;
        }
    }
}
