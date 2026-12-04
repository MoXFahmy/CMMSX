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

/// <summary>A component part a short kit needs on the short-for-work list: what is needed, what the store can give, and what is still short.</summary>
public sealed record KitNeed(Guid PartId, string PartNumber, string PartName, string Unit, decimal Needed, decimal Available, decimal Short);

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
    public const string AssembleOne = "Assemble at least one kit.";
    public const string BreakOne = "Break at least one kit.";
    public const string NotAKit = "This part isn't a kit.";
    public const string ShortParts = "Not enough parts to assemble: {0}";
    public const string OnlyKits = "Only {0} kits in {1}.";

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

    /// <summary>
    /// What each part of a broken kit comes back at: the value of the kits going out, shared by average cost times quantity (by quantity alone
    /// when none of the parts has a cost), as a unit cost per part. Together the parts come back worth the kits' value (to rounding).
    /// </summary>
    public static IReadOnlyList<decimal> BreakUnitCosts(decimal kitValueOut, IReadOnlyList<(decimal AverageCost, decimal Quantity)> parts)
    {
        var weights = parts.Select(p => p.AverageCost * p.Quantity).ToList();
        if (weights.All(w => w == 0)) weights = parts.Select(p => p.Quantity).ToList();
        var total = weights.Sum();
        return parts.Select((p, i) => total == 0 || p.Quantity == 0 ? 0m : Math.Round(kitValueOut * weights[i] / total / p.Quantity, 4)).ToList();
    }

    public static string Format(string message, params object[] values) => string.Format(System.Globalization.CultureInfo.InvariantCulture, message, values);
}
