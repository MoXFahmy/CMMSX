using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Identity;

/// <summary>
/// A browser or phone this person has signed in from before (0.30.0), recognised by a hash of its device cookie, so a sign-in from a
/// new device or a new country can be e-mailed. Unused for 180 days, it is forgotten.
/// </summary>
public class KnownDevice : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>SHA-256 (hex) of the device cookie.</summary>
    public required string DeviceKeyHash { get; set; }
    /// <summary>"Chrome on Windows"…</summary>
    public required string DeviceName { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    /// <summary>Two letters, from the edge; null = unknown.</summary>
    public string? LastCountry { get; set; }
}
