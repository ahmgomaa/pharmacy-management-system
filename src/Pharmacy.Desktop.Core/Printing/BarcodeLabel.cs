using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Printing;

/// <summary>One item's label: what is written on it and the code that goes on the bars.</summary>
public sealed record BarcodeLabel(
    Guid ProductId,
    string Sku,
    string Name,
    decimal Price,
    string Barcode,
    string PriceText,
    string CompanyName = "",
    string ExpireDate = "",
    string Phone = "",
    string InternalCode = "")
{
    /// <summary>The code as it is printed and carried by the bars; see <see cref="BarcodeFormats"/>.</summary>
    public string PrintedCode => BarcodeFormats.ForPrint(InternalCode.Length > 0 ? InternalCode : Barcode);
}
