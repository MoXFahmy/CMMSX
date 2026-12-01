using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// Encrypts each data-protection key's XML with AES-256-GCM under the key ring key derived from the master key (0.30.0), so the
/// <c>DataProtectionKeys</c> table (and any copy of the database) no longer holds keys that open the sign-in cookies and the console's
/// authenticator secrets. The master key lives in Secrets Manager, outside the database. Written as
/// <c>&lt;cmxEncryptedKey v="1" nonce=".." tag=".."&gt;base64&lt;/cmxEncryptedKey&gt;</c>.
/// </summary>
public sealed class KeyRingEncryptor(byte[] key) : IXmlEncryptor
{
    internal const string ElementName = "cmxEncryptedKey";
    internal static readonly byte[] Context = Encoding.UTF8.GetBytes("cmx/key-ring/v1");

    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        var plain = Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting));
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize); // 12 bytes, new every time
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        var cipher = new byte[plain.Length];
        using (var gcm = new AesGcm(key, tag.Length)) gcm.Encrypt(nonce, plain, cipher, tag, Context);
        CryptographicOperations.ZeroMemory(plain);
        var element = new XElement(ElementName,
            new XAttribute("v", "1"), new XAttribute("nonce", Convert.ToBase64String(nonce)), new XAttribute("tag", Convert.ToBase64String(tag)),
            Convert.ToBase64String(cipher));
        return new EncryptedXmlInfo(element, typeof(KeyRingDecryptor));
    }
}

/// <summary>
/// Opens what <see cref="KeyRingEncryptor"/> wrote. The framework builds it from the service provider (<c>ActivatorUtilities</c>), so it
/// finds the master-key-derived key in <see cref="SecurityKeys"/>; a host without a master key, or with another one, cannot open the
/// key and gets a <see cref="CryptographicException"/> (the framework logs it and skips that key).
/// </summary>
public sealed class KeyRingDecryptor : IXmlDecryptor
{
    private readonly byte[]? _key;

    [ActivatorUtilitiesConstructor]
    public KeyRingDecryptor(IServiceProvider services) => _key = services.GetService<SecurityKeys>()?.KeyRingKey;

    public KeyRingDecryptor(byte[] key) => _key = key;

    public XElement Decrypt(XElement encryptedElement)
    {
        if (_key is null) throw new CryptographicException($"The data-protection key ring is encrypted, but {SecurityKeys.Setting} is not set on this host.");
        try
        {
            var nonce = Convert.FromBase64String((string?)encryptedElement.Attribute("nonce") ?? "");
            var tag = Convert.FromBase64String((string?)encryptedElement.Attribute("tag") ?? "");
            var cipher = Convert.FromBase64String(encryptedElement.Value);
            var plain = new byte[cipher.Length];
            using (var gcm = new AesGcm(_key, tag.Length)) gcm.Decrypt(nonce, cipher, tag, plain, KeyRingEncryptor.Context);
            try { return XElement.Parse(Encoding.UTF8.GetString(plain)); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (FormatException e) { throw new CryptographicException("The encrypted data-protection key is damaged.", e); }
        catch (ArgumentException e) { throw new CryptographicException("The encrypted data-protection key is damaged.", e); }
    }
}

public static class KeyRingProtection
{
    /// <summary>Encrypts the keys the ring makes from now on; a no-op without a master key, and keys already stored stay readable either way.</summary>
    public static IDataProtectionBuilder ProtectKeysWithMasterKey(this IDataProtectionBuilder builder, SecurityKeys keys)
    {
        if (keys.KeyRingKey is { } key) builder.Services.Configure<KeyManagementOptions>(o => o.XmlEncryptor = new KeyRingEncryptor(key));
        return builder;
    }

    /// <summary>
    /// At start-up: when a master key is set and the ring's current default key is stored unencrypted (a ring made before 0.30.0), makes a
    /// new key that activates now, encrypted, so everything protected from here on is. Older keys stay for what they already protected
    /// (cookies, console authenticator secrets, which <c>OperatorAuth</c> re-protects as they are read). A ring with no key yet needs nothing:
    /// its first key is made encrypted.
    /// </summary>
    public static Task EnsureEncryptedDefaultKeyAsync(IServiceProvider services)
    {
        if (services.GetRequiredService<SecurityKeys>().KeyRingKey is null) return Task.CompletedTask;
        var options = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        var elements = options.XmlRepository?.GetAllElements() ?? [];
        var now = DateTimeOffset.UtcNow;

        var revoked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var massRevokedUntil = DateTimeOffset.MinValue;
        foreach (var r in elements.Where(e => e.Name == "revocation"))
        {
            var id = (string?)r.Element("key")?.Attribute("id");
            if (id == "*") { if (DateTimeOffset.TryParse((string?)r.Element("revocationDate"), out var until) && until > massRevokedUntil) massRevokedUntil = until; }
            else if (id is not null) revoked.Add(id);
        }

        XElement? current = null;
        var currentActivation = DateTimeOffset.MinValue;
        foreach (var k in elements.Where(e => e.Name == "key"))
        {
            if (!DateTimeOffset.TryParse((string?)k.Element("activationDate"), out var activation) || activation > now) continue;
            if (DateTimeOffset.TryParse((string?)k.Element("expirationDate"), out var expires) && expires <= now) continue;
            if (revoked.Contains((string?)k.Attribute("id") ?? "")) continue;
            if (DateTimeOffset.TryParse((string?)k.Element("creationDate"), out var created) && created <= massRevokedUntil) continue;
            if (activation >= currentActivation) { current = k; currentActivation = activation; }
        }

        if (current is not null && !current.Descendants(KeyRingEncryptor.ElementName).Any())
            services.GetRequiredService<IKeyManager>().CreateNewKey(now, now + options.NewKeyLifetime);
        return Task.CompletedTask;
    }
}
