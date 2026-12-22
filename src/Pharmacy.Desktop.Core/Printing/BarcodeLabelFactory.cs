using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Printing;

/// <summary>Turns what the API knows about an item into the three things a label says.</summary>
public static class BarcodeLabelFactory
{
    public static BarcodeLabel From(LabelProductDto product, Loc loc, string? expireDate = null,
        string? phone = null)
    {
        var name = loc.IsRightToLeft ? product.NameAr : product.NameEn;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = product.NameEn;
        }

        return new BarcodeLabel(
            product.ProductId,
            product.Sku,
            (name ?? string.Empty).Trim(),
            product.SellingPrice,
            (product.Barcode ?? string.Empty).Trim(),
            loc.FormatMoney(product.SellingPrice),
            loc["receipt.header"],
            BarcodeLabelLayout.MonthAndYear(expireDate),
            phone ?? string.Empty,
            product.InternalCode ?? string.Empty);
    }
}
