namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>The answer to a retry: the message is back in the queue.</summary>
public sealed record IntegrationRetryDto(Guid Id, string Status);

/// <summary>One account on the administration screen.</summary>
public sealed record AdminUserDto(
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
    IReadOnlyList<string> Roles);

public sealed record AdminUserPage(IReadOnlyList<AdminUserDto> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling((double)TotalCount / PageSize);
}

public sealed record AdminRoleDto(Guid Id, string Name, string? Description, bool IsReadOnly, IReadOnlyList<string> Permissions);

public sealed record AdminPermissionDto(Guid Id, string Code, string Module, string? Description);

public sealed record RoleCatalogDto(IReadOnlyList<AdminRoleDto> Roles, IReadOnlyList<AdminPermissionDto> Permissions);

/// <summary>A system setting with the row version the update has to carry back.</summary>
public sealed record SystemSettingDto(
    string Key,
    Guid? BranchId,
    string ValueJson,
    string? Description,
    int RowVersion,
    DateTimeOffset UpdatedAt);
