using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.UnitTests;

/// <summary>
/// The demo client behind the administration screen, served the way the real store serves it: the screen reads a
/// store, so the tests give it one over the same demo accounts and settings. A call this fake cannot answer throws
/// rather than answering empty - an empty account list would look like a pharmacy with nobody in it.
/// </summary>
internal sealed class DemoAdminStore(DemoApiClient client) : IAdminStore
{
    public async Task<ApiResult<AdminUserPage>> GetUsersAsync(string? query, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        var result = await client.GetUsersAsync(query, page, pageSize, cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the account list: " + result.Error?.Message)
            : result;
    }

    public async Task<ApiResult<RoleCatalogDto>> GetRolesAsync(CancellationToken cancellationToken)
    {
        var result = await client.GetRolesAsync(cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the role catalogue: " + result.Error?.Message)
            : result;
    }

    public async Task<ApiResult<IReadOnlyList<SystemSettingDto>>> GetSettingsAsync(
        CancellationToken cancellationToken)
    {
        var result = await client.GetSettingsAsync(cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the settings: " + result.Error?.Message)
            : result;
    }
}
