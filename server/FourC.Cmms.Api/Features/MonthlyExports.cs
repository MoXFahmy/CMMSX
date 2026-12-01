using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The monthly export (0.30.0, spec §7.3). An organization that switched it on (<see cref="TenantSettings.MonthlyExport"/>) gets a full copy
/// (<see cref="OrganizationExports"/>) once its own date is in a month after <see cref="Tenant.LastMonthlyExportFor"/>: the 1st of each month, and
/// the days after it for a server that was down on the 1st. The hourly platform job looks; a request goes through the same path as a person's
/// (the organization's row held, the 24-hour wait), so a refusal just leaves the month for the next look. The month is recorded in the same save
/// as the new export, so a crash between the two can't make a second copy. When a monthly copy is Ready, the people who manage settings and see
/// every site are e-mailed (<see cref="NotifyReadyAsync"/>).
/// </summary>
public static class MonthlyExports
{
    public const string EventKey = "export.monthly.ready";

    /// <summary>One look at the clock for every organization that wants a copy; one that fails is logged by id and the others go on.</summary>
    public static async Task RunAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(MonthlyExports));
        List<Guid> ids;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
        {
            // Active, Ending soon or Read-only; not suspended, not in its 4CSQL setup stage, not waiting for its sign-up e-mail. Settings is JSON, so it is read whole.
            var open = await root.Tenants.AsNoTracking()
                .Where(t => t.IsActive && t.State <= SubscriptionState.ReadOnly && t.SetupSince == null && t.SignUpPendingSince == null)
                .Select(t => new { t.Id, t.Settings, t.LastMonthlyExportFor }).ToListAsync(ct);
            ids = open.Where(t => t.Settings.MonthlyExport && IsDue(now, t.Settings.TimeZone, t.LastMonthlyExportFor)).Select(t => t.Id).ToList();
        }
        foreach (var id in ids)
        {
            try { await RequestAsync(options, id, now, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Monthly export failed for {TenantId} ({Error})", id, ex.GetType().Name);
            }
        }
    }

    /// <summary>
    /// Whether the job made the export, not a person who happens to be named "Monthly" (R63): the job's request entry in the activity log has no
    /// person behind it, while a person's always carries their id. Anything unreadable counts as a person's, so no e-mail goes out.
    /// </summary>
    public static async Task<bool> MadeByTheJobAsync(DbContextOptions<CmmsDbContext> options, ILogger log, Guid tenantId, Guid exportId)
    {
        try
        {
            await using var root = new CmmsDbContext(options, new FixedTenantContext(null));
            var asked = await root.AuditEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.TenantId == tenantId && a.EntityType == "OrganizationExport" && a.EntityId == exportId && a.Action == "ExportRequested")
                .Select(a => a.UserId).ToListAsync();
            return asked.Count == 1 && asked[0] is null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Monthly export {ExportId} of {TenantId}: who asked couldn't be read, so no e-mail goes out ({Error})", exportId, tenantId, e.GetType().Name);
            return false;
        }
    }

    /// <summary>The first day of the organization's month at <paramref name="now"/> (its own date).</summary>
    public static DateOnly MonthOf(DateTimeOffset now, string? timeZone)
    {
        var today = OrganizationTime.Today(now, timeZone);
        return new DateOnly(today.Year, today.Month, 1);
    }

    /// <summary>Whether the organization's date is in a month after the last one a copy was made for.</summary>
    public static bool IsDue(DateTimeOffset now, string? timeZone, DateOnly? last) => last is null || last < MonthOf(now, timeZone);

    private static async Task RequestAsync(DbContextOptions<CmmsDbContext> options, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId, null, OrganizationExports.MonthlyBy, "Job"));
        // Read again with the context bound to the organization (state may have moved since the list): the same conditions, by id.
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null || !tenant.IsActive || tenant.State > SubscriptionState.ReadOnly || tenant.SetupSince is not null || tenant.SignUpPendingSince is not null
            || !tenant.Settings.MonthlyExport || !IsDue(now, tenant.Settings.TimeZone, tenant.LastMonthlyExportFor)) return;
        var month = MonthOf(now, tenant.Settings.TimeZone);
        // A copy already queued or being built, or one from the last 24 hours, leaves the month for the next look (nothing recorded).
        await OrganizationExports.RequestAsync(db, OrganizationExports.MonthlyBy, ct, created: _ => tenant.LastMonthlyExportFor = month);
    }

    /// <summary>
    /// A monthly copy is Ready: one system e-mail to the active people who hold <c>settings.manage</c> and see every site. Who is limited is decided by
    /// <see cref="AccessService"/>, the rule behind <c>me.access.limited</c> (a person tied to sites or branches), never copied.
    /// </summary>
    public static async Task NotifyReadyAsync(IServiceProvider sp, Guid tenantId, Guid exportId, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var outbox = sp.GetRequiredService<EmailOutbox>();
        if (!outbox.Available) return;
        var access = sp.GetRequiredService<AccessService>();
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId, source: "Job"));
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return;
        var admins = await EmailOutbox.UsersAsync(db, await EmailOutbox.UserIdsWithAnyPermissionAsync(db, [Permissions.SettingsManage], ct), ct);
        var recipients = new List<EmailRecipient>();
        foreach (var admin in admins)
            if (admin.UserId is { } id && !(await access.GetAsync(id, ct)).Limited) recipients.Add(admin);
        if (recipients.Count == 0) return;
        // The date of the copy just built, not of some earlier one.
        var until = await db.OrganizationExports.AsNoTracking().Where(e => e.TenantId == tenantId && e.Id == exportId).Select(e => e.ExpiresAt).FirstOrDefaultAsync(ct);
        var zone = tenant.Settings.TimeZone;
        await outbox.MonthlyExportReadyAsync(db, tenant, recipients, OrganizationTime.Today(until ?? DateTimeOffset.UtcNow.Add(OrganizationExports.LinkLife), zone), ct);
        await db.SaveChangesAsync(ct);
    }
}
