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
}
