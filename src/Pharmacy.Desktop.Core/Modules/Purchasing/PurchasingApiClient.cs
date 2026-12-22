using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>
/// The HTTP side of the orders screen. It speaks the purchasing routes in docs/api-reference.md and reads
/// every payload defensively: a field the server omits falls back to a sane value instead of throwing, so a
/// slightly different envelope still fills the grid.
/// </summary>
public sealed class PurchasingApiClient(HttpClient httpClient, SessionStore sessionStore) : IPurchasingGateway
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? query,
        CancellationToken cancellationToken)
    {
        var path = "/suppliers?page=1&pageSize=200&q=" + Uri.EscapeDataString(query ?? string.Empty);
        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SupplierDto>>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var suppliers = Items(document.RootElement).Select(ReadSupplier).ToList();
        return ApiResult<IReadOnlyList<SupplierDto>>.Ok(suppliers, 200);
    }

    public async Task<ApiResult<IReadOnlyList<PurchaseOrderDto>>> GetOrdersAsync(OrderFilter filter,
        CancellationToken cancellationToken)
    {
        var path = "/purchase-orders?page=" + filter.Page + "&pageSize=" + filter.PageSize;
        if (!string.IsNullOrWhiteSpace(filter.Status))
        {
            path += "&status=" + Uri.EscapeDataString(filter.Status);
        }

        if (filter.SupplierId is { } supplierId)
        {
            path += "&supplierId=" + supplierId;
        }

        if (filter.From is { } from)
        {
            path += "&from=" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (filter.To is { } to)
        {
            path += "&to=" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<PurchaseOrderDto>>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var orders = Items(document.RootElement).Select(ReadOrder).ToList();
        return ApiResult<IReadOnlyList<PurchaseOrderDto>>.Ok(orders, 200);
    }

    public async Task<ApiResult<PurchaseOrderDto>> GetOrderAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "/purchase-orders/" + id, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<PurchaseOrderDto>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<PurchaseOrderDto>.Ok(ReadOrder(document.RootElement), 200);
    }

    public async Task<ApiResult<PurchaseOrderDto>> CreateOrderAsync(PurchaseOrderInput input,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            supplierId = input.SupplierId,
            expectedDate = input.ExpectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            notes = input.Notes,
            lines = input.Lines.Select(line => new { productId = line.ProductId, quantity = line.Quantity, unitCost = line.UnitCost })
        };

        using var response = await SendAsync(HttpMethod.Post, "/purchase-orders", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<PurchaseOrderDto>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<PurchaseOrderDto>.Ok(ReadOrder(document.RootElement), (int)response.StatusCode);
    }

    public async Task<ApiResult<ReceiveReceiptDto>> ReceiveOrderAsync(Guid id, IReadOnlyList<ReceiveLineInput> lines,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            lines = lines.Select(line => new
            {
                lineId = line.LineId,
                batchNumber = line.BatchNumber,
                expiry = line.Expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                quantity = line.Quantity,
                unitCost = line.UnitCost,
                expiryPrecision = line.ExpiryPrecision
            })
        };

        using var response = await SendAsync(HttpMethod.Post, "/purchase-orders/" + id + "/receive", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ReceiveReceiptDto>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var received = new List<ReceivedLineDto>();
        if (TryGetProperty(root, "lines") is { ValueKind: JsonValueKind.Array } accepted)
        {
            foreach (var line in accepted.EnumerateArray())
            {
                received.Add(new ReceivedLineDto(
                    ReadGuid(line, "lineId") ?? Guid.Empty,
                    ReadGuid(line, "productId") ?? Guid.Empty,
                    ReadDecimal(line, "quantity") ?? 0m,
                    ReadDecimal(line, "unitCost") ?? 0m));
            }
        }

        return ApiResult<ReceiveReceiptDto>.Ok(new ReceiveReceiptDto(
            ReadGuid(root, "id") ?? Guid.Empty,
            ReadString(root, "receiptNumber") ?? string.Empty,
            ReadGuid(root, "purchaseOrderId") ?? id,
            ReadString(root, "status") ?? "POSTED",
            ReadString(root, "purchaseOrderStatus") ?? string.Empty,
            ReadDecimal(root, "outstandingQuantity") ?? 0m,
            received), (int)response.StatusCode);
    }

    public async Task<ApiResult<IReadOnlyList<SupplierReturnDto>>> GetReturnsAsync(OrderFilter filter,
        CancellationToken cancellationToken)
    {
        var path = "/supplier-returns?page=" + filter.Page + "&pageSize=" + filter.PageSize;
        if (filter.SupplierId is { } supplierId)
        {
            path += "&supplierId=" + supplierId;
        }

        if (filter.From is { } from)
        {
            path += "&from=" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (filter.To is { } to)
        {
            path += "&to=" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SupplierReturnDto>>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var returns = Items(document.RootElement).Select(ReadReturn).ToList();
        return ApiResult<IReadOnlyList<SupplierReturnDto>>.Ok(returns, 200);
    }

    public async Task<ApiResult<SupplierReturnDto>> CreateReturnAsync(SupplierReturnInput input,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            supplierId = input.SupplierId,
            reason = input.Reason,
            returnType = input.ReturnType,
            lines = input.Lines.Select(line => new { batchId = line.BatchId, quantity = line.Quantity })
        };

        using var response = await SendAsync(HttpMethod.Post, "/supplier-returns", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<SupplierReturnDto>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<SupplierReturnDto>.Ok(ReadReturn(document.RootElement), (int)response.StatusCode);
    }

    private static SupplierDto ReadSupplier(JsonElement element) =>
        new(ReadGuid(element, "id") ?? Guid.Empty,
            ReadString(element, "supplierCode") ?? string.Empty,
            ReadString(element, "name") ?? string.Empty,
            ReadString(element, "phone"),
            ReadString(element, "taxRegNo"),
            ReadDecimal(element, "openingBalance") ?? 0m,
            ReadDecimal(element, "balance") ?? 0m);

    /// <summary>Reads an order from a list row, a detail envelope (<c>{ order, lines }</c>) or a create response.</summary>
    private static PurchaseOrderDto ReadOrder(JsonElement element)
    {
        var header = TryGetProperty(element, "order") is { ValueKind: JsonValueKind.Object } wrapped ? wrapped : element;
        var lines = ReadLines(element);

        return new PurchaseOrderDto(
            ReadGuid(header, "id") ?? Guid.Empty,
            ReadString(header, "number") ?? ReadString(header, "orderNumber") ?? string.Empty,
            ReadGuid(header, "supplierId") ?? Guid.Empty,
            ReadString(header, "supplierName") ?? string.Empty,
            ReadDate(header, "orderDate") ?? DateOnly.FromDateTime(DateTime.Today),
            ReadDate(header, "expectedDate"),
            ReadString(header, "status") ?? "DRAFT",
            ReadString(header, "notes"),
            ReadDecimal(header, "total") ?? 0m,
            ReadDecimal(header, "receivedTotal") ?? 0m,
            lines);
    }

    private static IReadOnlyList<PurchaseOrderLineDto> ReadLines(JsonElement element)
    {
        if (TryGetProperty(element, "lines") is not { ValueKind: JsonValueKind.Array } lines)
        {
            return Array.Empty<PurchaseOrderLineDto>();
        }

        var result = new List<PurchaseOrderLineDto>();
        foreach (var line in lines.EnumerateArray())
        {
            result.Add(new PurchaseOrderLineDto(
                ReadGuid(line, "lineId") ?? ReadGuid(line, "id") ?? Guid.Empty,
                ReadGuid(line, "productId") ?? Guid.Empty,
                ReadString(line, "productName") ?? ReadString(line, "name") ?? ReadString(line, "nameEn") ?? string.Empty,
                ReadGuid(line, "unitId") ?? Guid.Empty,
                ReadDecimal(line, "quantity") ?? 0m,
                ReadDecimal(line, "unitCost") ?? 0m,
                ReadDecimal(line, "receivedQuantity") ?? 0m,
                ReadDecimal(line, "remainingQuantity") ?? 0m));
        }

        return result;
    }

    private static SupplierReturnDto ReadReturn(JsonElement element) =>
        new(ReadGuid(element, "id") ?? Guid.Empty,
            ReadString(element, "number") ?? ReadString(element, "returnNumber") ?? string.Empty,
            ReadString(element, "returnType") ?? "STANDARD",
            ReadGuid(element, "supplierId") ?? Guid.Empty,
            ReadString(element, "supplierName") ?? string.Empty,
            ReadDate(element, "returnDate") ?? DateOnly.FromDateTime(DateTime.Today),
            ReadString(element, "status") ?? "POSTED",
            ReadDecimal(element, "totalCredit") ?? 0m,
            ReadReturnLines(element));

    private static IReadOnlyList<SupplierReturnLineDto> ReadReturnLines(JsonElement element)
    {
        if (TryGetProperty(element, "lines") is not { ValueKind: JsonValueKind.Array } lines)
        {
            return Array.Empty<SupplierReturnLineDto>();
        }

        var result = new List<SupplierReturnLineDto>();
        foreach (var line in lines.EnumerateArray())
        {
            result.Add(new SupplierReturnLineDto(
                ReadGuid(line, "id") ?? Guid.Empty,
                ReadGuid(line, "batchId") ?? Guid.Empty,
                ReadString(line, "batchNumber") ?? string.Empty,
                ReadString(line, "productName") ?? string.Empty,
                ReadDecimal(line, "quantity") ?? 0m,
                ReadDecimal(line, "credit") ?? 0m));
        }

        return result;
    }

    private static IEnumerable<JsonElement> Items(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root.EnumerateArray().ToList();
        }

        return TryGetProperty(root, "items") is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().ToList()
            : [];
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

        return await httpClient.SendAsync(request, cancellationToken);
    }

    private static async Task<ApiErrorBody> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(payload))
            {
                return new ApiErrorBody(null, response.ReasonPhrase, null);
            }

            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            return new ApiErrorBody(
                ReadString(root, "code"),
                ReadString(root, "detail") ?? ReadString(root, "title") ?? ReadString(root, "message"),
                ReadString(root, "messageAr"));
        }
        catch (JsonException)
        {
            return new ApiErrorBody(null, response.ReasonPhrase, null);
        }
    }

    private static JsonElement? TryGetProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (element.TryGetProperty(name, out var exact))
        {
            return exact;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement element, string name)
    {
        var value = TryGetProperty(element, name);
        return value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
    }

    private static decimal? ReadDecimal(JsonElement element, string name)
    {
        var value = TryGetProperty(element, name);
        if (value is not { } number)
        {
            return null;
        }

        return number.ValueKind switch
        {
            JsonValueKind.Number => number.TryGetDecimal(out var parsed) ? parsed : null,
            JsonValueKind.String => decimal.TryParse(number.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var text)
                ? text
                : null,
            _ => null
        };
    }

    private static Guid? ReadGuid(JsonElement element, string name)
    {
        var text = ReadString(element, name);
        return Guid.TryParse(text, out var parsed) ? parsed : null;
    }

    private static DateOnly? ReadDate(JsonElement element, string name)
    {
        var text = ReadString(element, name);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment)
            ? DateOnly.FromDateTime(moment.LocalDateTime)
            : null;
    }
}
