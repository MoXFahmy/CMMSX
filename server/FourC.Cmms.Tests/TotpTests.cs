using System.Text;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;

namespace FourC.Cmms.Tests;

/// <summary>Authenticator codes for the operator console (0.29.4): RFC 6238 TOTP, SHA-1, 6 digits, 30 seconds; and the recovery codes.</summary>
public class TotpTests
{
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
    public void The_uri_names_the_console_and_the_operator()
    {
        Assert.Equal("otpauth://totp/CMX%20Console:op@cworks.test?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=CMX%20Console&digits=6&period=30",
            Totp.Uri("op@cworks.test", RfcSecret));
    }

    [Fact]
    public void Recovery_codes_are_ten_one_time_codes_stored_as_hashes()
    {
        var (codes, hashes) = RecoveryCodes.New();
        Assert.Equal(10, codes.Length);
        Assert.Equal(10, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches(new Regex("^[ABCDEFGHJKMNPQRSTVWXYZ23456789]{4}-[ABCDEFGHJKMNPQRSTVWXYZ23456789]{4}$"), c));
        // SHA-256 of the code upper-cased without the dash: never the code itself.
        Assert.Equal(codes.Select(RecoveryCodes.Hash), hashes);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(codes[0].Replace("-", "")))), hashes[0]);
        Assert.DoesNotContain(hashes, h => codes.Any(c => h.Contains(c.Replace("-", ""))));

        // Each works once, typed in any case, with or without the dash.
        var left = hashes.ToList();
        Assert.True(RecoveryCodes.TryUse(left, codes[3].ToLowerInvariant().Replace("-", "")));
        Assert.Equal(9, left.Count);
        Assert.False(RecoveryCodes.TryUse(left, codes[3]));
        Assert.False(RecoveryCodes.TryUse(left, "AAAA-AAAA"));
        Assert.False(RecoveryCodes.TryUse(left, ""));
        Assert.Equal(9, left.Count);
    }
}
