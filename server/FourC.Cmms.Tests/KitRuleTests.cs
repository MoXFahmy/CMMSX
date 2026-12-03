using FourC.Cmms.Core.Inventory;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: what a kit may hold (no database).</summary>
public class KitRuleTests
{
    private static Part P(string no, bool kit = false, bool serial = false, bool shelf = false) =>
        new() { Id = Guid.NewGuid(), PartNumber = no, Name = no, UnitOfMeasure = "EA", IsKit = kit, IsSerialTracked = serial, IsShelfItem = shelf };

    private static string? Problem(Part kit, params (Part, decimal)[] lines) => Kits.Problem(kit, lines);

    [Fact]
    public void Valid_kit_has_no_problem() => Assert.Null(Problem(P("K"), (P("A"), 1), (P("B"), 2.5m)));

    [Fact]
    public void A_kit_needs_a_part() => Assert.Equal("A kit needs at least one part inside it.", Problem(P("K")));

    [Fact]
    public void A_kit_cannot_hold_itself()
    {
        var k = P("K");
        Assert.Equal("A kit can't hold itself.", Problem(k, (P("A"), 1), (k, 1)));
    }

    [Fact]
    public void A_part_cannot_be_listed_twice()
    {
        var a = P("A");
        Assert.Equal("A is listed twice.", Problem(P("K"), (a, 1), (a, 2)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Quantity_must_be_positive(int quantity) => Assert.Equal("Quantity per kit must be positive.", Problem(P("K"), (P("A"), quantity)));

    [Fact]
    public void A_kit_cannot_hold_a_kit() => Assert.Equal("KK is a kit: a kit can't hold another kit.", Problem(P("K"), (P("KK", kit: true), 1)));

    [Fact]
    public void A_kit_cannot_hold_a_serial_part() => Assert.Equal("S1 is serial-tracked: a kit can't hold it.", Problem(P("K"), (P("S1", serial: true), 1)));

    [Fact]
    public void A_kit_cannot_hold_a_shelf_life_part() => Assert.Equal("G1 is a shelf-life item: a kit can't hold it.", Problem(P("K"), (P("G1", shelf: true), 1)));

    [Fact]
    public void A_kit_cannot_be_serial_or_shelf_life()
    {
        Assert.Equal("A kit can't be serial-tracked or a shelf-life item.", Problem(P("K", serial: true), (P("A"), 1)));
        Assert.Equal("A kit can't be serial-tracked or a shelf-life item.", Problem(P("K", shelf: true), (P("A"), 1)));
    }
}
