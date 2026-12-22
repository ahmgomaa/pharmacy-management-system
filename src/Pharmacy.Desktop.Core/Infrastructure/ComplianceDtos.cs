namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record TaxDocumentDto(Guid Id, string DocumentType, Guid InternalReferenceId, string? ExternalUuid,
    string Status, string? ErrorMessage, DateTimeOffset? SubmittedAt, DateTimeOffset LastUpdated,
    string? InvoiceNumber, decimal? TotalAmount, string? CustomerName)
{
    public bool IsRetryable => Status is "REJECTED" or "INVALID" or "SUBMITTED" or "CANCELLED";

    public string Reference => string.IsNullOrWhiteSpace(InvoiceNumber)
        ? InternalReferenceId.ToString()[..8]
        : InvoiceNumber!;

    public string Error => string.IsNullOrWhiteSpace(ErrorMessage) ? "—" : ErrorMessage!;

    public string Submitted => SubmittedAt is { } at ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";

    public string Customer => string.IsNullOrWhiteSpace(CustomerName) ? "—" : CustomerName!;
}

public sealed record TaxSettingsDto(string TaxpayerRegistration, string Environment, IReadOnlyList<string> Environments,
    bool Ready)
{
    public bool IsProduction => string.Equals(Environment, "PRODUCTION", StringComparison.OrdinalIgnoreCase);
}

public sealed record TraceabilityEventDto(Guid Id, string EventType, DateTimeOffset EventTime, string SubmittedStatus,
    string? LocationReference, Guid BatchId, string BatchNumber, string BatchStatus, string Sku,
    string MedicineNameAr, string MedicineNameEn, string? SerialNumber)
{
    public bool IsRetryable => SubmittedStatus is "REJECTED" or "SUBMITTED";

    public bool BatchBlocked => BatchStatus is "QUARANTINED" or "RECALLED";

    public string MedicineName => string.IsNullOrWhiteSpace(MedicineNameEn) ? MedicineNameAr : MedicineNameEn;

    public string Serial => string.IsNullOrWhiteSpace(SerialNumber) ? "—" : SerialNumber!;

    public string When => EventTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
