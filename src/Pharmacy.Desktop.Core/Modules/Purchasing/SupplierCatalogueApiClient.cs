using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

public sealed class SupplierCatalogueApiClient(HttpClient httpClient, SessionStore sessionStore) : ISupplierCatalogueGateway
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ApiResult<IReadOnlyList<SupplierItemDto>>> ListItemsAsync(Guid supplierId, string? query,
        CancellationToken cancellationToken)
    {
        var path = $"/suppliers/{supplierId}/items?q=" + Uri.EscapeDataString(query ?? string.Empty);
        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SupplierItemDto>>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var rows = new List<SupplierItemDto>();
        foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            rows.Add(new SupplierItemDto(
                item.GetProperty("id").GetGuid(),
                item.GetProperty("supplierId").GetGuid(),
                item.GetProperty("productId").GetGuid(),
                item.GetProperty("sku").GetString() ?? string.Empty,
                item.GetProperty("nameEn").GetString() ?? string.Empty,
                item.GetProperty("nameAr").GetString() ?? string.Empty,
                item.GetProperty("supplierCode").GetString() ?? string.Empty,
                item.GetProperty("lastPrice").GetDecimal(),
                item.TryGetProperty("lastOrderDate", out var date) && date.ValueKind == JsonValueKind.String
                    ? DateOnly.Parse(date.GetString()!)
                    : null));
        }

        return ApiResult<IReadOnlyList<SupplierItemDto>>.Ok(rows, (int)response.StatusCode);
    }

    public async Task<ApiResult<IReadOnlyList<ProductSupplierDto>>> ListProductSuppliersAsync(Guid productId,
        CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/products/{productId}/suppliers", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ProductSupplierDto>>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var rows = new List<ProductSupplierDto>();
        foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            rows.Add(new ProductSupplierDto(
                item.GetProperty("id").GetGuid(),
                item.GetProperty("supplierId").GetGuid(),
                item.GetProperty("supplierName").GetString() ?? string.Empty,
                item.GetProperty("supplierCode").GetString() ?? string.Empty,
                item.GetProperty("lastPrice").GetDecimal(),
                item.TryGetProperty("lastOrderDate", out var date) && date.ValueKind == JsonValueKind.String
                    ? DateOnly.Parse(date.GetString()!)
                    : null));
        }

        return ApiResult<IReadOnlyList<ProductSupplierDto>>.Ok(rows, (int)response.StatusCode);
    }

    public Task<ApiResult<Guid>> AddItemAsync(Guid supplierId, SupplierItemInput input, CancellationToken cancellationToken) =>
        SendItemAsync(HttpMethod.Post, $"/suppliers/{supplierId}/items", input, cancellationToken);

    public Task<ApiResult<Guid>> UpdateItemAsync(Guid id, SupplierItemInput input, CancellationToken cancellationToken) =>
        SendItemAsync(HttpMethod.Put, $"/supplier-items/{id}", input, cancellationToken);

    public async Task<ApiResult<Guid>> RemoveItemAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, $"/supplier-items/{id}", null, cancellationToken);
        return response.IsSuccessStatusCode
            ? ApiResult<Guid>.Ok(id, (int)response.StatusCode)
            : ApiResult<Guid>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
    }

    private async Task<ApiResult<Guid>> SendItemAsync(HttpMethod method, string path, SupplierItemInput input,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            productId = input.ProductId,
            supplierCode = input.SupplierCode,
            lastPrice = input.LastPrice,
            lastOrderDate = input.LastOrderDate?.ToString("yyyy-MM-dd")
        };

        using var response = await SendAsync(method, path, body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<Guid>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<Guid>.Ok(document.RootElement.GetProperty("id").GetGuid(), (int)response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        var session = sessionStore.Current;
        if (session is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            if (session.DefaultBranchId is { } branchId)
            {
                request.Headers.Add("X-Branch-Id", branchId.ToString());
            }
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return await Infrastructure.NoServerAnswer.SendAsync(httpClient, request, method, path, cancellationToken);
    }

    private static async Task<ApiErrorBody> ReadErrorAsync(HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(text))
        {
            return new ApiErrorBody("HTTP_" + (int)response.StatusCode, response.ReasonPhrase ?? "Request failed", null);
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var code = document.RootElement.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
            var detail = document.RootElement.TryGetProperty("detail", out var detailElement) ? detailElement.GetString() : null;
            return new ApiErrorBody(code ?? "HTTP_" + (int)response.StatusCode, detail ?? text, null);
        }
        catch (JsonException)
        {
            return new ApiErrorBody("HTTP_" + (int)response.StatusCode, text, null);
        }
    }
}
