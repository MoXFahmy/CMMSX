using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// E-mails that carry a one-time link (0.30.0). The queued text holds <see cref="TokenSlot"/> where the token goes; the token itself is kept
/// data-protected in <c>OutboundEmail.ProtectedToken</c>, put into a copy of the text when the e-mail is sent, and forgotten once the row is
/// sent or has failed for good. So a copy of the database never holds a working link. Also the cap on the e-mails anyone can ask for without
/// signing in.
/// </summary>
public static class LinkMail
{
    /// <summary>Stands in the link of a queued e-mail; the sender puts the real token in a copy at send time.</summary>
    public const string TokenSlot = "{{cmx-link-token}}";

    /// <summary>What an anonymous visitor can set off: forgot password (a reset, or the invitation of someone who never chose a password) and sign-up confirmation.</summary>
    public static readonly string[] AnonymousKeys = ["user.reset", "user.invite.self", "signup.confirm"];

    /// <summary>Every e-mail whose link is a key: the sender forgets the token once the row is done.</summary>
    public static readonly string[] LinkKeys = ["user.invite", "user.invite.self", "user.reset", "user.reset.admin", "signup.confirm", OperatorAuth.SetupEventKey];

    public static bool IsLinkKey(string eventKey) => LinkKeys.Contains(eventKey);

    public const int DefaultPerOrgPerDay = 50;

    public static int PerOrgPerDay(IConfiguration config) => Math.Max(1, config.GetValue("Mail:LinkEmailsPerOrgPerDay", DefaultPerOrgPerDay));

    /// <summary>The token as it is stored: the data-protection output as a base64url string.</summary>
    public static string Protect(IDataProtectionProvider provider, string token) =>
        provider.CreateProtector(KeyRingProtection.OutboundEmailTokenPurpose).Protect(token);

    public static string Unprotect(IDataProtectionProvider provider, string protectedToken) =>
        provider.CreateProtector(KeyRingProtection.OutboundEmailTokenPurpose).Unprotect(protectedToken);

    /// <summary>A copy of <paramref name="text"/> with the token where the slot is.</summary>
    public static string Fill(string text, string token) => text.Replace(TokenSlot, token, StringComparison.Ordinal);

    /// <summary>
    /// Whether this organization may queue one more e-mail of the anonymous kinds: false once it has queued the cap (default 50) in the last
    /// 24 hours. The caller then answers as if it had sent it. The warning carries the organization's id only, and its text is fixed:
    /// cmms.yml's metric filter (<c>LinkEmailCapReached*</c>) and its alarm read it.
    /// </summary>
    public static async Task<bool> AllowedAsync(CmmsDbContext db, Guid tenantId, DateTimeOffset now, IConfiguration config, ILogger log, CancellationToken ct)
    {
        var since = now - TimeSpan.FromHours(24);
        var queued = await db.OutboundEmails.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(e => e.TenantId == tenantId && e.CreatedAt >= since && AnonymousKeys.Contains(e.EventKey), ct);
        if (queued < PerOrgPerDay(config)) return true;
        log.LogWarning("LinkEmailCapReached {TenantId}", tenantId);
        return false;
    }
}
