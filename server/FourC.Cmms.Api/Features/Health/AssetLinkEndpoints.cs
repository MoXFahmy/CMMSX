using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// How assets relate (0.37.0): "A feeds B" and "A drives B" mean B stops when A fails; "A backs up B" means A takes over when B fails. The page of an asset
/// shows both ends of each link and what stops if it fails. Which links a person sees follows the sites they can see (both ends must be visible).
/// </summary>
public static class AssetLinkEndpoints
{
    internal const string SelfMessage = "An asset cannot be linked to itself.";
    internal const string DuplicateMessage = "These assets are already linked that way.";
    internal const string LimitMessage = "An asset can have up to 50 links.";
    internal const string KindMessage = "Choose how the assets are linked.";
    internal const int MaxLinks = 50;

    public sealed record LinkInput(Guid? ToAssetId, AssetLinkKind? Kind, string? Note);

    public static void MapAssetLinkEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/assets").WithTags("Asset links");

        g.MapGet("/{id:guid}/links", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!await db.Assets.AnyAsync(a => a.Id == id, ct)) return Results.NotFound();
            // Only links whose two ends the person can see come back (the model's site filter).
            var links = await db.AssetLinks.AsNoTracking().Where(l => l.FromAssetId == id || l.ToAssetId == id).OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct);
            var otherIds = links.Select(l => l.FromAssetId == id ? l.ToAssetId : l.FromAssetId).Distinct().ToList();
            var others = await db.Assets.AsNoTracking().Where(a => otherIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

            object[] Items(AssetLinkKind kind, bool outgoing) => links
                .Where(l => l.Kind == kind && (outgoing ? l.FromAssetId == id : l.ToAssetId == id))
                .Select(l => (Link: l, Other: others.GetValueOrDefault(outgoing ? l.ToAssetId : l.FromAssetId)))
                .Where(x => x.Other is not null)
                .Select(x => (object)new
                {
                    LinkId = x.Link.Id, AssetId = x.Other!.Id, x.Other.AssetNumber, Name = Bilingual.Pick(x.Other.Name, x.Other.NameAr),
                    Consequence = Consequence.Of(x.Other), Status = x.Other.Status.ToString(), x.Link.Note,
                }).ToArray();

            var stops = await AssetLinks.StopsAsync(db, id, ct);
            return Results.Ok(new
            {
                Feeds = Items(AssetLinkKind.Feeds, true), Drives = Items(AssetLinkKind.Drives, true),
                FedBy = Items(AssetLinkKind.Feeds, false), DrivenBy = Items(AssetLinkKind.Drives, false),
                BacksUp = Items(AssetLinkKind.BacksUp, true), BackedUpBy = Items(AssetLinkKind.BacksUp, false),
                stops.Stops,
            });
        }).RequirePermission(Permissions.AssetsView);

        g.MapPost("/{id:guid}/links", async (Guid id, LinkInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = new Validator()
                .When(input.Kind is not { } k || !Enum.IsDefined(k), "kind", KindMessage)
                .MaxLength("note", input.Note.Clean(), "Note", 200);
            if (!v.IsValid) return v.Problem();
            // The same not-found as the asset pages give for an asset the person cannot see (or that does not exist), at either end.
            if (!await db.Assets.AnyAsync(a => a.Id == id, ct)) return Results.NotFound();
            if (input.ToAssetId is not { } to || !await db.Assets.AnyAsync(a => a.Id == to, ct)) return Results.NotFound();
            var kind = input.Kind!.Value;
            if (to == id) { v.Add("toAssetId", SelfMessage); return v.Problem(); }
            if (await db.AssetLinks.AnyAsync(l => l.FromAssetId == id && l.ToAssetId == to && l.Kind == kind, ct)) { v.Add("toAssetId", DuplicateMessage); return v.Problem(); }
            // The cap counts the asset's links to live assets, including those on sites the person cannot see.
            if (await CountAsync(db, id, ct) >= MaxLinks || await CountAsync(db, to, ct) >= MaxLinks) { v.Add("toAssetId", LimitMessage); return v.Problem(); }

            var link = new AssetLink { FromAssetId = id, ToAssetId = to, Kind = kind, Note = input.Note.Clean() };
            db.AssetLinks.Add(link);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/asset-links/{link.Id}", new { link.Id });
        }).RequirePermission(Permissions.AssetsEdit);

        api.MapDelete("/asset-links/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var link = await db.AssetLinks.FirstOrDefaultAsync(l => l.Id == id, ct);
            if (link is null) return Results.NotFound();
            db.AssetLinks.Remove(link); // soft delete; the history log records it
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).WithTags("Asset links").RequirePermission(Permissions.AssetsEdit);
    }

    /// <summary>The links of an asset whose other end is a live (not deleted) asset, on any site: the ones the page can show, however far off.</summary>
    private static Task<int> CountAsync(CmmsDbContext db, Guid asset, CancellationToken ct) =>
        db.AssetLinks.AllSites().CountAsync(l => (l.FromAssetId == asset && db.Assets.AllSites().Any(a => a.Id == l.ToAssetId))
                                                 || (l.ToAssetId == asset && db.Assets.AllSites().Any(a => a.Id == l.FromAssetId)), ct);
}

