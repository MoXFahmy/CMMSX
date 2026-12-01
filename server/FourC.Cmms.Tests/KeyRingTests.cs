using System.Security.Cryptography;
using System.Xml.Linq;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FourC.Cmms.Tests;

/// <summary>The data-protection key ring is encrypted with a key derived from the master key, outside the database (0.30.0).</summary>
public class KeyRingTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static SecurityKeys Keys(string? master) =>
        SecurityKeys.FromConfig(new ConfigurationBuilder().AddInMemoryCollection(master is null ? [] : new Dictionary<string, string?> { ["Security:MasterKey"] = master }).Build());

    private const string MasterA = "key-ring-test-master-key-a-0123456789-abcdef";
    private const string MasterB = "key-ring-test-master-key-b-0123456789-abcdef";

    /// <summary>A throw-away data-protection ring kept in <paramref name="dir"/>; encrypted when <paramref name="keys"/> is configured.</summary>
    private static ServiceProvider Ring(string dir, SecurityKeys keys)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(keys);
        services.AddDataProtection().SetApplicationName("FourC.Cmms.Test").PersistKeysToFileSystem(new DirectoryInfo(dir)).ProtectKeysWithMasterKey(keys);
        return services.BuildServiceProvider();
    }

    private static string NewDir() => Path.Combine(Path.GetTempPath(), "cmx-ring-" + Guid.NewGuid().ToString("N"));

    /// <summary>A ring already in use serves one more value from its old state before it takes a new key as its default (a host that has just started has no old state).</summary>
    private static async Task Warm(IDataProtector protector)
    {
        protector.Protect("refresh");
        await Task.Delay(100);
        protector.Protect("refresh");
    }

    private static string AllKeyText(string dir) => string.Concat(Directory.GetFiles(dir, "*.xml").Select(File.ReadAllText));

    [Fact]
    public void Encryptor_round_trips()
    {
        var key = Keys(MasterA).KeyRingKey!;
        var plain = new XElement("masterKey", new XElement("value", "super-secret-key-material"));

        var info = new KeyRingEncryptor(key).Encrypt(plain);
        Assert.Equal(typeof(KeyRingDecryptor), info.DecryptorType);
        Assert.Equal("cmxEncryptedKey", info.EncryptedElement.Name.LocalName);
        Assert.DoesNotContain("super-secret-key-material", info.EncryptedElement.ToString());
        Assert.DoesNotContain("masterKey", info.EncryptedElement.ToString());

        var back = new KeyRingDecryptor(key).Decrypt(info.EncryptedElement);
        Assert.True(XNode.DeepEquals(plain, back));

        // a fresh random nonce each time
        Assert.NotEqual((string?)info.EncryptedElement.Attribute("nonce"), (string?)new KeyRingEncryptor(key).Encrypt(plain).EncryptedElement.Attribute("nonce"));
    }

    [Fact]
    public void Wrong_master_key_cannot_decrypt()
    {
        var info = new KeyRingEncryptor(Keys(MasterA).KeyRingKey!).Encrypt(new XElement("k", "v"));
        Assert.ThrowsAny<CryptographicException>(() => new KeyRingDecryptor(Keys(MasterB).KeyRingKey!).Decrypt(info.EncryptedElement));

        // a changed ciphertext is refused too
        var tampered = new XElement(info.EncryptedElement) { Value = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)) };
        Assert.ThrowsAny<CryptographicException>(() => new KeyRingDecryptor(Keys(MasterA).KeyRingKey!).Decrypt(tampered));
    }

    [Fact]
    public void Not_configured_leaves_the_ring_alone()
    {
        var dir = NewDir();
        using var ring = Ring(dir, Keys(null));
        var protector = ring.GetRequiredService<IDataProtectionProvider>().CreateProtector("t");
        Assert.Equal("hello", protector.Unprotect(protector.Protect("hello")));
        Assert.DoesNotContain("cmxEncryptedKey", AllKeyText(dir));
    }

    /// <summary>Makes an encrypted key that is the default right now (what a ring has two days after Ensure), in a ring that already has a plain one.</summary>
    private static async Task ActivateEncryptedKey(ServiceProvider ring)
    {
        await Task.Delay(30); // later than the plain key's activation
        var now = DateTimeOffset.UtcNow;
        ring.GetRequiredService<IKeyManager>().CreateNewKey(now, now.AddDays(90));
        await Warm(ring.GetRequiredService<IDataProtectionProvider>().CreateProtector("warm"));
    }

    private static List<XElement> Stored(string dir) => Directory.GetFiles(dir, "*.xml").Select(f => XElement.Parse(File.ReadAllText(f))).ToList();

    [Fact]
    public async Task Values_protected_before_still_open()
    {
        var dir = NewDir();
        string before;
        using (var plainRing = Ring(dir, Keys(null)))
            before = plainRing.GetRequiredService<IDataProtectionProvider>().CreateProtector("t").Protect("written before");
        Assert.DoesNotContain("cmxEncryptedKey", AllKeyText(dir));

        var keys = Keys(MasterA);
        using var ring = Ring(dir, keys);
        var protector = ring.GetRequiredService<IDataProtectionProvider>().CreateProtector("t");
        Assert.Equal("written before", protector.Unprotect(before)); // the plain key stays readable

        await ActivateEncryptedKey(ring); // an encrypted key that is the default (what the ring has two days after Ensure)
        Assert.Contains("cmxEncryptedKey", AllKeyText(dir));
        Assert.Equal("written before", protector.Unprotect(before)); // and still is, once an encrypted key is the default

        var after = protector.Protect("written after");
        Assert.Equal("written after", protector.Unprotect(after));

        // New values use the encrypted key: a ring without the master key cannot open them, but one with it can, after a restart.
        using (var restarted = Ring(dir, keys))
            Assert.Equal("written after", restarted.GetRequiredService<IDataProtectionProvider>().CreateProtector("t").Unprotect(after));
        using var wrongKey = Ring(dir, Keys(MasterB));
        Assert.ThrowsAny<CryptographicException>(() => wrongKey.GetRequiredService<IDataProtectionProvider>().CreateProtector("t").Unprotect(after));
    }

    [Fact]
    public async Task Ensure_makes_one_pending_encrypted_key_and_the_default_stays_plain()
    {
        var dir = NewDir();
        string before;
        using (var plainRing = Ring(dir, Keys(null)))
            before = plainRing.GetRequiredService<IDataProtectionProvider>().CreateProtector("t").Protect("x");
        using var ring = Ring(dir, Keys(MasterA));
        var protector = (IPersistedDataProtector)ring.GetRequiredService<IDataProtectionProvider>().CreateProtector("t");
        protector.Unprotect(before);

        var now = DateTimeOffset.UtcNow;
        await KeyRingProtection.EnsureEncryptedDefaultKeyAsync(ring, now);
        var encrypted = Stored(dir).Where(e => e.Name == "key" && e.Descendants("cmxEncryptedKey").Any()).ToList();
        var one = Assert.Single(encrypted);
        var activation = DateTimeOffset.Parse((string)one.Element("activationDate")!);
        Assert.InRange(activation, now.AddDays(2).AddSeconds(-1), now.AddDays(2).AddSeconds(1));
        Assert.Equal(activation.AddDays(90), DateTimeOffset.Parse((string)one.Element("expirationDate")!));

        await KeyRingProtection.EnsureEncryptedDefaultKeyAsync(ring, now.AddHours(5)); // a restart inside the two days
        await KeyRingProtection.EnsureEncryptedDefaultKeyAsync(ring, now.AddDays(1));
        Assert.Single(Stored(dir), e => e.Name == "key" && e.Descendants("cmxEncryptedKey").Any());

        // Until the activation date the default is the plain key: an old value needs no move, and a rolled-back version can read what is made now.
        await Warm(protector);
        var fresh = protector.Protect("made today");
        protector.DangerousUnprotect(Convert.FromBase64String(Convert.ToBase64String(WebEncodersDecode(before))), false, out var migrate, out _);
        Assert.False(migrate);
        using var oldVersion = Ring(dir, Keys(null)); // no master key: cannot read the encrypted key
        Assert.Equal("made today", oldVersion.GetRequiredService<IDataProtectionProvider>().CreateProtector("t").Unprotect(fresh));
    }

    private static byte[] WebEncodersDecode(string s) => Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(s);

    [Fact]
    public async Task Fresh_ring_is_encrypted_from_the_first_key()
    {
        var dir = NewDir();
        using var ring = Ring(dir, Keys(MasterA));
        await KeyRingProtection.EnsureEncryptedDefaultKeyAsync(ring); // nothing to replace: the framework makes the first key when asked
        var protector = ring.GetRequiredService<IDataProtectionProvider>().CreateProtector("t");
        Assert.Equal("v", protector.Unprotect(protector.Protect("v")));
        Assert.Contains("cmxEncryptedKey", AllKeyText(dir));
        Assert.Single(ring.GetRequiredService<IKeyManager>().GetAllKeys());
    }

    [Fact]
    public async Task Operator_secret_is_re_protected_with_the_new_key_and_keeps_its_value()
    {
        var dir = NewDir();
        var secret = RandomNumberGenerator.GetBytes(20);
        var op = new Operator { Email = "x@test.local", NormalizedEmail = "X@TEST.LOCAL", FullName = "X" };
        using (var plainRing = Ring(dir, Keys(null)))
            op.ProtectedTotpSecret = OperatorAuth.ProtectSecret(plainRing.GetRequiredService<IDataProtectionProvider>(), secret);
        var old = op.ProtectedTotpSecret;

        using var ring = Ring(dir, Keys(MasterA));
        var provider = ring.GetRequiredService<IDataProtectionProvider>();
        Assert.Equal(secret, OperatorAuth.UnprotectSecret(provider, op)); // still the default key: nothing to migrate
        Assert.Equal(old, op.ProtectedTotpSecret);

        await ActivateEncryptedKey(ring);
        Assert.Equal(secret, OperatorAuth.UnprotectSecret(provider, op));
        Assert.NotEqual(old, op.ProtectedTotpSecret); // now protected with the encrypted key
        Assert.Equal(secret, OperatorAuth.UnprotectSecret(provider, op));
        var again = op.ProtectedTotpSecret;
        OperatorAuth.UnprotectSecret(provider, op);
        Assert.Equal(again, op.ProtectedTotpSecret); // and once only
    }

    [SkippableFact]
    public async Task Plain_keys_are_revoked_after_30_days_and_values_move_first()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var dir = NewDir();
        var secret = RandomNumberGenerator.GetBytes(20);
        var email = $"{Guid.NewGuid():N}@test.local";
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = OperatorAuth.PlatformDb(scope.ServiceProvider);
        using (var plainRing = Ring(dir, Keys(null)))
            db.Operators.Add(new Operator { Email = email, NormalizedEmail = email.ToUpperInvariant(), FullName = "K", ProtectedTotpSecret = OperatorAuth.ProtectSecret(plainRing.GetRequiredService<IDataProtectionProvider>(), secret) });
        await db.SaveChangesAsync();
        var untouched = await db.Operators.AsNoTracking().Where(o => o.Email == email).Select(o => o.ProtectedTotpSecret).SingleAsync();

        using var ring = Ring(dir, Keys(MasterA));
        var plainIds = Stored(dir).Where(e => e.Name == "key").Select(e => (string)e.Attribute("id")!).ToList();
        await ActivateEncryptedKey(ring);
        var activated = DateTimeOffset.UtcNow;
        int Revoked() => Stored(dir).Count(e => e.Name == "revocation");

        // Encrypted key active for 5 days: nothing happens.
        Assert.Equal(0, await KeyRingProtection.RevokePlainKeysAsync(ring, db, activated.AddDays(5)));
        Assert.Equal(0, Revoked());
        Assert.Equal(untouched, await db.Operators.AsNoTracking().Where(o => o.Email == email).Select(o => o.ProtectedTotpSecret).SingleAsync());

        // 31 days: the stored value moves under the encrypted key, then the plain key is revoked.
        Assert.Equal(1, await KeyRingProtection.RevokePlainKeysAsync(ring, db, activated.AddDays(31)));
        Assert.Equal(1, Revoked());
        var moved = await db.Operators.AsNoTracking().Where(o => o.Email == email).Select(o => o.ProtectedTotpSecret).SingleAsync();
        Assert.NotEqual(untouched, moved);
        Assert.DoesNotContain(Stored(dir), e => e.Name == "revocation" && !plainIds.Contains((string)e.Element("key")!.Attribute("id")!));
        var op = await db.Operators.AsNoTracking().SingleAsync(o => o.Email == email);
        using var restarted = Ring(dir, Keys(MasterA));
        Assert.Equal(secret, OperatorAuth.UnprotectSecret(restarted.GetRequiredService<IDataProtectionProvider>(), op)); // still opens, now under the encrypted key
        Assert.Throws<CryptographicException>(() => // the old value no longer opens: its key is revoked
            OperatorAuth.UnprotectSecret(restarted.GetRequiredService<IDataProtectionProvider>(), untouched!));

        // A second run changes nothing.
        Assert.Equal(0, await KeyRingProtection.RevokePlainKeysAsync(ring, db, activated.AddDays(40)));
        Assert.Equal(1, Revoked());
        Assert.Equal(moved, await db.Operators.AsNoTracking().Where(o => o.Email == email).Select(o => o.ProtectedTotpSecret).SingleAsync());
    }

    [SkippableFact]
    public async Task Plain_keys_stay_when_a_value_cannot_be_moved()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var dir = NewDir();
        var email = $"{Guid.NewGuid():N}@test.local";
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = OperatorAuth.PlatformDb(scope.ServiceProvider);
        db.Operators.Add(new Operator { Email = email, NormalizedEmail = email.ToUpperInvariant(), FullName = "K", ProtectedTotpSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(60)) });
        await db.SaveChangesAsync();
        using (var plainRing = Ring(dir, Keys(null))) plainRing.GetRequiredService<IDataProtectionProvider>().CreateProtector("t").Protect("x");
        using var ring = Ring(dir, Keys(MasterA));
        await ActivateEncryptedKey(ring);
        Assert.Equal(0, await KeyRingProtection.RevokePlainKeysAsync(ring, db, DateTimeOffset.UtcNow.AddDays(31)));
        Assert.DoesNotContain(Stored(dir), e => e.Name == "revocation");
        db.Operators.Remove(await db.Operators.SingleAsync(o => o.Email == email));
        await db.SaveChangesAsync();
    }

    [SkippableFact]
    public async Task Start_up_adds_an_encrypted_default_key()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        // The host starts with a master key: whatever it protects goes under an encrypted key.
        scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("x");
        await KeyRingProtection.EnsureEncryptedDefaultKeyAsync(fx.Factory.Services);
        var db = scope.ServiceProvider.GetRequiredService<CmmsDbContext>();
        var rows = await db.DataProtectionKeys.AsNoTracking().Select(k => k.Xml).ToListAsync();
        Assert.Contains(rows, x => x!.Contains("cmxEncryptedKey"));
        Assert.DoesNotContain("super-secret", string.Concat(rows));
    }
}
