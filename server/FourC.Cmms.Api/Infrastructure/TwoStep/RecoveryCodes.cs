using System.Security.Cryptography;
using System.Text;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// The ten one-time recovery codes a person gets when they finish setting up two-step sign-in, for when the phone with the authenticator is
/// lost. Shown once; stored only as <c>v2:</c> plus the hex HMAC-SHA-256 of the code (upper-cased, without its dash and spaces) under a key
/// derived from the master key (0.30.0), so a copy of the database alone can't be used to guess codes. Hashes from before 0.30.0 are plain
/// SHA-256 hex, still accepted (once each) until the person makes new codes.
/// </summary>
public static class RecoveryCodes
{
    public const int Count = 10;
    public const string Prefix = "v2:";
    /// <summary>No 0/O, 1/I/L or U: letters and digits that can't be misread.</summary>
    internal const string Alphabet = "ABCDEFGHJKMNPQRSTVWXYZ23456789";

    /// <summary>Ten new codes (<c>XXXX-XXXX</c>) and their keyed hashes, in the same order.</summary>
    public static (string[] Codes, List<string> Hashes) New(byte[] key)
    {
        var codes = new HashSet<string>();
        while (codes.Count < Count)
        {
            var chars = new char[9];
            for (var i = 0; i < chars.Length; i++) chars[i] = i == 4 ? '-' : Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            codes.Add(new string(chars));
        }
        var list = codes.ToArray();
        return (list, list.Select(c => Hash(c, key)).ToList());
    }

    /// <summary>The code as compared: upper-cased, without its dash and spaces (so either way of typing it matches).</summary>
    private static byte[] Normalised(string? code) =>
        Encoding.UTF8.GetBytes(new string((code ?? "").Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant());

    /// <summary>What is stored for a code: <c>v2:</c> and the hex HMAC-SHA-256 of its normal form under <paramref name="key"/>.</summary>
    public static string Hash(string code, byte[] key) => Prefix + Convert.ToHexString(HMACSHA256.HashData(key, Normalised(code)));

    /// <summary>What was stored before 0.30.0: hex SHA-256 of the normal form (no key, no prefix).</summary>
    public static string LegacyHash(string code) => Convert.ToHexString(SHA256.HashData(Normalised(code)));

    /// <summary>Whether any of <paramref name="hashes"/> is an old-format one, so the person should make new codes.</summary>
    public static bool HasLegacy(IEnumerable<string> hashes) => hashes.Any(h => !h.StartsWith(Prefix, StringComparison.Ordinal));

    /// <summary>
    /// Uses <paramref name="code"/> if it is one of <paramref name="hashes"/>: removes it (it never works again) and says true. <c>v2:</c> entries
    /// are matched by <paramref name="key"/>; un-prefixed (pre-0.30.0) ones by the legacy hash only when <paramref name="allowLegacy"/>
    /// (the operator console passes true; the default is keyed-only, for every newer caller).
    /// </summary>
    public static bool TryUse(List<string> hashes, string? code, byte[] key, bool allowLegacy = false)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 40) return false;
        var keyed = Encoding.ASCII.GetBytes(Hash(code, key));
        var legacy = Encoding.ASCII.GetBytes(LegacyHash(code));
        var match = -1;
        // Every stored hash is compared in constant time, so the time taken doesn't say which, or how much of one, matched.
        for (var i = 0; i < hashes.Count; i++)
        {
            var isKeyed = hashes[i].StartsWith(Prefix, StringComparison.Ordinal);
            if (!isKeyed && !allowLegacy) continue;
            var against = isKeyed ? keyed : legacy;
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hashes[i]), against) && match < 0) match = i;
        }
        if (match < 0) return false;
        hashes.RemoveAt(match);
        return true;
    }
}
