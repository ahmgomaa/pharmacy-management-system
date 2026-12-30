namespace Pharmacy.Desktop.Core.Modules.Admin;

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

/// <summary>
/// One register on the administration screen: the code the till prints on an invoice, the name the pharmacy
/// calls the counter, the drawer its shift is opened against, and whether a shift is open on it right now.
/// </summary>
public sealed record RegisterDto(
    Guid Id,
    string RegisterCode,
    string RegisterName,
    bool IsActive,
    int RowVersion,
    string? DrawerName,
    string? OpenShiftStatus,
    string? OpenedByName)
{
    public bool HasOpenShift => OpenShiftStatus is not null;
}
