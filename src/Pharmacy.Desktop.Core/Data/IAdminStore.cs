using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The administration screen's lists, from the terminal's own tables. An interface so the screen can be driven in
/// a test without a server and without a database, and so the SQL lives in one place.
/// </summary>
public interface IAdminStore
{
    Task<ApiResult<AdminUserPage>> GetUsersAsync(string? query, int page, int pageSize,
        CancellationToken cancellationToken);

    Task<ApiResult<RoleCatalogDto>> GetRolesAsync(CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SystemSettingDto>>> GetSettingsAsync(CancellationToken cancellationToken);

    /// <summary>The branch's registers, each with the drawer its shift opens against.</summary>
    Task<ApiResult<IReadOnlyList<RegisterDto>>> GetRegistersAsync(CancellationToken cancellationToken);

    /// <summary>Adds a register and the drawer that belongs to it, in one write.</summary>
    Task<ApiResult<RegisterDto>> CreateRegisterAsync(string registerCode, string registerName,
        CancellationToken cancellationToken);

    /// <summary>Renames a register or turns it on or off. A register with an open shift cannot be turned off.</summary>
    Task<ApiResult<RegisterDto>> UpdateRegisterAsync(Guid id, string registerName, bool isActive, int rowVersion,
        CancellationToken cancellationToken);
}
