using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Identity;

public enum PasswordLinkPurpose { Invite = 1, Reset = 2 }

/// <summary>
/// An e-mailed link for choosing a password (0.29.4): an invitation (7 days) or a reset (1 hour). Only the token's hash is kept;
/// the token itself is only ever in the e-mail.
/// </summary>
public class PasswordLink : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public PasswordLinkPurpose Purpose { get; set; }
    /// <summary>SHA-256 of the token, as lower-case hex.</summary>
    public required string TokenHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}
