using System.Text.RegularExpressions;

namespace FourC.Cmms.Core.Identity;

/// <summary>What a phone knows of its last sync, as stored on its session.</summary>
public sealed record SyncState(DateTimeOffset? LastSyncAt, string? AppVersion, string? ViewVersion, short? PendingActions);

/// <summary>
/// 0.42.0 (C19): what the server notes about a phone or the web's tech view each time it syncs: when, which app and view versions, and how
/// many changes wait to be sent. Pure rules: reading the headers and deciding whether a write is worth making (a write at most every
/// 5 minutes, or at once when a version or the count changed).
/// </summary>
public static partial class SyncRules
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    public const int MaxPending = 9_999;

    private const string AppPrefix = "4CCMMS-Android/";

    [GeneratedRegex(@"^[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\z")] private static partial Regex VersionPattern();

    /// <summary>The <c>X-App-Version</c> header when it is a version like 0.42.0, else null.</summary>
    public static string? ViewVersion(string? header) => header is not null && VersionPattern().IsMatch(header) ? header : null;

    /// <summary>The <c>X-Pending</c> header when it is a whole number from 0 to 9,999, else null.</summary>
    public static short? Pending(string? header) =>
        int.TryParse(header, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= MaxPending
            ? (short)n
            : null;

    /// <summary>The app's version from its user agent (<c>… 4CCMMS-Android/0.42.0</c>), kept only when it is a version like 0.42.0.</summary>
    public static string? AppVersion(string? userAgent)
    {
        if (string.IsNullOrEmpty(userAgent)) return null;
        var at = userAgent.IndexOf(AppPrefix, StringComparison.Ordinal);
        if (at < 0) return null;
        var rest = userAgent.AsSpan(at + AppPrefix.Length);
        var end = rest.IndexOfAny(" \t;)");
        return ViewVersion((end < 0 ? rest : rest[..end]).ToString());
    }

    /// <summary>The stored state with each incoming value laid over it; a null incoming value keeps the stored one.</summary>
    public static SyncState Merge(SyncState stored, string? appVersion, string? viewVersion, short? pending) =>
        stored with { AppVersion = appVersion ?? stored.AppVersion, ViewVersion = viewVersion ?? stored.ViewVersion, PendingActions = pending ?? stored.PendingActions };

    /// <summary>True when it never synced, 5 minutes have passed, or a version or the waiting count changed.</summary>
    public static bool ShouldWrite(SyncState stored, SyncState merged, DateTimeOffset now) =>
        stored.LastSyncAt is not { } last || now - last >= Every
        || stored.AppVersion != merged.AppVersion || stored.ViewVersion != merged.ViewVersion || stored.PendingActions != merged.PendingActions;
}
