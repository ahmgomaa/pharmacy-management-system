namespace Pharmacy.Desktop.Core.Infrastructure;

public interface IMedicinesGateway
{
    Task<ApiResult<MedicinePage>> GetPageAsync(string? query, int page, int pageSize, CancellationToken cancellationToken);
}
