using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// The one place that reads an organization's time zone (R60). Tenants aren't filtered by the context, so the row is always asked for by the id
/// the context is bound to: a query without it reads whichever organization comes first.
/// </summary>
public static class OrganizationTime
{
    /// <summary>The time zone setting of the organization <paramref name="db"/> is bound to; null when it has none or the organization is gone.</summary>
    public static async Task<string?> ZoneOfAsync(CmmsDbContext db, CancellationToken ct) =>
        (await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstOrDefaultAsync(ct))?.TimeZone;

    /// <summary>The organization's date at <paramref name="now"/>.</summary>
    public static DateOnly Today(DateTimeOffset now, string? timeZone) => Sla.LocalDay(now, Sla.Zone(timeZone));
}
