using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Dashboards;

/// <summary>
/// A short notice on the bulletin board (0.36.0): plain text with its line breaks, for everyone or for one site, and for every role or only some,
/// shown from <see cref="StartsAt"/> until <see cref="EndsAt"/>. The poster is the row's <c>CreatedById</c>. Its site filter is the one of teams
/// and print layouts: a post for everyone is seen by all, a site's by the people who see that site.
/// </summary>
public class BulletinPost : TenantEntity
{
    public const int MaxTitle = 120, MaxBody = 2000;

    public required string Title { get; set; }
    public required string Body { get; set; }
    /// <summary>The site it is for; null means everyone.</summary>
    public Guid? SiteId { get; set; }
    /// <summary>The roles it is for; empty means every role.</summary>
    public List<Guid> RoleIds { get; set; } = [];
    public DateTimeOffset StartsAt { get; set; }
    /// <summary>When it comes down; null means it stays until someone removes it.</summary>
    public DateTimeOffset? EndsAt { get; set; }
    /// <summary>Pinned posts come first.</summary>
    public bool Pinned { get; set; }
}
