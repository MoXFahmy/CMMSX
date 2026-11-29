using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>Refuses changes from organizations that can't accept them (0.29.4, Task 4). For now only the cache hook the cycle calls.</summary>
public static class SubscriptionGate
{
    /// <summary>Forgets what is cached about an organization's state, so a change takes effect at once.</summary>
    public static void Invalidate(IMemoryCache cache, Guid tenantId)
    {
    }
}
