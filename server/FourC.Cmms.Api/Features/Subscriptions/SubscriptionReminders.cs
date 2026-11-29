using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>The e-mails sent before a subscription ends (0.29.4): 30, 14 and 7 days ahead, to the organization's administrators and to CWorks.</summary>
public static class SubscriptionReminders
{
    public const string EventKey = "subscription.reminder";

    /// <summary>
    /// Sends the <paramref name="threshold"/>-day reminder for <paramref name="t"/>: a system e-mail to every active person who holds
    /// <c>settings.manage</c> (each in their own language, else the organization's), then CWorks' copy to <c>Operator:NotifyEmail</c> when
    /// it is set. The administrators' e-mails and <c>ReminderSent</c> are saved together, so a failure sends nothing and is retried;
    /// the copy follows and, if it fails, is logged by the organization's id and not repeated. Does nothing when e-mail isn't set up
    /// (the reminder stays due) or when this reminder, or a closer one, was already sent.
    /// </summary>
    public static async Task SendAsync(IServiceProvider sp, Tenant t, int threshold, DateOnly today, CancellationToken ct)
    {
        var outbox = sp.GetRequiredService<EmailOutbox>();
        if (!outbox.Available) return;
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var endsOn = t.EndsOn ?? throw new InvalidOperationException("A reminder needs an end date.");
        var days = endsOn.DayNumber - today.DayNumber;

        string organization;
        await using (var db = new CmmsDbContext(options, new FixedTenantContext(t.Id, null, "CWorks", "CWorks")))
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(x => x.Id == t.Id, ct);
            if (tenant is null || tenant.ReminderSent is { } sent && sent <= threshold) return;
            organization = tenant.Name;

            var ids = await EmailOutbox.UserIdsWithPermissionAsync(db, Permissions.SettingsManage, ct);
            var admins = await db.Users.AsNoTracking().People()
                .Where(u => ids.Contains(u.Id) && u.IsActive && u.AnonymisedAt == null)
                .Select(u => new EmailRecipient(u.Email, u.FullName, u.Id)).ToListAsync(ct);
            await outbox.QueueAsync(db, new FixedTenantContext(t.Id, source: "Job"), EventKey, admins, org => EmailTemplates.SubscriptionReminder(org, endsOn, days),
                "Tenant", t.Id, ct, ignoreToggles: true, ignoreEnabled: true, keepActor: true, system: true);
            tenant.ReminderSent = threshold;
            await db.SaveChangesAsync(ct);
        }

        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(SubscriptionReminders));
        try
        {
            if (sp.GetRequiredService<IConfiguration>()["Operator:NotifyEmail"]?.Trim() is not { Length: > 0 } copyTo) return;
            await using var platform = new CmmsDbContext(options, new FixedTenantContext(null));
            EmailContent content;
            using (Translator.Use(Languages.English)) content = EmailTemplates.SubscriptionReminderCopy(organization, endsOn, days);
            await outbox.QueuePlatformAsync(platform, EventKey, copyTo, null, content, ct);
            await platform.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ids only, never the address.
            log.LogError("Subscription reminder copy failed for {TenantId} ({Error})", t.Id, ex.GetType().Name);
        }
    }
}
