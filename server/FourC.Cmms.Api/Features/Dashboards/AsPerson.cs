using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// The tenant context of a scope that works for one person away from a request (0.36.0). Scoped: when <see cref="Context"/> is set, every
/// service of the scope (the database context, the report runner, the KPIs) sees it instead of the request's.
/// </summary>
public sealed class TenantContextOverride
{
    public ITenantContext? Context { get; set; }
}

/// <summary>
/// Scopes that see what one person sees (0.36.0): their organization, their sites and branches, worked out from the same source as their web
/// requests (<see cref="AccessService"/> narrowed with no site chosen). A scheduled e-mail is rendered in one of these per recipient, so nothing of
/// one person's view reaches another. The caller puts the person's language on with <c>Translator.Use</c>.
/// </summary>
public sealed class AsPerson(IServiceProvider sp)
{
    public async Task<AsyncServiceScope> CreateScopeAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        string name;
        using (var lookup = sp.CreateScope())
        await using (var root = new CmmsDbContext(lookup.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null)))
        {
            // Never another organization's person: the user must belong to the organization the scope is for.
            var user = await root.Users.AsNoTracking().Where(u => u.Id == userId && u.TenantId == tenantId).Select(u => new { u.FullName }).FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("The person is not in the organization.");
            name = user.FullName;
        }
        var scope = Access.Narrow(await sp.GetRequiredService<AccessService>().GetAsync(userId, ct), null);
        var created = sp.CreateAsyncScope();
        created.ServiceProvider.GetRequiredService<TenantContextOverride>().Context =
            new FixedTenantContext(tenantId, userId, name, "Job", scope.SiteIds, scope.BranchPaths);
        return created;
    }
}
