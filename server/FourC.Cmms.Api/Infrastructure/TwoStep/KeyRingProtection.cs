using System.Security.Cryptography;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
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
    /// <summary>Purpose for client people's authenticator secrets (0.30.0); Task 6 protects with it, the re-protect step below reads with it.</summary>
    public const string UserTotpPurpose = "User.Totp";
    /// <summary>Purpose for the one-time link tokens kept on queued e-mails (0.30.0, Task 4).</summary>
    public const string OutboundEmailTokenPurpose = "OutboundEmail.LinkToken";

    /// <summary>A new encrypted key waits this long before it is the default, so older app versions and a second starting task can see it first.</summary>
    public static readonly TimeSpan ActivationDelay = TimeSpan.FromDays(2);
    /// <summary>How long an encrypted key is the default before the plain keys are revoked.</summary>
    public static readonly TimeSpan PlainKeyGrace = TimeSpan.FromDays(30);

    /// <summary>Encrypts the keys the ring makes from now on; a no-op without a master key, and keys already stored stay readable either way.</summary>
    public static IDataProtectionBuilder ProtectKeysWithMasterKey(this IDataProtectionBuilder builder, SecurityKeys keys)
    {
        if (keys.KeyRingKey is { } key) builder.Services.Configure<KeyManagementOptions>(o => o.XmlEncryptor = new KeyRingEncryptor(key));
        return builder;
    }

    private sealed record StoredKey(Guid Id, DateTimeOffset Activation, DateTimeOffset Expiration, bool Encrypted, bool Revoked);

    private static List<StoredKey> ReadKeys(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        var elements = options.XmlRepository?.GetAllElements() ?? [];
        var revoked = new HashSet<Guid>();
        var massRevokedUntil = DateTimeOffset.MinValue;
        foreach (var r in elements.Where(e => e.Name == "revocation"))
        {
            var id = (string?)r.Element("key")?.Attribute("id");
            if (id == "*") { if (DateTimeOffset.TryParse((string?)r.Element("revocationDate"), out var until) && until > massRevokedUntil) massRevokedUntil = until; }
            else if (Guid.TryParse(id, out var g)) revoked.Add(g);
        }
        var keys = new List<StoredKey>();
        foreach (var k in elements.Where(e => e.Name == "key"))
        {
            if (!Guid.TryParse((string?)k.Attribute("id"), out var id)
                || !DateTimeOffset.TryParse((string?)k.Element("activationDate"), out var activation)
                || !DateTimeOffset.TryParse((string?)k.Element("expirationDate"), out var expires)) continue;
            var created = DateTimeOffset.TryParse((string?)k.Element("creationDate"), out var c) ? c : activation;
            keys.Add(new StoredKey(id, activation, expires, k.Descendants(KeyRingEncryptor.ElementName).Any(), revoked.Contains(id) || created <= massRevokedUntil));
        }
        return keys;
    }

    /// <summary>The key new values are protected with at <paramref name="now"/>: the latest activation that has begun, not revoked, not expired.</summary>
    private static StoredKey? DefaultKey(List<StoredKey> keys, DateTimeOffset now) =>
        keys.Where(k => !k.Revoked && k.Activation <= now && k.Expiration > now).OrderBy(k => k.Activation).LastOrDefault();

    /// <summary>
    /// At start-up: when a master key is set and the ring holds usable plain keys but no usable encrypted key (a ring made before 0.30.0), makes ONE
    /// encrypted key that becomes the default two days from now (<see cref="ActivationDelay"/>), expiring 90 days after that. Until then the default
    /// stays the plain key, so a rolling deployment, an automatic rollback or a second task starting at the same time sees nothing change. A restart
    /// within the two days makes no second key (a pending key counts). A ring with no key yet needs nothing: its first key is made encrypted.
    /// Without a master key it changes nothing, but says so loudly (R76) when the ring already holds encrypted keys: this host can't open them.
    /// </summary>
    public static Task EnsureEncryptedDefaultKeyAsync(IServiceProvider services, DateTimeOffset? now = null)
    {
        if (services.GetRequiredService<SecurityKeys>().KeyRingKey is null)
        {
            if (ReadKeys(services).Any(k => k.Encrypted && !k.Revoked))
                services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(KeyRingProtection).FullName!).LogCritical(
                    "The data-protection key ring holds encrypted keys, but {Setting} is not set on this host, so it can't open them: sign-ins, two-step " +
                    "codes and e-mailed links made under those keys won't work here. Set {Setting} to the master key the other hosts use.", SecurityKeys.Setting, SecurityKeys.Setting);
            return Task.CompletedTask;
        }
        var at = now ?? DateTimeOffset.UtcNow;
        var keys = ReadKeys(services);
        bool Usable(StoredKey k) => !k.Revoked && k.Expiration > at;
        if (keys.Any(k => Usable(k) && k.Encrypted) || !keys.Any(k => Usable(k) && !k.Encrypted)) return Task.CompletedTask;
        var activation = at + ActivationDelay;
        services.GetRequiredService<IKeyManager>().CreateNewKey(activation, activation + services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.NewKeyLifetime);
        return Task.CompletedTask;
    }

    /// <summary>
    /// At start-up, after <see cref="EnsureEncryptedDefaultKeyAsync"/>: once an encrypted key has been the default for 30 days, revokes the plain
    /// keys of the ring one by one (expiry never stops a key opening what it protected; only revoking does). Before that, every stored protected value
    /// is protected again under the current default key (operators' and people's authenticator secrets, queued link tokens), and if any value cannot
    /// be read or saved nothing is revoked. Idempotent; never touches encrypted keys; logs counts only. Returns how many keys were revoked.
    /// </summary>
    public static async Task<int> RevokePlainKeysAsync(IServiceProvider services, CmmsDbContext db, DateTimeOffset? now = null, CancellationToken ct = default)
    {
        if (services.GetRequiredService<SecurityKeys>().KeyRingKey is null) return 0;
        var at = now ?? DateTimeOffset.UtcNow;
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(KeyRingProtection).FullName!);
        var keys = ReadKeys(services);
        var current = DefaultKey(keys, at);
        var plain = keys.Where(k => !k.Revoked && !k.Encrypted).ToList();
        if (plain.Count == 0 || current is not { Encrypted: true }) return 0;
        if (!keys.Any(k => k.Encrypted && !k.Revoked && k.Activation <= at - PlainKeyGrace)) return 0;

        var provider = services.GetRequiredService<IDataProtectionProvider>();
        int moved = 0, failed = 0;
        async Task<string?> Again(string purpose, string value, bool base64Url)
        {
            var protector = (IPersistedDataProtector)provider.CreateProtector(purpose);
            var raw = base64Url ? WebEncoders.Base64UrlDecode(value) : Convert.FromBase64String(value);
            var plainValue = protector.DangerousUnprotect(raw, ignoreRevocationErrors: true, out var migrate, out _);
            if (!migrate) return null;
            var fresh = protector.Protect(plainValue);
            await Task.CompletedTask;
            return base64Url ? WebEncoders.Base64UrlEncode(fresh) : Convert.ToBase64String(fresh);
        }

        foreach (var o in await db.Operators.AsNoTracking().Where(x => x.ProtectedTotpSecret != null).Select(x => new { x.Id, x.ProtectedTotpSecret }).ToListAsync(ct))
        {
            try
            {
                if (await Again(OperatorAuth.TotpPurpose, o.ProtectedTotpSecret!, false) is { } fresh)
                    moved += await db.Operators.Where(x => x.Id == o.Id && x.ProtectedTotpSecret == o.ProtectedTotpSecret).ExecuteUpdateAsync(u => u.SetProperty(x => x.ProtectedTotpSecret, fresh), ct);
            }
            catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { failed++; }
        }
        foreach (var u in await db.Users.IgnoreQueryFilters().AsNoTracking().Where(x => x.ProtectedTotpSecret != null).Select(x => new { x.Id, x.ProtectedTotpSecret }).ToListAsync(ct))
        {
            try
            {
                if (await Again(UserTotpPurpose, u.ProtectedTotpSecret!, false) is { } fresh)
                    moved += await db.Users.IgnoreQueryFilters().Where(x => x.Id == u.Id && x.ProtectedTotpSecret == u.ProtectedTotpSecret).ExecuteUpdateAsync(s => s.SetProperty(x => x.ProtectedTotpSecret, fresh), ct);
            }
            catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { failed++; }
        }
        foreach (var m in await db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(x => x.ProtectedToken != null).Select(x => new { x.Id, x.ProtectedToken }).ToListAsync(ct))
        {
            try
            {
                if (await Again(OutboundEmailTokenPurpose, m.ProtectedToken!, true) is { } fresh)
                    moved += await db.OutboundEmails.IgnoreQueryFilters().Where(x => x.Id == m.Id && x.ProtectedToken == m.ProtectedToken).ExecuteUpdateAsync(s => s.SetProperty(x => x.ProtectedToken, fresh), ct);
            }
            catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { failed++; }
        }
        if (failed > 0)
        {
            log.LogWarning("The old plain data-protection keys were kept: {Failed} stored values could not be protected again ({Moved} were).", failed, moved);
            return 0;
        }

        var manager = services.GetRequiredService<IKeyManager>();
        foreach (var k in plain) manager.RevokeKey(k.Id, "Replaced by an encrypted key (0.30.0)");
        log.LogInformation("Revoked {Keys} plain data-protection keys; {Moved} stored values were protected again first.", plain.Count, moved);
        return plain.Count;
    }
}
