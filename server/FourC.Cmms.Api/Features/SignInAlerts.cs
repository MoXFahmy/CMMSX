using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Sign-in alerts (0.30.0, design §6.6). A browser or phone is recognised by a cookie of its own (<see cref="DeviceCookie"/>: 32 random bytes,
/// kept only as a hash), and a sign-in carries the country the edge named for the visitor (two letters, never an address). When an
/// organization has the alerts on, a person who already had a known device is e-mailed about a sign-in from a device they haven't used, or
/// from a country none of their last 90 days' sessions came from. The device and country are recorded whether or not the alerts are on, so
/// switching them on starts from what is already known. Only the sign-in gate calls <see cref="RecordAsync"/>, as a session starts.
/// </summary>
public static class SignInAlerts
{
    public const string DeviceCookie = "cmx.device";

    /// <summary>How far back a country counts as one the person signs in from.</summary>
    public static readonly TimeSpan CountryWindow = TimeSpan.FromDays(90);

    private static readonly TimeSpan CookieLife = TimeSpan.FromDays(400);

    /// <summary>32 bytes in Base64Url, without padding.</summary>
    private const int CookieLength = 43;

    /// <summary>
    /// Records the device (its cookie's hash) and the country of the sign-in that <paramref name="session"/> just began, and queues the alert
    /// when it is due (and the person has an address to write to). Nothing is saved here: the gate saves, in the same step as the sign-in.
    /// A failure here never stops the sign-in: the alert is lost, the person is still signed in.
    /// </summary>
    public static async Task RecordAsync(HttpContext http, CmmsDbContext db, EmailOutbox mail, AppUser user, UserSession session, CancellationToken ct)
    {
        try { await RecordCoreAsync(http, db, mail, user, session, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignInAlerts))
                .LogWarning(ex, "Sign-in alert for user {UserId} failed", user.Id);
        }
    }

    private static async Task RecordCoreAsync(HttpContext http, CmmsDbContext db, EmailOutbox mail, AppUser user, UserSession session, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var country = session.Country;
        var hash = Hash(CookieValue(http));
        var devices = db.KnownDevices.IgnoreQueryFilters().Where(d => d.UserId == user.Id);
        var known = await devices.Where(d => d.DeviceKeyHash == hash).FirstOrDefaultAsync(ct);
        var hadDevice = known is not null || await devices.AnyAsync(ct);
        // Countries this person signed in from in the last 90 days (this sign-in apart); an empty list says nothing about this one.
        var since = now - CountryWindow;
        var recent = await db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == user.Id && s.Id != session.Id && s.CreatedAt >= since && s.Country != null)
            .Select(s => s.Country!).Distinct().ToListAsync(ct);
        var newDevice = known is null;
        var newCountry = country is not null && recent.Count > 0 && !recent.Contains(country);

        if (known is null)
            db.KnownDevices.Add(new KnownDevice { TenantId = user.TenantId, UserId = user.Id, DeviceKeyHash = hash, DeviceName = session.DeviceName, FirstSeenAt = now, LastSeenAt = now, LastCountry = country });
        else
        {
            known.LastSeenAt = now; known.DeviceName = session.DeviceName;
            if (country is not null) known.LastCountry = country; // an unknown country doesn't wipe a known one
        }

        if (!hadDevice || !(newDevice || newCountry)) return;
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, ct);
        if (tenant.Settings.Security?.SignInAlerts != true) return;
        AuditLog.Event(db, "AppUser", user.Id, "NewDeviceSignIn", new Dictionary<string, object?>
        {
            ["Device"] = new { to = session.DeviceName }, ["Country"] = new { to = country },
        }, user.TenantId, user.Id, user.FullName);
        // No address to write to (a shared workshop account): the activity entry is all there is, and nothing is queued.
        await mail.SignInAlertAsync(db, tenant, user, now, session.DeviceName, country, ct);
    }

    /// <summary>The device cookie's value when it is one of ours (43 Base64Url characters), else a new one, set on the response (and set again each time, so 400 days count from the last use).</summary>
    private static string CookieValue(HttpContext http)
    {
        var value = http.Request.Cookies[DeviceCookie];
        if (value is not { Length: CookieLength } || !Base64Url.IsValid(value)) value = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        http.Response.Cookies.Append(DeviceCookie, value, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, // as the app's own cookie: Secure behind HTTPS
            MaxAge = CookieLife, Expires = DateTimeOffset.UtcNow + CookieLife, IsEssential = true,
        });
        return value;
    }

    private static string Hash(string cookie) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie))).ToLowerInvariant();

    /// <summary>A country's name in the reader's language (<see cref="Translator"/>'s current one), from <see cref="CountryNames"/>; the code itself when nothing is known about it.</summary>
    public static string CountryName(string code) => CountryNames.Of(code, Translator.CurrentLanguage);
}
