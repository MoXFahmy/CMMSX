using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Inventory;

/// <summary>0.34.0: one component of a kit and how many of it go into one kit.</summary>
public class KitComponent : TenantEntity
{
    public Guid KitPartId { get; set; }
    public Part? KitPart { get; set; }
    public Guid ComponentPartId { get; set; }
    public Part? ComponentPart { get; set; }
    public decimal QuantityPerKit { get; set; }
}

/// <summary>One line of a kit definition as sent: a part and how many of it go into one kit.</summary>
public sealed record KitComponentInput(Guid PartId, decimal QuantityPerKit);

/// <summary>Kit rules that need no database (0.34.0). The texts are English message keys: the API's translator puts them into the reader's language.</summary>
public static class Kits
{
    public const string NeedsParts = "A kit needs at least one part inside it.";
    public const string HoldsItself = "A kit can't hold itself.";
    public const string ListedTwice = "{0} is listed twice.";
    public const string QuantityPositive = "Quantity per kit must be positive.";
    public const string HoldsKit = "{0} is a kit: a kit can't hold another kit.";
    public const string HoldsSerial = "{0} is serial-tracked: a kit can't hold it.";
    public const string HoldsShelf = "{0} is a shelf-life item: a kit can't hold it.";
    public const string KitFlags = "A kit can't be serial-tracked or a shelf-life item.";
    public const string InsideKit = "{0} is inside kit {1}: take it out of the kit first.";
    public const string InStock = "{0} has assembled kits in stock: break them first.";

    /// <summary>The first problem with this kit definition, or null.</summary>
    public static string? Problem(Part kit, IReadOnlyList<(Part Part, decimal QuantityPerKit)> components)
    {
        if (components.Count == 0) return NeedsParts;
        if (kit.IsSerialTracked || kit.IsShelfItem) return KitFlags;
        var seen = new HashSet<Guid>();
        foreach (var (part, quantity) in components)
        {
            if (part.Id == kit.Id) return HoldsItself;
            if (!seen.Add(part.Id)) return Format(ListedTwice, part.PartNumber);
            if (quantity <= 0) return QuantityPositive;
            if (part.IsKit) return Format(HoldsKit, part.PartNumber);
            if (part.IsSerialTracked) return Format(HoldsSerial, part.PartNumber);
            if (part.IsShelfItem) return Format(HoldsShelf, part.PartNumber);
        }
        return null;
    }

    public static string Format(string message, params object[] values) => string.Format(System.Globalization.CultureInfo.InvariantCulture, message, values);
}
