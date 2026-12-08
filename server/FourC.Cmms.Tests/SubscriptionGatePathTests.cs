using FourC.Cmms.Api.Features;
using Microsoft.AspNetCore.Http;

namespace FourC.Cmms.Tests;

/// <summary>The paths a read-only organization may still change (0.29.4): whole path segments only, in any letter case. No database needed.</summary>
public class SubscriptionGatePathTests
{
    [Theory]
    [InlineData("/api/auth/change-password", true)]
    [InlineData("/API/Auth/x", true)]
    [InlineData("/api/auth/me/two-step/authenticator/start", true)]
    [InlineData("/api/auth/two-step", true)] // the sign-in gate's second step (0.30.0)
    [InlineData("/api/auth/two-step/setup/confirm", true)]
    [InlineData("/api/settings/security/two-step", false)]
    [InlineData("/api/settings/data/monthly-export", true)] // the monthly copy's switch (R64), this path only
    [InlineData("/api/settings/data", false)]
    [InlineData("/api/settings/data/monthly-export/x", false)]
    [InlineData("/api/authx", false)]
    [InlineData("/api/devices/abc", true)]
    [InlineData("/api/devicesfoo", false)]
    [InlineData("/api/users/7f6c1e9e-1111-4b1a-9c1d-2a3b4c5d6e7f", false)]
    [InlineData("/api/users/7f6c1e9e-1111-4b1a-9c1d-2a3b4c5d6e7f/devices/abc", true)]
    [InlineData("/api/users/7f6c1e9e-1111-4b1a-9c1d-2a3b4c5d6e7f/roles", false)]
    [InlineData("/api/users/7f6c1e9e-1111-4b1a-9c1d-2a3b4c5d6e7f/sign-out-everywhere", true)] // an administrator's force-out (0.30.0)
    [InlineData("/api/users/7f6c1e9e-1111-4b1a-9c1d-2a3b4c5d6e7f/sign-out-everywhere/", true)]
    [InlineData("/api/users/7f6c1e9e-1111-4b1a-9c1d-2a3b4c5d6e7f/sign-out-everywhere/x", false)]
    [InlineData("/api/users/sign-out-everywhere", false)]
    [InlineData("/api/organization-exports", true)]
    [InlineData("/api/organization-exports/7f6c1e9e-1111-4b1a-9c1d-2a3b4c5d6e7f/download", true)]
    [InlineData("/api/organization-exportsx", false)]
    [InlineData("/api/labels", true)]
    [InlineData("/api/labelsx", false)]
    [InlineData("/api/assets", false)]
    public void Allowed_paths(string path, bool allowed) => Assert.Equal(allowed, SubscriptionGate.Allowed(new PathString(path)));

    [Theory]
    [InlineData("/api/users", true)]
    [InlineData("/api/users/1f2e", true)]
    [InlineData("/api/users/1f2e/invite", true)]
    [InlineData("/API/Users/1f2e/roles", true)]
    [InlineData("/api/roles", true)]
    [InlineData("/api/roles/7/columns/assets", true)]
    [InlineData("/api/employees/9a/login", true)]
    [InlineData("/api/employees/9a/login/", false)]
    [InlineData("/api/employees/9a", false)]
    [InlineData("/api/employees", false)]
    [InlineData("/api/employees/9a/login/x", false)]
    [InlineData("/api/userstuff", false)]
    [InlineData("/api/rolesx", false)]
    [InlineData("/api/workorders", false)]
    [InlineData("/api/tech/actions", false)]
    [InlineData("/api/settings", false)]
    public void Shadow_allowed_paths(string path, bool allowed) => Assert.Equal(allowed, SubscriptionGate.ShadowAllowed(new PathString(path)));
}
