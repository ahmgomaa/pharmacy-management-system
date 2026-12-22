namespace Pharmacy.Desktop.Core.Modules.Sales;

/// <summary>
/// Where Tab takes the cursor in the sale entry grid: code -> unit -> quantity -> the next row's code,
/// and back the same way with Shift+Tab. Kept out of the view so the path can be tested.
/// </summary>
public static class SaleGridNavigation
{
    public static (int Row, int Column) Next(int rowIndex, int columnIndex, int rowCount, int columnCount, bool backwards)
    {
        if (rowCount <= 0 || columnCount <= 0)
        {
            return (rowIndex, columnIndex);
        }

        if (!backwards)
        {
            if (columnIndex + 1 < columnCount)
            {
                return (rowIndex, columnIndex + 1);
            }

            return rowIndex + 1 < rowCount ? (rowIndex + 1, 0) : (rowIndex, columnIndex);
        }

        if (columnIndex > 0)
        {
            return (rowIndex, columnIndex - 1);
        }

        return rowIndex > 0 ? (rowIndex - 1, columnCount - 1) : (rowIndex, columnIndex);
    }

    /// <summary>Tab out of the code cell of an empty row loads that code into the row before moving on.</summary>
    public static bool CommitsCodeOnTab(int columnIndex, bool rowIsEmpty, string? code) =>
        columnIndex == 0 && rowIsEmpty && !string.IsNullOrWhiteSpace(code);
}
