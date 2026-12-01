using System.Security.Cryptography;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// The code printed on a signed access review or a deletion certificate (0.30.0) so that anyone holding the page can check it on the public
/// verify page: <c>XXXX-XXXX-XXXX-XXXX</c>, drawn with a cryptographic generator from an alphabet of its own. It is read off paper and typed
/// back, so it leaves out the recovery codes' look-alikes too: no S (5), Z (2) or B (8). A code typed with one of them is read as the digit,
/// so a misread code still verifies. Recovery codes keep their own alphabet (codes in use rely on it).
/// </summary>
public static class VerificationCodes
{
    public const int Groups = 4, GroupLength = 4;

    /// <summary>No 0/O, 1/I/L, U, and none of S/5, Z/2, B/8 (V5).</summary>
    internal const string Alphabet = "ACDEFGHJKMNPQRTVWXY23456789";

    public static string New()
    {
        var chars = new char[Groups * GroupLength + Groups - 1];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = (i + 1) % (GroupLength + 1) == 0 ? '-' : Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }

    /// <summary>
    /// A code as typed (any case, with or without its dashes or spaces; S, Z and B read as 5, 2 and 8) in its stored form, or null when it
    /// can't be one: so a visitor's text never reaches a query unless it has the shape of a code.
    /// </summary>
    public static string? Normalise(string? typed)
    {
        if (typed is null || typed.Length > 40) return null;
        var plain = new string(typed.Where(c => c != '-' && !char.IsWhiteSpace(c)).Select(c => char.ToUpperInvariant(c) switch
        {
            'S' => '5',
            'Z' => '2',
            'B' => '8',
            var other => other,
        }).ToArray());
        if (plain.Length != Groups * GroupLength || plain.Any(c => !Alphabet.Contains(c))) return null;
        return string.Join('-', Enumerable.Range(0, Groups).Select(g => plain.Substring(g * GroupLength, GroupLength)));
    }
}
