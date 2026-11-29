using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Authenticator-app codes for the operator console (0.29.4): RFC 6238 TOTP with SHA-1, 6 digits and 30-second steps, the settings every
/// authenticator app uses by default.
/// </summary>
public static class Totp
{
    public const int Digits = 6;
    public const int PeriodSeconds = 30;
    private const string Issuer = "CMX%20Console";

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
    /// The <c>otpauth://</c> address an authenticator app reads from the QR code. The account is the operator's e-mail address, escaped for the
    /// address except its <c>@</c> (as authenticator apps show it).
    /// </summary>
    public static string Uri(string email, byte[] secret) =>
        $"otpauth://totp/{Issuer}:{System.Uri.EscapeDataString(email).Replace("%40", "@")}?secret={Base32.Encode(secret)}&issuer={Issuer}&digits={Digits}&period={PeriodSeconds}";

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

/// <summary>
/// The ten one-time recovery codes an operator gets when they finish setting up (0.29.4), for when the phone with the authenticator is lost.
/// Shown once; stored only as the SHA-256 of the code upper-cased without its dash.
/// </summary>
public static class RecoveryCodes
{
    public const int Count = 10;
    /// <summary>No 0/O, 1/I/L or U: letters and digits that can't be misread.</summary>
    private const string Alphabet = "ABCDEFGHJKMNPQRSTVWXYZ23456789";

    /// <summary>Ten new codes (<c>XXXX-XXXX</c>) and their hashes, in the same order.</summary>
    public static (string[] Codes, List<string> Hashes) New()
    {
        var codes = new HashSet<string>();
        while (codes.Count < Count)
        {
            var chars = new char[9];
            for (var i = 0; i < chars.Length; i++) chars[i] = i == 4 ? '-' : Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            codes.Add(new string(chars));
        }
        var list = codes.ToArray();
        return (list, list.Select(Hash).ToList());
    }

    /// <summary>What is stored for a code: hex SHA-256 of the code upper-cased, without its dash and spaces (so either way of typing it matches).</summary>
    public static string Hash(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(new string((code ?? "").Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant())));

    /// <summary>Uses <paramref name="code"/> if it is one of <paramref name="hashes"/>: removes it (it never works again) and says true.</summary>
    public static bool TryUse(List<string> hashes, string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 40) return false;
        var given = Encoding.ASCII.GetBytes(Hash(code));
        var match = -1;
        // Every stored hash is compared in constant time, so the time taken doesn't say which, or how much of one, matched.
        for (var i = 0; i < hashes.Count; i++)
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hashes[i]), given) && match < 0) match = i;
        if (match < 0) return false;
        hashes.RemoveAt(match);
        return true;
    }
}
