namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// The editable half of a product: the catalogue row plus the flags and the row version the
/// server sends back, which the update route needs to refuse a stale edit.
/// </summary>
public sealed record ProductEditDto(
    Guid Id,
    string Sku,
    string NameEn,
    string NameAr,
    string? GenericName,
    string? DosageForm,
    int? UnitsPerPack,
    decimal SellingPrice,
    bool RequiresRx,
    string? ControlSchedule,
    bool IsActive,
    int RowVersion,
    string? PriceChangeReason = null,
    decimal? LastPrice = null,
    decimal? PreviousPrice = null,
    string? LastPriceReason = null,
    DateTimeOffset? LastPriceChangedAt = null,
    string? DefaultLocationCode = null);

public sealed record ProductWrite(
    Guid? Id,
    string Sku,
    string NameEn,
    string NameAr,
    string? GenericName,
    string? DosageForm,
    int? UnitsPerPack,
    decimal SellingPrice,
    bool RequiresRx,
    string? ControlSchedule,
    bool IsActive,
    int RowVersion,
    string? PriceChangeReason = null,
    string? DefaultLocationCode = null);

/// <summary>What the quarantine route answers: the batch, its new state and the quantity it took off the shelf.</summary>
public sealed record BatchQuarantineDto(Guid Id, string BatchNumber, string Status, decimal Quarantined, string? Reason);
