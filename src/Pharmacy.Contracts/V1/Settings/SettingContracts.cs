namespace Pharmacy.Contracts.V1.Settings;

public sealed record SettingDto(
    string Key,
    Guid? BranchId,
    string ValueJson,
    string? Description,
    int RowVersion,
    DateTimeOffset UpdatedAt);

public sealed record UpdateSettingRequest(string ValueJson, int RowVersion);