/// <summary>One asset that stops when another fails: how far along the feeds and drives links it sits (1 = directly fed or driven).</summary>
internal sealed record StopItem(Guid AssetId, string AssetNumber, string Name, int Consequence, int Depth);

/// <param name="Stops">What stops; empty when the asset has a live backup.</param>
/// <param name="BackedUpBy">The live backups: assets with a BacksUp link to this one that are not Disposed.</param>
internal sealed record StopsResult(IReadOnlyList<StopItem> Stops, IReadOnlyList<Guid> BackedUpBy);

/// <summary>
/// The organization's feeds, drives and live backup links, held in memory so that any number of walks cost no further queries (0.37.0). Load once with
/// <see cref="AssetLinks.LoadGraphAsync"/>; it holds only what the signed-in person can see (a link needs both ends visible).
/// </summary>
internal sealed class LinkGraph
{
    private static readonly IReadOnlyList<Guid> None = [];
    private readonly Dictionary<Guid, List<Guid>> _stopsWhen;
    private readonly Dictionary<Guid, List<Guid>> _backups;

    internal LinkGraph(Dictionary<Guid, List<Guid>> stopsWhen, Dictionary<Guid, List<Guid>> backups) { _stopsWhen = stopsWhen; _backups = backups; }

    /// <summary>Assets that stop when <paramref name="asset"/> fails, directly (feeds and drives links from it).</summary>
    public IReadOnlyList<Guid> Dependents(Guid asset) => _stopsWhen.TryGetValue(asset, out var l) ? l : None;

    /// <summary>The live backups of <paramref name="asset"/>.</summary>
    public IReadOnlyList<Guid> BackedUpBy(Guid asset) => _backups.TryGetValue(asset, out var l) ? l : None;

    /// <summary>Whether a feeds or drives link leaves the asset (otherwise nothing can stop with it).</summary>
    public bool HasDependents(Guid asset) => _stopsWhen.ContainsKey(asset);

    /// <summary>Every asset with at least one feeds or drives link leaving it.</summary>
    public IEnumerable<Guid> Sources => _stopsWhen.Keys;

