using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// 0.42.0 (C19): what the phone tells the server each time it syncs: the app's version (its user agent), the web view's version
/// (<c>X-App-Version</c>) and how many changes wait to be sent (<c>X-Pending</c>). The session keeps them with when the phone last synced, for the
/// devices list. A write is made at most every 5 minutes, or at once when a version or the count changed (<see cref="SyncRules"/>).
/// </summary>
public static class SyncHealth
{
    public const string VersionHeader = "X-App-Version";
    public const string PendingHeader = "X-Pending";

    /// <summary>
    /// Notes this sync on the caller's session (none, for a request without one). Never throws to the caller: a failure here must not fail the
    /// phone's sync, so it is logged and ignored.
    /// </summary>
    public static async Task TouchAsync(HttpContext http, CmmsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            if (await Sessions.CurrentAsync(http) is not { } id) return;
            var stored = await db.UserSessions.AsNoTracking().Where(s => s.Id == id)
                .Select(s => new SyncState(s.LastSyncAt, s.AppVersion, s.ViewVersion, s.PendingActions)).FirstOrDefaultAsync(ct);
            if (stored is null) return;
            var merged = SyncRules.Merge(stored, SyncRules.AppVersion(http.Request.Headers.UserAgent.ToString()),
                SyncRules.ViewVersion(http.Request.Headers[VersionHeader].ToString()), SyncRules.Pending(http.Request.Headers[PendingHeader].ToString()));
            if (!SyncRules.ShouldWrite(stored, merged, now)) return;
            await db.UserSessions.Where(s => s.Id == id).ExecuteUpdateAsync(x => x.SetProperty(s => s.LastSyncAt, now)
                .SetProperty(s => s.AppVersion, merged.AppVersion).SetProperty(s => s.ViewVersion, merged.ViewVersion).SetProperty(s => s.PendingActions, merged.PendingActions), ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("SyncHealth").LogWarning(ex, "Could not note a sync on the session.");
        }
    }
}
