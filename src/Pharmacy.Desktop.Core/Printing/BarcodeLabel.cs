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
    string Phone = "");
