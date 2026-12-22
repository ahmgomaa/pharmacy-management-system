using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Receiving;

namespace Pharmacy.UnitTests;

/// <summary>
/// A delivery arrives in boxes. The line carries the unit it was counted in, and the receipt carries base
/// pieces: three boxes of twenty is sixty pieces at a twentieth of the box cost each, not three pieces.
/// </summary>
public sealed class ReceivingUnitTests
{
    private static ReceivingLineItem Line() =>
        new(new MedicineDto(Guid.NewGuid(), "MED-0001", "صنف", "Item", null, null, null, 20, 100m, false, "NONE", true));

    [Fact]
    public void A_line_starts_on_the_pack_and_records_base_pieces()
    {
        var line = Line();
        line.SetUnits([
            new SaleUnit(Guid.NewGuid(), "Piece", "قطعة", 1m, true),
            new SaleUnit(Guid.NewGuid(), "Box", "علبة", 20m, false)
        ]);

        Assert.Equal("Box", line.SelectedUnit?.NameEn);

        line.Quantity = 3m;
        line.UnitCost = 40m;

        Assert.Equal(60m, line.BaseQuantity);
        Assert.Equal(2m, line.BaseUnitCost);
    }

    [Fact]
    public void Switching_to_pieces_leaves_the_typed_quantity_meaning_pieces()
    {
        var line = Line();
        line.SetUnits([
            new SaleUnit(Guid.NewGuid(), "Piece", "قطعة", 1m, true),
            new SaleUnit(Guid.NewGuid(), "Box", "علبة", 20m, false)
        ]);

        line.SelectedUnit = line.UnitOptions.First(unit => unit.NameEn == "Piece");
        line.Quantity = 3m;

        Assert.Equal(3m, line.BaseQuantity);
    }

    [Fact]
    public void A_catalogue_entry_with_no_units_still_offers_pieces()
    {
        Loc.Instance.SetLanguage(false);
        var line = Line();

        line.SetUnits([]);

        Assert.Single(line.UnitOptions);
        Assert.Equal("Piece", line.SelectedUnit?.NameEn);
        Assert.Equal(1m, line.SelectedUnit?.Conversion);
    }

    [Fact]
    public void A_line_with_no_units_yet_counts_pieces()
    {
        var line = Line();
        line.Quantity = 5m;

        Assert.Equal(5m, line.BaseQuantity);
    }
}
