using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Imports;

/// <summary>
/// 0.45.0: a client's live, read-only link to its 4CSQL database. The server address, login and password are never kept here: they live only in the
/// secret named <see cref="SecretName"/> (AWS Secrets Manager, or the local folder store). One link per client.
/// </summary>
public class LegacyLink : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    /// <summary>The secret that holds the link's details.</summary>
    public required string SecretName { get; set; }
    /// <summary>A practice client that uses another client's link: the client whose link owns the secret; null when this row owns it.</summary>
    public Guid? SharedFromTenantId { get; set; }
    /// <summary>
    /// Which server, port and database the saved details point at, as a keyed hash (lowercase hex HMAC-SHA-256 of the trimmed, lowercased
    /// server, the port and the trimmed, lowercased database), so a save during shadow sync can tell a new login or password from a new target
    /// without reading the secret back. Never the details themselves, never shown or logged; null on a row that uses another client's link
    /// and on rows saved before it was kept.
    /// </summary>
    public string? TargetHash { get; set; }
    public DateTimeOffset SavedAt { get; set; }
    /// <summary>The operator's name, as shown in the console.</summary>
    public required string SavedBy { get; set; }
    public Guid? SavedById { get; set; }
    /// <summary>The operator who started shadow sync, who is e-mailed when it keeps failing.</summary>
    public Guid? ShadowStartedById { get; set; }
    public string? ShadowStartedByName { get; set; }
}
