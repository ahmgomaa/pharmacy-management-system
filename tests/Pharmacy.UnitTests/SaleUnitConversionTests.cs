using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

public sealed class SaleUnitConversionTests
{
    private static SaleLineItem Line() =>
        new(Guid.NewGuid(), "صنف", "Item", Guid.NewGuid(), "B1", new DateOnly(2027, 1, 1), 1m, 2m, 240)
        {
            OnHand = 480
        };

    private static readonly SaleUnitOption Piece = new(Guid.Parse("11111111-1111-1111-1111-111111111101"), "Piece", 1m, true);
    private static readonly SaleUnitOption Strip = new(Guid.Parse("11111111-1111-1111-1111-111111111102"), "Strip", 10m, false);
    private static readonly SaleUnitOption Box = new(Guid.Parse("11111111-1111-1111-1111-111111111103"), "Box", 240m, false);

    [Fact]
    public void Switching_to_a_box_keeps_the_physical_amount_and_prices_the_box()
    {
        var line = Line();
        line.SetUnits([Piece, Strip, Box]);
        line.Units = 24m;

        line.SelectedUnit = Box;

        Assert.Equal(0.1m, line.Units);
        Assert.Equal(240m, line.UnitPrice);
        Assert.Equal("Box", line.UnitLabel);
        Assert.Equal(24m, line.LineTotal);
    }

    [Fact]
    public void Switching_to_a_strip_divides_the_quantity_and_multiplies_the_price()
    {
        var line = Line();
        line.SetUnits([Piece, Strip, Box]);
        line.Units = 20m;

        line.SelectedUnit = Strip;

        Assert.Equal(2m, line.Units);
        Assert.Equal(10m, line.UnitPrice);
        Assert.Equal(20m, line.LineTotal);
    }

    [Fact]
    public void The_balance_reads_in_pieces_whatever_unit_the_line_is_sold_in()
    {
        var line = Line();
        line.SetUnits([Piece, Strip, Box]);

        Assert.Equal("480", line.BalanceLabel);

        line.SelectedUnit = Box;
        Assert.Equal("480", line.BalanceLabel);

        line.SelectedUnit = Strip;
        Assert.Equal("480", line.BalanceLabel);
    }

    [Fact]
    public void A_piece_sale_keeps_the_base_price_and_the_partial_box()
    {
        var line = Line();
        line.SetUnits([Piece, Strip, Box]);
        line.Units = 4m;

        Assert.Equal(1m, line.UnitPrice);
        Assert.Equal(4m, line.LineTotal);
        Assert.Equal("480", line.BalanceLabel);
    }
}
