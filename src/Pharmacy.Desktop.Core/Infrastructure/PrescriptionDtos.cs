namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record PrescriptionDto(Guid Id, string PrescriptionNumber, Guid? CustomerId, string? CustomerName,
    string PatientName, string PrescriberName, string? PrescriberLicense, DateOnly IssueDate, DateOnly ValidUntil,
    string Status, int RefillsAllowed, int RefillsUsed, int ItemCount, int ItemsComplete, DateTimeOffset CreatedAt)
{
    public bool IsDispensable => Status is "PENDING" or "VALIDATED";

    public string Progress => ItemsComplete + "/" + ItemCount;

    public string Refills => RefillsUsed + "/" + RefillsAllowed;

    public string CustomerLabel => string.IsNullOrWhiteSpace(CustomerName) ? "—" : CustomerName!;

}

public sealed record PrescriptionItemDto(Guid Id, Guid MedicineId, string Sku, string NameAr, string NameEn,
    string ControlledClass, bool RequiresPrescription, decimal? PrescribedQuantity, decimal DispensedQuantity,
    string? Instructions, string? Dose, string? Frequency, string? Duration, decimal OnHand)
{
    public string MedicineName => string.IsNullOrWhiteSpace(NameEn) ? NameAr : NameEn;

    public decimal Remaining => Math.Max(0m, (PrescribedQuantity ?? 0m) - DispensedQuantity);

    public bool IsControlled => !string.Equals(ControlledClass, "NONE", StringComparison.OrdinalIgnoreCase);

    public string ClassLabel => IsControlled ? ControlledClass : "—";
}

public sealed record PrescriptionDetailDto(PrescriptionDto Header, IReadOnlyList<PrescriptionItemDto> Items);

public sealed record PrescriptionItemWrite(Guid MedicineId, decimal PrescribedQuantity, string? Instructions,
    string? Dose, string? Frequency, string? Duration);

public sealed record PrescriptionWrite(Guid? CustomerId, string PatientName, string PrescriberName,
    string? PrescriberLicense, DateOnly IssueDate, DateOnly ValidUntil, int RefillsAllowed,
    IReadOnlyList<PrescriptionItemWrite> Items);

public sealed record ControlledRegisterEntryDto(Guid Id, long RegisterSeq, DateTimeOffset DispensedAt,
    string ControlledClass, decimal QuantityDispensed, string Sku, string MedicineNameAr, string MedicineNameEn,
    string BatchNumber, string PatientName, string PrescriberName, string? PrescriberLicense, string PharmacistName,
    string PrescriptionNumber, string InvoiceNumber)
{
    public string MedicineName => string.IsNullOrWhiteSpace(MedicineNameEn) ? MedicineNameAr : MedicineNameEn;

    public string LicenseLabel => string.IsNullOrWhiteSpace(PrescriberLicense) ? "—" : PrescriberLicense!;
}

/// <summary>One cart line as the pre-check reads it: a medicine and the units about to be sold.</summary>
public sealed record PrescriptionCartLineInput(Guid MedicineId, decimal Quantity);

/// <summary>The answer of the pre-check: the cart fits the prescription, with the patient it is for.</summary>
public sealed record PrescriptionCheckDto(bool Ok, Guid PrescriptionId, string? PatientName, string? Status);
