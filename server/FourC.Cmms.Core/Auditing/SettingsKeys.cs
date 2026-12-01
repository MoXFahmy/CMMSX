using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FourC.Cmms.Core.Auditing;

/// <summary>
/// Which settings a save changed, by top-level key, for the activity log: one line per setting ("settings.timeZone" for the organization
/// since 0.25.0, "site.workOrderNumberPrefix" for a site since 0.30.0), so "Last changed by" can name the person for each one.
/// </summary>
public static class SettingsKeys
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>{ "<paramref name="prefix"/>.key": { from, to }, … } for every changed key (those <paramref name="include"/> accepts, all by default), compared as JSON, in key order.</summary>
    public static Dictionary<string, object?> Diff(object before, object after, string prefix, Func<string, bool>? include = null)
    {
        var a = JsonSerializer.SerializeToNode(before, before.GetType(), Json)!.AsObject();
        var b = JsonSerializer.SerializeToNode(after, after.GetType(), Json)!.AsObject();
        var changes = new Dictionary<string, object?>();
        foreach (var key in a.Select(p => p.Key).Union(b.Select(p => p.Key)).Where(k => include?.Invoke(k) ?? true).Order(StringComparer.Ordinal))
        {
            var from = a[key];
            var to = b[key];
            if (JsonNode.DeepEquals(from, to)) continue;
            changes[$"{prefix}.{key}"] = new { from = from?.DeepClone(), to = to?.DeepClone() };
        }
        return changes;
    }
}
