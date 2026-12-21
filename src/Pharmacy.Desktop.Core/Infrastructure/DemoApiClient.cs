namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed class DemoApiClient : IApiClient
{
    private readonly DemoMedicinesGateway _medicines = new();

    public Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<LoginResponseDto>.Ok(
            new LoginResponseDto(
                "demo-token",
                DateTimeOffset.Now.AddHours(8),
                new UserDto(Guid.NewGuid(), username, "System Administrator"),
                ["users.manage", "medicines.view"],
                Guid.NewGuid(),
                false),
            200));

    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<ApiResult<MedicinePage>> GetPageAsync(string? query, int page, int pageSize, CancellationToken cancellationToken) =>
        _medicines.GetPageAsync(query, page, pageSize, cancellationToken);
}
