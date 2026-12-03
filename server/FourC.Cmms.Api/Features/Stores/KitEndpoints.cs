using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Kit definitions (0.34.0): what goes into a kit and how many of each. Assembling and breaking kits is a stock movement of its own.</summary>
public static class KitEndpoints
{
    public sealed record KitInput(bool IsKit, List<KitComponentInput>? Components);

    /// <summary>
    /// A part about to become serial-tracked or a shelf-life item (<paramref name="serial"/> / <paramref name="shelf"/>: the flag being switched ON) can't be a kit,
    /// nor be inside one: a kit is counted in pieces, and its parts are taken out of and put back into it unit by unit without batches or serial numbers.
    /// </summary>
    internal static async Task<string?> SwitchProblemAsync(CmmsDbContext db, Part part, bool serial, bool shelf, CancellationToken ct)
    {
        if (!(serial && !part.IsSerialTracked) && !(shelf && !part.IsShelfItem)) return null;
        if (part.IsKit) return Kits.KitFlags;
        var kit = await db.KitComponents.Where(k => k.ComponentPartId == part.Id).Select(k => k.KitPart!.PartNumber).FirstOrDefaultAsync(ct);
        return kit is null ? null : Kits.Format(Kits.InsideKit, part.PartNumber, kit);
    }

    internal static async Task CheckSwitchAsync(CmmsDbContext db, Part part, bool serial, bool shelf, CancellationToken ct)
    {
        if (await SwitchProblemAsync(db, part, serial, shelf, ct) is { } problem) throw new DomainException(problem);
    }

    public static void MapKitEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/inventory/parts/{id:guid}/kit").WithTags("Kits");

        g.MapGet("/", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var part = await db.Parts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
            if (part is null) return Results.NotFound();
            var ar = Bilingual.Arabic;
            var components = await db.KitComponents.AsNoTracking().Where(k => k.KitPartId == id).OrderBy(k => k.ComponentPart!.PartNumber).Select(k => new
            {
                PartId = k.ComponentPartId, PartNumber = k.ComponentPart!.PartNumber, Name = ar && k.ComponentPart.NameAr != null ? k.ComponentPart.NameAr : k.ComponentPart.Name,
                Unit = k.ComponentPart.UnitOfMeasure, k.QuantityPerKit, k.ComponentPart.AverageCost,
            }).ToListAsync(ct);
            var usedIn = await db.KitComponents.AsNoTracking().Where(k => k.ComponentPartId == id).OrderBy(k => k.KitPart!.PartNumber).Select(k => new
            {
                k.KitPartId, PartNumber = k.KitPart!.PartNumber, Name = ar && k.KitPart.NameAr != null ? k.KitPart.NameAr : k.KitPart.Name,
            }).ToListAsync(ct);
            return Results.Ok(new { part.IsKit, components, usedIn });
        }).RequirePermission(Permissions.InventoryView);

        g.MapPut("/", async (Guid id, KitInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var part = await db.Parts.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (part is null) return Results.NotFound();
            var lines = i.IsKit ? i.Components ?? [] : [];
            if (i.IsKit)
            {
                var ids = lines.Select(l => l.PartId).Distinct().ToList();
                var parts = await db.Parts.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
                if (ids.Any(x => !parts.ContainsKey(x))) throw new DomainException("Part not found.");
                if (Kits.Problem(part, lines.Select(l => (parts[l.PartId], l.QuantityPerKit)).ToList()) is { } problem) throw new DomainException(problem);
            }
            else if (part.IsKit && await db.StockLevels.AllSites().AnyAsync(l => l.PartId == id && l.QuantityOnHand > 0, ct))
                throw new DomainException(Kits.Format(Kits.InStock, part.PartNumber));

            // Rows of parts still listed are kept (their quantity changes); the rest are removed and new ones added.
            var existing = await db.KitComponents.Where(k => k.KitPartId == id).ToListAsync(ct);
            foreach (var row in existing)
            {
                var line = lines.FirstOrDefault(l => l.PartId == row.ComponentPartId);
                if (line is null) db.KitComponents.Remove(row); else row.QuantityPerKit = line.QuantityPerKit;
            }
            foreach (var line in lines.Where(l => existing.All(e => e.ComponentPartId != l.PartId)))
                db.KitComponents.Add(new KitComponent { KitPartId = id, ComponentPartId = line.PartId, QuantityPerKit = line.QuantityPerKit });
            part.IsKit = i.IsKit;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { part.Id, part.IsKit });
        }).RequirePermission(Permissions.InventoryManage);
    }
}
