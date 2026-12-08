using FourC.Cmms.Core.Imports;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The pure rules of the 4CSQL shadow sync (0.45.0, D15–D17). Database-free, so the tests call them directly. The night and the large size
/// come from the import window (<see cref="ImportWindow"/>, from the settings via <see cref="ImportWindow.From"/>), never a copy of its values.
/// </summary>
public static class ShadowRules
{
    /// <summary>
    /// Whether a nightly sync is due at <paramref name="now"/> (D16): the night window is open and no sync of the client was created since the
    /// current window opened. <paramref name="lastSyncCreatedAt"/> is the newest sync's creation time, or null when there was none.
    /// </summary>
    public static bool NightlyDue(DateTimeOffset now, DateTimeOffset? lastSyncCreatedAt, ImportWindow window)
    {
        if (!LegacyImportRules.InWindow(now, window)) return false;
        return lastSyncCreatedAt is not { } last || last < LegacyImportRules.WindowOpenedAt(now, window);
    }

    /// <summary>
    /// Whether a failure e-mail is due after a sync ended <c>Failed</c> (D17). <paramref name="newestFirst"/> holds the statuses of the client's
    /// last three ended syncs, newest first. The e-mail goes once per streak: the newest two failed and the one before them did not.
    /// </summary>
    public static bool ShouldMailFailure(IReadOnlyList<LegacyJobStatus> newestFirst) =>
        newestFirst.Count >= 2 && newestFirst[0] == LegacyJobStatus.Failed && newestFirst[1] == LegacyJobStatus.Failed
        && (newestFirst.Count < 3 || newestFirst[2] != LegacyJobStatus.Failed);

    /// <summary>
    /// Whether the database has room for a sync (D15): what is used now, plus the larger of 50 MB and a tenth of the last check's size, must stay
    /// within the limit.
    /// </summary>
    public static bool SyncRoomOk(long usedMb, long limitMb, long lastCheckMb) =>
        usedMb + Math.Max(50, lastCheckMb / 10) <= limitMb;

    /// <summary>
    /// A sync whose last passed check measured more than the window's large size (<see cref="ImportWindow.LargeMb"/>, 200 MB by default) is large
    /// and waits for the night (D15). The same threshold <see cref="LegacyImportRules.NextStart"/> uses.
    /// </summary>
    public static bool Large(long? lastCheckMb, ImportWindow window) => lastCheckMb > window.LargeMb;
}
