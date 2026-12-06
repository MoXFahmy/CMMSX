namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// The map background this server uses (0.42.0): <c>Maps:StyleUrl</c> is a MapLibre style, <c>Maps:Hosts</c> the https origins (space
/// separated) the browser may load it, its tiles, sprites and glyphs from; the page's content security policy names exactly these. A blank
/// style means maps are not set up on this server: the organization switch is hidden and the policy is the one every page had before.
/// </summary>
public sealed class MapOptions
{
    public const string BadHosts = "Maps:StyleUrl must be served from one of Maps:Hosts.";

    public string? StyleUrl { get; set; }
    public string? Hosts { get; set; }

    /// <summary>The server has a style, so maps can be switched on for an organization.</summary>
    public bool Available => !string.IsNullOrWhiteSpace(StyleUrl);

    public IReadOnlyList<string> HostList => (Hosts ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// What is wrong with a style and hosts pair, or null. With a style, every host must be an absolute https origin exactly (no path, query,
    /// fragment or wildcard), there must be at least one, and the style must be an https address on one of them.
    /// </summary>
    public static string? Problem(string? styleUrl, string? hosts)
    {
        if (string.IsNullOrWhiteSpace(styleUrl)) return null;
        var list = new MapOptions { Hosts = hosts }.HostList;
        if (list.Count == 0 || !list.All(IsOrigin)) return BadHosts;
        if (!Uri.TryCreate(styleUrl.Trim(), UriKind.Absolute, out var style) || style.Scheme != Uri.UriSchemeHttps) return BadHosts;
        var origin = style.GetLeftPart(UriPartial.Authority);
        return list.Any(h => string.Equals(h, origin, StringComparison.OrdinalIgnoreCase)) ? null : BadHosts;
    }

    private static bool IsOrigin(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.GetLeftPart(UriPartial.Authority), text, StringComparison.OrdinalIgnoreCase) && !text.Contains('*');

    public static MapOptions From(IConfiguration c) => new() { StyleUrl = c["Maps:StyleUrl"]?.Trim(), Hosts = c["Maps:Hosts"] };
}
