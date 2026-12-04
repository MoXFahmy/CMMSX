using System.Text.Json.Nodes;
using Amazon.SimpleEmailV2.Model;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using static FourC.Cmms.Tests.Loop;
using EmailContent = FourC.Cmms.Api.Features.EmailContent;

namespace FourC.Cmms.Tests;

/// <summary>E-mail attachments (0.36.0): what goes to the mail service, what the outbox stores, and the 7-day clean-up.</summary>
public class EmailAttachmentTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Key = "report.scheduled";
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private EmailSenderService Sender => fx.Factory!.Services.GetRequiredService<EmailSenderService>();
    private EmailOutbox Outbox => fx.Factory!.Services.GetRequiredService<EmailOutbox>();

    private static EmailAttachment File(string name = "report.xlsx", int size = 16) => new(name, Xlsx, Enumerable.Range(0, size).Select(i => (byte)(i % 251)).ToArray());

    private static EmailMessage Message(params EmailAttachment[] files) =>
        new("to@cmms.test", "مها", "from@cmms.test", "شركة via CMX", "me@cmms.test", "تقرير أوامر العمل", "<p>مرحبا</p>", "مرحبا", files.Length == 0 ? null : files);

    /// <summary>Queues one e-mail per recipient the way a scheduled report does, and saves it.</summary>
    private async Task<bool> QueueAsync(Loop.Org org, Guid? actor, EmailRecipient to, Func<string, (EmailContent, IReadOnlyList<EmailAttachment>)> build, string key = Key)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(org.Tenant, actor, "Test");
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);
        var queued = await Outbox.QueuePerRecipientAsync(db, ctx, key, to, build, "Dashboard", Guid.NewGuid(), CancellationToken.None);
        await db.SaveChangesAsync();
        return queued;
    }

    private static Func<string, (EmailContent, IReadOnlyList<EmailAttachment>)> Build(params EmailAttachment[] files) =>
        _ => (new EmailContent("Weekly report", "<p>Hi</p>", "Hi"), files);

    private static Task<List<OutboundEmail>> RowsAsync(ApiFixture fx, string to) =>
        DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.ToAddress == to).ToListAsync());

    // ---------------- Transport ----------------

    [Fact]
    public void Ses_raw_message_has_html_text_and_xlsx_part()
    {
        var file = File("تقرير الأسبوع.xlsx", 300);
        var bytes = MimeMail.Build(Message(file));

        Assert.All(bytes, b => Assert.True(b < 128, "the raw message must be 7-bit safe"));
        var mime = MimeMessage.Load(new MemoryStream(bytes));
        Assert.Equal("تقرير أوامر العمل", mime.Subject);
        Assert.Equal("to@cmms.test", mime.To.Mailboxes.Single().Address);
        Assert.Equal("مها", mime.To.Mailboxes.Single().Name);
        Assert.Equal("from@cmms.test", mime.From.Mailboxes.Single().Address);
        Assert.Equal("me@cmms.test", mime.ReplyTo.Mailboxes.Single().Address);
        // Lines end in CRLF whatever the platform (RFC 5322), the header block ends at the first blank line, and the Arabic names are encoded words, not raw.
        var text = System.Text.Encoding.ASCII.GetString(bytes);
        Assert.DoesNotMatch("(?<!\r)\n", text);
        var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Assert.True(headerEnd > 0, "no blank line after the headers");
        var headers = text[..headerEnd];
        Assert.Contains("Subject: =?utf-8?", headers);
        // The file name is an RFC 2047 word in the part's headers, which older Outlook reads.
        Assert.Matches("name=\"?=\\?utf-8\\?", text);
        Assert.Matches("filename=\"?=\\?utf-8\\?", text);

        var mixed = Assert.IsAssignableFrom<Multipart>(mime.Body);
        Assert.Equal("mixed", mixed.ContentType.MediaSubtype);
        Assert.Equal(2, mixed.Count);
        var alternative = Assert.IsAssignableFrom<Multipart>(mixed[0]);
        Assert.Equal("alternative", alternative.ContentType.MediaSubtype);
        Assert.Equal("مرحبا", alternative.OfType<TextPart>().Single(p => p.IsPlain).Text);
        Assert.Equal("<p>مرحبا</p>", alternative.OfType<TextPart>().Single(p => p.IsHtml).Text);
        var part = Assert.IsAssignableFrom<MimePart>(mixed[1]);
        Assert.Equal("تقرير الأسبوع.xlsx", part.FileName);
        Assert.Equal(Xlsx, part.ContentType.MimeType);
        Assert.True(part.IsAttachment);
        using var content = new MemoryStream();
        Assert.NotNull(part.Content);
        part.Content.DecodeTo(content);
        Assert.Equal(file.Content, content.ToArray());
    }

    [Fact]
    public void Smtp_and_ses_share_one_mime_builder_with_or_without_files()
    {
        // SmtpEmailSender sends MimeMail.BuildMessage itself, so what it sends is what this builds.
        var withFile = MimeMail.BuildMessage(Message(File("a.xlsx")));
        Assert.Equal("mixed", Assert.IsAssignableFrom<Multipart>(withFile.Body).ContentType.MediaSubtype);
        var plain = MimeMail.BuildMessage(Message());
        Assert.Equal("alternative", Assert.IsAssignableFrom<Multipart>(plain.Body).ContentType.MediaSubtype);
        Assert.Equal(2, Assert.IsAssignableFrom<Multipart>(plain.Body).Count);
        Assert.Equal("me@cmms.test", plain.ReplyTo.Mailboxes.Single().Address);
    }

    [Fact]
    public void Message_without_attachments_still_uses_simple_content()
    {
        var plain = SesEmailSender.BuildRequest(Message());
        Assert.NotNull(plain.Content.Simple);
        Assert.Null(plain.Content.Raw);
        Assert.Equal("تقرير أوامر العمل", plain.Content.Simple.Subject.Data);
        Assert.Equal("<p>مرحبا</p>", plain.Content.Simple.Body.Html.Data);

        var withFile = SesEmailSender.BuildRequest(Message(File()));
        Assert.Null(withFile.Content.Simple);
        Assert.NotNull(withFile.Content.Raw);
        Assert.Equal(EmailOptions.Mailbox("شركة via CMX", "from@cmms.test"), withFile.FromEmailAddress);
        Assert.Single(withFile.Destination.ToAddresses);
        Assert.Equal("me@cmms.test", Assert.Single(withFile.ReplyToAddresses));

        // An empty list is "no attachments" too.
        Assert.Null(SesEmailSender.BuildRequest(Message() with { Attachments = [] }).Content.Raw);
    }

    // ---------------- Queue ----------------

    [SkippableFact]
    public async Task Queue_per_recipient_respects_opt_out_and_disabled_event()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var optedOut = await UserAsync(fx, org.Admin, "Technician");
        var open = await UserAsync(fx, org.Admin, "Maintenance Manager");
        await DbAsync(fx, async db =>
        {
            (await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == optedOut.Id)).EmailOptOuts = [Key];
            return await db.SaveChangesAsync();
        });

        Assert.False(await QueueAsync(org, org.AdminId, new(optedOut.Email, "Out", optedOut.Id), Build(File())));
        Assert.Empty(await RowsAsync(fx, optedOut.Email));
        Assert.True(await QueueAsync(org, org.AdminId, new(open.Email, "In", open.Id), Build(File())));
        Assert.Single(await RowsAsync(fx, open.Email));

        // An address that can't be sent to, and a recipient without an address, are dropped too.
        Assert.False(await QueueAsync(org, org.AdminId, new("not an address", null, null), Build(File())));
        Assert.False(await QueueAsync(org, org.AdminId, new(null, null, null), Build(File())));

        // The organization switched the event off.
        await TestSettings.SetSettingsAsync(org.Admin, s => s["disabledEmails"] = new JsonArray(Key));
        var other = Addr("other");
        Assert.False(await QueueAsync(org, org.AdminId, new(other, "O", null), Build(File())));
        Assert.Empty(await RowsAsync(fx, other));

        // And the organization's own e-mail switch.
        await TestSettings.SetSettingsAsync(org.Admin, s => { s["disabledEmails"] = new JsonArray(); s["emailEnabled"] = false; });
        Assert.False(await QueueAsync(org, org.AdminId, new(other, "O", null), Build(File())));
        Assert.Empty(await RowsAsync(fx, other));
    }

    [SkippableFact]
    public async Task Queue_per_recipient_keeps_the_actor()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        // The actor is the schedule's owner: they are the recipient, and still hear (QueueAsync would have left them out).
        Assert.True(await QueueAsync(org, org.AdminId, new(org.AdminEmail, "Admin", org.AdminId), Build(File())));
        var row = Assert.Single(await RowsAsync(fx, org.AdminEmail));
        Assert.Equal(org.Tenant, row.TenantId);

        // Each person is built for in their own language.
        var arabic = await UserAsync(fx, org.Admin, "Technician", name: "عربي");
        await DbAsync(fx, async db =>
        {
            (await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == arabic.Id)).Language = "ar";
            return await db.SaveChangesAsync();
        });
        string? asked = null;
        Assert.True(await QueueAsync(org, org.AdminId, new(arabic.Email, "عربي", arabic.Id), name =>
        {
            asked = Translator.CurrentLanguage;
            return (new EmailContent("s", "<p>h</p>", "h"), new List<EmailAttachment>());
        }));
        Assert.Equal("ar", asked);
    }

    [SkippableFact]
    public async Task Attachment_rows_saved_with_the_email()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var to = Addr("recipient");
        var a = File("a.xlsx", 100); var b = File("ب.xlsx", 7);
        Assert.True(await QueueAsync(org, null, new(to, "R", null), Build(a, b)));

        var email = Assert.Single(await RowsAsync(fx, to));
        var rows = await DbAsync(fx, db => db.OutboundEmailAttachments.AsNoTracking().Where(x => x.OutboundEmailId == email.Id).OrderBy(x => x.Size).ToListAsync());
        Assert.Equal(new[] { "ب.xlsx", "a.xlsx" }, rows.Select(x => x.FileName).ToArray());
        Assert.Equal(new[] { 7, 100 }, rows.Select(x => x.Size).ToArray());
        Assert.Equal(b.Content, rows[0].Content);
        Assert.All(rows, x => Assert.Equal(Xlsx, x.ContentType));

        // No files: no rows; and deleting the e-mail takes its files with it.
        var plain = Addr("plain");
        Assert.True(await QueueAsync(org, null, new(plain, "P", null), Build()));
        var plainId = Assert.Single(await RowsAsync(fx, plain)).Id;
        Assert.Empty(await DbAsync(fx, db => db.OutboundEmailAttachments.AsNoTracking().Where(x => x.OutboundEmailId == plainId).ToListAsync()));
        await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().Where(e => e.Id == email.Id).ExecuteDeleteAsync());
        Assert.Empty(await DbAsync(fx, db => db.OutboundEmailAttachments.AsNoTracking().Where(x => x.OutboundEmailId == email.Id).ToListAsync()));
    }

    [SkippableFact]
    public async Task Over_five_mb_is_refused_by_queue()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        const int Limit = 5 * 1024 * 1024;
        var to = Addr("big");

        // The files of one e-mail are added up: two halves that are just over together are refused, and nothing is queued.
        Assert.False(await QueueAsync(org, null, new(to, "B", null), Build(File("a.xlsx", Limit / 2 + 1), File("b.xlsx", Limit / 2))));
        Assert.Empty(await RowsAsync(fx, to));
        Assert.Equal(0, await DbAsync(fx, db => db.OutboundEmailAttachments.CountAsync(x => x.FileName == "a.xlsx" && x.Size == Limit / 2 + 1)));

        // Exactly 5 MB is allowed.
        Assert.True(await QueueAsync(org, null, new(to, "B", null), Build(File("exact.xlsx", Limit))));
        Assert.Single(await RowsAsync(fx, to));
    }

    // ---------------- Sending ----------------

    [SkippableFact]
    public async Task Sender_passes_attachments_to_transport()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var to = Addr("sendme"); var plain = Addr("plainmail");
        var file = File("week.xlsx", 64);
        Assert.True(await QueueAsync(org, null, new(to, "S", null), Build(file)));
        Assert.True(await QueueAsync(org, null, new(plain, "P", null), Build()));

        await Sender.RunOnceAsync();

        var sent = Assert.Single(fx.Emails.To(to));
        var got = Assert.Single(sent.Attachments!);
        Assert.Equal(("week.xlsx", Xlsx), (got.FileName, got.ContentType));
        Assert.Equal(file.Content, got.Content);
        Assert.Null(Assert.Single(fx.Emails.To(plain)).Attachments?.FirstOrDefault());
        Assert.All(await RowsAsync(fx, to), r => Assert.Equal(EmailStatus.Sent, r.Status));
    }

    // ---------------- Clean-up ----------------

    [SkippableFact]
    public async Task Housekeeping_clears_content_after_seven_days()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var now = DateTimeOffset.UtcNow;
        OutboundEmail Mail(EmailStatus status, DateTimeOffset? sentAt, DateTimeOffset createdAt) =>
            new() { TenantId = org.Tenant, EventKey = Key, ToAddress = Addr("hk"), Subject = "s", HtmlBody = "h", TextBody = "t", Status = status, SentAt = sentAt, CreatedAt = createdAt };
        var oldSent = Mail(EmailStatus.Sent, now.AddDays(-8), now.AddDays(-8));
        var oldFailed = Mail(EmailStatus.Failed, null, now.AddDays(-9));
        var recentSent = Mail(EmailStatus.Sent, now.AddDays(-6), now.AddDays(-6));
        var oldPending = Mail(EmailStatus.Pending, null, now.AddDays(-30));
        OutboundEmailAttachment Att(OutboundEmail m) => new() { OutboundEmailId = m.Id, FileName = "r.xlsx", ContentType = Xlsx, Content = [1, 2, 3, 4], Size = 4 };
        var all = new[] { oldSent, oldFailed, recentSent, oldPending };
        await DbAsync(fx, async db =>
        {
            db.OutboundEmails.AddRange(all);
            db.OutboundEmailAttachments.AddRange(all.Select(Att));
            return await db.SaveChangesAsync();
        });

        var cleared = await DbAsync(fx, db => Housekeeping.TrimEmailAttachmentsAsync(db, now));
        Assert.Equal(2, cleared);

        var rows = await DbAsync(fx, db => db.OutboundEmailAttachments.AsNoTracking().Where(a => all.Select(m => m.Id).Contains(a.OutboundEmailId)).ToListAsync());
        byte[] ContentOf(OutboundEmail m) => rows.Single(r => r.OutboundEmailId == m.Id).Content;
        Assert.Empty(ContentOf(oldSent));
        Assert.Empty(ContentOf(oldFailed));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, ContentOf(recentSent));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, ContentOf(oldPending)); // still waiting to be sent: never cleared
        Assert.All(rows, r => Assert.Equal("r.xlsx", r.FileName)); // the line stays as the record

        // Idempotent, and it runs with the day's jobs.
        Assert.Equal(0, await DbAsync(fx, db => Housekeeping.TrimEmailAttachmentsAsync(db, now)));
    }
}
