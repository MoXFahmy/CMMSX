using FourC.Cmms.Api.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace FourC.Cmms.Tests;

/// <summary>The master key and the keys derived from it (0.30.0).</summary>
public class SecurityKeyTests
{
    private static IConfiguration Config(string? master) =>
        new ConfigurationBuilder().AddInMemoryCollection(master is null ? [] : new Dictionary<string, string?> { ["Security:MasterKey"] = master }).Build();

    [Fact]
    public void Short_master_key_stops_the_start()
    {
        var e = Assert.Throws<InvalidOperationException>(() => SecurityKeys.FromConfig(Config("too-short")));
        Assert.Contains("Security:MasterKey", e.Message);
        Assert.Throws<InvalidOperationException>(() => SecurityKeys.FromConfig(Config(new string('x', 31))));
        Assert.True(SecurityKeys.FromConfig(Config(new string('x', 32))).Configured);
    }

    [Fact]
    public void Derived_keys_differ_and_are_stable()
    {
        var master = "a-test-master-key-that-is-long-enough-1234";
        var a = SecurityKeys.FromConfig(Config(master));
        var b = SecurityKeys.FromConfig(Config(master));
        Assert.True(a.Configured);
        Assert.Equal(32, a.RecoveryCodeKey.Length);
        Assert.Equal(a.RecoveryCodeKey, b.RecoveryCodeKey);
        Assert.Equal(a.KeyRingKey, b.KeyRingKey);
        Assert.NotEqual(a.RecoveryCodeKey, a.KeyRingKey);
        Assert.NotEqual(a.RecoveryCodeKey, SecurityKeys.FromConfig(Config(master + "!")).RecoveryCodeKey);
    }

    [Fact]
    public void Unconfigured_has_no_key_ring_key()
    {
        foreach (var none in new string?[] { null, "", "   " })
        {
            var k = SecurityKeys.FromConfig(Config(none));
            Assert.False(k.Configured);
            Assert.Null(k.KeyRingKey);
            Assert.Equal(32, k.RecoveryCodeKey.Length); // still keyed, with the fixed constant
        }
    }
}
