namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record CustomerDto(Guid Id, string CustomerCode, string FullName, string? Phone, string? Address,
    decimal CreditLimit, bool IsActive, int RowVersion, bool IsBlacklisted = false);

public sealed record CustomerWrite(Guid? Id, string? CustomerCode, string FullName, string? Phone, string? Address,
    decimal CreditLimit, bool IsActive, int? RowVersion);
