namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record PatientSummaryDto(string Key, string Name, Guid? CustomerId, string? Phone, string? CustomerCode,
    int PrescriptionCount, DateOnly? LastPrescription, string? Note)
{
    public string LastSeen => LastPrescription is { } date ? date.ToString("yyyy-MM-dd") : "—";

    public string Detail => string.IsNullOrWhiteSpace(Phone)
        ? CustomerCode ?? string.Empty
        : CustomerCode is null ? Phone! : CustomerCode + " · " + Phone;

    /// <summary>The shell's combo box shows the item itself, so the name is what it reads.</summary>
    public override string ToString() => Name;
}

public sealed record PatientDetailDto(string Key, string? Name, Guid? CustomerId, string? Phone, string? CustomerCode,
    string? Address, int PrescriptionCount, DateOnly? LastPrescription, string? Note)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Key : Name!;

    public string PhoneLabel => string.IsNullOrWhiteSpace(Phone) ? "—" : Phone!;

    public string CodeLabel => string.IsNullOrWhiteSpace(CustomerCode) ? "—" : CustomerCode!;

    public string AddressLabel => string.IsNullOrWhiteSpace(Address) ? "—" : Address!;
}

public sealed record PatientPrescriptionDto(Guid Id, string PrescriptionNumber, DateOnly IssueDate, DateOnly ValidUntil,
    string Status, string PrescriberName, string? PrescriberLicense, int RefillsAllowed, int RefillsUsed, int ItemCount)
{
    public string Refills => RefillsUsed + "/" + RefillsAllowed;
}

public sealed record PatientDispensedDto(Guid SaleId, string InvoiceNumber, DateTimeOffset SaleDate,
    string PrescriptionNumber, string Sku, string NameAr, string NameEn, decimal Quantity, decimal LineTotal,
    string PrescriberName)
{
    public string MedicineName => string.IsNullOrWhiteSpace(NameEn) ? NameAr : NameEn;

    public string DispensedOn => SaleDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

public sealed record PatientControlledDto(Guid Id, long RegisterSeq, DateTimeOffset DispensedAt, string ControlledClass,
    decimal QuantityDispensed, string NameAr, string NameEn, string BatchNumber, string PrescriptionNumber,
    string PharmacistName)
{
    public string MedicineName => string.IsNullOrWhiteSpace(NameEn) ? NameAr : NameEn;

    public string DispensedOn => DispensedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

public sealed record PatientCardDto(PatientDetailDto Patient, IReadOnlyList<PatientPrescriptionDto> Prescriptions,
    IReadOnlyList<PatientDispensedDto> Dispensed, IReadOnlyList<PatientControlledDto> Controlled);
