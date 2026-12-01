using System.Security.Cryptography;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// The code printed on a signed access review (0.30.0) so that anyone holding the page can check it on the public verify page:
/// <c>XXXX-XXXX-XXXX-XXXX</c> from the recovery codes' alphabet (letters and digits that can't be misread), drawn with a cryptographic generator.
/// </summary>
public static class VerificationCodes
{
    public const int Groups = 4, GroupLength = 4;

    public static string New()
    {
        var chars = new char[Groups * GroupLength + Groups - 1];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = (i + 1) % (GroupLength + 1) == 0 ? '-' : RecoveryCodes.Alphabet[RandomNumberGenerator.GetInt32(RecoveryCodes.Alphabet.Length)];
        return new string(chars);
    }

    /// <summary>
    /// A code as typed (any case, with or without its dashes or spaces) in its stored form, or null when it can't be one: so a visitor's
    /// text never reaches a query unless it has the shape of a code.
    /// </summary>
    public static string? Normalise(string? typed)
    {
        if (typed is null || typed.Length > 40) return null;
        var plain = new string(typed.Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        if (plain.Length != Groups * GroupLength || plain.Any(c => !RecoveryCodes.Alphabet.Contains(c))) return null;
        return string.Join('-', Enumerable.Range(0, Groups).Select(g => plain.Substring(g * GroupLength, GroupLength)));
    }
}
