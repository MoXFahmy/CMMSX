using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// Authenticator-app codes (0.29.4 for the operator console, shared with client two-step since 0.30.0): RFC 6238 TOTP with SHA-1, 6 digits and 30-second steps, the settings every
/// authenticator app uses by default.
/// </summary>
public static class Totp
{
    public const int Digits = 6;
    public const int PeriodSeconds = 30;

    /// <summary>A new secret: 20 random bytes (160 bits, the RFC's length for SHA-1).</summary>
    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    /// <summary>The code an authenticator shows at <paramref name="unixSeconds"/>.</summary>
    public static string Compute(byte[] secret, long unixSeconds) => CodeAt(secret, unixSeconds / PeriodSeconds);

    /// <summary>
    /// Whether <paramref name="code"/> is the code of the current step or the one either side of it (a phone's clock a little off), and of a
    /// step after <paramref name="lastStep"/>: a code already accepted, or an older one, never works again. <paramref name="step"/> is the step
    /// that matched, to be remembered as the new last step.
    /// </summary>
    public static bool Verify(byte[] secret, string? code, DateTimeOffset now, long? lastStep, out long step)
    {
        step = 0;
        code = code?.Trim();
        if (code is not { Length: Digits } || !code.All(char.IsAsciiDigit)) return false;
        var given = Encoding.ASCII.GetBytes(code);
        var current = now.ToUnixTimeSeconds() / PeriodSeconds;
        var found = false;
        for (var s = current - 1; s <= current + 1; s++)
        {
            if (lastStep is { } last && s <= last) continue;
            // Every step is compared in full, in constant time, so the answer doesn't show which part matched.
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(CodeAt(secret, s)), given) && !found)
            {
                found = true;
                step = s;
            }
        }
        return found;
    }

    /// <summary>
    /// The <c>otpauth://</c> address an authenticator app reads from the QR code. <paramref name="issuer"/> is the name the app shows
    /// (<c>CMX Console</c> for operators, <c>CMX</c> for clients); the account is the person's e-mail address, escaped for the address except
    /// its <c>@</c> (as authenticator apps show it).
    /// </summary>
    public static string Uri(string issuer, string account, byte[] secret)
    {
        var name = System.Uri.EscapeDataString(issuer);
        return $"otpauth://totp/{name}:{System.Uri.EscapeDataString(account).Replace("%40", "@")}?secret={Base32.Encode(secret)}&issuer={name}&digits={Digits}&period={PeriodSeconds}";
    }

    /// <summary>HOTP (RFC 4226) for one counter value: HMAC-SHA-1, dynamic truncation, 6 digits.</summary>
    private static string CodeAt(byte[] secret, long counter)
    {
        Span<byte> message = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(message, counter);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
        HMACSHA1.HashData(secret, message, hash);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>RFC 4648 base32 (A–Z, 2–7), without padding: how authenticator apps take a secret typed by hand or read from the QR code.</summary>
public static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Encode(byte[] data)
    {
        var text = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                text.Append(Alphabet[(buffer >> bits) & 31]);
            }
            buffer &= (1 << bits) - 1;
        }
        if (bits > 0) text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }
}
