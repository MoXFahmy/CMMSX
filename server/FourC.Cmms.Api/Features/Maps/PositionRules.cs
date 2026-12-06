using FourC.Cmms.Core.Maps;

namespace FourC.Cmms.Api.Features.Maps;

/// <summary>How a position was set: its source, its accuracy (GPS only) and when.</summary>
internal readonly record struct PositionFields(PositionSource? Source, short? AccuracyM, DateTimeOffset? SetAt);

/// <summary>
/// 0.42.0 (D5): how a saved position records the way it was set, for the location and asset answers and the phone's <c>position.set</c>.
/// </summary>
internal static class PositionRules
{
    /// <summary>
    /// The position's source, accuracy and time from a page that manages them: the source sent (Typed when left out of a moved pair), the
    /// accuracy only for a GPS position, the time now when the pair or the source changed; none of them once the position is cleared. An unmoved
    /// pair sent with no source keeps all three as stored, so a position from before 0.42.0 (no source) isn't relabelled or dated by a save
    /// that didn't touch it.
    /// </summary>
    internal static PositionFields ManagedPosition(PositionFields stored, double? oldLat, double? oldLng, double? lat, double? lng, PositionSource? source, short? accuracyM)
    {
        if (lat is null || lng is null) return default;
        var sent = source is { } s && Enum.IsDefined(s) ? s : (PositionSource?)null;
        var moved = Geo.Changed(oldLat, oldLng, lat, lng);
        if (!moved && sent is null) return stored;
        var src = sent ?? PositionSource.Typed;
        var accuracy = src == PositionSource.Gps && accuracyM is >= 0 ? accuracyM : null;
        return new PositionFields(src, accuracy, moved || stored.Source != src ? DateTimeOffset.UtcNow : stored.SetAt);
    }

    /// <summary>Without the flag: a changed pair was typed (no accuracy, set now), a cleared one has none, an unchanged one keeps what it had.</summary>
    internal static PositionFields UnmanagedPosition(PositionFields stored, double? oldLat, double? oldLng, double? lat, double? lng) =>
        lat is null && lng is null ? default
        : Geo.Changed(oldLat, oldLng, lat, lng) ? new PositionFields(PositionSource.Typed, null, DateTimeOffset.UtcNow)
        : stored;
}
