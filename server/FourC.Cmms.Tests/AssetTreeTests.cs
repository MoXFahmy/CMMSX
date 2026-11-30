using FourC.Cmms.Api.Features;

namespace FourC.Cmms.Tests;

/// <summary>0.29.5: the order of the asset picker, no database needed.</summary>
public class AssetTreeTests
{
    private static (Guid Id, string Number, Guid? ParentId) A(Guid id, string number, Guid? parent = null) => (id, number, parent);

    [Fact]
    public void Order_puts_components_under_their_parent_by_number()
    {
        Guid l1 = Guid.NewGuid(), g1 = Guid.NewGuid(), m1 = Guid.NewGuid(), l2 = Guid.NewGuid();
        var order = AssetTree.Order([A(l2, "L2"), A(m1, "M1", g1), A(g1, "G1", l1), A(l1, "L1")]);
        Assert.Equal([(l1, 0), (g1, 1), (m1, 2), (l2, 0)], order);
    }

    [Fact]
    public void A_component_whose_parent_is_missing_is_a_root()
    {
        Guid orphan = Guid.NewGuid(), other = Guid.NewGuid();
        var order = AssetTree.Order([A(other, "B"), A(orphan, "A", Guid.NewGuid())]);
        Assert.Equal([(orphan, 0), (other, 0)], order);
    }
}
