namespace FourC.Cmms.Core.Tenancy;

/// <summary>What kind of plan an organization is on (0.29.4).</summary>
public enum PlanKind { Trial = 1, Paid = 2, Internal = 3 }

/// <summary>
/// Where an organization is in its subscription (0.29.4). The order matters: below <see cref="ReadOnly"/> it accepts changes,
/// below <see cref="Suspended"/> its people can sign in.
/// </summary>
public enum SubscriptionState { Active = 1, EndingSoon = 2, ReadOnly = 3, Suspended = 4, DueForDeletion = 5 }

public static class TenantQueries
{
    /// <summary>Organizations that are switched on and accept changes (not read-only, suspended, due for deletion, being set up or in shadow sync: its data is copied from 4CSQL, so no automatic job changes it).</summary>
    public static IQueryable<Tenant> Writable(this IQueryable<Tenant> tenants) => tenants.Where(t => t.IsActive && t.State < SubscriptionState.ReadOnly && t.SetupSince == null && t.ShadowSince == null);
}
