using FourC.Cmms.Api.Features.Support;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Allowed networks (0.30.0, design §6.5 and D8): an organization may name the public address ranges its <b>office users</b>
/// (<see cref="Seats.Classify"/> says <see cref="UserType.Office"/>) may reach it from. The rule follows the person, not the device: the web and
/// the Android app obey it alike, and technicians and requesters never do (they work in the field). An empty list, the default, changes nothing.
/// <para>It is checked in three places: at sign-in, after the password (or the passkey) is right, so a wrong password from outside still says
/// "Invalid email or password." and nothing is revealed (<see cref="CheckSignInAsync"/>; the steps of a pending ticket check it too, through the
/// gate); on every later request of a signed-in office user (<see cref="UseOrgNetworks"/>: 403 and <c>X-Network-Refused: 1</c>, the session
/// stays so coming back inside carries on); and, when the organization ticks it, for requests made with an API key.</para>
/// <para>The visitor's address is used in memory only: it is never stored, logged or put in the activity log (<see cref="VisitorAddress.Ip"/>).
/// An address CMX can't tell counts as outside.</para>
/// </summary>
public static class OrgNetworks
{
    public const string RefusedHeader = "X-Network-Refused";
    public const string SignInNotAllowed = "Sign-in to this organization isn't allowed from your network. Ask your administrator.";
    public const string NotAllowedHere = "This organization can't be used from your network. Ask your administrator.";
    public const string CantTell = "CMX can't tell your address, so this list can't be saved safely.";
    public const int MostRanges = 50;
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);

    /// <summary>An organization's rule: the ranges and whether API keys obey them.</summary>
    internal sealed record Rule(IReadOnlyList<IPNetwork> Networks, bool CoverApiKeys, bool Restricted)
    {
        public static readonly Rule None = new([], false, false);
    }

    private static string Key(Guid tenantId) => $"orgnet:{tenantId}";

    /// <summary>Forgets the cached rule: it is read again at the next request (a save does this at once; other servers within 60 seconds).</summary>
    public static void Invalidate(IMemoryCache cache, Guid tenantId) => cache.Remove(Key(tenantId));

    /// <summary>
    /// R40: a stored list that isn't empty restricts, whatever is readable in it. Non-public stored ranges are dropped (saving never stores one); when
    /// none is left the rule fails closed: office users are refused until the list is cleared (CWorks can, from the console).
    /// </summary>
    internal static async Task<Rule> RuleAsync(CmmsDbContext db, IMemoryCache cache, Guid tenantId, CancellationToken ct, ILogger? log = null)
    {
        if (cache.TryGetValue(Key(tenantId), out Rule? known)) return known!;
        var security = (await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Settings).FirstOrDefaultAsync(ct))?.Security;
        var rule = security is null || security.AllowedNetworks.Count == 0 ? Rule.None
            : new Rule([.. Parse(security.AllowedNetworks).Where(n => !IsPrivate(n))], security.NetworksCoverApiKeys, Restricted: true);
        if (rule.Restricted && rule.Networks.Count == 0)
            log?.LogWarning("Organization {TenantId} has allowed networks but none is a readable public range: office users are refused until it is cleared.", tenantId);
        cache.Set(Key(tenantId), rule, CacheFor);
        return rule;
    }

    /// <summary>The organization's ranges (kept for 60 seconds; a save forgets them at once). Empty = from anywhere.</summary>
    public static async Task<IReadOnlyList<IPNetwork>> ForTenantAsync(CmmsDbContext db, IMemoryCache cache, Guid tenantId, CancellationToken ct) =>
        (await RuleAsync(db, cache, tenantId, ct)).Networks;

    /// <summary>The stored ranges, each read by the console's rules (<see cref="NetworkAllowList.Parse"/>); a part that can't be read is left out (saving never stores one).</summary>
    private static List<IPNetwork> Parse(IEnumerable<string> ranges)
    {
        var networks = new List<IPNetwork>();
        foreach (var part in ranges)
        {
            try { networks.AddRange(NetworkAllowList.Parse(part)); }
            catch (InvalidOperationException) { /* not a range: ignored, as if it were not there */ }
        }
        return networks;
    }

    /// <summary>
    /// Whether this person may not use the organization from this request's address: the list isn't empty, the person is an office user and the
    /// address isn't in it (an unknown address counts as outside).
    /// </summary>
    public static Task<bool> RefusedAsync(HttpContext http, CmmsDbContext db, AppUser user, CancellationToken ct) =>
        RefusedAsync(http, db, user.TenantId, user.Id, ct);

    internal static async Task<bool> RefusedAsync(HttpContext http, CmmsDbContext db, Guid tenantId, Guid userId, CancellationToken ct)
    {
        // A CWorks support visit (0.30.1) is never refused by the client's list: CWorks' own allowed networks apply to it instead.
        if (SupportVisits.Of(http) is not null) return false;
        var services = http.RequestServices;
        var rule = await RuleAsync(db, services.GetRequiredService<IMemoryCache>(), tenantId, ct, Log(http));
        if (!rule.Restricted) return false;
        if (Seats.Classify(await services.GetRequiredService<PermissionService>().GetAsync(userId)) != UserType.Office) return false;
        return Outside(http, rule);
    }

    private static ILogger Log(HttpContext http) => http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("OrgNetworks");

    /// <summary>
    /// The visitor's address when it is a public one (R40). Behind the proxy a missing viewer header leaves the connection's address, which is
    /// private or loopback: that is not the visitor, so it counts as unknown, everywhere.
    /// </summary>
    internal static IPAddress? PublicAddress(HttpContext http)
    {
        var ip = VisitorAddress.Ip(http, http.RequestServices.GetRequiredService<IConfiguration>());
        if (ip is null) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return IsPrivate(new IPNetwork(ip, ip.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : 32)) ? null : ip;
    }

    /// <summary>Outside the list: an unknown address, or a list with nothing readable in it (fail closed), or an address that isn't in it.</summary>
    private static bool Outside(HttpContext http, Rule rule) =>
        PublicAddress(http) is not { } ip || rule.Networks.Count == 0 || !new NetworkAllowList(rule.Networks).Allows(ip);

    /// <summary>
    /// The sign-in's check, after the first step is right (the password, or the passkey) and before anything else is said to the person: null
    /// when they may come in, else the refusal (<c>403 { code: "network" }</c>), written to the activity log without the address.
    /// </summary>
    public static async Task<IResult?> CheckSignInAsync(HttpContext http, CmmsDbContext db, AppUser user, CancellationToken ct)
    {
        if (!await RefusedAsync(http, db, user, ct)) return null;
        AuditLog.Event(db, "AppUser", user.Id, "SignInRefusedNetwork", AuthEndpoints.Device(http), user.TenantId, user.Id, user.FullName);
        await db.SaveChangesAsync(ct);
        return Results.Problem(title: Translator.T(SignInNotAllowed), statusCode: StatusCodes.Status403Forbidden,
            extensions: new Dictionary<string, object?> { ["code"] = "network" });
    }

    // ---------------- Saving ----------------

    /// <summary>The address ranges a person may not name: private, loopback, link-local, unique-local and shared (carrier-grade NAT) space.</summary>
    private static readonly IPNetwork[] NotPublic =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"), IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("::/128"), IPNetwork.Parse("::1/128"), IPNetwork.Parse("fe80::/10"), IPNetwork.Parse("fc00::/7"),
    ];

    /// <summary>Whether the range is, holds or overlaps any non-public space (so "0.0.0.0/0" isn't a list either).</summary>
    public static bool IsPrivate(IPNetwork network)
    {
        network = Unmapped(network);
        return NotPublic.Any(p => p.Contains(network.BaseAddress) || network.Contains(p.BaseAddress));
    }

    /// <summary>An IPv4 address written as IPv6 (::ffff:a.b.c.d/N) is the IPv4 range it stands for.</summary>
    private static IPNetwork Unmapped(IPNetwork network) =>
        network.BaseAddress.IsIPv4MappedToIPv6 && network.PrefixLength >= 96 ? new IPNetwork(network.BaseAddress.MapToIPv4(), network.PrefixLength - 96) : network;

    /// <summary>The ranges as saved: one canonical "203.0.113.0/24" each, once, in the order given.</summary>
    internal static string Canonical(IPNetwork network) => Unmapped(network).ToString();

    /// <summary>What the visitor's address is, for showing it to its owner (never stored or logged); null when CMX can't tell.</summary>
    internal static string? Shown(HttpContext http)
    {
        return PublicAddress(http)?.ToString();
    }

    /// <summary>The parts of what was typed (commas, new lines), trimmed.</summary>
    private static IEnumerable<string> Parts(IEnumerable<string>? ranges) =>
        (ranges ?? []).SelectMany(r => (r ?? "").Split([',', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>
    /// The checked list, or the problems: each part is read by the console's rules, the bad one named; no private range; and the saver's own
    /// address must be inside a list that isn't empty. When CMX can't tell the address, a list can't be saved at all (Review Focus 3): it
    /// could lock everyone out, the saver first.
    /// </summary>
    internal static (List<IPNetwork>? Networks, Validator Problems) Check(IEnumerable<string>? ranges, IPAddress? yours, bool skipOwnAddress = false)
    {
        var v = new Validator();
        var networks = new List<IPNetwork>();
        var seen = new HashSet<string>();
        foreach (var part in Parts(ranges))
        {
            IPNetwork? network = null;
            try { if (NetworkAllowList.Parse(part) is [var one]) network = one; }
            catch (InvalidOperationException) { /* named below */ }
            if (network is not { } n) { v.Add("ranges", $"{part} isn't an address range. Write ranges like 203.0.113.0/24 or 2001:db8::/48, one on each line."); continue; }
            if (IsPrivate(n)) { v.Add("ranges", $"{part}: Use public address ranges only."); continue; }
            if (seen.Add(Canonical(n))) networks.Add(Unmapped(n));
        }
        if (networks.Count > MostRanges) v.Add("ranges", "Enter at most 50 address ranges.");
        if (v.IsValid && networks.Count > 0 && !skipOwnAddress)
        {
            if (yours is null) v.Add("ranges", CantTell);
            else if (!new NetworkAllowList(networks).Allows(yours)) v.Add("ranges", "Your own address isn't in this list. Add the range you are on now, or you would lock yourself out.");
        }
        return (v.IsValid ? networks : null, v);
    }

    // ---------------- Every request ----------------

    /// <summary>
    /// After sign-in and the API key rules, before the subscription gate and permissions: a signed-in office user's request from outside the
    /// organization's allowed networks is refused (403 and <c>X-Network-Refused: 1</c>); their session stays. An API key's is refused only when
    /// the organization ticked that. Never for the operator console (it has its own allow-list), anything anonymous, or signing out (so the
    /// page's sign-out button works from anywhere).
    /// </summary>
    public static IApplicationBuilder UseOrgNetworks(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (await RefusesAsync(http))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            http.Response.Headers[RefusedHeader] = "1";
            await http.Response.WriteAsJsonAsync(new { title = Translator.T(NotAllowedHere), status = 403, code = "network" }, options: null, contentType: "application/problem+json");
            return;
        }
        await next();
    });

    private static async Task<bool> RefusesAsync(HttpContext http)
    {
        var path = http.Request.Path;
        if (http.User.Identity?.IsAuthenticated != true || !path.StartsWithSegments("/api") || path.StartsWithSegments("/api/operator")
            || path.StartsWithSegments("/api/auth/logout") || http.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null
            || !Guid.TryParse(http.User.FindFirstValue(ClaimNames.TenantId), out var tenantId))
            return false;
        var db = http.RequestServices.GetRequiredService<CmmsDbContext>();
        if (ApiKeyAuth.IsKey(http.User))
        {
            var rule = await RuleAsync(db, http.RequestServices.GetRequiredService<IMemoryCache>(), tenantId, http.RequestAborted, Log(http));
            return rule is { CoverApiKeys: true, Restricted: true } && Outside(http, rule);
        }
        return Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) && await RefusedAsync(http, db, tenantId, userId, http.RequestAborted);
    }
}
