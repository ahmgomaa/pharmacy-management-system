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

    /// <summary>The registers this fake holds, kept in memory the way the real store keeps them in a table.</summary>
    private readonly List<RegisterDto> _registers =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "POS-1", "Counter 1", true, 1,
            "Main Till Drawer", null, null)
    ];

    public Task<ApiResult<IReadOnlyList<RegisterDto>>> GetRegistersAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<RegisterDto>>.Ok(_registers.ToList(), 200));

    public Task<ApiResult<RegisterDto>> CreateRegisterAsync(string registerCode, string registerName,
        CancellationToken cancellationToken)
    {
        var code = registerCode.Trim();
        if (code.Length == 0 || registerName.Trim().Length == 0)
        {
            return Task.FromResult(ApiResult<RegisterDto>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "A register needs a code and a name.", null), 400));
        }

        if (_registers.Any(register => string.Equals(register.RegisterCode, code, StringComparison.OrdinalIgnoreCase)))
        {
            return Task.FromResult(ApiResult<RegisterDto>.Fail(
                new ApiErrorBody("DUPLICATE_REGISTER", "A register with this code or name already exists in this branch.",
                    null), 409));
        }

        var created = new RegisterDto(Guid.NewGuid(), code, registerName.Trim(), true, 1,
            registerName.Trim() + " Drawer", null, null);
        _registers.Add(created);
        return Task.FromResult(ApiResult<RegisterDto>.Ok(created, 201));
    }

    public Task<ApiResult<RegisterDto>> UpdateRegisterAsync(Guid id, string registerName, bool isActive,
        int rowVersion, CancellationToken cancellationToken)
    {
        var existing = _registers.FirstOrDefault(register => register.Id == id);
        if (existing is null)
        {
            return Task.FromResult(ApiResult<RegisterDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No register exists with this identifier.", null), 404));
        }

        if (!isActive && existing.HasOpenShift)
        {
            return Task.FromResult(ApiResult<RegisterDto>.Fail(
                new ApiErrorBody("REGISTER_IN_SHIFT",
                    "This register has an open shift. Close the shift before turning the register off.", null), 409));
        }

        var updated = existing with { RegisterName = registerName.Trim(), IsActive = isActive, RowVersion = rowVersion + 1 };
        _registers[_registers.IndexOf(existing)] = updated;
        return Task.FromResult(ApiResult<RegisterDto>.Ok(updated, 200));
    }
}
