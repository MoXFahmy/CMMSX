using System.Text;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Infrastructure;

namespace FourC.Cmms.Tests;

/// <summary>Authenticator codes for the operator console (0.29.4): RFC 6238 TOTP, SHA-1, 6 digits, 30 seconds; and the recovery codes.</summary>
public class TotpTests
{
    private static readonly byte[] KeyA = Encoding.ASCII.GetBytes("recovery-key-A-0123456789abcdef");
    private static readonly byte[] KeyB = Encoding.ASCII.GetBytes("recovery-key-B-0123456789abcdef");

    /// <summary>The RFC 6238 test secret for SHA-1: the ASCII bytes of "12345678901234567890".</summary>
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void Codes_match_the_rfc_6238_vectors(long unixSeconds, string expected) =>
        Assert.Equal(expected, Totp.Compute(RfcSecret, unixSeconds));

    [Fact]
    public void Verify_accepts_one_step_either_side_and_no_more()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        foreach (var seconds in new[] { -30, 0, 30 })
        {
            Assert.True(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, now.ToUnixTimeSeconds() + seconds), now, null, out var step), $"{seconds} s");
            Assert.Equal((now.ToUnixTimeSeconds() + seconds) / 30, step);
        }
        foreach (var seconds in new[] { -60, 60 })
            Assert.False(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, now.ToUnixTimeSeconds() + seconds), now, null, out _), $"{seconds} s");
    }

    [Fact]
    public void A_step_already_used_is_refused()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        var code = Totp.Compute(RfcSecret, now.ToUnixTimeSeconds());
        Assert.True(Totp.Verify(RfcSecret, code, now, null, out var step));
        Assert.False(Totp.Verify(RfcSecret, code, now, step, out _)); // the same code again
        Assert.False(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, now.ToUnixTimeSeconds() - 30), now, step, out _)); // an older one
        Assert.True(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, now.ToUnixTimeSeconds() + 30), now, step, out var next)); // the next one
        Assert.Equal(step + 1, next);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    public void Malformed_codes_are_refused(string code) =>
        Assert.False(Totp.Verify(RfcSecret, code, DateTimeOffset.FromUnixTimeSeconds(59), null, out _));

    [Fact]
    public void Base32_encodes_as_rfc_4648()
    {
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Base32.Encode(RfcSecret));
        Assert.Equal("MZXW6YQ", Base32.Encode("foob"u8.ToArray())); // a partial last group, no padding
    }

    [Fact]
    public void New_secrets_are_20_random_bytes()
    {
        var a = Totp.NewSecret();
        Assert.Equal(20, a.Length);
        Assert.NotEqual(a, Totp.NewSecret());
    }

    [Fact]
    public void The_uri_names_the_issuer_and_the_account()
    {
        Assert.Equal("otpauth://totp/CMX%20Console:op@cworks.test?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=CMX%20Console&digits=6&period=30",
            Totp.Uri("CMX Console", "op@cworks.test", RfcSecret));
        Assert.Equal("otpauth://totp/CMX:a%2Bb@cworks.test?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=CMX&digits=6&period=30",
            Totp.Uri("CMX", "a+b@cworks.test", RfcSecret));
    }

    [Fact]
    public void Recovery_codes_are_ten_one_time_codes_stored_as_hashes()
    {
        var (codes, hashes) = RecoveryCodes.New(KeyA);
        Assert.Equal(10, codes.Length);
        Assert.Equal(10, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches(new Regex("^[ABCDEFGHJKMNPQRSTVWXYZ23456789]{4}-[ABCDEFGHJKMNPQRSTVWXYZ23456789]{4}$"), c));
        // SHA-256 of the code upper-cased without the dash: never the code itself.
        Assert.Equal(codes.Select(c => RecoveryCodes.Hash(c, KeyA)), hashes);
        Assert.Equal("v2:" + Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(KeyA, Encoding.UTF8.GetBytes(codes[0].Replace("-", "")))), hashes[0]);
        Assert.DoesNotContain(hashes, h => codes.Any(c => h.Contains(c.Replace("-", ""))));

        // Each works once, typed in any case, with or without the dash.
        var left = hashes.ToList();
        Assert.True(RecoveryCodes.TryUse(left, codes[3].ToLowerInvariant().Replace("-", ""), KeyA));
        Assert.Equal(9, left.Count);
        Assert.False(RecoveryCodes.TryUse(left, codes[3], KeyA));
        Assert.False(RecoveryCodes.TryUse(left, "AAAA-AAAA", KeyA));
        Assert.False(RecoveryCodes.TryUse(left, "", KeyA));
        Assert.Equal(9, left.Count);
    }

    [Fact]
    public void Recovery_codes_are_keyed()
    {
        var (codes, hashes) = RecoveryCodes.New(KeyA);
        Assert.NotEqual(RecoveryCodes.Hash(codes[0], KeyA), RecoveryCodes.Hash(codes[0], KeyB));
        Assert.StartsWith("v2:", RecoveryCodes.Hash(codes[0], KeyA));
        Assert.StartsWith("v2:", RecoveryCodes.Hash(codes[0], KeyB));
        Assert.All(hashes, h => Assert.StartsWith("v2:", h));
        // A code made under another key doesn't match.
        Assert.False(RecoveryCodes.TryUse(hashes.ToList(), codes[0], KeyB));
        Assert.False(RecoveryCodes.HasLegacy(hashes));
    }

    [Fact]
    public void Legacy_hashes_still_work_once()
    {
        const string code = "ABCD-EFGH";
        var list = new List<string> { RecoveryCodes.LegacyHash(code) };
        Assert.True(RecoveryCodes.HasLegacy(list));
        Assert.True(RecoveryCodes.TryUse(list, code, KeyA, allowLegacy: true));
        Assert.False(RecoveryCodes.TryUse(list, code, KeyA, allowLegacy: true));
        Assert.Empty(list);
        // The legacy form is the plain SHA-256 of the normal form.
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("ABCDEFGH"u8.ToArray())), RecoveryCodes.LegacyHash(code));
    }

    [Fact]
    public void Legacy_hashes_are_refused_unless_allowed()
    {
        const string code = "ABCD-EFGH";
        var list = new List<string> { RecoveryCodes.LegacyHash(code), RecoveryCodes.Hash("WXYZ-2345", KeyA) };
        Assert.False(RecoveryCodes.TryUse(list, code, KeyA)); // keyed-only by default
        Assert.False(RecoveryCodes.TryUse(list, code, KeyA, allowLegacy: false));
        Assert.Equal(2, list.Count);
        Assert.True(RecoveryCodes.TryUse(list, "WXYZ-2345", KeyA)); // keyed ones work without the switch
        Assert.True(RecoveryCodes.TryUse(list, code, KeyA, allowLegacy: true));
    }

    [Fact]
    public void Typed_variants_match()
    {
        const string code = "ABCD-EFGH";
        foreach (var typed in new[] { "abcd-efgh", "abcdefgh", " abcd efgh ", "ABCD-EFGH", "AbCd-eFgH" })
        {
            Assert.True(RecoveryCodes.TryUse([RecoveryCodes.Hash(code, KeyA)], typed, KeyA), typed);
            Assert.True(RecoveryCodes.TryUse([RecoveryCodes.LegacyHash(code)], typed, KeyA, allowLegacy: true), $"legacy {typed}");
        }
    }
}
