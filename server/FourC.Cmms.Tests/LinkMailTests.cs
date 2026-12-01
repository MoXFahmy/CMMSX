using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Data.Migrations;
using FourC.Cmms.Core.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.30.0: link e-mails keep no token in their text, the anonymous ones are capped per organization, and a reset isn't sent twice within 5 minutes.</summary>
public class LinkMailTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly Regex TokenIn = new(@"/set-password\?token=([A-Za-z0-9_\-]+)");
    private EmailSenderService Sender => fx.Factory!.Services.GetRequiredService<EmailSenderService>();

    private static Task<HttpResponseMessage> ForgotAsync(HttpClient c, string email) => c.PostAsJsonAsync("/api/auth/forgot-password", new { email });

    /// <summary>Fills the organization's last 24 hours with anonymous link e-mails, up to the default cap of 50 (the shared host's setting stays as it is).</summary>
    private Task FillCapAsync(Guid tenant) => DbAsync(fx, async db =>
    {
        for (var i = 0; i < 50; i++)
            db.OutboundEmails.Add(new OutboundEmail { TenantId = tenant, EventKey = "user.reset", ToAddress = Addr("filler"), Subject = "s", HtmlBody = "h", TextBody = "t", Status = EmailStatus.Sent, SentAt = DateTimeOffset.UtcNow });
        return await db.SaveChangesAsync();
    });

    [SkippableFact]
    public async Task Queued_link_email_holds_no_token()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        Assert.Equal(HttpStatusCode.OK, (await ForgotAsync(fx.Client(), person.Email)).StatusCode);

        var row = Assert.Single(await RowsAsync(fx, person.Email));
        Assert.NotNull(row.ProtectedToken);
        Assert.Contains($"/set-password?token={LinkMail.TokenSlot}", row.TextBody);
        Assert.Contains(LinkMail.TokenSlot, row.HtmlBody);
        var token = TokenIn.Match(WithToken(fx, row)).Groups[1].Value;
        Assert.NotEmpty(token);
        Assert.DoesNotContain(token, row.TextBody + row.HtmlBody + row.ProtectedToken); // the stored value is protected, not the token itself

        while (await Sender.RunOnceAsync() > 0) { } // the shared host may hold other tests' mail too
        var sent = Assert.Single(fx.Emails.To(person.Email));
        Assert.Contains($"/set-password?token={token}", sent.Text);
        Assert.Contains($"/set-password?token={token}", sent.Html);
        Assert.DoesNotContain(LinkMail.TokenSlot, sent.Text + sent.Html);
        Assert.Equal(HttpStatusCode.OK, (await fx.Client().PostAsJsonAsync("/api/auth/set-password", new { token, password = "Brand-new-Passw0rd!" })).StatusCode); // the link works
    }

    [SkippableFact]
    public async Task Sent_row_forgets_the_token()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        await ForgotAsync(fx.Client(), person.Email);
        Assert.NotNull(Assert.Single(await RowsAsync(fx, person.Email)).ProtectedToken);

        while (await Sender.RunOnceAsync() > 0) { }

        var row = Assert.Single(await RowsAsync(fx, person.Email));
        Assert.Equal(EmailStatus.Sent, row.Status);
        Assert.Null(row.ProtectedToken);
        Assert.Contains(LinkMail.TokenSlot, row.TextBody);
        Assert.Contains(LinkMail.TokenSlot, row.HtmlBody);
        Assert.DoesNotMatch(@"token=[A-Za-z0-9_\-]{20,}", row.TextBody + row.HtmlBody);
    }

    [SkippableFact]
    public async Task Old_sent_rows_lose_their_tokens()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var to = Addr("old");
        var (sent, failed, pending) = await DbAsync(fx, async db =>
        {
            OutboundEmail Row(string key, EmailStatus status) => new() { TenantId = org.Tenant, EventKey = key, ToAddress = to, Subject = "s", HtmlBody = "<a href=\"x?token=abc\">", TextBody = "x?token=abc", Status = status };
            var a = Row("user.reset", EmailStatus.Sent); var b = Row("signup.confirm", EmailStatus.Failed); var c = Row("user.reset", EmailStatus.Pending);
            db.OutboundEmails.AddRange(a, b, c);
            await db.SaveChangesAsync();
            return (a.Id, b.Id, c.Id);
        });

        await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(ClientSecurity030.BlankSentLinkMailSql));

        var rows = await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.ToAddress == to).ToDictionaryAsync(e => e.Id));
        Assert.Equal("", rows[sent].TextBody);
        Assert.Equal("", rows[sent].HtmlBody);
        Assert.Equal("", rows[failed].TextBody);
        Assert.Contains("token=abc", rows[pending].TextBody); // still to be sent
    }

    [SkippableFact]
    public async Task Cap_stops_anonymous_link_emails_quietly()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        await FillCapAsync(org.Tenant);

        var r = await ForgotAsync(fx.Client(), person.Email);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("\"ok\":true", await r.Content.ReadAsStringAsync());
        Assert.Empty(await RowsAsync(fx, person.Email));
        Assert.False(await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == person.Id))); // no link was made either
    }

    [SkippableFact]
    public async Task Another_organization_is_not_held_by_the_cap()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var full = await OrgAsync(fx);
        await FillCapAsync(full.Tenant);
        var other = await OrgAsync(fx);
        var person = await UserAsync(fx, other.Admin, "Technician");

        await ForgotAsync(fx.Client(), person.Email);

        Assert.Single(await RowsAsync(fx, person.Email));
    }

    [SkippableFact]
    public async Task Admin_invitations_are_not_capped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await FillCapAsync(org.Tenant);
        var roleId = Id((await Ok(await org.Admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == "Technician"));
        var email = Addr("invitee");

        await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Invitee", email, isActive = true, roleIds = new[] { roleId }, invite = true }));

        var row = Assert.Single(await RowsAsync(fx, email));
        Assert.Equal("user.invite", row.EventKey);
        Assert.NotNull(row.ProtectedToken);
    }

    [SkippableFact]
    public async Task Second_reset_within_5_minutes_sends_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        var anon = fx.Client();

        var first = await ForgotAsync(anon, person.Email);
        var second = await ForgotAsync(anon, person.Email);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Single(await RowsAsync(fx, person.Email));

        // Five minutes later a new link is allowed again.
        await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().Where(l => l.UserId == person.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-6))));
        await ForgotAsync(anon, person.Email);
        Assert.Equal(2, (await RowsAsync(fx, person.Email)).Count);
    }

    [SkippableFact]
    public async Task Someone_who_never_set_a_password_gets_the_self_invitation_key()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var roleId = Id((await Ok(await org.Admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == "Technician"));
        var email = Addr("never");
        var created = await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Never", email, isActive = true, roleIds = new[] { roleId }, invite = true }));
        await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().Where(l => l.UserId == Id(created)).ExecuteUpdateAsync(s => s.SetProperty(l => l.CreatedAt, DateTimeOffset.UtcNow.AddHours(-1))));

        await ForgotAsync(fx.Client(), email);

        Assert.Equal(["user.invite", "user.invite.self"], (await RowsAsync(fx, email)).OrderBy(r => r.CreatedAt).Select(r => r.EventKey).ToArray());
    }

    [SkippableFact]
    public async Task Admin_resend_ignores_the_cooldown()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var roleId = Id((await Ok(await org.Admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == "Technician"));
        var email = Addr("again");
        var created = await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Again", email, isActive = true, roleIds = new[] { roleId }, invite = true }));

        await Ok(await org.Admin.PostAsync($"/api/users/{Id(created)}/invite", null));
        await Ok(await org.Admin.PostAsync($"/api/users/{Id(created)}/invite", null));

        var rows = await RowsAsync(fx, email);
        Assert.Equal(3, rows.Count); // the invitation and two resends, none held back
        Assert.All(rows, r => Assert.Equal("user.invite", r.EventKey));
    }

    [SkippableFact]
    public async Task Rows_queued_before_0_30_0_are_blanked_once_sent()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var to = Addr("legacy");
        var id = await DbAsync(fx, async db =>
        {
            var m = new OutboundEmail { TenantId = org.Tenant, EventKey = "user.reset", ToAddress = to, Subject = "s", HtmlBody = "<a href=\"x?token=abc\">", TextBody = "x?token=abc" };
            db.OutboundEmails.Add(m);
            await db.SaveChangesAsync();
            return m.Id;
        });

        while (await Sender.RunOnceAsync() > 0) { }

        var row = await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == id));
        Assert.Equal(EmailStatus.Sent, row.Status);
        Assert.Equal("", row.TextBody);
        Assert.Equal("", row.HtmlBody);
    }

    [SkippableFact]
    public async Task Cap_logs_the_line_the_alarm_reads()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await FillCapAsync(org.Tenant);
        var log = new ListLogger();

        var allowed = await DbAsync(fx, db => LinkMail.AllowedAsync(db, org.Tenant, DateTimeOffset.UtcNow,
            fx.Factory!.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), log, CancellationToken.None));

        Assert.False(allowed);
        // cmms.yml's LinkEmailCapReachedMetric matches '{ $.Message = "LinkEmailCapReached*" }': this exact text, a warning, the organization's id only.
        Assert.Equal($"Warning LinkEmailCapReached {org.Tenant} ", Assert.Single(log.Lines));
    }

    [SkippableFact]
    public async Task Admin_reset_uses_its_own_key_and_ignores_the_cap()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        await FillCapAsync(org.Tenant);

        await Ok(await org.Admin.PostAsync($"/api/users/{person.Id}/invite", null));

        var row = Assert.Single(await RowsAsync(fx, person.Email));
        Assert.Equal("user.reset.admin", row.EventKey);
        Assert.NotNull(row.ProtectedToken);
        // Resets by an administrator don't use up the organization's allowance for Forgot password.
        await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().Where(e => e.TenantId == org.Tenant && e.EventKey == "user.reset").ExecuteDeleteAsync());
        Assert.True(await DbAsync(fx, db => LinkMail.AllowedAsync(db, org.Tenant, DateTimeOffset.UtcNow, fx.Factory!.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), new ListLogger(), CancellationToken.None)));
    }
}
