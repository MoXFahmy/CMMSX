using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>A fixture where CWorks has an address for copies of subscription reminders (<c>Operator:NotifyEmail</c>).</summary>
public sealed class OperatorNotifyFixture : ApiFixture
{
    public const string Copy = "operator-copy@cmms.test";
    protected override void Configure(IWebHostBuilder b) => b.UseSetting("Operator:NotifyEmail", Copy);
}

/// <summary>Reminders before a subscription ends (0.29.4): 30, 14 and 7 days, to administrators once each, and a platform copy to CWorks.</summary>
public class SubscriptionReminderTests(OperatorNotifyFixture fx) : IClassFixture<OperatorNotifyFixture>
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private EmailSenderService Sender => fx.Factory!.Services.GetRequiredService<EmailSenderService>();

    private Task SetAsync(Guid tenant, Action<Tenant> change) => DbAsync(fx, async db =>
    {
        var t = await db.Tenants.FirstAsync(x => x.Id == tenant);
        change(t);
        await db.SaveChangesAsync();
        return 0;
    });

    /// <summary>Ends on <paramref name="days"/> from the organization's own today.</summary>
    private async Task EndsInAsync(Guid tenant, int days)
    {
        var t = await DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(x => x.Id == tenant));
        var end = SubscriptionRules.Today(t.Settings.TimeZone, Now).AddDays(days);
        await SetAsync(tenant, x => { x.EndsOn = end; Subscriptions.EndsOnChanged(x); });
    }

    private async Task RunAsync()
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await Subscriptions.RunAsync(scope.ServiceProvider, Now, CancellationToken.None);
    }

    [SkippableFact]
    public async Task Reminders_go_to_settings_managers_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var second = await UserAsync(fx, org.Admin, "Administrator", name: "Second Admin");
        var arabic = await UserAsync(fx, org.Admin, "Administrator", name: "Arabic Admin");
        var tech = await UserAsync(fx, org.Admin, "Technician");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == arabic.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "ar")));
        await EndsInAsync(org.Tenant, 30);

        await RunAsync();
        await RunAsync(); // the second run finds the reminder already sent
        await Sender.RunOnceAsync();

        var mine = fx.Emails.To(org.AdminEmail, second.Email);
        Assert.Equal(2, mine.Count);
        Assert.All(mine, m => { Assert.Contains("Your CMX subscription ends on", m.Subject); Assert.Contains("30 days", m.Html); });
        var ar = Assert.Single(fx.Emails.To(arabic.Email));
        Assert.StartsWith("ينتهي اشتراكك في CMX في", ar.Subject);
        Assert.DoesNotContain("Your CMX subscription", ar.Subject);
        // The heading is worded for any count (3 to 10 take a plural noun in Arabic), and the footer is the organization's.
        Assert.Contains("عدد الأيام المتبقية على انتهاء اشتراكك في CMX: 30", ar.Html);
        Assert.DoesNotContain("ينتهي اشتراكك في CMX خلال", ar.Html);
        Assert.Contains("عدد الأيام المتبقية على انتهاء اشتراكك في CMX: 30", ar.Text);
        Assert.All(mine, m => Assert.DoesNotContain("Change your e-mail settings", m.Text)); // a subscription reminder cannot be turned off
        // Read-only starts ON Ends on (not after it): the body says from that date people can only view and export, for 14 days.
        Assert.All(mine, m =>
        {
            Assert.Matches(@"From \d{1,2} \w{3} \d{4} you can only view and export your data, for 14 days\. After that, nobody can sign in\.", m.Text);
            Assert.DoesNotContain("After that date", m.Text);
        });
        Assert.Contains("يمكنك عرض بياناتك وتصديرها فقط، لمدة 14 يومًا", ar.Text);
        Assert.DoesNotContain("بعد هذا التاريخ", ar.Text);
        Assert.Empty(fx.Emails.To(tech.Email));
        Assert.Equal(30, (await DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(t => t.Id == org.Tenant))).ReminderSent);

        // Ends on moved: the reminders start afresh, and the closer one (14 days) goes out when it is reached.
        await EndsInAsync(org.Tenant, 14);
        await RunAsync();
        await RunAsync();
        await Sender.RunOnceAsync();
        Assert.Equal(4, fx.Emails.To(org.AdminEmail, second.Email).Count);
        Assert.Equal(14, (await DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(t => t.Id == org.Tenant))).ReminderSent);
    }

    [SkippableFact]
    public async Task Operators_get_a_copy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await EndsInAsync(org.Tenant, 7);
        var before = fx.Emails.To(OperatorNotifyFixture.Copy).Count;

        await RunAsync();
        await RunAsync();
        await Sender.RunOnceAsync();

        var copies = fx.Emails.To(OperatorNotifyFixture.Copy);
        var copy = copies[before..].Single(m => m.Html.Contains("Loop Co"));
        Assert.Equal("CMX", copy.FromName);
        Assert.Contains("Loop Co", copy.Subject);
        Assert.Contains("7 days", copy.Html);
        var rows = await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.ToAddress == OperatorNotifyFixture.Copy).ToListAsync());
        Assert.All(rows, r => Assert.Equal(Guid.Empty, r.TenantId));
        Assert.Equal(EmailStatus.Sent, rows.Single(r => r.TextBody.Contains("Loop Co")).Status);
        // A platform e-mail has no organization settings to change, so it has no such footer; since 0.30.2 neither has any e-mail nobody can turn off.
        Assert.DoesNotContain("Change your e-mail settings", copy.Html);
        Assert.DoesNotContain("Change your e-mail settings", copy.Text);
        Assert.DoesNotContain("Change your e-mail settings", EmailTemplates.OperatorSetup("Sam", "https://x.test/l").Html);
        Assert.DoesNotContain("Change your e-mail settings", EmailTemplates.Invitation("Loop Co", "https://x.test/l").Html); // a system e-mail too (0.30.2)
    }

    [SkippableFact]
    public async Task Bound_contexts_still_stamp_their_organization()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        OutboundEmail Row(string to) => new() { EventKey = "test", ToAddress = to, Subject = "s", HtmlBody = "h", TextBody = "t" };

        // Bound: stamped with its own organization.
        var bound = Addr("bound");
        await using (var db = new CmmsDbContext(options, new FourC.Cmms.Core.Common.FixedTenantContext(org.Tenant)))
        {
            db.OutboundEmails.Add(Row(bound));
            await db.SaveChangesAsync();
        }
        Assert.Equal(org.Tenant, (await RowsAsync(fx, bound)).Single().TenantId);

        // Unbound: an e-mail may belong to no organization, and nothing else may.
        var platform = Addr("platform");
        await using (var db = new CmmsDbContext(options, new FourC.Cmms.Core.Common.FixedTenantContext(null)))
        {
            db.OutboundEmails.Add(Row(platform));
            await db.SaveChangesAsync();
        }
        Assert.Equal(Guid.Empty, (await RowsAsync(fx, platform)).Single().TenantId);

        // Bound, but the row names another organization: refused.
        await using (var db = new CmmsDbContext(options, new FourC.Cmms.Core.Common.FixedTenantContext(org.Tenant)))
        {
            var foreign = Row(Addr("foreign"));
            foreign.TenantId = Guid.NewGuid();
            db.OutboundEmails.Add(foreign);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Equal("Cross-tenant write blocked.", ex.Message);
        }

        await using (var db = new CmmsDbContext(options, new FourC.Cmms.Core.Common.FixedTenantContext(null)))
        {
            db.Sites.Add(new FourC.Cmms.Core.Locations.Site { Code = "X", Name = "No organization" });
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Equal("No tenant in context.", ex.Message);
        }
    }

    [SkippableFact]
    public async Task Internal_orgs_get_no_reminders()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await SetAsync(org.Tenant, t => t.Kind = PlanKind.Internal);
        await EndsInAsync(org.Tenant, 7);

        await RunAsync();
        await Sender.RunOnceAsync();

        Assert.Empty(fx.Emails.To(org.AdminEmail));
        Assert.Null((await DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(t => t.Id == org.Tenant))).ReminderSent);
    }
}
