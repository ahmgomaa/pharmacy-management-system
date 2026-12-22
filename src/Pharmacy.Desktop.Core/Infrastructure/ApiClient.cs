using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed class ApiClient(HttpClient httpClient, SessionStore sessionStore) : IApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "/auth/login",
            new { username, password },
            JsonOptions,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<LoginResponseDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        var payload = await response.Content.ReadFromJsonAsync<LoginResponseDto>(JsonOptions, cancellationToken);
        return payload is null
            ? ApiResult<LoginResponseDto>.Fail(new ApiErrorBody("EMPTY_RESPONSE", "The server returned an empty sign-in response.", null), 200)
            : ApiResult<LoginResponseDto>.Ok(payload, 200);
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync("/health/live", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public async Task<ApiResult<MedicinePage>> GetPageAsync(string? query, int page, int pageSize, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            $"/products?q={Uri.EscapeDataString(query ?? string.Empty)}&page={page}&pageSize={pageSize}");

        var session = sessionStore.Current;
        if (session is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            if (session.DefaultBranchId is { } branchId)
            {
                request.Headers.Add("X-Branch-Id", branchId.ToString());
            }
        }

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<MedicinePage>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return ApiResult<MedicinePage>.Ok(ParsePage(body, page, pageSize), 200);
    }

    public async Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/batches?productId={productId}&includeEmpty=false", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<BatchDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<BatchDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new BatchDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadGuid(element, "productId") ?? Guid.Empty,
                    ReadString(element, "batchNumber") ?? string.Empty,
                    ReadDate(element, "expiryDate") ?? DateOnly.MinValue,
                    ReadString(element, "status") ?? "ACTIVE",
                    ReadDecimal(element, "onHand") ?? 0m,
                    ReadDecimal(element, "unitCost") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<BatchDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<MedicineDto>>> GetAlternativesAsync(Guid productId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/products/{productId}/alternatives", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<MedicineDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<MedicineDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadMedicine(element));
            }
        }

        return ApiResult<IReadOnlyList<MedicineDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<ShiftDto>> GetCurrentShiftAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/shifts/current", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ShiftDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<ShiftDto>.Ok(ReadShift(document.RootElement), 200);
    }

    public async Task<ApiResult<ShiftDto>> OpenShiftAsync(decimal openingAmount, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, "/shifts/open", new { openingAmount }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ShiftDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<ShiftDto>.Ok(ReadShift(document.RootElement), 200);
    }

    public async Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
        IReadOnlyList<SalePaymentInput> payments, Guid? prescriptionId, CancellationToken cancellationToken)
    {
        var body = new
        {
            shiftId,
            prescriptionId,
            lines = lines.Select(line => new { batchId = line.BatchId, units = line.Units }),
            payments = payments.Select(payment => new { method = payment.Method, amount = payment.Amount })
        };

        var response = await SendAsync(HttpMethod.Post, "/sales", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<SaleResultDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var saleLines = new List<SaleLineResultDto>();
        if (TryGetProperty(root, "lines") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                saleLines.Add(new SaleLineResultDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadGuid(element, "productId") ?? Guid.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadDecimal(element, "units") ?? 0m,
                    ReadDecimal(element, "unitPrice") ?? 0m,
                    ReadDecimal(element, "lineTotal") ?? 0m));
            }
        }

        return ApiResult<SaleResultDto>.Ok(new SaleResultDto(
            ReadGuid(root, "id") ?? Guid.Empty,
            ReadString(root, "invoiceNumber") ?? string.Empty,
            ReadDateTime(root, "saleDate") ?? DateTimeOffset.UtcNow,
            ReadDecimal(root, "totalAmount") ?? 0m,
            ReadString(root, "status") ?? "COMPLETED",
            saleLines), 201);
    }

    public async Task<ApiResult<IReadOnlyList<SaleSummaryDto>>> FindSalesAsync(string receiptNo, CancellationToken cancellationToken)
    {
        var query = Uri.EscapeDataString(receiptNo.Trim());
        var response = await SendAsync(HttpMethod.Get, $"/sales?receiptNo={query}&pageSize=10", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SaleSummaryDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<SaleSummaryDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new SaleSummaryDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "invoiceNumber") ?? string.Empty,
                    ReadDateTime(element, "saleDate") ?? DateTimeOffset.MinValue,
                    ReadDecimal(element, "totalAmount") ?? 0m,
                    ReadString(element, "paymentStatus") ?? string.Empty,
                    ReadString(element, "status") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<SaleSummaryDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<SaleDetailDto>> GetSaleAsync(Guid saleId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/sales/{saleId}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<SaleDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var lines = new List<SaleDetailLineDto>();
        if (TryGetProperty(root, "lines") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                lines.Add(new SaleDetailLineDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadGuid(element, "productId") ?? Guid.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadDecimal(element, "units") ?? 0m,
                    ReadDecimal(element, "unitPrice") ?? 0m,
                    ReadDecimal(element, "taxAmount") ?? 0m,
                    ReadDecimal(element, "lineTotal") ?? 0m));
            }
        }

        return ApiResult<SaleDetailDto>.Ok(new SaleDetailDto(
            ReadGuid(root, "id") ?? saleId,
            ReadString(root, "invoiceNumber") ?? string.Empty,
            ReadDateTime(root, "saleDate") ?? DateTimeOffset.MinValue,
            ReadDecimal(root, "totalAmount") ?? 0m,
            ReadString(root, "paymentStatus") ?? string.Empty,
            ReadString(root, "status") ?? string.Empty,
            lines), 200);
    }

    public async Task<ApiResult<ReturnResultDto>> CreateSalesReturnAsync(Guid saleId, string? reason,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken)
    {
        var body = new
        {
            reason,
            lines = lines.Select(line => new { saleLineId = line.SaleLineId, quantity = line.Quantity, restockable = line.Restockable })
        };

        var response = await SendAsync(HttpMethod.Post, $"/sales/{saleId}/returns", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ReturnResultDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var results = new List<ReturnLineResultDto>();
        if (TryGetProperty(root, "lines") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                results.Add(new ReturnLineResultDto(
                    ReadGuid(element, "saleLineId") ?? Guid.Empty,
                    ReadDecimal(element, "quantity") ?? 0m,
                    ReadDecimal(element, "refund") ?? 0m,
                    !string.Equals(ReadString(element, "restockable"), "false", StringComparison.OrdinalIgnoreCase)));
            }
        }

        var total = ReadDecimal(root, "totalRefund") ?? results.Sum(x => x.Refund);
        return ApiResult<ReturnResultDto>.Ok(new ReturnResultDto(
            ReadGuid(root, "id") ?? Guid.Empty,
            ReadString(root, "status") ?? "POSTED",
            total,
            results), 201);
    }

    public async Task<ApiResult<ShiftDetailDto>> GetCurrentShiftDetailAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/shifts/current", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ShiftDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<ShiftDetailDto>.Ok(ReadShiftDetail(document.RootElement), 200);
    }

    public async Task<ApiResult<ShiftDetailDto>> OpenShiftDetailAsync(decimal openingAmount, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, "/shifts/open", new { openingAmount }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ShiftDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<ShiftDetailDto>.Ok(ReadShiftDetail(document.RootElement), 200);
    }

    public async Task<ApiResult<ShiftDetailDto>> CloseShiftAsync(Guid shiftId, decimal actualClosingAmount, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/shifts/{shiftId}/close", new { actualClosingAmount }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ShiftDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<ShiftDetailDto>.Ok(ReadShiftDetail(document.RootElement), 200);
    }

    public async Task<ApiResult<CashMovementDto>> AddCashMovementAsync(string kind, decimal amount, string? reason,
        Guid? shiftId, CancellationToken cancellationToken)
    {
        var body = new { kind, amount, reason, shiftId };
        var response = await SendAsync(HttpMethod.Post, "/cash-movements", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<CashMovementDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        return ApiResult<CashMovementDto>.Ok(new CashMovementDto(
            ReadGuid(root, "id") ?? Guid.Empty,
            ReadGuid(root, "shiftId"),
            (ReadString(root, "kind") ?? kind).ToUpperInvariant(),
            ReadDecimal(root, "amount") ?? amount,
            ReadString(root, "reason") ?? reason,
            ReadDateTime(root, "createdAt") ?? DateTimeOffset.Now), 200);
    }

    public async Task<ApiResult<IReadOnlyList<CashMovementDto>>> GetCashMovementsAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/cash-movements", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<CashMovementDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<CashMovementDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new CashMovementDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadGuid(element, "shiftId"),
                    ReadString(element, "movementType") ?? string.Empty,
                    ReadDecimal(element, "amount") ?? 0m,
                    ReadString(element, "description"),
                    ReadDateTime(element, "createdAt") ?? DateTimeOffset.MinValue));
            }
        }

        return ApiResult<IReadOnlyList<CashMovementDto>>.Ok(items, 200);
    }

    private static ShiftDetailDto ReadShiftDetail(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadGuid(element, "registerId") ?? Guid.Empty,
        ReadGuid(element, "branchId") ?? Guid.Empty,
        ReadDecimal(element, "openingAmount") ?? 0m,
        ReadDecimal(element, "expectedClosingAmount"),
        ReadDecimal(element, "actualClosingAmount"),
        ReadDecimal(element, "variance"),
        ReadDateTime(element, "openedAt") ?? DateTimeOffset.UtcNow,
        ReadDateTime(element, "closedAt"),
        ReadString(element, "status") ?? "OPEN");

    public async Task<ApiResult<GoodsReceiptResultDto>> CreateGoodsReceiptAsync(Guid? supplierId,
        IReadOnlyList<GoodsReceiptLineInput> lines, string? purchaseOrderNumber, string? supplierInvoiceNumber,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            supplierId,
            purchaseOrderNumber,
            supplierInvoiceNumber,
            lines = lines.Select(line => new
            {
                productId = line.ProductId,
                batchNumber = line.BatchNumber,
                expiryDate = line.ExpiryDate.ToString("yyyy-MM-dd"),
                quantity = line.Quantity,
                unitCost = line.UnitCost,
                bonusQuantity = line.BonusQuantity,
                locationCode = line.LocationCode
            })
        };

        var response = await SendAsync(HttpMethod.Post, "/goods-receipts", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<GoodsReceiptResultDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var batchCount = TryGetProperty(root, "batches") is { ValueKind: JsonValueKind.Array } array ? array.GetArrayLength() : 0;

        return ApiResult<GoodsReceiptResultDto>.Ok(new GoodsReceiptResultDto(
            ReadGuid(root, "id") ?? Guid.Empty,
            ReadString(root, "receiptNumber") ?? string.Empty,
            ReadString(root, "status") ?? "POSTED",
            batchCount), 200);
    }

    public async Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? query, CancellationToken cancellationToken)
    {
        var path = "/suppliers?pageSize=200";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SupplierDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<SupplierDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new SupplierDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "supplierCode") ?? string.Empty,
                    ReadString(element, "name") ?? string.Empty,
                    ReadString(element, "phone"),
                    ReadString(element, "taxRegNo"),
                    ReadDecimal(element, "balance") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<SupplierDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<CustomerDto>>> GetCustomersAsync(string? query, CancellationToken cancellationToken)
    {
        var path = string.IsNullOrWhiteSpace(query)
            ? "/customers?pageSize=200"
            : "/customers?pageSize=200&q=" + Uri.EscapeDataString(query.Trim());

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<CustomerDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<CustomerDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadCustomer(element));
            }
        }

        return ApiResult<IReadOnlyList<CustomerDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<CustomerDto>> GetCustomerAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/customers/{id}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<CustomerDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<CustomerDto>.Ok(ReadCustomer(document.RootElement), 200);
    }

    public async Task<ApiResult<CustomerDto>> SaveCustomerAsync(CustomerWrite customer, CancellationToken cancellationToken)
    {
        var body = new
        {
            customerCode = customer.CustomerCode,
            fullName = customer.FullName,
            phone = customer.Phone,
            address = customer.Address,
            creditLimit = customer.CreditLimit,
            isActive = customer.IsActive,
            rowVersion = customer.RowVersion
        };

        var isNew = customer.Id is null;
        var path = isNew ? "/customers" : $"/customers/{customer.Id}";
        var response = await SendAsync(isNew ? HttpMethod.Post : HttpMethod.Put, path, body, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<CustomerDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<CustomerDto>.Ok(ReadCustomer(document.RootElement), isNew ? 201 : 200);
    }

    private static CustomerDto ReadCustomer(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadString(element, "customerCode") ?? string.Empty,
        ReadString(element, "fullName") ?? string.Empty,
        ReadString(element, "phone"),
        ReadString(element, "address"),
        ReadDecimal(element, "creditLimit") ?? 0m,
        element.TryGetProperty("isActive", out var active) && active.ValueKind == JsonValueKind.True,
        (int)(ReadDecimal(element, "rowVersion") ?? 0m));

    public async Task<ApiResult<IReadOnlyList<ConsumptionDto>>> GetConsumptionAsync(string? query, bool sortByConsumption,
        CancellationToken cancellationToken)
    {
        var path = "/products/consumption?pageSize=200";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ConsumptionDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ConsumptionDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new ConsumptionDto(
                    ReadGuid(element, "productId") ?? Guid.Empty,
                    ReadString(element, "sku") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadDecimal(element, "units30") ?? 0m,
                    ReadDecimal(element, "units90") ?? 0m,
                    ReadDecimal(element, "perDay30") ?? 0m,
                    ReadDecimal(element, "perDay90") ?? 0m,
                    ReadDateTime(element, "lastSaleDate"),
                    ReadDecimal(element, "onHand") ?? 0m));
            }
        }

        // The server orders by name; the screen can also show the fast movers first.
        if (sortByConsumption)
        {
            items = items.OrderByDescending(item => item.Units30).ThenBy(item => item.NameEn).ToList();
        }

        return ApiResult<IReadOnlyList<ConsumptionDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<StockCountDetailDto>> CreateStockCountAsync(IReadOnlyList<StockCountLineInput> lines,
        string? scope, CancellationToken cancellationToken)
    {
        var body = new
        {
            scope,
            lines = lines.Select(line => new { batchId = line.BatchId, countedQuantity = line.CountedQuantity })
        };

        var response = await SendAsync(HttpMethod.Post, "/stock-counts", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<StockCountDetailDto>.Fail(await ReadProblemAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<StockCountDetailDto>.Ok(ReadStockCount(document.RootElement), (int)response.StatusCode);
    }

    public async Task<ApiResult<StockCountDetailDto>> PostStockCountAsync(Guid stockCountId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/stock-counts/{stockCountId}/post", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<StockCountDetailDto>.Fail(await ReadProblemAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<StockCountDetailDto>.Ok(ReadStockCount(document.RootElement), (int)response.StatusCode);
    }

    public async Task<ApiResult<StockCountDetailDto>> GetStockCountAsync(Guid stockCountId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/stock-counts/{stockCountId}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<StockCountDetailDto>.Fail(await ReadProblemAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<StockCountDetailDto>.Ok(ReadStockCount(document.RootElement), 200);
    }

    /// <summary>
    /// RFC 9457 problem details carry the message in `detail`, not `message`, so the stock count calls
    /// read that too: the screen shows what the server said rather than the HTTP reason phrase.
    /// </summary>
    private static async Task<ApiErrorBody> ReadProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(body))
        {
            return new ApiErrorBody(null, response.ReasonPhrase, null);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            return new ApiErrorBody(
                ReadString(root, "code"),
                ReadString(root, "detail", "message") ?? response.ReasonPhrase,
                ReadString(root, "messageAr", "message_ar"));
        }
        catch (JsonException)
        {
            return new ApiErrorBody(null, response.ReasonPhrase, null);
        }
    }

    private static StockCountDetailDto ReadStockCount(JsonElement element)
    {
        var lines = new List<StockCountLineDto>();
        if (TryGetProperty(element, "lines") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var line in array.EnumerateArray())
            {
                var systemQuantity = ReadDecimal(line, "snapshotQuantity", "systemQuantity") ?? 0m;
                var counted = ReadDecimal(line, "countedQuantity") ?? systemQuantity;
                var difference = ReadDecimal(line, "difference") ??
                    Math.Round(counted - systemQuantity, 3, MidpointRounding.AwayFromZero);

                lines.Add(new StockCountLineDto(
                    ReadGuid(line, "batchId") ?? Guid.Empty,
                    systemQuantity,
                    counted,
                    difference));
            }
        }

        return new StockCountDetailDto(
            ReadGuid(element, "id") ?? Guid.Empty,
            ReadString(element, "countNumber") ?? string.Empty,
            ReadString(element, "status") ?? "COUNTING",
            ReadString(element, "scope"),
            ReadDateTime(element, "createdAt") ?? DateTimeOffset.Now,
            lines);
    }

    public async Task<ApiResult<IReadOnlyList<SalesSummaryRowDto>>> GetSalesSummaryAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var path = $"/reports/sales-summary?from={FormatDate(from)}&to={FormatDate(to)}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SalesSummaryRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<SalesSummaryRowDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new SalesSummaryRowDto(
                    ReadDate(element, "day") ?? DateOnly.MinValue,
                    ReadInt(element, "receipts") ?? 0,
                    ReadDecimal(element, "total") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<SalesSummaryRowDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<StockOnHandRowDto>>> GetStockOnHandAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/reports/stock-on-hand", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<StockOnHandRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<StockOnHandRowDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new StockOnHandRowDto(
                    ReadString(element, "sku") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadDecimal(element, "onHand") ?? 0m,
                    ReadDecimal(element, "available") ?? 0m,
                    ReadDecimal(element, "quarantined") ?? 0m,
                    ReadDecimal(element, "expired") ?? 0m,
                    ReadDecimal(element, "minimumStock") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<StockOnHandRowDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<ProfitRowDto>>> GetProfitAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var path = $"/reports/profit?from={FormatDate(from)}&to={FormatDate(to)}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ProfitRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ProfitRowDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new ProfitRowDto(
                    ReadDate(element, "day") ?? DateOnly.MinValue,
                    ReadInt(element, "receipts") ?? 0,
                    ReadDecimal(element, "revenue") ?? 0m,
                    ReadDecimal(element, "cost") ?? 0m,
                    ReadDecimal(element, "refunds") ?? 0m,
                    ReadDecimal(element, "profit") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<ProfitRowDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetExpiryAlertsAsync(int days,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/reports/expiry?days={days}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ExpiryAlertDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new ExpiryAlertDto(
                    ReadString(element, "sku") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadString(element, "batchNumber") ?? string.Empty,
                    ReadDate(element, "expiryDate") ?? DateOnly.MinValue,
                    ReadDecimal(element, "onHand") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<IntegrationMessageDto>>> GetIntegrationMessagesAsync(string? status,
        CancellationToken cancellationToken)
    {
        var path = string.IsNullOrWhiteSpace(status)
            ? "/integration/messages"
            : "/integration/messages?status=" + Uri.EscapeDataString(status.Trim());

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<IntegrationMessageDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<IntegrationMessageDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new IntegrationMessageDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "targetSystem") ?? string.Empty,
                    ReadString(element, "eventType") ?? string.Empty,
                    ReadString(element, "status") ?? string.Empty,
                    ReadInt(element, "retryCount") ?? 0,
                    ReadString(element, "lastError"),
                    ReadDateTime(element, "createdAt") ?? DateTimeOffset.MinValue));
            }
        }

        return ApiResult<IReadOnlyList<IntegrationMessageDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<DayReceiptDto>>> GetDayReceiptsAsync(DateOnly day,
        CancellationToken cancellationToken)
    {
        var path = $"/reports/day-receipts?from={FormatDate(day)}&to={FormatDate(day)}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<DayReceiptDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<DayReceiptDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new DayReceiptDto(
                    ReadString(element, "invoiceNumber") ?? string.Empty,
                    ReadDateTime(element, "soldAt") ?? DateTimeOffset.MinValue,
                    ReadDecimal(element, "total") ?? 0m,
                    ReadString(element, "paymentStatus") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<DayReceiptDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<ItemSalesRowDto>>> GetItemSalesAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var path = $"/reports/item-sales?from={FormatDate(from)}&to={FormatDate(to)}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ItemSalesRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ItemSalesRowDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new ItemSalesRowDto(
                    ReadGuid(element, "medicineId") ?? Guid.Empty,
                    ReadString(element, "sku") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadDecimal(element, "quantity") ?? 0m,
                    ReadDecimal(element, "value") ?? 0m,
                    ReadString(element, "category") ?? string.Empty,
                    ReadString(element, "supplier") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<ItemSalesRowDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<ItemSaleLineDto>>> GetItemSaleLinesAsync(Guid medicineId, DateOnly from,
        DateOnly to, CancellationToken cancellationToken)
    {
        var path = $"/reports/item-sales-detail?item={medicineId}&from={FormatDate(from)}&to={FormatDate(to)}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ItemSaleLineDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ItemSaleLineDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new ItemSaleLineDto(
                    ReadDate(element, "day") ?? DateOnly.MinValue,
                    ReadString(element, "invoiceNumber") ?? string.Empty,
                    ReadDecimal(element, "quantity") ?? 0m,
                    ReadDecimal(element, "value") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<ItemSaleLineDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<StockMovementRowDto>>> GetStockMovementsAsync(string? query, DateOnly from,
        DateOnly to, CancellationToken cancellationToken)
    {
        var path = $"/reports/item-movement?from={FormatDate(from)}&to={FormatDate(to)}";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<StockMovementRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<StockMovementRowDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new StockMovementRowDto(
                    ReadDate(element, "day") ?? DateOnly.MinValue,
                    ReadDateTime(element, "at") ?? DateTimeOffset.MinValue,
                    ReadString(element, "sku") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadString(element, "documentType") ?? string.Empty,
                    ReadString(element, "documentNumber") ?? string.Empty,
                    ReadDecimal(element, "in") ?? 0m,
                    ReadDecimal(element, "out") ?? 0m,
                    ReadDecimal(element, "balance") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<StockMovementRowDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<SalesInvoiceRowDto>>> GetSalesInvoicesAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var path = $"/reports/sales-invoices?from={FormatDate(from)}&to={FormatDate(to)}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SalesInvoiceRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<SalesInvoiceRowDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new SalesInvoiceRowDto(
                    ReadString(element, "invoiceNumber") ?? string.Empty,
                    ReadDateTime(element, "soldAt") ?? DateTimeOffset.MinValue,
                    ReadString(element, "customer") ?? string.Empty,
                    ReadString(element, "paymentMethod") ?? string.Empty,
                    ReadDecimal(element, "total") ?? 0m,
                    ReadDecimal(element, "paid") ?? 0m,
                    ReadDecimal(element, "remaining") ?? 0m,
                    ReadString(element, "status") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<SalesInvoiceRowDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<PurchaseInvoiceRowDto>>> GetPurchaseInvoicesAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var path = $"/reports/purchase-invoices?from={FormatDate(from)}&to={FormatDate(to)}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<PurchaseInvoiceRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<PurchaseInvoiceRowDto>();
        if (TryGetProperty(document.RootElement, "rows") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new PurchaseInvoiceRowDto(
                    ReadString(element, "supplier") ?? string.Empty,
                    ReadString(element, "invoiceNumber") ?? string.Empty,
                    ReadDate(element, "invoiceDate") ?? DateOnly.MinValue,
                    ReadDecimal(element, "total") ?? 0m,
                    ReadDecimal(element, "paid") ?? 0m,
                    ReadDecimal(element, "remaining") ?? 0m,
                    ReadString(element, "status") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<PurchaseInvoiceRowDto>>.Ok(items, 200);
    }

    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public async Task<ApiResult<IReadOnlyList<PrescriptionDto>>> GetPrescriptionsAsync(string? query, string? status,
        CancellationToken cancellationToken)
    {
        var path = "/prescriptions?pageSize=200";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            path += "&status=" + Uri.EscapeDataString(status.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<PrescriptionDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<PrescriptionDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadPrescription(element));
            }
        }

        return ApiResult<IReadOnlyList<PrescriptionDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<PrescriptionDetailDto>> GetPrescriptionAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/prescriptions/{id}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<PrescriptionDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<PrescriptionDetailDto>.Ok(ReadPrescriptionDetail(document.RootElement), 200);
    }

    public async Task<ApiResult<PrescriptionDto>> CreatePrescriptionAsync(PrescriptionWrite write,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            customerId = write.CustomerId,
            patientName = write.PatientName,
            prescriberName = write.PrescriberName,
            prescriberLicense = write.PrescriberLicense,
            issueDate = write.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            validUntil = write.ValidUntil.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            refillsAllowed = write.RefillsAllowed,
            items = write.Items.Select(item => new
            {
                medicineId = item.MedicineId,
                prescribedQuantity = item.PrescribedQuantity,
                instructions = item.Instructions
            }).ToArray()
        };

        var response = await SendAsync(HttpMethod.Post, "/prescriptions", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<PrescriptionDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var header = TryGetProperty(document.RootElement, "header");
        return ApiResult<PrescriptionDto>.Ok(ReadPrescription(header is { } value ? value : document.RootElement), 201);
    }

    public async Task<ApiResult<PrescriptionDetailDto>> DispensePrescriptionAsync(Guid prescriptionId, Guid saleId,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/prescriptions/{prescriptionId}/dispense", new { saleId }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<PrescriptionDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<PrescriptionDetailDto>.Ok(ReadPrescriptionDetail(document.RootElement), 200);
    }

    public async Task<ApiResult<PrescriptionCheckDto>> ValidatePrescriptionAsync(Guid prescriptionId,
        IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken)
    {
        var body = new
        {
            lines = lines.Select(line => new { medicineId = line.MedicineId, quantity = line.Quantity }).ToArray()
        };

        var response = await SendAsync(HttpMethod.Post, $"/prescriptions/{prescriptionId}/validate", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<PrescriptionCheckDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        return ApiResult<PrescriptionCheckDto>.Ok(new PrescriptionCheckDto(
            true,
            ReadGuid(root, "prescriptionId") ?? prescriptionId,
            ReadString(root, "patientName"),
            ReadString(root, "status")), 200);
    }

    public async Task<ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>> GetControlledRegisterAsync(string? query,
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        var path = "/controlled-register?pageSize=200";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        if (from is { } start)
        {
            path += "&from=" + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (to is { } end)
        {
            path += "&to=" + end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ControlledRegisterEntryDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadRegisterEntry(element));
            }
        }

        return ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>.Ok(items, 200);
    }

    private static PrescriptionDetailDto ReadPrescriptionDetail(JsonElement element)
    {
        var header = TryGetProperty(element, "header");
        var items = new List<PrescriptionItemDto>();
        if (TryGetProperty(element, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var item in array.EnumerateArray())
            {
                items.Add(ReadPrescriptionItem(item));
            }
        }

        return new PrescriptionDetailDto(ReadPrescription(header is { } value ? value : element), items);
    }

    private static PrescriptionDto ReadPrescription(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadString(element, "prescriptionNumber") ?? string.Empty,
        ReadGuid(element, "customerId"),
        ReadString(element, "customerName"),
        ReadString(element, "patientName") ?? string.Empty,
        ReadString(element, "prescriberName") ?? string.Empty,
        ReadString(element, "prescriberLicense"),
        ReadDate(element, "issueDate") ?? default,
        ReadDate(element, "validUntil") ?? default,
        ReadString(element, "status") ?? "PENDING",
        ReadInt(element, "refillsAllowed") ?? 0,
        ReadInt(element, "refillsUsed") ?? 0,
        ReadInt(element, "itemCount") ?? 0,
        ReadInt(element, "itemsComplete") ?? 0,
        ReadDateTime(element, "createdAt") ?? DateTimeOffset.UtcNow);

    private static PrescriptionItemDto ReadPrescriptionItem(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadGuid(element, "medicineId") ?? Guid.Empty,
        ReadString(element, "sku") ?? string.Empty,
        ReadString(element, "nameAr") ?? string.Empty,
        ReadString(element, "nameEn") ?? string.Empty,
        ReadString(element, "controlledClass") ?? "NONE",
        ReadBool(element, "requiresPrescription") ?? false,
        ReadDecimal(element, "prescribedQuantity"),
        ReadDecimal(element, "dispensedQuantity") ?? 0m,
        ReadString(element, "instructions"),
        ReadDecimal(element, "onHand") ?? 0m);

    private static ControlledRegisterEntryDto ReadRegisterEntry(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        (long)(ReadDecimal(element, "registerSeq") ?? 0m),
        ReadDateTime(element, "dispensedAt") ?? DateTimeOffset.UtcNow,
        ReadString(element, "controlledClass") ?? "NONE",
        ReadDecimal(element, "quantityDispensed") ?? 0m,
        ReadString(element, "sku") ?? string.Empty,
        ReadString(element, "medicineNameAr") ?? string.Empty,
        ReadString(element, "medicineNameEn") ?? string.Empty,
        ReadString(element, "batchNumber") ?? string.Empty,
        ReadString(element, "patientName") ?? string.Empty,
        ReadString(element, "prescriberName") ?? string.Empty,
        ReadString(element, "prescriberLicense"),
        ReadString(element, "pharmacistName") ?? string.Empty,
        ReadString(element, "prescriptionNumber") ?? string.Empty,
        ReadString(element, "invoiceNumber") ?? string.Empty);

    public async Task<ApiResult<IReadOnlyList<TaxDocumentDto>>> GetTaxDocumentsAsync(string? query, string? status,
        CancellationToken cancellationToken)
    {
        var path = "/tax-documents?pageSize=200";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            path += "&status=" + Uri.EscapeDataString(status.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<TaxDocumentDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<TaxDocumentDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new TaxDocumentDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "documentType") ?? string.Empty,
                    ReadGuid(element, "internalReferenceId") ?? Guid.Empty,
                    ReadString(element, "externalUuid"),
                    ReadString(element, "status") ?? "PENDING",
                    ReadString(element, "errorMessage"),
                    ReadDateTime(element, "submittedAt"),
                    ReadDateTime(element, "lastUpdated") ?? DateTimeOffset.UtcNow,
                    ReadString(element, "invoiceNumber"),
                    ReadDecimal(element, "totalAmount"),
                    ReadString(element, "customerName")));
            }
        }

        return ApiResult<IReadOnlyList<TaxDocumentDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<bool>> RetryTaxDocumentAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/tax-documents/{id}/retry", null, cancellationToken);
        return response.IsSuccessStatusCode
            ? ApiResult<bool>.Ok(true, 200)
            : ApiResult<bool>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
    }

    public async Task<ApiResult<TaxSettingsDto>> GetTaxSettingsAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/tax-settings", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<TaxSettingsDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<TaxSettingsDto>.Ok(ReadTaxSettings(document.RootElement), 200);
    }

    public async Task<ApiResult<TaxSettingsDto>> SaveTaxSettingsAsync(string taxpayerRegistration, string environment,
        CancellationToken cancellationToken)
    {
        var body = new { taxpayerRegistration, environment };
        var response = await SendAsync(HttpMethod.Put, "/tax-settings", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<TaxSettingsDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<TaxSettingsDto>.Ok(ReadTaxSettings(document.RootElement), 200);
    }

    public async Task<ApiResult<IReadOnlyList<TraceabilityEventDto>>> GetTraceabilityEventsAsync(string? query,
        string? status, CancellationToken cancellationToken)
    {
        var path = "/traceability/events?pageSize=200";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            path += "&status=" + Uri.EscapeDataString(status.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<TraceabilityEventDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<TraceabilityEventDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new TraceabilityEventDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "eventType") ?? string.Empty,
                    ReadDateTime(element, "eventTime") ?? DateTimeOffset.UtcNow,
                    ReadString(element, "submittedStatus") ?? "PENDING",
                    ReadString(element, "locationReference"),
                    ReadGuid(element, "batchId") ?? Guid.Empty,
                    ReadString(element, "batchNumber") ?? string.Empty,
                    ReadString(element, "batchStatus") ?? string.Empty,
                    ReadString(element, "sku") ?? string.Empty,
                    ReadString(element, "medicineNameAr") ?? string.Empty,
                    ReadString(element, "medicineNameEn") ?? string.Empty,
                    ReadString(element, "serialNumber")));
            }
        }

        return ApiResult<IReadOnlyList<TraceabilityEventDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<bool>> RetryTraceabilityEventAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/traceability/events/{id}/retry", null, cancellationToken);
        return response.IsSuccessStatusCode
            ? ApiResult<bool>.Ok(true, 200)
            : ApiResult<bool>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
    }

    public async Task<ApiResult<bool>> QuarantineBatchAsync(Guid batchId, string reason, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/traceability/batches/{batchId}/quarantine",
            new { reason }, cancellationToken);
        return response.IsSuccessStatusCode
            ? ApiResult<bool>.Ok(true, 200)
            : ApiResult<bool>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
    }

    private static TaxSettingsDto ReadTaxSettings(JsonElement element)
    {
        var environments = new List<string>();
        if (TryGetProperty(element, "environments") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } value)
                {
                    environments.Add(value);
                }
            }
        }

        return new TaxSettingsDto(
            ReadString(element, "taxpayerRegistration") ?? string.Empty,
            ReadString(element, "environment") ?? "TEST",
            environments,
            ReadBool(element, "ready") ?? false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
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

    private static ShiftDto ReadShift(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadGuid(element, "registerId") ?? Guid.Empty,
        ReadDecimal(element, "openingAmount") ?? 0m,
        ReadString(element, "status") ?? "OPEN",
        ReadDateTime(element, "openedAt") ?? DateTimeOffset.UtcNow);

    private static DateOnly? ReadDate(JsonElement element, params string[] names)
    {
        var text = ReadString(element, names);
        return DateOnly.TryParse(text, out var value) ? value : null;
    }

    private static DateTimeOffset? ReadDateTime(JsonElement element, params string[] names)
    {
        var text = ReadString(element, names);
        return DateTimeOffset.TryParse(text, out var value) ? value : null;
    }

    internal static MedicinePage ParsePage(string body, int requestedPage, int requestedPageSize)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        var itemsNode = root.ValueKind == JsonValueKind.Array
            ? root
            : TryGetProperty(root, "items", "data", "results");

        var items = new List<MedicineDto>();
        if (itemsNode is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadMedicine(element));
            }
        }

        var total = root.ValueKind == JsonValueKind.Object
            ? ReadInt(root, "totalCount", "total", "count") ?? items.Count
            : items.Count;
        var page = root.ValueKind == JsonValueKind.Object ? ReadInt(root, "page", "pageNumber") ?? requestedPage : requestedPage;
        var pageSize = root.ValueKind == JsonValueKind.Object ? ReadInt(root, "pageSize") ?? requestedPageSize : requestedPageSize;

        return new MedicinePage(items, page, pageSize, total);
    }

    private static MedicineDto ReadMedicine(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadString(element, "sku") ?? string.Empty,
        ReadString(element, "nameAr", "name_ar") ?? string.Empty,
        ReadString(element, "nameEn", "name_en") ?? string.Empty,
        ReadString(element, "genericName", "generic_name"),
        ReadString(element, "dosageForm", "dosage_form", "pharmaceuticalForm", "pharmaceutical_form"),
        ReadString(element, "route"),
        ReadInt(element, "unitsPerPack", "units_per_pack"),
        ReadDecimal(element, "sellingPrice", "selling_price") ?? 0m,
        ReadBool(element, "requiresRx", "requires_rx", "prescriptionRequired", "prescription_required") ?? false,
        ReadString(element, "controlSchedule", "control_schedule", "controlledClass", "controlled_class") ?? "NONE",
        ReadBool(element, "isActive", "is_active") ?? true);

    private static async Task<ApiErrorBody> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(body))
        {
            return new ApiErrorBody(null, response.ReasonPhrase, null);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            return new ApiErrorBody(
                ReadString(root, "code"),
                ReadString(root, "message") ?? response.ReasonPhrase,
                ReadString(root, "messageAr", "message_ar"));
        }
        catch (JsonException)
        {
            return new ApiErrorBody(null, response.ReasonPhrase, null);
        }
    }

    private static JsonElement? TryGetProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement element, params string[] names)
    {
        var node = TryGetProperty(element, names);
        return node is { ValueKind: JsonValueKind.String } ? node.Value.GetString() : null;
    }

    private static int? ReadInt(JsonElement element, params string[] names)
    {
        var node = TryGetProperty(element, names);
        return node is { ValueKind: JsonValueKind.Number } && node.Value.TryGetInt32(out var value) ? value : null;
    }

    private static decimal? ReadDecimal(JsonElement element, params string[] names)
    {
        var node = TryGetProperty(element, names);
        if (node is { ValueKind: JsonValueKind.Number } && node.Value.TryGetDecimal(out var value))
        {
            return value;
        }

        if (node is { ValueKind: JsonValueKind.String } && decimal.TryParse(node.Value.GetString(), out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static bool? ReadBool(JsonElement element, params string[] names)
    {
        var node = TryGetProperty(element, names);
        return node?.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static Guid? ReadGuid(JsonElement element, params string[] names)
    {
        var text = ReadString(element, names);
        return Guid.TryParse(text, out var value) ? value : null;
    }
}
