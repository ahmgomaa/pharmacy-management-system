using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The administration screen's three lists - accounts, roles with their permissions, and the system settings -
/// read from the terminal's own tables. The screen that holds them is where a pharmacy changes who may do what,
/// and it was asking a server for the very tables it was editing.
///
/// The permissions the controllers carried are asked of the roles table here, with the codes those controllers
/// used: users.manage for the account list and the role catalogue, settings.manage for the settings.
/// </summary>
public sealed class SqlAdminStore(Func<PmsDbContext>? contextFactory, SessionContext session) : IAdminStore
{
    public string? UnavailableReason { get; private set; }

    /// <summary>What the screen says when this terminal cannot reach its own database.</summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    private sealed record UserRow(Guid Id, string Username, string FullName, string? Phone, string? LicenseNumber,
        bool IsActive, bool MustChangePassword, DateTimeOffset? LockedUntil, DateTimeOffset? LastLoginAt,
        int RowVersion, string[]? Roles);

    private sealed record RoleRow(Guid Id, string Name, string? Description, bool IsReadOnly, string[]? Permissions);

    private sealed record PermissionRow(Guid Id, string Code, string Module, string? Description);

    private sealed record SettingRow(string Key, Guid? BranchId, string ValueJson, string? Description, int RowVersion,
        DateTimeOffset UpdatedAt);


    public async Task<ApiResult<AdminUserPage>> GetUsersAsync(string? query, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.UserId is not { } userId)
        {
            UnavailableReason = contextFactory is null
                ? "no database connection is configured on this terminal"
                : "no user is signed in on this terminal";
            return Unreachable<AdminUserPage>();
        }

        try
        {
            await using var database = contextFactory();
            if (!await InProcessPermissions.HasAsync(database, userId, "users.manage", cancellationToken))
            {
                return ApiResult<AdminUserPage>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the users.manage permission.", null), 403);
            }

            var wanted = Math.Max(1, page);
            var take = Math.Clamp(pageSize, 1, 200);
            var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();

            var total = await database.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM users u
                WHERE u.deleted_at IS NULL
                  AND (CAST({term} AS text) IS NULL
                       OR u.username ILIKE '%' || CAST({term} AS text) || '%'
                       OR u.full_name ILIKE '%' || CAST({term} AS text) || '%')
                """).SingleAsync(cancellationToken);

            var rows = await database.Database.SqlQuery<UserRow>($"""
                SELECT u.id AS "Id", u.username AS "Username", u.full_name AS "FullName", u.phone AS "Phone",
                       u.license_number AS "LicenseNumber", u.is_active AS "IsActive",
                       u.must_change_password AS "MustChangePassword", u.locked_until AS "LockedUntil",
                       u.last_login_at AS "LastLoginAt", u.row_version AS "RowVersion",
                       coalesce((SELECT array_agg(r.name ORDER BY r.name)
                                 FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                                 WHERE ur.user_id = u.id), ARRAY[]::varchar[]) AS "Roles"
                FROM users u
                WHERE u.deleted_at IS NULL
                  AND (CAST({term} AS text) IS NULL
                       OR u.username ILIKE '%' || CAST({term} AS text) || '%'
                       OR u.full_name ILIKE '%' || CAST({term} AS text) || '%')
                ORDER BY u.username
                LIMIT {take} OFFSET {(wanted - 1) * take}
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<AdminUserPage>.Ok(new AdminUserPage(rows
                .Select(row => new AdminUserDto(row.Id, row.Username, row.FullName, row.Phone, row.LicenseNumber,
                    row.IsActive, row.MustChangePassword, row.LockedUntil, row.LastLoginAt, row.RowVersion,
                    row.Roles ?? []))
                .ToList(), wanted, take, total), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<AdminUserPage>();
        }
    }

    public async Task<ApiResult<RoleCatalogDto>> GetRolesAsync(CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.UserId is not { } userId)
        {
            UnavailableReason = contextFactory is null
                ? "no database connection is configured on this terminal"
                : "no user is signed in on this terminal";
            return Unreachable<RoleCatalogDto>();
        }

        try
        {
            await using var database = contextFactory();
            if (!await InProcessPermissions.HasAsync(database, userId, "users.manage", cancellationToken))
            {
                return ApiResult<RoleCatalogDto>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the users.manage permission.", null), 403);
            }

            var roles = await database.Database.SqlQuery<RoleRow>($"""
                SELECT r.id AS "Id", r.name AS "Name", r.description AS "Description", r.is_read_only AS "IsReadOnly",
                       coalesce((SELECT array_agg(p.code ORDER BY p.code)
                                 FROM role_permissions rp JOIN permissions p ON p.id = rp.permission_id
                                 WHERE rp.role_id = r.id), ARRAY[]::varchar[]) AS "Permissions"
                FROM roles r
                ORDER BY r.name
                """).ToListAsync(cancellationToken);

            var permissions = await database.Database.SqlQuery<PermissionRow>($"""
                SELECT p.id AS "Id", p.code AS "Code", p.module AS "Module", p.description AS "Description"
                FROM permissions p
                ORDER BY p.module, p.code
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<RoleCatalogDto>.Ok(new RoleCatalogDto(
                roles.Select(row => new AdminRoleDto(row.Id, row.Name, row.Description, row.IsReadOnly,
                    row.Permissions ?? [])).ToList(),
                permissions.Select(row => new AdminPermissionDto(row.Id, row.Code, row.Module, row.Description))
                    .ToList()), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<RoleCatalogDto>();
        }
    }

    public async Task<ApiResult<IReadOnlyList<SystemSettingDto>>> GetSettingsAsync(CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.UserId is not { } userId)
        {
            UnavailableReason = contextFactory is null
                ? "no database connection is configured on this terminal"
                : "no user is signed in on this terminal";
            return Unreachable<IReadOnlyList<SystemSettingDto>>();
        }

        try
        {
            await using var database = contextFactory();
            if (!await InProcessPermissions.HasAsync(database, userId, "settings.manage", cancellationToken))
            {
                return ApiResult<IReadOnlyList<SystemSettingDto>>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the settings.manage permission.", null), 403);
            }

            var rows = await database.Database.SqlQuery<SettingRow>($"""
                SELECT s.setting_key AS "Key", s.branch_id AS "BranchId", s.setting_value AS "ValueJson",
                       s.description AS "Description", s.row_version AS "RowVersion", s.updated_at AS "UpdatedAt"
                FROM system_settings s
                ORDER BY s.setting_key
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<SystemSettingDto>>.Ok(rows
                .Select(row => new SystemSettingDto(row.Key, row.BranchId, row.ValueJson, row.Description,
                    row.RowVersion, row.UpdatedAt))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<IReadOnlyList<SystemSettingDto>>();
        }
    }

    public async Task<ApiResult<IReadOnlyList<RegisterDto>>> GetRegistersAsync(CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.UserId is not { } userId || session.BranchId is not { } branchId)
        {
            UnavailableReason = contextFactory is null
                ? "no database connection is configured on this terminal"
                : "no user or branch is signed in on this terminal";
            return Unreachable<IReadOnlyList<RegisterDto>>();
        }

        try
        {
            await using var database = contextFactory();
            if (!await InProcessPermissions.HasAsync(database, userId, "settings.manage", cancellationToken))
            {
                return ApiResult<IReadOnlyList<RegisterDto>>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the settings.manage permission.", null), 403);
            }

            var rows = await new EfRegisterRepository(database).ListAsync(branchId, cancellationToken);
            UnavailableReason = null;
            return ApiResult<IReadOnlyList<RegisterDto>>.Ok(rows.Select(Map).ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<IReadOnlyList<RegisterDto>>();
        }
    }

    public async Task<ApiResult<RegisterDto>> CreateRegisterAsync(string registerCode, string registerName,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.UserId is not { } userId || session.BranchId is not { } branchId)
        {
            UnavailableReason = contextFactory is null
                ? "no database connection is configured on this terminal"
                : "no user or branch is signed in on this terminal";
            return Unreachable<RegisterDto>();
        }

        try
        {
            await using var database = contextFactory();
            if (!await InProcessPermissions.HasAsync(database, userId, "settings.manage", cancellationToken))
            {
                return ApiResult<RegisterDto>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the settings.manage permission.", null), 403);
            }

            var result = await new EfRegisterRepository(database).CreateAsync(branchId, registerCode, registerName,
                cancellationToken);
            UnavailableReason = result.Success ? null : result.ErrorMessage;
            return result is { Success: true, Register: { } created }
                ? ApiResult<RegisterDto>.Ok(Map(created), 201)
                : ApiResult<RegisterDto>.Fail(
                    new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST",
                        result.ErrorMessage ?? "The register could not be saved.", null), result.StatusCode);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<RegisterDto>();
        }
    }

    public async Task<ApiResult<RegisterDto>> UpdateRegisterAsync(Guid id, string registerName, bool isActive,
        int rowVersion, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.UserId is not { } userId || session.BranchId is not { } branchId)
        {
            UnavailableReason = contextFactory is null
                ? "no database connection is configured on this terminal"
                : "no user or branch is signed in on this terminal";
            return Unreachable<RegisterDto>();
        }

        try
        {
            await using var database = contextFactory();
            if (!await InProcessPermissions.HasAsync(database, userId, "settings.manage", cancellationToken))
            {
                return ApiResult<RegisterDto>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the settings.manage permission.", null), 403);
            }

            var result = await new EfRegisterRepository(database).UpdateAsync(branchId, id, registerName, isActive,
                rowVersion, cancellationToken);
            UnavailableReason = result.Success ? null : result.ErrorMessage;
            return result is { Success: true, Register: { } updated }
                ? ApiResult<RegisterDto>.Ok(Map(updated), 200)
                : ApiResult<RegisterDto>.Fail(
                    new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST",
                        result.ErrorMessage ?? "The register could not be saved.", null), result.StatusCode);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<RegisterDto>();
        }
    }

    private static RegisterDto Map(RegisterRow row) =>
        new(row.Id, row.RegisterCode, row.RegisterName, row.IsActive, row.RowVersion, row.DrawerName,
            row.OpenShiftStatus, row.OpenedByName);
}
