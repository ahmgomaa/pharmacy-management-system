namespace Pharmacy.Desktop.Core.Modules.BasicData;

public sealed record CompanyDto(Guid Id, string Name, string? NameAr, string? Country, bool IsActive, int RowVersion,
    int ProductCount);

public sealed record CompanyProductDto(Guid Id, string Sku, string NameEn, string NameAr, bool IsActive,
    decimal SellingPrice);

public sealed record CompanyWrite(Guid? Id, string Name, string? NameAr, string? Country, bool IsActive,
    int? RowVersion);

public sealed record CategoryDto(Guid Id, string NameEn, string? NameAr, Guid? ParentId, string? ParentName,
    bool IsActive, int RowVersion, int ProductCount);

public sealed record CategoryWrite(Guid? Id, string NameEn, string? NameAr, Guid? ParentId, bool IsActive,
    int? RowVersion);

public sealed record StorageLocationDto(Guid Id, string LocationCode, string? Zone, string? Cabinet, string? Shelf,
    string? Bin, string? Description, bool IsActive, int RowVersion, int ProductCount);

public sealed record StorageLocationWrite(Guid? Id, string LocationCode, string? Zone, string? Cabinet,
    string? Shelf, string? Bin, string? Description, bool IsActive, int? RowVersion);

public sealed record DoctorDto(Guid Id, string FullName, string? Clinic, string? Phone, string? License,
    bool IsActive, int RowVersion, int PrescriptionCount);

public sealed record DoctorWrite(Guid? Id, string FullName, string? Clinic, string? Phone, string? License,
    bool IsActive, int? RowVersion);

public sealed record DoctorPrescriptionDto(Guid Id, string PrescriptionNumber, string PatientName, DateOnly IssueDate,
    string Status);

public sealed record CourierDto(Guid Id, string FullName, string Phone, bool IsActive, int RowVersion,
    int DeliveryCount);

public sealed record CourierWrite(Guid? Id, string FullName, string? Phone, bool IsActive, int? RowVersion);

public sealed record PaymentAccountDto(Guid Id, string Name, string Kind, string? AccountNumber, string? HolderName,
    bool IsActive, int RowVersion);

public sealed record PaymentAccountWrite(Guid? Id, string Name, string Kind, string? AccountNumber,
    string? HolderName, bool IsActive, int? RowVersion);
