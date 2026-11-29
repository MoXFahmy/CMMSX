using System.Net;
using System.Net.Sockets;
using FourC.Cmms.Api.Infrastructure;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The address ranges the operator console may be reached from (0.29.4): <c>Operator:AllowedNetworks</c>, comma-separated CIDR ranges, IPv4 or
/// IPv6 (a bare address is that one address). Empty = from anywhere. Read once at start-up: a value that isn't a range stops the start and
/// says which. From any other address, <c>/api/operator/…</c> answers 404 before sign-in is even looked at, as if the console weren't there.
/// The visitor's address is the one the per-address limits use (<see cref="VisitorAddress"/>), without their IPv6 /64 grouping.
/// </summary>
public sealed class NetworkAllowList(IReadOnlyList<IPNetwork> networks)
{
    public const string Setting = "Operator:AllowedNetworks";

    public IReadOnlyList<IPNetwork> Networks { get; } = networks;
    public bool Restricted => Networks.Count > 0;

    public static NetworkAllowList FromConfig(IConfiguration config) => new(Parse(config[Setting]));

    /// <summary>The ranges in a setting value; throws, naming the setting and the bad part, when a part isn't a range or an address.</summary>
    public static IReadOnlyList<IPNetwork> Parse(string? value)
    {
        var networks = new List<IPNetwork>();
        foreach (var part in (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPNetwork.TryParse(part, out var network)) networks.Add(network);
            else if (!part.Contains('/') && IPAddress.TryParse(part, out var single))
                networks.Add(new IPNetwork(single, single.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : 32));
            else
                throw new InvalidOperationException(
                    $"{Setting} has \"{part}\", which isn't an address range. Write ranges like 203.0.113.0/24 or 2001:db8::/48 (no bits set after the prefix), separated by commas.");
        }
        return networks;
    }

    /// <summary>Whether <paramref name="address"/> is in one of the ranges (always, when there are none); an unknown address never is.</summary>
    public bool Allows(IPAddress? address)
    {
        if (!Restricted) return true;
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return Networks.Any(n => n.Contains(address));
    }
}

public static class NetworkAllowListMiddleware
{
    /// <summary>Before sign-in: hides <c>/api/operator</c> from addresses outside <see cref="NetworkAllowList"/> (nothing to do when it is empty).</summary>
    public static IApplicationBuilder UseOperatorNetworkAllowList(this IApplicationBuilder app)
    {
        var list = app.ApplicationServices.GetRequiredService<NetworkAllowList>();
        if (!list.Restricted) return app;
        var config = app.ApplicationServices.GetRequiredService<IConfiguration>();
        return app.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/api/operator") && !list.Allows(VisitorAddress.Ip(http, config)))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next(http);
        });
    }
}
