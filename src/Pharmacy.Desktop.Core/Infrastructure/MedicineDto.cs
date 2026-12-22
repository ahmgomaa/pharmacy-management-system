namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record MedicineDto(
    Guid Id,
    string Sku,
    string NameAr,
    string NameEn,
    string? GenericName,
    string? PharmaceuticalForm,
    string? Route,
    int? UnitsPerPack,
    decimal SellingPrice,
    bool PrescriptionRequired,
    string ControlledClass,
    bool IsActive,
    string? DefaultLocationCode = null);

public sealed record MedicinePage(IReadOnlyList<MedicineDto> Items, int Page, int PageSize, int TotalCount);
