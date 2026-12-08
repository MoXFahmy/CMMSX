using System.Security.Cryptography;
using System.Text;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// The one master key (<c>Security:MasterKey</c>, a Secrets Manager secret in AWS) and the keys derived from it (0.30.0), each for one job, by
/// HKDF-SHA-256 with its own label, so no derived key can stand in for another. Unconfigured (local development, or a deployment that hasn't
/// set it yet) the recovery-code key comes from a fixed constant, which still works but protects nothing: <see cref="Configured"/> says which,
/// and the key ring key is then absent.
/// </summary>
public sealed class SecurityKeys
{
    public const string Setting = "Security:MasterKey";
    public const int MinLength = 32;
    private const string Unconfigured = "cmx-unconfigured";

    private SecurityKeys(string? master)
    {
        Configured = master is not null;
        RecoveryCodeKey = Derive(master ?? Unconfigured, "cmx/recovery-codes/v2");
        KeyRingKey = master is null ? null : Derive(master, "cmx/key-ring/v1");
        LinkTargetKey = Derive(master ?? Unconfigured, "cmx/legacy-link-target/v1");
    }

    /// <summary>Whether a master key is set.</summary>
    public bool Configured { get; }
    /// <summary>The key the recovery-code hashes are keyed with.</summary>
    public byte[] RecoveryCodeKey { get; }
    /// <summary>The key that protects the data-protection key ring; null when no master key is set.</summary>
    public byte[]? KeyRingKey { get; }
    /// <summary>The key a live 4CSQL link's target (server, port, database) is hashed with (0.45.0), so the hash alone names no server.</summary>
    public byte[] LinkTargetKey { get; }

    /// <summary>Reads <c>Security:MasterKey</c>; a value shorter than 32 characters stops the start, naming the setting.</summary>
    public static SecurityKeys FromConfig(IConfiguration config)
    {
        var master = config[Setting];
        if (string.IsNullOrWhiteSpace(master)) return new SecurityKeys(null);
        if (master.Length < MinLength)
            throw new InvalidOperationException($"{Setting} must be at least {MinLength} characters long (or left unset).");
        return new SecurityKeys(master);
    }

    private static byte[] Derive(string master, string label) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(master), 32, salt: [], info: Encoding.UTF8.GetBytes(label));
}