    /// <summary>
    /// Breadth first along feeds and drives with a visited set, to <see cref="AssetLinks.MaxDepth"/> levels and <see cref="AssetLinks.MaxStops"/> assets. The asset
    /// itself never appears. Does not look at backups: <see cref="AssetLinks.StopsAsync(CmmsDbContext, LinkGraph, Guid, CancellationToken)"/> does.
    /// </summary>
    public IReadOnlyList<(Guid AssetId, int Depth)> Reach(Guid asset)
    {
        var reached = new List<(Guid, int)>();
        var seen = new HashSet<Guid> { asset };
        var level = new List<Guid> { asset };
        for (var depth = 1; depth <= AssetLinks.MaxDepth && level.Count > 0; depth++)
        {
            var next = new List<Guid>();
            foreach (var from in level)
                foreach (var to in Dependents(from))
                {
                    if (!seen.Add(to)) continue;
                    reached.Add((to, depth));
                    if (reached.Count >= AssetLinks.MaxStops) return reached;
                    next.Add(to);
                }
            level = next;
        }
        return reached;
    }
}

/// <summary>What stops if an asset fails (0.37.0).</summary>
internal static class AssetLinks
{
    internal const int MaxDepth = 10;
    internal const int MaxStops = 200;

    /// <summary>
    /// Loads the feeds, drives and live backup links in one query (an organization has few). A backup counts when its asset is not Disposed.
    /// </summary>
    internal static async Task<LinkGraph> LoadGraphAsync(CmmsDbContext db, CancellationToken ct)
    {
        var rows = await db.AssetLinks.AsNoTracking()
            // Both ends must be live assets the person can see (db.Assets drops deleted ones: a delete leaves its links behind); a backup must not be Disposed.
            .Where(l => db.Assets.Any(a => a.Id == l.FromAssetId) && db.Assets.Any(a => a.Id == l.ToAssetId))
            .Where(l => l.Kind != AssetLinkKind.BacksUp || !db.Assets.Any(a => a.Id == l.FromAssetId && a.Status == AssetStatus.Disposed))
            .Select(l => new { l.FromAssetId, l.ToAssetId, l.Kind })
            .ToListAsync(ct);
        static Dictionary<Guid, List<Guid>> Index(IEnumerable<(Guid Key, Guid Value)> pairs) =>
            pairs.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Select(p => p.Value).Distinct().Order().ToList());
        var stopsWhen = Index(rows.Where(r => r.Kind != AssetLinkKind.BacksUp).Select(r => (r.FromAssetId, r.ToAssetId)));
        var backups = Index(rows.Where(r => r.Kind == AssetLinkKind.BacksUp).Select(r => (r.ToAssetId, r.FromAssetId)));
        return new LinkGraph(stopsWhen, backups);
    }

    /// <summary>
    /// What stops if <paramref name="assetId"/> fails, and its live backups. Two queries however deep the chain: the link graph, then the stopped assets.
    /// With a live backup nothing stops.
    /// </summary>
    internal static async Task<StopsResult> StopsAsync(CmmsDbContext db, Guid assetId, CancellationToken ct) =>
        await StopsAsync(db, await LoadGraphAsync(db, ct), assetId, ct);

    /// <summary>
    /// The same for a graph already loaded, for callers that ask about many assets (the "below what stops" queue): the walk is in memory and only
    /// the stopped assets of this one are read.
    /// </summary>
    internal static async Task<StopsResult> StopsAsync(CmmsDbContext db, LinkGraph graph, Guid assetId, CancellationToken ct)
    {
        var backups = graph.BackedUpBy(assetId);
        if (backups.Count > 0) return new StopsResult([], backups);
        var reached = graph.Reach(assetId);
        if (reached.Count == 0) return new StopsResult([], []);

        var ids = reached.Select(r => r.AssetId).ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var stops = reached.Where(r => assets.ContainsKey(r.AssetId))
            .Select(r => { var a = assets[r.AssetId]; return new StopItem(a.Id, a.AssetNumber, Bilingual.Pick(a.Name, a.NameAr), Consequence.Of(a), r.Depth); })
            .OrderBy(s => s.Depth).ThenBy(s => s.AssetNumber, StringComparer.Ordinal).ToList();
        return new StopsResult(stops, []);
    }
}
