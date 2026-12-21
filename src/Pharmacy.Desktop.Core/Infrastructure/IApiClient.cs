namespace Pharmacy.Desktop.Core.Infrastructure;

public interface IApiClient : IMedicinesGateway
{
    Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password, CancellationToken cancellationToken);
    Task<bool> IsHealthyAsync(CancellationToken cancellationToken);
}
