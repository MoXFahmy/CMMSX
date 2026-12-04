using Amazon;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>A file sent with an e-mail (0.36.0: a scheduled report's Excel file).</summary>
public sealed record EmailAttachment(string FileName, string ContentType, byte[] Content);

/// <summary>One e-mail, ready for the mail service.</summary>
public sealed record EmailMessage(string To, string? ToName, string From, string FromName, string? ReplyTo, string Subject, string Html, string Text,
    IReadOnlyList<EmailAttachment>? Attachments = null);

public interface IEmailSender
{
    Task SendAsync(EmailMessage m, CancellationToken ct);
}

/// <summary>Server-wide e-mail settings (section "Email"). Organizations switch e-mail on in their own settings.</summary>
public sealed class EmailOptions
{
    /// <summary>"Ses" (Amazon SES, credentials from the environment/task role) or "Smtp"; empty = e-mail is not set up.</summary>
    public string? Provider { get; set; }
    public string? From { get; set; }
    public string FromName { get; set; } = "CMX";
    /// <summary>SES region; defaults to the SDK's own region resolution.</summary>
    public string? Region { get; set; }
    public int PollSeconds { get; set; } = 15;
    /// <summary>Pause between full batches while there is a backlog.</summary>
    public double BacklogPauseSeconds { get; set; } = 2;
    /// <summary>Run the background sender (tests switch it off and send the queue themselves).</summary>
    public bool AutoSend { get; set; } = true;
    public SmtpOptions Smtp { get; set; } = new();
    /// <summary>Organizations (short names) allowed to send; "*" = all. Empty = all only while public sign-up is closed.</summary>
    public string? AllowedOrganizations { get; set; }

    /// <summary>Seconds a sender may spend on one claimed batch; it stops and releases the rest well before the claim expires.</summary>
    public double BatchTimeLimitSeconds { get; set; } = 240;
    /// <summary>Longest wait for the mail service on one message; longer counts as a failed attempt.</summary>
    public int SendTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// While anyone can sign up, a stranger's organization must not be able to send mail from the operator's domain:
    /// only organizations listed in <see cref="AllowedOrganizations"/> may ("*" = all). With sign-up closed, all may.
    /// </summary>
    public bool AllowsOrganization(string slug, bool openSignUp)
    {
        var list = (AllowedOrganizations ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (list.Contains("*")) return true;
        return list.Length > 0 ? list.Contains(slug, StringComparer.OrdinalIgnoreCase) : !openSignUp;
    }

    public bool Available => Provider?.ToLowerInvariant() is "ses" or "smtp" && !string.IsNullOrWhiteSpace(From);

    public sealed class SmtpOptions
    {
        public string? Host { get; set; }
        public int Port { get; set; } = 587;
        public string? User { get; set; }
        public string? Password { get; set; }
        public bool UseTls { get; set; } = true;
    }

    /// <summary>"Name" &lt;address&gt; with the name encoded for headers when it isn't plain ASCII.</summary>
    public static string Mailbox(string? name, string address) =>
        new MailboxAddress(name ?? "", address).ToString(FormatOptions.Default, encode: true);
}

/// <summary>Amazon SES (API v2). On AWS the ECS task role grants ses:SendEmail; no secret is stored.</summary>
public sealed class SesEmailSender : IEmailSender, IDisposable
{
    private readonly AmazonSimpleEmailServiceV2Client _client;

    public SesEmailSender(IOptions<EmailOptions> options) =>
        _client = options.Value.Region is { Length: > 0 } r ? new(RegionEndpoint.GetBySystemName(r)) : new();

    public Task SendAsync(EmailMessage m, CancellationToken ct) => _client.SendEmailAsync(BuildRequest(m), ct);

    /// <summary>
    /// The request for one message: simple content (as always) when it has no attachments, else a raw MIME message (<see cref="MimeMail"/>),
    /// the only way SES sends files.
    /// </summary>
    public static SendEmailRequest BuildRequest(EmailMessage m)
    {
        Amazon.SimpleEmailV2.Model.Content Utf8(string s) => new() { Data = s, Charset = "UTF-8" };
        return new SendEmailRequest
        {
            FromEmailAddress = EmailOptions.Mailbox(m.FromName, m.From),
            Destination = new Destination { ToAddresses = [EmailOptions.Mailbox(m.ToName, m.To)] },
            ReplyToAddresses = m.ReplyTo is null ? null : [m.ReplyTo],
            Content = m.Attachments is { Count: > 0 }
                ? new Amazon.SimpleEmailV2.Model.EmailContent { Raw = new RawMessage { Data = new MemoryStream(MimeMail.Build(m)) } }
                : new Amazon.SimpleEmailV2.Model.EmailContent { Simple = new Message { Subject = Utf8(m.Subject), Body = new Body { Html = Utf8(m.Html), Text = Utf8(m.Text) } } },
        };
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>The MIME message of an e-mail, for SMTP and for SES "raw" content: text and HTML as alternatives, then one part per file.</summary>
public static class MimeMail
{
    /// <summary>
    /// How a message is written, for SES and SMTP alike: CRLF line ends whatever the platform (RFC 5322; MimeKit's default takes the platform's, which is
    /// LF in the Linux container) and file names as RFC 2047 words, which older Outlook reads where RFC 2231 would show them raw.
    /// </summary>
    public static readonly FormatOptions Format = CreateFormat();

    private static FormatOptions CreateFormat()
    {
        var f = FormatOptions.Default.Clone();
        f.NewLineFormat = NewLineFormat.Dos;
        f.ParameterEncodingMethod = ParameterEncodingMethod.Rfc2047;
        return f;
    }

    public static byte[] Build(EmailMessage m)
    {
        var msg = BuildMessage(m);
        // 7-bit safe: the Arabic text and file names go out encoded, whatever the mail service does with 8-bit.
        msg.Prepare(EncodingConstraint.SevenBit);
        using var ms = new MemoryStream();
        msg.WriteTo(Format, ms);
        return ms.ToArray();
    }

    public static MimeMessage BuildMessage(EmailMessage m)
    {
        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(m.FromName, m.From));
        msg.To.Add(new MailboxAddress(m.ToName ?? "", m.To));
        if (m.ReplyTo is not null) msg.ReplyTo.Add(new MailboxAddress("", m.ReplyTo));
        msg.Subject = m.Subject;
        var body = new BodyBuilder { HtmlBody = m.Html, TextBody = m.Text };
        foreach (var a in m.Attachments ?? [])
        {
            var part = body.Attachments.Add(a.FileName, a.Content, ContentType.Parse(a.ContentType));
            // Each file-name parameter says how it is encoded (the format options alone don't reach a header that was already encoded when it was set).
            foreach (var p in part.ContentType.Parameters.Concat(part.ContentDisposition?.Parameters ?? new ParameterList()).Where(p => p.Name is "name" or "filename"))
                p.EncodingMethod = ParameterEncodingMethod.Rfc2047;
        }
        msg.Body = body.ToMessageBody();
        return msg;
    }
}

/// <summary>Any SMTP server: a local test mailbox (Mailpit), Microsoft 365, an SMTP relay...</summary>
public sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    /// <summary>With TLS on, never fall back to plain text (that would send the SMTP password in clear): STARTTLS, or TLS from the start on port 465.</summary>
    public static SecureSocketOptions Security(EmailOptions.SmtpOptions o) =>
        !o.UseTls ? SecureSocketOptions.None : o.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;

    public async Task SendAsync(EmailMessage m, CancellationToken ct)
    {
        var o = options.Value.Smtp;
        var msg = MimeMail.BuildMessage(m);
        using var client = new SmtpClient();
        await client.ConnectAsync(o.Host ?? "localhost", o.Port, Security(o), ct);
        if (!string.IsNullOrEmpty(o.User)) await client.AuthenticateAsync(o.User, o.Password ?? "", ct);
        await client.SendAsync(MimeMail.Format, msg, ct);
        await client.DisconnectAsync(true, ct);
    }
}

/// <summary>Makes user-typed text safe for e-mails.</summary>
public static class EmailText
{
    /// <summary>For subjects and display names: no line breaks (header injection), at most 200 characters.</summary>
    public static string OneLine(string? s)
    {
        var t = string.Join(' ', (s ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return t.Length > 200 ? t[..200] : t;
    }

    /// <summary>"Organization via CMX"; just the app name when there is no organization name or it is the same.</summary>
    public static string SenderName(string? organization, string app)
    {
        var org = OneLine(organization);
        return org.Length == 0 || string.Equals(org, app.Trim(), StringComparison.OrdinalIgnoreCase) ? OneLine(app) : OneLine($"{org} via {app}");
    }

    /// <summary>
    /// A plain address (name@domain.tld) that can be sent to: no display name, spaces, line breaks or second address, at most
    /// 254 characters. Imported data can hold "a@x.com; b@y.com" or half an address; those are left out instead of failing later.
    /// </summary>
    public static bool IsAddress(string? s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 254 || s.Any(c => char.IsWhiteSpace(c) || c is ';' or ',' or '<' or '>')) return false;
        if (!System.Net.Mail.MailAddress.TryCreate(s, out var a) || a.Address != s) return false;
        var domain = a.Host;
        return domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.');
    }

    /// <summary>For HTML bodies.</summary>
    public static string Html(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
}
