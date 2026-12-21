namespace Pharmacy.Contracts.V1.Users;

public sealed record PermissionDto(Guid Id, string Code, string Module, string? Description);

public sealed record RoleDto(
    Guid Id,
    string Name,
    string? Description,
    bool IsReadOnly,
    IReadOnlyList<string> Permissions);

public sealed record UserSummaryDto(
    Guid Id,
    string Username,
    string FullName,
    string? Phone,
    string? LicenseNumber,
    bool IsActive,
    bool MustChangePassword,
    DateTimeOffset? LockedUntil,
    DateTimeOffset? LastLoginAt,
    int RowVersion,
    IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> BranchIds);

public sealed record CreateUserRequest(
    string Username,
    string FullName,
    string TemporaryPassword,
    string? Phone,
    string? LicenseNumber,
    IReadOnlyList<Guid> RoleIds,
    IReadOnlyList<Guid> BranchIds,
    Guid? DefaultBranchId);

public sealed record UpdateUserRequest(
    string FullName,
    string? Phone,
    string? LicenseNumber,
    bool IsActive,
    IReadOnlyList<Guid> RoleIds,
    IReadOnlyList<Guid> BranchIds,
    Guid? DefaultBranchId,
    int RowVersion);

public sealed record ResetPasswordRequest(string TemporaryPassword);
