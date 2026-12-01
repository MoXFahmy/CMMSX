using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Tenancy;

namespace FourC.Cmms.Api.Features;

/// <summary>Which organization settings a save changed, by top-level key, for the activity log (0.25.0).</summary>
public static class SettingsDiff
{
    /// <summary>Keys kept as they are by the general settings page; they change (and are logged) through their own pages (security, lists, logo).</summary>
    private static readonly HashSet<string> Skipped = ["security", "listLabels", "logoVersion", "logoContentType"];

    /// <summary>{ "settings.timeZone": { from, to }, … } for every changed key, compared as JSON.</summary>
    public static Dictionary<string, object?> Changes(TenantSettings before, TenantSettings after, string? keep = null) =>
        SettingsKeys.Diff(before, after, "settings", k => keep is null ? !Skipped.Contains(k) : k == keep);
}
