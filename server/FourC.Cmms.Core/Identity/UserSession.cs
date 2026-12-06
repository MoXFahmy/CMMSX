using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Identity;

/// <summary>
/// A signed-in device (browser or app). The auth cookie carries its id; signing it out (RevokedAt) stops the cookie
/// working, so a lost phone can be cut off.
/// </summary>
public class UserSession : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>"Android app 0.4.0", "Chrome on Windows"… (no IP address is kept).</summary>
    public required string DeviceName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    /// <summary>
    /// When the sign-in runs out if the device isn't used again (last use + how long its sign-in lasts). Past this, the
    /// device is no longer listed; null for rows written before this was kept.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    /// <summary>The phone app's Firebase token for push notifications (0.11.0); signing the device out removes it.</summary>
    public string? PushToken { get; set; }
    /// <summary>0.30.0: the country the sign-in came from (two letters, from the edge), for the new-country alert; null = unknown.</summary>
    public string? Country { get; set; }
    /// <summary>0.30.0: the latest the sign-in may last whatever its use (the organization's maximum session length); null = no maximum.</summary>
    public DateTimeOffset? NotAfter { get; set; }
    /// <summary>0.30.0: a sign-in from the phone app (idle limits don't apply to it).</summary>
    public bool AppSession { get; set; }
    /// <summary>
    /// 0.30.0 (R31): when this sign-in passed a second step (an authenticator code, a recovery code, a passkey, or the setup at sign-in), set
    /// by the sign-in gate as the session starts; null for a sign-in without one (the password alone, the sign-up link, a session started
    /// before two-step was on). For 15 minutes after it, the person can make sensitive two-step changes without a code again.
    /// </summary>
    public DateTimeOffset? SecondStepAt { get; set; }
    /// <summary>0.30.1: the CWorks support visit this sign-in belongs to; null for every ordinary sign-in.</summary>
    public Guid? SupportVisitId { get; set; }
    /// <summary>0.42.0: when the phone last synced, the app and web-view versions it reported, and how many actions it said were waiting to send.</summary>
    public DateTimeOffset? LastSyncAt { get; set; }
    public string? AppVersion { get; set; }
    public string? ViewVersion { get; set; }
    public short? PendingActions { get; set; }
}
