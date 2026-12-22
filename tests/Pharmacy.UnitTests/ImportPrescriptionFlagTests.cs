using Pharmacy.Application.Import;

namespace Pharmacy.UnitTests;

/// <summary>
/// The item file's prescription column, read the several ways a spreadsheet says yes. Without it every item
/// imports as over-the-counter, and an antibiotic sells at the till because nobody could say otherwise.
/// </summary>
public sealed class ImportPrescriptionFlagTests
{
    private static ImportRow Row(string? value)
    {
        var header = ItemImportPreview.ReadHeader(["trade_name_en", "product_id", "price", "prescription_required"]);
        return new ImportRow(header, ["Item", "MED-0001", "10.00", value ?? string.Empty], 2);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData("yes")]
    [InlineData("Rx")]
    [InlineData("required")]
    public void A_row_that_says_yes_needs_a_prescription(string value) => Assert.True(Row(value).PrescriptionRequired);

    [Theory]
    [InlineData("0")]
    [InlineData("no")]
    [InlineData("")]
    [InlineData(null)]
    public void A_row_that_says_nothing_does_not(string? value) => Assert.False(Row(value).PrescriptionRequired);

    [Fact]
    public void A_file_with_no_such_column_imports_as_over_the_counter()
    {
        var header = ItemImportPreview.ReadHeader(["trade_name_en", "product_id", "price"]);
        var row = new ImportRow(header, ["Item", "MED-0001", "10.00"], 2);

        Assert.False(row.PrescriptionRequired);
    }
}
