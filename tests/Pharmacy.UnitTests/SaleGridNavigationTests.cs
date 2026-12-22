using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

public sealed class SaleGridNavigationTests
{
    [Fact]
    public void Tab_walks_code_to_unit_to_quantity()
    {
        Assert.Equal((3, 1), SaleGridNavigation.Next(3, 0, 14, 8, false));
        Assert.Equal((3, 2), SaleGridNavigation.Next(3, 1, 14, 8, false));
    }

    [Fact]
    public void Tab_from_the_last_cell_of_a_row_moves_to_the_next_rows_code()
    {
        Assert.Equal((4, 0), SaleGridNavigation.Next(3, 7, 14, 8, false));
    }

    [Fact]
    public void Tab_at_the_last_cell_of_the_last_row_stays_in_the_grid()
    {
        Assert.Equal((13, 7), SaleGridNavigation.Next(13, 7, 14, 8, false));
    }

    [Fact]
    public void Shift_tab_walks_back_to_the_previous_row()
    {
        Assert.Equal((2, 7), SaleGridNavigation.Next(3, 0, 14, 8, true));
        Assert.Equal((3, 1), SaleGridNavigation.Next(3, 2, 14, 8, true));
        Assert.Equal((0, 0), SaleGridNavigation.Next(0, 0, 14, 8, true));
    }

    [Theory]
    [InlineData(0, true, "8412345678901", true)]
    [InlineData(0, false, "8412345678901", false)]
    [InlineData(1, true, "8412345678901", false)]
    [InlineData(0, true, "  ", false)]
    public void Tab_out_of_the_code_cell_loads_an_unloaded_code(int column, bool empty, string code, bool expected)
    {
        Assert.Equal(expected, SaleGridNavigation.CommitsCodeOnTab(column, empty, code));
    }
}
