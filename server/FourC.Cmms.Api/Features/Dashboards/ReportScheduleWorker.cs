using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// Sends scheduled report e-mails (0.36.0). Every 5 minutes it finds the schedules whose time has come, in every organization, and claims each
/// one by moving its next run past now in a single statement that only succeeds if no other server moved it first; only then is anything built.
/// A crash after the claim loses that one send, and a schedule found late (the service was down for days) sends once and moves on: never a
/// repeat, never a burst. Each recipient's e-mail is worked out in a scope of their own (<see cref="AsPerson"/>), in their language.
/// Off where e-mail isn't sent automatically, and under tests, which call <see cref="RunDueAsync"/>.
/// </summary>
public sealed class ReportScheduleWorker(IServiceScopeFactory scopes, AsPerson asPerson, PermissionService permissions, EmailOutbox mail,
    IOptions<EmailOptions> email, IConfiguration config, ILogger<ReportScheduleWorker> log) : BackgroundService
{
    public const int MaxPerRun = 100;
    /// <summary>The most one run of a schedule attaches across its recipients; past it, the rest get the summary with a note.</summary>
    public const long MaxRunBytes = 25L * 1024 * 1024;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly ReportChoices NoChoices = new(null, null, null, null, null, null, null, null, null, null, null);

    /// <summary>The largest Excel file one e-mail carries (the outbox's limit); tests lower it.</summary>
    internal int MaxFileBytes { get; set; } = EmailOutbox.MaxAttachmentBytes;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!email.Value.Available || !email.Value.AutoSend) return;
        try { await Task.Delay(TimeSpan.FromSeconds(config.GetValue("Reports:ScheduleStartDelaySeconds", 90)), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { await RunDueAsync(DateTimeOffset.UtcNow, stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Scheduled report e-mails failed"); }
            try { await Task.Delay(Interval, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Runs the schedules due at <paramref name="now"/> (only <paramref name="onlyTenant"/>'s when given); returns how many this server claimed.</summary>
    public async Task<int> RunDueAsync(DateTimeOffset now, CancellationToken ct, Guid? onlyTenant = null)
    {
        using var scope = scopes.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        List<(Guid Id, Guid TenantId, DateTimeOffset At)> due;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            // the schedule worker claims due schedules across organizations; each run then works inside the recipient's own scope
            due = (await root.ReportSchedules.IgnoreQueryFilters().AsNoTracking()
                    .Where(s => s.Active && !s.IsDeleted && s.NextRunAt <= now && (onlyTenant == null || s.TenantId == onlyTenant))
                    .OrderBy(s => s.NextRunAt).Take(MaxPerRun).Select(s => new { s.Id, s.TenantId, s.NextRunAt }).ToListAsync(ct))
                .Select(s => (s.Id, s.TenantId, s.NextRunAt)).ToList();
        var handled = 0;
        foreach (var (id, tenantId, at) in due)
        {
            try { if (await RunOneAsync(options, id, tenantId, at, now, ct)) handled++; }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Scheduled report {Schedule} failed", id); }
        }
        return handled;
    }

    /// <summary>Claims and runs one schedule in its organization's context; false when another server claimed it first.</summary>
    private async Task<bool> RunOneAsync(DbContextOptions<CmmsDbContext> options, Guid id, Guid tenantId, DateTimeOffset dueAt, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId, null, "CMX"));
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        var s = await db.ReportSchedules.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (tenant is null || s is null) return false;
        var next = ScheduleClock.Next(s, Downtime.Zone(tenant.Settings.TimeZone), now);
        // The claim: the next run moves past now only if it is still the one read above (in this organization's context, so its filters hold).
        var claimed = await db.ReportSchedules.Where(x => x.Id == id && x.NextRunAt == dueAt && x.Active)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.NextRunAt, next).SetProperty(x => x.LastRunAt, now), ct);
        if (claimed == 0) return false;

        (string Text, bool Pause) result;
        try { result = await SendAsync(db, tenant, s, now, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Scheduled report {Schedule} failed", id);
            result = (string.Format(NotSentFor, WentWrong), false);
        }
        var text = result.Text.Length > ReportSchedule.MaxResult ? result.Text[..ReportSchedule.MaxResult] : result.Text;
        var keepOn = !result.Pause;
        await db.ReportSchedules.Where(x => x.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.LastResult, text).SetProperty(x => x.Active, x => x.Active && keepOn), ct);
        return true;
    }

    // The texts a result is made of. Stored in English (the organization's people read it in their own language: ResultText), so each is in ar.json.
    internal const string SentTo = "Sent to {0}", SkippedFor = "Skipped {0}: {1}", PausedFor = "Paused: {0}", NotSentFor = "Not sent: {0}";
    internal const string OwnerLeft = "the owner has left", OwnerCantSchedule = "the owner can no longer schedule e-mails", ReportDeleted = "the report was deleted",
        DashboardDeleted = "the dashboard was deleted", OwnerCantSee = "the owner can no longer see it", EmailOff = "e-mail is off", WentWrong = "something went wrong",
        NotActive = "not active", NoAddress = "no e-mail address", OptedOut = "opted out", NoAccess = "no access", NothingToShow = "nothing to show",
        Dropped = "not sent", Failed = "failed";
    internal static readonly string[] ResultPhrases = [SentTo, SkippedFor, PausedFor, NotSentFor, OwnerLeft, OwnerCantSchedule, ReportDeleted, DashboardDeleted,
        OwnerCantSee, EmailOff, WentWrong, NotActive, NoAddress, OptedOut, NoAccess, NothingToShow, Dropped, Failed];

    /// <summary>A stored result in the current language, part by part ("Sent to 3 · Skipped 1: opted out").</summary>
    public static string? ResultText(string? stored) => stored is null ? null : string.Join(" · ", stored.Split(" · ").Select(part => Translator.T(part)));

    private static (string, bool) Pause(string why) => (string.Format(PausedFor, why), true);

    /// <summary>A schedule ready to send: its organization, target and owner, and what every recipient's e-mail shares.</summary>
    private sealed record Run(Tenant Tenant, ReportSchedule Schedule, Target Target, string OwnerName, TimeZoneInfo Zone, DateOnly Today, string? Link, string? SettingsLink,
        FixedTenantContext ReplyTo);

    private sealed record Person(Guid Id, string FullName, string? Email, bool IsActive, string? Language, List<string> EmailOptOuts);

    /// <summary>The checks of the schedule itself (its owner, its target, e-mail being on): the run, or why it stops (and whether that pauses it).</summary>
    private async Task<(Run? Run, string? Stop, bool Pause)> PrepareAsync(CmmsDbContext db, Tenant tenant, ReportSchedule s, DateTimeOffset now, CancellationToken ct)
    {
        var owner = await db.Users.AsNoTracking().People().Where(u => u.Id == s.OwnerUserId && u.TenantId == tenant.Id).Select(u => new { u.FullName, u.IsActive }).FirstOrDefaultAsync(ct);
        if (owner is not { IsActive: true }) return Stop(Pause(OwnerLeft));
        if (!(await permissions.GetAsync(s.OwnerUserId)).Contains(Permissions.DashboardsManage)) return Stop(Pause(OwnerCantSchedule));

        var target = await TargetAsync(db, s, ct);
        if (target is null) return Stop(Pause(s.DashboardId is null ? ReportDeleted : DashboardDeleted));
        if (!TargetAccess.CanSee(s.OwnerUserId, await TargetAccess.RoleIdsAsync(db, s.OwnerUserId, ct), target.Owner, target.SharedRoleIds))
            return Stop(Pause(OwnerCantSee));

        // E-mail off (or this e-mail switched off) for the organization, or the organization can't work: nothing is built, the next run is set.
        if (!mail.AllowedFor(tenant) || !tenant.Settings.EmailEnabled || (tenant.Settings.DisabledEmails ?? []).Contains(EmailEvents.ReportScheduled)
            || !await db.Tenants.AsNoTracking().Writable().AnyAsync(t => t.Id == tenant.Id, ct))
            return Stop((string.Format(NotSentFor, EmailOff), false));

        var zone = Downtime.Zone(tenant.Settings.TimeZone);
        return (new Run(tenant, s, target, owner.FullName, zone, Downtime.LocalDay(now, zone), Link(target.Path), Link("/?emails=1"),
            new FixedTenantContext(tenant.Id, s.OwnerUserId, owner.FullName, "Job")), null, false); // replies go to the person who scheduled it

        static (Run?, string?, bool) Stop((string Text, bool Pause) why) => (null, why.Text, why.Pause);
    }

    private static Task<List<Person>> PeopleAsync(CmmsDbContext db, Guid tenantId, List<Guid> ids, CancellationToken ct) =>
        db.Users.AsNoTracking().People().Where(u => ids.Contains(u.Id) && u.TenantId == tenantId)
            .Select(u => new Person(u.Id, u.FullName, u.Email, u.IsActive, u.Language, u.EmailOptOuts)).ToListAsync(ct);

    /// <summary>The checks of the schedule, then one e-mail per recipient who may have it.</summary>
    private async Task<(string Text, bool Pause)> SendAsync(CmmsDbContext db, Tenant tenant, ReportSchedule s, DateTimeOffset now, CancellationToken ct)
    {
        var (run, stop, pause) = await PrepareAsync(db, tenant, s, now, ct);
        if (run is null) return (stop!, pause);
        var ids = s.RecipientUserIds.Distinct().ToList();
        var people = await PeopleAsync(db, tenant.Id, ids, ct);
        var sent = 0;
        var skipped = new List<string>();
        long attached = 0;
        foreach (var uid in ids)
        {
            var (skip, bytes) = await DeliverAsync(db, run, uid, people.FirstOrDefault(p => p.Id == uid), attached, ct);
            if (skip is not null) { skipped.Add(skip); continue; }
            attached += bytes;
            sent++;
        }
        return (string.Join(" · ", new[] { string.Format(SentTo, sent) }.Concat(skipped.GroupBy(x => x).Select(g => string.Format(SkippedFor, g.Count(), g.Key)))), false);
    }

    /// <summary>
    /// Sends the e-mail of a schedule to its owner alone, now, as a run would build it for them (the schedules page's "Send now"); the run times and
    /// the last result are left alone. Null when queued, else why not, as a stored result reads ("Not sent: opted out").
    /// </summary>
    public async Task<string?> SendNowAsync(Guid tenantId, Guid scheduleId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, null, "CMX"));
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        var s = await db.ReportSchedules.AsNoTracking().FirstOrDefaultAsync(x => x.Id == scheduleId, ct);
        if (tenant is null || s is null) return string.Format(NotSentFor, NoAccess);
        var (run, stop, _) = await PrepareAsync(db, tenant, s, DateTimeOffset.UtcNow, ct);
        if (run is null) return stop;
        var owner = (await PeopleAsync(db, tenantId, [s.OwnerUserId], ct)).FirstOrDefault();
        return (await DeliverAsync(db, run, s.OwnerUserId, owner, 0, ct)).Skip is { } skip ? string.Format(NotSentFor, skip) : null;
    }

    /// <summary>One recipient's e-mail, worked out in their own scope and language and queued; null when queued (with the bytes attached), else why not.</summary>
    private async Task<(string? Skip, long Bytes)> DeliverAsync(CmmsDbContext db, Run run, Guid uid, Person? u, long attachedSoFar, CancellationToken ct)
    {
        var (tenant, s, target) = (run.Tenant, run.Schedule, run.Target);
        if (u is not { IsActive: true }) return (NotActive, 0);
        if (!EmailText.IsAddress(u.Email) || EmailOutbox.Undeliverable(u.Email!)) return (NoAddress, 0);
        if (u.EmailOptOuts.Contains(EmailEvents.ReportScheduled)) return (OptedOut, 0);
        var perms = await permissions.GetAsync(uid);
        if (await ReachAsync(db, uid, perms, target.Report?.ReportKey, target.IsDashboard, target.Owner, target.SharedRoleIds, ct) != Reach.Yes) return (NoAccess, 0);
        try
        {
            // Nothing built for one person is used for another: their own scope, sites and language, from the report run to the file.
            await using var person = await asPerson.CreateScopeAsync(tenant.Id, uid, ct);
            var personDb = person.ServiceProvider.GetRequiredService<CmmsDbContext>();
            using var speaking = Translator.Use(Languages.Effective(u.Language, tenant.Settings.DefaultLanguage));
            var (sections, hidden) = await PartsAsync(person.ServiceProvider, personDb, target, uid, perms, run.Today, ct);
            if (sections.Count == 0) return (NothingToShow, 0);
            var file = ScheduleRender.Workbook(sections, run.Zone);
            // Too large for one e-mail, or for what this run may attach in all: the summary goes with a note instead of the file.
            var tooLarge = file is not null && (file.Length > MaxFileBytes || attachedSoFar + file.Length > MaxRunBytes);
            IReadOnlyList<EmailAttachment> files = file is null || tooLarge ? [] : [new EmailAttachment(ScheduleRender.FileName(target.Name, run.Today), ScheduleRender.XlsxType, file)];
            var content = ScheduleRender.Email(tenant.Name, target.Name, sections, target.IsDashboard, hidden, tooLarge, run.Link, run.OwnerName, run.SettingsLink, run.Zone);
            if (!await mail.QueuePerRecipientAsync(personDb, run.ReplyTo, EmailEvents.ReportScheduled, new EmailRecipient(u.Email!, u.FullName, uid), _ => (content, files),
                    "ReportSchedule", s.Id, ct))
                return (Dropped, 0); // a gate of the outbox dropped it
            await personDb.SaveChangesAsync(ct);
            return (null, files.Sum(f => (long)f.Content.Length));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Scheduled report {Schedule} failed for one recipient", s.Id);
            return (Failed, 0);
        }
    }

    /// <summary>Whether a person may have a schedule's e-mail: yes, not with their permissions, or not shared with them.</summary>
    internal enum Reach { Yes, NotAllowed, NotShared }

    /// <summary>
    /// The one rule of who may have a schedule's e-mail, asked when it is saved (the refusal names them) and again for each recipient on every
    /// run: reports, and the saved report's own permission (what opening it asks, <see cref="SavedReportEndpoints.OpenableAsync"/>) or dashboards
    /// for a dashboard's (the link opens it); then the report or dashboard shared with them. A dashboard's widgets are each checked on the run.
    /// </summary>
    internal static async Task<Reach> ReachAsync(CmmsDbContext db, Guid userId, IReadOnlySet<string> perms, string? reportKey, bool dashboard, Guid owner,
        IReadOnlyList<Guid> shared, CancellationToken ct)
    {
        var allowed = perms.Contains(Permissions.ReportsView)
            && (dashboard ? perms.Contains(Permissions.DashboardView) : SavedReportEndpoints.DefOf(reportKey, perms) is not null);
        if (!allowed) return Reach.NotAllowed;
        return TargetAccess.CanSee(userId, await TargetAccess.RoleIdsAsync(db, userId, ct), owner, shared) ? Reach.Yes : Reach.NotShared;
    }

    private sealed record Target(string Name, Guid Owner, List<Guid> SharedRoleIds, string Path, SavedReport? Report, Dashboard? Board)
    {
        public bool IsDashboard => Board is not null;
    }

    private static async Task<Target?> TargetAsync(CmmsDbContext db, ReportSchedule s, CancellationToken ct)
    {
        if (s.SavedReportId is { } rid)
            return await db.SavedReports.AsNoTracking().FirstOrDefaultAsync(r => r.Id == rid, ct) is { } r
                ? new Target(r.Name, r.OwnerUserId, r.SharedRoleIds, ScheduleRender.SavedLink(r), r, null) : null;
        if (s.DashboardId is { } did)
            return await db.Dashboards.AsNoTracking().FirstOrDefaultAsync(d => d.Id == did, ct) is { } d
                ? new Target(d.Name, d.OwnerUserId, d.SharedRoleIds, $"/dashboards/{d.Id}", null, d) : null;
        return null;
    }

    /// <summary>
    /// The parts one person gets, run in their scope (<paramref name="db"/> carries their sites): the saved report, or each dashboard widget an
    /// e-mail can carry that they may see. <c>Hidden</c> counts the widgets left out because they may not see them (or they failed to run).
    /// </summary>
    private async Task<(List<ScheduleSection> Sections, int Hidden)> PartsAsync(IServiceProvider sp, CmmsDbContext db, Target target, Guid uid, IReadOnlySet<string> perms,
        DateOnly today, CancellationToken ct)
    {
        var runner = sp.GetRequiredService<ReportRunner>();
        var sections = new List<ScheduleSection>();
        if (target.Report is { } report)
        {
            if (SavedReportEndpoints.DefOf(report.ReportKey, perms) is not null && await runner.RunAsync(uid, report.ReportKey, report.Choices, ct) is ReportOutcome.Ok ok)
                sections.Add(new ScheduleSection(report.Name, ReportColumns.Apply(ok.Result, report.Columns), null));
            return (sections, 0);
        }
        var hidden = 0;
        foreach (var w in target.Board!.Widgets.Where(w => WidgetTypes.Emailable.Contains(w.Type)))
        {
            try
            {
                var part = await DashboardBoardEndpoints.EmailWidgetAvailableAsync(db, w, uid, perms, ct) ? await WidgetAsync(sp, db, w, uid, perms, today, runner, ct) : null;
                if (part is null) hidden++; else sections.Add(part);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A widget that can't run (its asset was deleted, a timeout, an odd row) is left out and counted: the rest still go.
                log.LogWarning(ex, "Widget {Type} ({Widget}) of a scheduled dashboard didn't run", w.Type, w.Id);
                hidden++;
            }
        }
        return (sections, hidden);
    }

    private static async Task<ScheduleSection?> WidgetAsync(IServiceProvider sp, CmmsDbContext db, DashboardWidget w, Guid uid, IReadOnlySet<string> perms, DateOnly today,
        ReportRunner runner, CancellationToken ct)
    {
        switch (w.Type)
        {
            case WidgetTypes.Report:
                return w.ReportKey is { } key && await runner.RunAsync(uid, key, w.Choices ?? NoChoices, ct) is ReportOutcome.Ok ok
                    ? new ScheduleSection(w.Title ?? ok.Result.Title, ReportColumns.Apply(ok.Result, w.Columns), null) : null;
            case WidgetTypes.SavedReport:
                return w.SavedReportId is { } id && await SavedReportEndpoints.OpenableAsync(db, id, uid, perms, ct) is { } saved
                    && await runner.RunAsync(uid, saved.ReportKey, saved.Choices, ct) is ReportOutcome.Ok run
                    ? new ScheduleSection(w.Title ?? saved.Name, ReportColumns.Apply(run.Result, saved.Columns), null) : null;
            case WidgetTypes.KpiTrend:
                var months = Math.Clamp(w.Months ?? DashboardBoardEndpoints.DefaultMonths, KpiCatalog.FewestMonths, KpiCatalog.MostMonths);
                var trend = await sp.GetRequiredService<KpiService>().TrendAsync(w.KpiKeys ?? [], months, w.SiteId, today, ct);
                return new ScheduleSection(w.Title ?? Translator.T("KPI trend"), null, trend);
            default:
                return null;
        }
    }

    private string? Link(string path) => config["App:PublicUrl"] is { Length: > 0 } url ? url.TrimEnd('/') + path : null;
}
