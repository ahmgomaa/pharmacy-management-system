namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>An item as it comes back for a label: its name, its price and the barcode that goes on the bars.</summary>
public sealed record LabelProductDto(
    Guid ProductId,
    string Sku,
    string NameEn,
    string NameAr,
    decimal SellingPrice,
    string Barcode,
    string BarcodeType,
    bool IsNew,
    string InternalCode = "");
