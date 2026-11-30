using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Assets as a tree (0.29.5): components sit under their parent, at any depth.</summary>
public static class AssetTree
{
    /// <summary>Roots by number, each followed depth-first by its components by number. A component whose parent is not in the list is a root.</summary>
    public static IReadOnlyList<(Guid Id, int Depth)> Order(IReadOnlyList<(Guid Id, string Number, Guid? ParentId)> assets)
    {
        var present = assets.Select(a => a.Id).ToHashSet();
        var children = assets.Where(a => a.ParentId is { } p && present.Contains(p) && p != a.Id)
            .GroupBy(a => a.ParentId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Number, StringComparer.OrdinalIgnoreCase).ToList());
        var roots = assets.Where(a => a.ParentId is not { } p || !present.Contains(p) || p == a.Id).OrderBy(a => a.Number, StringComparer.OrdinalIgnoreCase);
        var result = new List<(Guid, int)>(assets.Count);
        var seen = new HashSet<Guid>();
        void Walk(Guid id, int depth)
        {
            if (!seen.Add(id)) return;
            result.Add((id, depth));
            if (children.TryGetValue(id, out var kids)) foreach (var k in kids) Walk(k.Id, depth + 1);
        }
        foreach (var r in roots) Walk(r.Id, 0);
        return result;
    }

    /// <summary>The asset and all its components at every level.</summary>
    public static async Task<HashSet<Guid>> WithComponentsAsync(CmmsDbContext db, Guid assetId, CancellationToken ct)
    {
        var ids = new HashSet<Guid> { assetId };
        var children = (await db.Assets.AsNoTracking().Where(x => x.ParentAssetId != null).Select(x => new { x.Id, Parent = x.ParentAssetId!.Value }).ToListAsync(ct))
            .ToLookup(x => x.Parent, x => x.Id);
        var queue = new Queue<Guid>(ids);
        while (queue.Count > 0) foreach (var c in children[queue.Dequeue()]) if (ids.Add(c)) queue.Enqueue(c);
        return ids;
    }
}
