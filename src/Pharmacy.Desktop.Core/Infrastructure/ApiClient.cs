using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Modules.Customers;
using Pharmacy.Desktop.Core.Modules.Receivables;

using Pharmacy.Desktop.Core.Modules.Delivery;

namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed partial class ApiClient : IApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient httpClient;
    private readonly SessionStore sessionStore;

    public ApiClient(HttpClient httpClient, SessionStore sessionStore)
    {
        this.httpClient = httpClient;
        this.sessionStore = sessionStore;
        basicData = new Modules.BasicData.BasicDataApiClient(httpClient, sessionStore);
    }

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
        // Through SendAsync, not straight to httpClient: this call used to be the one path that bypassed the
        // recording wrapper, so a machine with no server died here with a stack instead of naming the path.
        using var response = await SendAsync(HttpMethod.Get,
            $"/products?q={Uri.EscapeDataString(query ?? string.Empty)}&page={page}&pageSize={pageSize}",
            null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<MedicinePage>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return ApiResult<MedicinePage>.Ok(ParsePage(body, page, pageSize), 200);
    }

    public async Task<ApiResult<IReadOnlyList<MedicineDto>>> GetByBarcodeMatchesAsync(string code,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/barcodes/" + Uri.EscapeDataString(code.Trim()), null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<MedicineDto>>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var matches = new List<MedicineDto>();
        if (TryGetProperty(document.RootElement, "matches") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                matches.Add(ReadMedicine(element));
            }
        }

        return ApiResult<IReadOnlyList<MedicineDto>>.Ok(matches, 200);
    }

    public async Task<ApiResult<IReadOnlyList<LabelProductDto>>> GetLabelProductsAsync(
        IReadOnlyList<Guid> productIds, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, "/labels/products", new { productIds }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<LabelProductDto>>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<LabelProductDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new LabelProductDto(
                    ReadGuid(element, "productId") ?? Guid.Empty,
                    ReadString(element, "sku") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadDecimal(element, "sellingPrice") ?? 0m,
                    ReadString(element, "barcode") ?? string.Empty,
                    ReadString(element, "barcodeType") ?? string.Empty,
                    ReadBool(element, "isNew") ?? false,
                    ReadString(element, "internalCode") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<LabelProductDto>>.Ok(items, 200);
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
                    ReadDecimal(element, "unitCost") ?? 0m,
                    ReadString(element, "expiryPrecision") ?? "MONTH"));
            }
        }

        return ApiResult<IReadOnlyList<BatchDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<MedicineUnitDto>>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/products/{productId}/units", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<MedicineUnitDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<MedicineUnitDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new MedicineUnitDto(
                    element.GetProperty("id").GetGuid(),
                    element.GetProperty("nameEn").GetString() ?? "Unit",
                    element.TryGetProperty("nameAr", out var nameAr) && nameAr.ValueKind == JsonValueKind.String ? nameAr.GetString() : null,
                    element.GetProperty("conversion").GetDecimal(),
                    element.GetProperty("isBaseUnit").GetBoolean()));
            }
        }

        return ApiResult<IReadOnlyList<MedicineUnitDto>>.Ok(items, 200);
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
        IReadOnlyList<SalePaymentInput> payments, Guid? prescriptionId, Guid? customerId,
        CancellationToken cancellationToken, decimal? discountPercent = null, Guid? saleId = null)
    {
        var body = new
        {
            shiftId,
            saleId,
            prescriptionId,
            customerId,
            discountPercent,
            lines = lines.Select(line => new { batchId = line.BatchId, units = line.Units, unitId = line.UnitId }),
            payments = payments.Select(payment => new
            {
                method = payment.Method, amount = payment.Amount, tenderedAmount = payment.TenderedAmount
            })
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
        => await CreateSalesReturnAsync(saleId, reason, "CASH", lines, cancellationToken);

    public async Task<ApiResult<ReturnResultDto>> CreateSalesReturnAsync(Guid saleId, string? reason, string refundMethod,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken)
    {
        var body = new
        {
            reason,
            refundMethod,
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
            results,
            ReadString(root, "refundMethod") ?? refundMethod), 201);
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

    public async Task<ApiResult<IReadOnlyList<CashMovementDto>>> GetCashMovementsAsync(Guid? shiftId,
        CancellationToken cancellationToken)
    {
        var path = shiftId is { } id ? $"/cash-movements?shiftId={id}" : "/cash-movements";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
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
                    ReadDateTime(element, "createdAt") ?? DateTimeOffset.MinValue,
                    ReadString(element, "createdByName"),
                    ReadString(element, "kind"),
                    ReadString(element, "containerName")));
            }
        }

        return ApiResult<IReadOnlyList<CashMovementDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<CashContainerDto>>> GetCashContainersAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/cash-containers", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<CashContainerDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<CashContainerDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new CashContainerDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "containerType") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<CashContainerDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<SupplierBalanceDto>>> GetSupplierBalancesAsync(string? query,
        CancellationToken cancellationToken)
    {
        var path = "/supplier-balances?pageSize=200";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SupplierBalanceDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<SupplierBalanceDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new SupplierBalanceDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "supplierCode") ?? string.Empty,
                    ReadString(element, "name") ?? string.Empty,
                    ReadString(element, "phone"),
                    ReadDecimal(element, "openingBalance") ?? 0m,
                    ReadDecimal(element, "purchased") ?? 0m,
                    ReadDecimal(element, "paid") ?? 0m,
                    ReadDecimal(element, "owed") ?? 0m));
            }
        }

        return ApiResult<IReadOnlyList<SupplierBalanceDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<SupplierPaymentDto>>> GetSupplierPaymentsAsync(Guid? supplierId,
        DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var path = $"/supplier-payments?from={FormatDate(from)}&to={FormatDate(to)}&pageSize=200";
        if (supplierId is { } id)
        {
            path += $"&supplierId={id}";
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SupplierPaymentDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<SupplierPaymentDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadSupplierPayment(element));
            }
        }

        return ApiResult<IReadOnlyList<SupplierPaymentDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<SupplierPaymentDto>> CreateSupplierPaymentAsync(SupplierPaymentInput input,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            supplierId = input.SupplierId,
            amount = input.Amount,
            paymentMethod = input.PaymentMethod,
            reference = input.Reference,
            cashContainerId = input.CashContainerId,
            notes = input.Notes
        };

        var response = await SendAsync(HttpMethod.Post, "/supplier-payments", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<SupplierPaymentDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (TryGetProperty(document.RootElement, "payment") is { } payment)
        {
            return ApiResult<SupplierPaymentDto>.Ok(ReadSupplierPayment(payment), 200);
        }

        return ApiResult<SupplierPaymentDto>.Fail(
            new ApiErrorBody("INVALID_RESPONSE", "The server did not return the payment it stored.", null), 500);
    }

    private static SupplierPaymentDto ReadSupplierPayment(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadString(element, "number") ?? string.Empty,
        ReadGuid(element, "supplierId") ?? Guid.Empty,
        ReadString(element, "supplierName") ?? string.Empty,
        ReadDateTime(element, "paidAt") ?? DateTimeOffset.MinValue,
        ReadDecimal(element, "amount") ?? 0m,
        ReadString(element, "paymentMethod") ?? "CASH",
        ReadString(element, "reference"),
        ReadString(element, "containerName"),
        ReadString(element, "createdByName"));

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
        ReadString(element, "status") ?? "OPEN",
        ReadDecimal(element, "cashTotal") ?? 0m,
        ReadDecimal(element, "instapayTotal") ?? 0m,
        ReadDecimal(element, "walletTotal") ?? 0m,
        ReadDecimal(element, "creditTotal") ?? 0m,
        ReadDecimal(element, "expensesTotal") ?? 0m,
        ReadDecimal(element, "cashInTotal") ?? 0m,
        ReadDecimal(element, "cashOutTotal") ?? 0m,
        ReadDecimal(element, "refundTotal") ?? 0m,
        ReadDecimal(element, "expectedCash") ?? 0m,
        ReadString(element, "openedByName"),
        ReadString(element, "closedByName"));

    public async Task<ApiResult<IReadOnlyList<SalesReturnRowDto>>> GetSalesReturnsAsync(DateOnly from, DateOnly to,
        string? invoiceNumber, CancellationToken cancellationToken)
    {
        var path = $"/sales-returns?from={FormatDate(from)}&to={FormatDate(to)}&pageSize=200";
        if (!string.IsNullOrWhiteSpace(invoiceNumber))
        {
            path += "&invoiceNumber=" + Uri.EscapeDataString(invoiceNumber.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SalesReturnRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<SalesReturnRowDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadSalesReturnRow(element));
            }
        }

        return ApiResult<IReadOnlyList<SalesReturnRowDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<SalesReturnDetailDto>> GetSalesReturnAsync(Guid returnId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/sales-returns/{returnId}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<SalesReturnDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var lines = new List<SalesReturnItemDto>();
        if (TryGetProperty(root, "lines") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                lines.Add(new SalesReturnItemDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "sku") ?? string.Empty,
                    ReadDecimal(element, "quantity") ?? 0m,
                    ReadDecimal(element, "refundAmount") ?? 0m,
                    ReadBool(element, "restockable") ?? false));
            }
        }

        var header = ReadSalesReturnRow(root);
        return ApiResult<SalesReturnDetailDto>.Ok(new SalesReturnDetailDto(header.Id, header.ReturnNumber,
            header.InvoiceNumber, header.ReturnedAt, header.Reason, header.TotalRefund, header.RefundMethod,
            header.Status, header.CreatedByName, lines), 200);
    }

    public async Task<ApiResult<IReadOnlyList<ExpenseCategoryDto>>> GetExpenseCategoriesAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/expense-categories", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ExpenseCategoryDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ExpenseCategoryDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new ExpenseCategoryDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<ExpenseCategoryDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<IReadOnlyList<ExpenseRowDto>>> GetExpensesAsync(DateOnly from, DateOnly to,
        Guid? categoryId, CancellationToken cancellationToken)
    {
        var path = $"/expenses?from={FormatDate(from)}&to={FormatDate(to)}&pageSize=200";
        if (categoryId is { } id)
        {
            path += $"&categoryId={id}";
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ExpenseRowDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ExpenseRowDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadExpense(element));
            }
        }

        return ApiResult<IReadOnlyList<ExpenseRowDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<ExpenseRowDto>> SaveExpenseAsync(Guid? expenseId, ExpenseWriteInput write,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            categoryId = write.CategoryId,
            description = write.Description,
            amount = write.Amount,
            expenseDate = FormatDate(write.ExpenseDate),
            paymentMethod = write.PaymentMethod,
            cashContainerId = write.CashContainerId,
            rowVersion = write.RowVersion
        };

        var response = expenseId is { } id
            ? await SendAsync(HttpMethod.Put, $"/expenses/{id}", body, cancellationToken)
            : await SendAsync(HttpMethod.Post, "/expenses", body, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ExpenseRowDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<ExpenseRowDto>.Ok(ReadExpense(document.RootElement), 200);
    }


    private static SalesReturnRowDto ReadSalesReturnRow(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadString(element, "returnNumber") ?? string.Empty,
        ReadString(element, "invoiceNumber") ?? string.Empty,
        ReadDateTime(element, "returnedAt") ?? DateTimeOffset.MinValue,
        ReadString(element, "reason") ?? string.Empty,
        ReadDecimal(element, "totalRefund") ?? 0m,
        ReadString(element, "refundMethod") ?? "CASH",
        ReadInt(element, "itemCount") ?? 0,
        ReadString(element, "createdByName"),
        ReadString(element, "status") ?? "POSTED");

    private static ExpenseRowDto ReadExpense(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadString(element, "number") ?? string.Empty,
        ReadDate(element, "expenseDate") ?? DateOnly.FromDateTime(DateTime.Now),
        ReadGuid(element, "categoryId") ?? Guid.Empty,
        ReadString(element, "categoryNameEn") ?? string.Empty,
        ReadString(element, "categoryNameAr") ?? string.Empty,
        ReadString(element, "description") ?? string.Empty,
        ReadDecimal(element, "amount") ?? 0m,
        ReadString(element, "paymentMethod") ?? "CASH",
        ReadString(element, "containerName"),
        ReadString(element, "createdByName"),
        ReadString(element, "status") ?? "POSTED",
        ReadInt(element, "rowVersion") ?? 0,
        ReadGuid(element, "cashContainerId"));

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

    public async Task<ApiResult<IReadOnlyList<ApproverDto>>> GetApproversAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/api/v1/users?page=1&pageSize=200", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<ApproverDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<ApproverDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                if (TryGetProperty(element, "isActive") is { ValueKind: JsonValueKind.False })
                {
                    continue;
                }

                items.Add(new ApproverDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "username") ?? string.Empty,
                    ReadString(element, "fullName") ?? string.Empty));
            }
        }

        return ApiResult<IReadOnlyList<ApproverDto>>.Ok(items, 200);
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

    public async Task<ApiResult<CustomerStatementDto>> GetCustomerStatementAsync(Guid customerId, DateOnly from,
        DateOnly to, CancellationToken cancellationToken)
    {
        var path = $"/customers/{customerId}/statement?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<CustomerStatementDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var items = new List<CustomerStatementLineDto>();
        if (TryGetProperty(root, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new CustomerStatementLineDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    element.TryGetProperty("entryDate", out var date) ? date.GetDateTimeOffset() : default,
                    ReadString(element, "documentType") ?? string.Empty,
                    ReadString(element, "documentNumber") ?? string.Empty,
                    ReadDecimal(element, "debit") ?? 0m,
                    ReadDecimal(element, "credit") ?? 0m,
                    ReadDecimal(element, "balanceAfter") ?? 0m));
            }
        }

        return ApiResult<CustomerStatementDto>.Ok(new CustomerStatementDto(customerId, from, to,
            ReadDecimal(root, "openingBalance") ?? 0m, ReadDecimal(root, "closingBalance") ?? 0m,
            ReadDecimal(root, "totalDebit") ?? 0m, ReadDecimal(root, "totalCredit") ?? 0m, items), 200);
    }

    public async Task<ApiResult<ReceivablesPageDto>> GetReceivablesAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/customers/receivables", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ReceivablesPageDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var rows = new List<ReceivableRowDto>();
        if (TryGetProperty(root, "customers") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                rows.Add(new ReceivableRowDto(
                    ReadGuid(element, "customerId") ?? Guid.Empty,
                    ReadString(element, "customerCode") ?? string.Empty,
                    ReadString(element, "fullName") ?? string.Empty,
                    ReadString(element, "phone"),
                    ReadDecimal(element, "balance") ?? 0m,
                    ReadDecimal(element, "creditLimit") ?? 0m,
                    ReadDecimal(element, "creditAvailable") ?? 0m,
                    element.TryGetProperty("isBlacklisted", out var blacklisted) && blacklisted.ValueKind == JsonValueKind.True,
                    element.TryGetProperty("oldestOpenDate", out var oldest) ? oldest.GetDateTimeOffset() : default,
                    (int)(ReadDecimal(element, "daysOutstanding") ?? 0m),
                    ReadDecimal(element, "current") ?? 0m,
                    ReadDecimal(element, "days31To60") ?? 0m,
                    ReadDecimal(element, "days61To90") ?? 0m,
                    ReadDecimal(element, "over90") ?? 0m));
            }
        }

        return ApiResult<ReceivablesPageDto>.Ok(new ReceivablesPageDto(
            ReadDecimal(root, "totalOwed") ?? 0m, (int)(ReadDecimal(root, "count") ?? 0m), rows), 200);
    }

    public async Task<ApiResult<CustomerPaymentResultDto>> TakeCustomerPaymentAsync(Guid customerId, decimal amount,
        string method, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/customers/{customerId}/payments",
            new { amount, method }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<CustomerPaymentResultDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        return ApiResult<CustomerPaymentResultDto>.Ok(new CustomerPaymentResultDto(
            ReadGuid(root, "paymentId") ?? Guid.Empty,
            ReadString(root, "paymentNumber") ?? string.Empty,
            ReadGuid(root, "customerId") ?? Guid.Empty,
            ReadString(root, "customerName") ?? string.Empty,
            ReadDecimal(root, "amount") ?? 0m,
            ReadString(root, "method") ?? string.Empty,
            ReadDecimal(root, "balanceBefore") ?? 0m,
            ReadDecimal(root, "balanceAfter") ?? 0m,
            ReadGuid(root, "shiftId")), 200);
    }

    public async Task<ApiResult<DeliveryOrdersPageDto>> GetDeliveryOrdersAsync(string? status, CancellationToken cancellationToken)
    {
        var path = string.IsNullOrWhiteSpace(status)
            ? "/delivery-orders"
            : $"/delivery-orders?status={Uri.EscapeDataString(status)}";
        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<DeliveryOrdersPageDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var items = new List<DeliveryOrderRowDto>();
        if (TryGetProperty(root, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(ReadDeliveryOrderRow(element));
            }
        }

        var counts = new DeliveryOrderCountsDto(0, 0, 0);
        if (TryGetProperty(root, "counts") is { ValueKind: JsonValueKind.Object } countsElement)
        {
            counts = new DeliveryOrderCountsDto(
                (int)(ReadDecimal(countsElement, "pending") ?? 0m),
                (int)(ReadDecimal(countsElement, "outForDelivery") ?? 0m),
                (int)(ReadDecimal(countsElement, "delivered") ?? 0m));
        }

        return ApiResult<DeliveryOrdersPageDto>.Ok(new DeliveryOrdersPageDto(counts, items), 200);
    }

    public async Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/couriers", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<CourierDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var couriers = new List<CourierDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                couriers.Add(new CourierDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "fullName") ?? string.Empty,
                    ReadString(element, "phone") ?? string.Empty,
                    element.TryGetProperty("isActive", out var active) && active.ValueKind == JsonValueKind.True));
            }
        }

        return ApiResult<IReadOnlyList<CourierDto>>.Ok(couriers, 200);
    }

    public async Task<ApiResult<DeliveryOrderDetailDto>> DispatchDeliveryOrderAsync(Guid id, Guid? courierId,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/delivery-orders/{id}/dispatch", new { courierId },
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<DeliveryOrderDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<DeliveryOrderDetailDto>.Ok(ReadDeliveryOrderDetail(document.RootElement), 200);
    }

    public async Task<ApiResult<DeliveryOrderDetailDto>> MarkDeliveryOrderDeliveredAsync(Guid id,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/delivery-orders/{id}/deliver", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<DeliveryOrderDetailDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<DeliveryOrderDetailDto>.Ok(ReadDeliveryOrderDetail(document.RootElement), 200);
    }

    private static DeliveryOrderRowDto ReadDeliveryOrderRow(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadGuid(element, "saleId") ?? Guid.Empty,
        ReadString(element, "invoiceNumber") ?? string.Empty,
        ReadDecimal(element, "saleTotal") ?? 0m,
        ReadString(element, "deliveryAddress") ?? string.Empty,
        ReadDecimal(element, "deliveryFee") ?? 0m,
        ReadDecimal(element, "codAmount") ?? 0m,
        ReadString(element, "status") ?? string.Empty,
        ReadGuid(element, "courierId"),
        ReadString(element, "courierName") ?? string.Empty,
        ReadNullableDate(element, "dispatchedAt"),
        ReadNullableDate(element, "deliveredAt"),
        ReadNullableDate(element, "saleDate") ?? default);

    private static DeliveryOrderDetailDto ReadDeliveryOrderDetail(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadGuid(element, "saleId") ?? Guid.Empty,
        ReadString(element, "invoiceNumber") ?? string.Empty,
        ReadString(element, "deliveryAddress") ?? string.Empty,
        ReadDecimal(element, "deliveryFee") ?? 0m,
        ReadDecimal(element, "codAmount") ?? 0m,
        ReadString(element, "status") ?? string.Empty,
        ReadGuid(element, "courierId"),
        ReadString(element, "courierName") ?? string.Empty,
        ReadNullableDate(element, "dispatchedAt"),
        ReadNullableDate(element, "deliveredAt"));

    private static DateTimeOffset? ReadNullableDate(JsonElement element, string name) =>
        TryGetProperty(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetDateTimeOffset() : null;

    private static CustomerDto ReadCustomer(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadString(element, "customerCode") ?? string.Empty,
        ReadString(element, "fullName") ?? string.Empty,
        ReadString(element, "phone"),
        ReadString(element, "address"),
        ReadDecimal(element, "creditLimit") ?? 0m,
        element.TryGetProperty("isActive", out var active) && active.ValueKind == JsonValueKind.True,
        (int)(ReadDecimal(element, "rowVersion") ?? 0m));


    public async Task<ApiResult<ImportPreviewDto>> ImportPreviewAsync(string filePath, string barcodePolicy,
        CancellationToken cancellationToken)
    {
        // A path the pharmacist typed that is not there has to come back as a sentence on the screen. It used
        // to throw out of the window and take the capture with it.
        if (!File.Exists(filePath))
        {
            return ApiResult<ImportPreviewDto>.Fail(
                new ApiErrorBody("FILE_NOT_FOUND", "The file was not found: " + filePath, null), 404);
        }

        using var content = ImportForm(filePath, barcodePolicy);
        var response = await SendAsync(HttpMethod.Post, "/products/import/preview", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ImportPreviewDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var counts = root.GetProperty("counts");
        var rows = new List<ImportPreviewRowDto>();
        foreach (var row in root.GetProperty("samples").EnumerateArray())
        {
            rows.Add(new ImportPreviewRowDto(
                row.GetProperty("rowNumber").GetInt32(),
                row.GetProperty("status").GetString() ?? string.Empty,
                row.GetProperty("name").GetString() ?? string.Empty,
                row.GetProperty("company").GetString(),
                row.GetProperty("barcode").GetString(),
                row.GetProperty("reason").GetString()));
        }

        return ApiResult<ImportPreviewDto>.Ok(new ImportPreviewDto(
            root.GetProperty("fileName").GetString() ?? Path.GetFileName(filePath),
            root.GetProperty("totalRows").GetInt32(),
            new ImportCountsDto(counts.GetProperty("ADD").GetInt32(), counts.GetProperty("DUPLICATE").GetInt32(),
                counts.GetProperty("CONFLICT").GetInt32(), counts.GetProperty("ERROR").GetInt32()),
            rows,
            root.GetProperty("conflictCount").GetInt32(),
            ReadCount(root, "withPackSize"),
            ReadCount(root, "needsPackSize"),
            ReadNeedsRows(root),
            ReadCount(root, "singleContainers")), 200);
    }

    public async Task<ApiResult<ImportBatchResultDto>> ImportBatchAsync(string filePath, int from, int count,
        string barcodePolicy, CancellationToken cancellationToken)
    {
        using var content = ImportForm(filePath, barcodePolicy);
        content.Add(new StringContent(from.ToString(System.Globalization.CultureInfo.InvariantCulture)), "from");
        content.Add(new StringContent(count.ToString(System.Globalization.CultureInfo.InvariantCulture)), "count");

        var response = await SendAsync(HttpMethod.Post, "/products/import", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ImportBatchResultDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var failures = new List<string>();
        if (root.TryGetProperty("failures", out var failureRows) && failureRows.ValueKind == JsonValueKind.Array)
        {
            foreach (var failure in failureRows.EnumerateArray())
            {
                failures.Add("row " + failure.GetProperty("rowNumber").GetInt32() + ": " +
                             (failure.GetProperty("reason").GetString() ?? string.Empty));
            }
        }

        return ApiResult<ImportBatchResultDto>.Ok(new ImportBatchResultDto(
            root.GetProperty("from").GetInt32(),
            root.GetProperty("processed").GetInt32(),
            root.GetProperty("next").GetInt32(),
            root.GetProperty("hasMore").GetBoolean(),
            root.GetProperty("added").GetInt32(),
            root.GetProperty("skipped").GetInt32(),
            root.GetProperty("failed").GetInt32(),
            failures,
            ReadCount(root, "withPackSize"),
            ReadCount(root, "needsPackSize"),
            ReadNeedsRows(root),
            ReadCount(root, "singleContainers")), 200);
    }

    private static int ReadCount(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;

    private static IReadOnlyList<ImportNeedsRowDto> ReadNeedsRows(JsonElement root)
    {
        var rows = new List<ImportNeedsRowDto>();
        if (root.TryGetProperty("needsSamples", out var samples) && samples.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in samples.EnumerateArray())
            {
                rows.Add(new ImportNeedsRowDto(
                    row.GetProperty("rowNumber").GetInt32(),
                    row.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null,
                    row.GetProperty("name").GetString() ?? string.Empty,
                    row.TryGetProperty("form", out var form) && form.ValueKind == JsonValueKind.String ? form.GetString() : null));
            }
        }

        return rows;
    }

    private static MultipartFormDataContent ImportForm(string filePath, string barcodePolicy)
    {
        var content = new MultipartFormDataContent();
        var stream = File.OpenRead(filePath);
        var file = new StreamContent(stream);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
        content.Add(file, "file", Path.GetFileName(filePath));
        content.Add(new StringContent(barcodePolicy), "barcodePolicy");
        return content;
    }

    public async Task<ApiResult<ProductEditDto>> GetProductAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, $"/products/{id}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ProductEditDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<ProductEditDto>.Ok(ReadProduct(document.RootElement), 200);
    }

    public async Task<ApiResult<ProductEditDto>> SaveProductAsync(ProductWrite product, CancellationToken cancellationToken)
    {
        var body = new
        {
            sku = product.Sku,
            nameEn = product.NameEn,
            nameAr = product.NameAr,
            genericName = product.GenericName,
            dosageForm = product.DosageForm,
            unitsPerPack = product.UnitsPerPack,
            sellingPrice = product.SellingPrice,
            requiresRx = product.RequiresRx,
            controlSchedule = product.ControlSchedule,
            rowVersion = product.RowVersion,
            priceChangeReason = product.PriceChangeReason,
            defaultLocationCode = product.DefaultLocationCode
        };

        var isNew = product.Id is null;
        var path = isNew ? "/products" : $"/products/{product.Id}";
        var response = await SendAsync(isNew ? HttpMethod.Post : HttpMethod.Put, path, body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<ProductEditDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<ProductEditDto>.Ok(ReadProduct(document.RootElement), isNew ? 201 : 200);
    }

    private static ProductEditDto ReadProduct(JsonElement element) => new(
        ReadGuid(element, "id") ?? Guid.Empty,
        ReadString(element, "sku") ?? string.Empty,
        ReadString(element, "nameEn") ?? string.Empty,
        ReadString(element, "nameAr") ?? string.Empty,
        ReadString(element, "genericName"),
        ReadString(element, "dosageForm"),
        ReadDecimal(element, "unitsPerPack") is { } pack ? (int)pack : null,
        ReadDecimal(element, "sellingPrice") ?? 0m,
        element.TryGetProperty("requiresRx", out var requiresRx) && requiresRx.ValueKind == JsonValueKind.True,
        ReadString(element, "controlSchedule"),
        !(element.TryGetProperty("isActive", out var isActive) && isActive.ValueKind == JsonValueKind.False),
        ReadDecimal(element, "rowVersion") is { } version ? (int)version : 0,
        null,
        ReadDecimal(element, "lastPrice"),
        ReadDecimal(element, "previousPrice"),
        ReadString(element, "lastPriceReason"),
        ReadDateTime(element, "lastPriceChangedAt"),
        ReadString(element, "defaultLocationCode"));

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
                    ReadDecimal(element, "onHand") ?? 0m,
                    ReadDecimal(element, "sold30") ?? 0m,
                    ReadDecimal(element, "returned30") ?? 0m));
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
        string? scope, Guid? parentCountId, CancellationToken cancellationToken)
    {
        var body = new
        {
            scope,
            parentCountId,
            lines = lines.Select(line => new { batchId = line.BatchId, countedQuantity = line.CountedQuantity, reason = line.Reason })
        };

        var response = await SendAsync(HttpMethod.Post, "/stock-counts", body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<StockCountDetailDto>.Fail(await ReadProblemAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<StockCountDetailDto>.Ok(ReadStockCount(document.RootElement), (int)response.StatusCode);
    }

    public async Task<ApiResult<StockCountDetailDto>> PostStockCountAsync(Guid stockCountId, Guid? approverId,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/stock-counts/{stockCountId}/post", new { approverId }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<StockCountDetailDto>.Fail(await ReadProblemAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<StockCountDetailDto>.Ok(ReadStockCount(document.RootElement), (int)response.StatusCode);
    }

    public async Task<ApiResult<StockCountDetailDto>> ApproveStockCountAsync(Guid stockCountId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, $"/stock-counts/{stockCountId}/approve", null, cancellationToken);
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

    public async Task<ApiResult<StockCountPage>> SearchStockCountsAsync(DateOnly? from, DateOnly? to, string? status,
        string? scope, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (from is { } fromDate)
        {
            query.Add("from=" + FormatDate(fromDate));
        }

        if (to is { } toDate)
        {
            query.Add("to=" + FormatDate(toDate));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query.Add("status=" + Uri.EscapeDataString(status.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(scope))
        {
            query.Add("scope=" + Uri.EscapeDataString(scope.Trim()));
        }

        var response = await SendAsync(HttpMethod.Get, "/stock-counts?" + string.Join("&", query), null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<StockCountPage>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var items = new List<StockCountRowDto>();
        if (TryGetProperty(root, "items") is { ValueKind: JsonValueKind.Array } rows)
        {
            foreach (var element in rows.EnumerateArray())
            {
                items.Add(new StockCountRowDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "countNumber") ?? string.Empty,
                    ReadString(element, "status") ?? string.Empty,
                    ReadString(element, "scope"),
                    ReadDateTime(element, "createdAt") ?? DateTimeOffset.MinValue,
                    ReadDateTime(element, "approvedAt"),
                    ReadString(element, "countedBy"),
                    ReadString(element, "approvedBy"),
                    ReadString(element, "parentCountNumber"),
                    ReadInt(element, "lineCount") ?? 0,
                    ReadInt(element, "varianceCount") ?? 0,
                    ReadDecimal(element, "netDifference") ?? 0m));
            }
        }

        var pageNumber = ReadInt(root, "page") ?? page;
        var size = ReadInt(root, "pageSize") ?? pageSize;
        var total = ReadInt(root, "totalCount") ?? items.Count;
        return ApiResult<StockCountPage>.Ok(new StockCountPage(items, pageNumber, size, total), 200);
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
                    difference,
                    ReadString(line, "sku") ?? string.Empty,
                    ReadString(line, "nameAr") ?? string.Empty,
                    ReadString(line, "nameEn") ?? string.Empty,
                    ReadString(line, "batchNumber") ?? string.Empty,
                    ReadDate(line, "expiryDate") ?? DateOnly.MinValue,
                    ReadString(line, "reason")));
            }
        }

        return new StockCountDetailDto(
            ReadGuid(element, "id") ?? Guid.Empty,
            ReadString(element, "countNumber") ?? string.Empty,
            ReadString(element, "status") ?? "COUNTING",
            ReadString(element, "scope"),
            ReadDateTime(element, "createdAt") ?? DateTimeOffset.Now,
            ReadGuid(element, "parentCountId"),
            ReadString(element, "parentCountNumber"),
            ReadGuid(element, "countedByUserId"),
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
                    ReadDecimal(element, "onHand") ?? 0m,
                    ReadGuid(element, "batchId") ?? Guid.Empty,
                    ReadDecimal(element, "unitCost") ?? 0m,
                    ReadString(element, "status") ?? "ACTIVE",
                    ReadInt(element, "daysLeft") ?? 0,
                    ReadGuid(element, "productId") ?? Guid.Empty,
                    !(ReadString(element, "sourceDocument") ?? string.Empty)
                        .Contains("expiry not stated", StringComparison.OrdinalIgnoreCase)));
            }
        }

        return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<string>> QuarantineBatchAsync(Guid batchId, string reason, CancellationToken cancellationToken) =>
        await BatchActionAsync($"/traceability/batches/{batchId}/quarantine", reason, cancellationToken);

    public async Task<ApiResult<string>> ReleaseBatchAsync(Guid batchId, string reason, CancellationToken cancellationToken) =>
        await BatchActionAsync($"/traceability/batches/{batchId}/release", reason, cancellationToken);

    private async Task<ApiResult<string>> BatchActionAsync(string path, string reason, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Post, path, new { reason }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<string>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var message = ReadString(document.RootElement, "message") ?? string.Empty;
        return ApiResult<string>.Ok(message, (int)response.StatusCode);
    }

    public async Task<ApiResult<SupplierReturnDraftDto>> CreateDraftSupplierReturnAsync(Guid batchId, decimal quantity,
        string reason, CancellationToken cancellationToken)
    {
        var body = new
        {
            reason,
            returnType = "EXPIRY",
            draft = true,
            lines = new[] { new { batchId, quantity } }
        };

        return await SendSupplierReturnAsync(HttpMethod.Post, "/supplier-returns", body, cancellationToken);
    }

    public async Task<ApiResult<SupplierReturnDraftDto>> PostSupplierReturnAsync(Guid returnId,
        CancellationToken cancellationToken)
    {
        return await SendSupplierReturnAsync(HttpMethod.Post, $"/supplier-returns/{returnId}/post", null, cancellationToken);
    }

    private async Task<ApiResult<SupplierReturnDraftDto>> SendSupplierReturnAsync(HttpMethod method, string path, object? body,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(method, path, body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<SupplierReturnDraftDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var draft = new SupplierReturnDraftDto(
            ReadGuid(root, "id") ?? Guid.Empty,
            ReadString(root, "returnNumber") ?? string.Empty,
            ReadString(root, "status") ?? string.Empty,
            ReadDecimal(root, "totalCredit") ?? 0m);

        return ApiResult<SupplierReturnDraftDto>.Ok(draft, (int)response.StatusCode);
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
        ReadString(element, "dose"),
        ReadString(element, "frequency"),
        ReadString(element, "duration"),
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

    public async Task<ApiResult<AdminUserPage>> GetUsersAsync(string? query, int page, int pageSize, CancellationToken cancellationToken)
    {
        var path = $"/api/v1/users?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<AdminUserPage>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var items = new List<AdminUserDto>();
        if (TryGetProperty(root, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new AdminUserDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "username") ?? string.Empty,
                    ReadString(element, "fullName") ?? string.Empty,
                    ReadString(element, "phone"),
                    ReadString(element, "licenseNumber"),
                    ReadBool(element, "isActive") ?? true,
                    ReadBool(element, "mustChangePassword") ?? false,
                    ReadDateTime(element, "lockedUntil"),
                    ReadDateTime(element, "lastLoginAt"),
                    ReadInt(element, "rowVersion") ?? 0,
                    ReadStringArray(element, "roles")));
            }
        }

        return ApiResult<AdminUserPage>.Ok(new AdminUserPage(
            items,
            ReadInt(root, "page") ?? page,
            ReadInt(root, "pageSize") ?? pageSize,
            ReadInt(root, "totalCount") ?? items.Count), 200);
    }

    public async Task<ApiResult<RoleCatalogDto>> GetRolesAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/api/v1/roles", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<RoleCatalogDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;

        var roles = new List<AdminRoleDto>();
        if (TryGetProperty(root, "roles") is { ValueKind: JsonValueKind.Array } roleArray)
        {
            foreach (var element in roleArray.EnumerateArray())
            {
                roles.Add(new AdminRoleDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "name") ?? string.Empty,
                    ReadString(element, "description"),
                    ReadBool(element, "isReadOnly") ?? false,
                    ReadStringArray(element, "permissions")));
            }
        }

        var permissions = new List<AdminPermissionDto>();
        if (TryGetProperty(root, "permissions") is { ValueKind: JsonValueKind.Array } permissionArray)
        {
            foreach (var element in permissionArray.EnumerateArray())
            {
                permissions.Add(new AdminPermissionDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "code") ?? string.Empty,
                    ReadString(element, "module") ?? string.Empty,
                    ReadString(element, "description")));
            }
        }

        return ApiResult<RoleCatalogDto>.Ok(new RoleCatalogDto(roles, permissions), 200);
    }

    public async Task<ApiResult<IReadOnlyList<SystemSettingDto>>> GetSettingsAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/api/v1/settings", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<SystemSettingDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var settings = new List<SystemSettingDto>();

        // The settings controller answers with a bare array, so accept both shapes.
        var rows = root.ValueKind == JsonValueKind.Array ? root : TryGetProperty(root, "items");
        if (rows is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                settings.Add(ReadSetting(element));
            }
        }

        return ApiResult<IReadOnlyList<SystemSettingDto>>.Ok(settings, 200);
    }

    public async Task<ApiResult<SystemSettingDto>> UpdateSettingAsync(string key, string valueJson, int rowVersion,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Put, $"/api/v1/settings/{Uri.EscapeDataString(key)}",
            new { valueJson, rowVersion }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<SystemSettingDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<SystemSettingDto>.Ok(ReadSetting(document.RootElement), 200);
    }

    private static SystemSettingDto ReadSetting(JsonElement element) => new(
        ReadString(element, "key") ?? string.Empty,
        ReadGuid(element, "branchId"),
        ReadString(element, "valueJson") ?? "null",
        ReadString(element, "description"),
        ReadInt(element, "rowVersion") ?? 0,
        ReadDateTime(element, "updatedAt") ?? DateTimeOffset.MinValue);

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, params string[] names)
    {
        if (TryGetProperty(element, names) is not { ValueKind: JsonValueKind.Array } array)
        {
            return Array.Empty<string>();
        }

        return array.EnumerateArray()
            .Where(value => value.ValueKind == JsonValueKind.String)
            .Select(value => value.GetString()!)
            .ToList();
    }

    /// <summary>
    /// Every call that could not reach a server, by path. A screen that still needs the server on a machine
    /// with no server has to be named, not photographed: the capture reads this list and fails with it.
    /// </summary>
    public static System.Collections.Concurrent.ConcurrentBag<string> UnreachableCalls { get; } = new();

    /// <summary>What a screen says when the program cannot reach its server at all.</summary>
    public const string NoServerCode = "NO_SERVER";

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

        try
        {
            return await httpClient.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            // A machine with no server used to throw out of the screen and take the window with it. The call
            // becomes an answer the screen already knows how to show, and the path is recorded so the capture
            // can say which screens still need a server.
            UnreachableCalls.Add(method + " " + path);
            return NoServerResponse(path);
        }
    }

    private static HttpResponseMessage NoServerResponse(string path)
    {
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            code = NoServerCode,
            message = "The program could not reach its server, and this screen has no in-process path yet: " + path,
            messageAr = "البرنامج مش قادر يوصل للسيرفر، والشاشة دي لسه مالهاش طريق مباشر لقاعدة البيانات."
        }, JsonOptions);

        return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        };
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
        ReadBool(element, "isActive", "is_active") ?? true,
        ReadString(element, "defaultLocationCode", "default_location_code"));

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
    public async Task<ApiResult<IReadOnlyList<PatientSummaryDto>>> SearchPatientsAsync(string? query,
        CancellationToken cancellationToken)
    {
        var path = "/patients?limit=100";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += "&q=" + Uri.EscapeDataString(query.Trim());
        }

        var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<PatientSummaryDto>>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<PatientSummaryDto>();
        if (TryGetProperty(document.RootElement, "items") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var element in array.EnumerateArray())
            {
                items.Add(new PatientSummaryDto(
                    ReadString(element, "key") ?? string.Empty,
                    ReadString(element, "name") ?? string.Empty,
                    ReadGuid(element, "customerId"),
                    ReadString(element, "phone"),
                    ReadString(element, "customerCode"),
                    ReadInt(element, "prescriptionCount") ?? 0,
                    ReadDate(element, "lastPrescription"),
                    ReadString(element, "note")));
            }
        }

        return ApiResult<IReadOnlyList<PatientSummaryDto>>.Ok(items, 200);
    }

    public async Task<ApiResult<PatientCardDto>> GetPatientCardAsync(string key, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "/patients/" + Uri.EscapeDataString(key), null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<PatientCardDto>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var patientNode = TryGetProperty(root, "patient");
        var patientElement = patientNode is { } node ? node : root;

        var patient = new PatientDetailDto(
            ReadString(patientElement, "key") ?? key,
            ReadString(patientElement, "name"),
            ReadGuid(patientElement, "customerId"),
            ReadString(patientElement, "phone"),
            ReadString(patientElement, "customerCode"),
            ReadString(patientElement, "address"),
            ReadInt(patientElement, "prescriptionCount") ?? 0,
            ReadDate(patientElement, "lastPrescription"),
            ReadString(patientElement, "note"));

        var prescriptions = new List<PatientPrescriptionDto>();
        if (TryGetProperty(root, "prescriptions") is { ValueKind: JsonValueKind.Array } prescriptionArray)
        {
            foreach (var element in prescriptionArray.EnumerateArray())
            {
                prescriptions.Add(new PatientPrescriptionDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    ReadString(element, "prescriptionNumber") ?? string.Empty,
                    ReadDate(element, "issueDate") ?? default,
                    ReadDate(element, "validUntil") ?? default,
                    ReadString(element, "status") ?? "PENDING",
                    ReadString(element, "prescriberName") ?? string.Empty,
                    ReadString(element, "prescriberLicense"),
                    ReadInt(element, "refillsAllowed") ?? 0,
                    ReadInt(element, "refillsUsed") ?? 0,
                    ReadInt(element, "itemCount") ?? 0));
            }
        }

        var dispensed = new List<PatientDispensedDto>();
        if (TryGetProperty(root, "dispensed") is { ValueKind: JsonValueKind.Array } dispensedArray)
        {
            foreach (var element in dispensedArray.EnumerateArray())
            {
                dispensed.Add(new PatientDispensedDto(
                    ReadGuid(element, "saleId") ?? Guid.Empty,
                    ReadString(element, "invoiceNumber") ?? string.Empty,
                    ReadDateTime(element, "saleDate") ?? DateTimeOffset.UtcNow,
                    ReadString(element, "prescriptionNumber") ?? string.Empty,
                    ReadString(element, "sku") ?? string.Empty,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadDecimal(element, "quantity") ?? 0m,
                    ReadDecimal(element, "lineTotal") ?? 0m,
                    ReadString(element, "prescriberName") ?? string.Empty));
            }
        }

        var controlled = new List<PatientControlledDto>();
        if (TryGetProperty(root, "controlled") is { ValueKind: JsonValueKind.Array } controlledArray)
        {
            foreach (var element in controlledArray.EnumerateArray())
            {
                controlled.Add(new PatientControlledDto(
                    ReadGuid(element, "id") ?? Guid.Empty,
                    (long)(ReadDecimal(element, "registerSeq") ?? 0m),
                    ReadDateTime(element, "dispensedAt") ?? DateTimeOffset.UtcNow,
                    ReadString(element, "controlledClass") ?? "NONE",
                    ReadDecimal(element, "quantityDispensed") ?? 0m,
                    ReadString(element, "nameAr") ?? string.Empty,
                    ReadString(element, "nameEn") ?? string.Empty,
                    ReadString(element, "batchNumber") ?? string.Empty,
                    ReadString(element, "prescriptionNumber") ?? string.Empty,
                    ReadString(element, "pharmacistName") ?? string.Empty));
            }
        }

        return ApiResult<PatientCardDto>.Ok(new PatientCardDto(patient, prescriptions, dispensed, controlled), 200);
    }

    public async Task<ApiResult<bool>> SavePatientNoteAsync(string key, string? note, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Put, "/patients/" + Uri.EscapeDataString(key) + "/note",
            new { note }, cancellationToken);
        return response.IsSuccessStatusCode
            ? ApiResult<bool>.Ok(true, 200)
            : ApiResult<bool>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
    }

}
