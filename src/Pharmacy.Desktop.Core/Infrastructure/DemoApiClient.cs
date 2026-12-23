using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Domain.Rules;
using Pharmacy.Desktop.Core.Modules.Customers;
using Pharmacy.Desktop.Core.Modules.Receivables;

using Pharmacy.Desktop.Core.Modules.Delivery;

namespace Pharmacy.Desktop.Core.Infrastructure;

public partial class DemoApiClient : IApiClient
{
    private readonly HashSet<string> _quarantinedBatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _quarantinedIds = new();
    private readonly Dictionary<Guid, string> _supplierReturnDrafts = new();
    private readonly Dictionary<Guid, string> _batchNumbersById = new()
    {
        [DemoBatchId("B2408")] = "B2408",
        [DemoBatchId("B2409")] = "B2409",
        [DemoBatchId("B2411")] = "B2411",
        [DemoBatchId("B2413")] = "B2413",
        [DemoBatchId("B2415")] = "B2415",
        [DemoBatchId("B2417")] = "B2417"
    };

    private readonly DemoMedicinesGateway _medicines = new();
    private readonly Guid _shiftId = Guid.NewGuid();

    private readonly List<CourierDto> _couriers =
    [
        new(Guid.Parse("99999999-9999-9999-9999-999999999991"), "Hassan Ali", "01001112223", true),
        new(Guid.Parse("99999999-9999-9999-9999-999999999992"), "Mahmoud Fathy", "01004445556", true),
        new(Guid.Parse("99999999-9999-9999-9999-999999999993"), "Samir Nabil", "01007778889", false)
    ];

    private readonly List<DeliveryOrderRowDto> _deliveryOrders =
    [
        new(Guid.Parse("77777777-7777-7777-7777-777777777771"), Guid.Parse("66666666-6666-6666-6666-666666666661"),
            "INV-2026-000101", 320m, "Giza, Dokki, 12 Tahrir St", 25m, 345m, "PENDING", null, string.Empty,
            null, null, DateTimeOffset.Now.AddDays(-1)),
        new(Guid.Parse("77777777-7777-7777-7777-777777777772"), Guid.Parse("66666666-6666-6666-6666-666666666662"),
            "INV-2026-000102", 480m, "Cairo, Maadi, 5 Road 9", 30m, 510m, "OUT_FOR_DELIVERY",
            Guid.Parse("99999999-9999-9999-9999-999999999991"), "Hassan Ali", DateTimeOffset.Now.AddHours(-3), null,
            DateTimeOffset.Now.AddHours(-4)),
        new(Guid.Parse("77777777-7777-7777-7777-777777777773"), Guid.Parse("66666666-6666-6666-6666-666666666663"),
            "INV-2026-000103", 150m, "Giza, Haram, 8 El Lebeny St", 20m, 170m, "DELIVERED",
            Guid.Parse("99999999-9999-9999-9999-999999999992"), "Mahmoud Fathy", DateTimeOffset.Now.AddDays(-2),
            DateTimeOffset.Now.AddDays(-2).AddHours(4), DateTimeOffset.Now.AddDays(-2))
    ];

    public Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<LoginResponseDto>.Ok(
            new LoginResponseDto(
                "demo-token",
                DateTimeOffset.Now.AddHours(8),
                new UserDto(Guid.NewGuid(), username, "System Administrator"),
                ["users.manage", "medicines.view", "sales.create", "sales.view"],
                Guid.NewGuid(),
                false),
            200));

    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<ApiResult<MedicinePage>> GetPageAsync(string? query, int page, int pageSize, CancellationToken cancellationToken) =>
        _medicines.GetPageAsync(query, page, pageSize, cancellationToken);

    /// <summary>The demo catalogue carries one real EAN-13 per item, so a scanned label resolves here too.</summary>
    public async Task<ApiResult<IReadOnlyList<MedicineDto>>> GetByBarcodeMatchesAsync(string code,
        CancellationToken cancellationToken)
    {
        var page = await _medicines.GetPageAsync(null, 1, 200, cancellationToken);
        IReadOnlyList<MedicineDto> matches = page.Value is null
            ? []
            : page.Value.Items
                .Where(item => string.Equals(DemoBarcode(item.Id), code.Trim(), StringComparison.Ordinal))
                .ToList();
        return matches.Count == 0
            ? ApiResult<IReadOnlyList<MedicineDto>>.Fail(
                new ApiErrorBody("NOT_FOUND", "No item carries this barcode.", null), 404)
            : ApiResult<IReadOnlyList<MedicineDto>>.Ok(matches, 200);
    }

    public async Task<ApiResult<IReadOnlyList<LabelProductDto>>> GetLabelProductsAsync(
        IReadOnlyList<Guid> productIds, CancellationToken cancellationToken)
    {
        var page = await _medicines.GetPageAsync(null, 1, 200, cancellationToken);
        var catalogue = page.Value?.Items ?? [];
        var items = new List<LabelProductDto>();
        foreach (var id in productIds)
        {
            var product = catalogue.FirstOrDefault(candidate => candidate.Id == id);
            if (product is null)
            {
                continue;
            }

            items.Add(new LabelProductDto(product.Id, product.Sku, product.NameEn, product.NameAr,
                product.SellingPrice, DemoBarcode(product.Id), "INTERNAL", false, DemoInternalCode(product.Id)));
        }

        return items.Count == 0
            ? ApiResult<IReadOnlyList<LabelProductDto>>.Fail(new ApiErrorBody("NOT_FOUND", "None of these items exists.", null), 404)
            : ApiResult<IReadOnlyList<LabelProductDto>>.Ok(items, 200);
    }

    /// <summary>A stable EAN-13 for a demo item, derived from its id so it never changes between runs.</summary>
    public static string DemoBarcode(Guid productId) => InternalBarcode.Create(productId);

    /// <summary>The demo's own internal code: a small integer, the way the real catalogue numbers its items.</summary>
    public static string DemoInternalCode(Guid productId) =>
        ((int)(Math.Abs(productId.GetHashCode()) % 38728) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public virtual Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId, CancellationToken cancellationToken)
    {
        var batches = new List<BatchDto>
        {
            new(StableId(productId, 1), productId, "B2408", new DateOnly(2027, 1, 1), "ACTIVE", 12m, 30m),
            new(StableId(productId, 2), productId, "B2501", new DateOnly(2027, 8, 1), "ACTIVE", 40m, 32m)
        };

        // The demo keeps the balance it showed, so a count taken here snapshots what the sheet showed.
        foreach (var batch in batches)
        {
            if (!_batchOnHand.ContainsKey(batch.Id))
            {
                _batchOnHand[batch.Id] = batch.OnHand;
            }
        }

        batches = batches
            .Select(batch => _quarantinedIds.Contains(batch.Id) || _quarantinedBatches.Contains(batch.BatchNumber)
                ? batch with { Status = "QUARANTINED", OnHand = 0m }
                : batch with { OnHand = _batchOnHand[batch.Id] })
            .ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<BatchDto>>.Ok(batches, 200));
    }

    public virtual Task<ApiResult<IReadOnlyList<SaleSummaryDto>>> FindSalesAsync(string receiptNo, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<SaleSummaryDto>>.Ok(
            string.IsNullOrWhiteSpace(receiptNo)
                ? Array.Empty<SaleSummaryDto>()
                : new List<SaleSummaryDto>
                {
                    new(Guid.Parse("22222222-2222-2222-2222-222222222222"), receiptNo.Trim().ToUpperInvariant(),
                        DateTimeOffset.Now.AddMinutes(-20), 12.50m, "PAID", "COMPLETED")
                },
            200));

    public virtual Task<ApiResult<SaleDetailDto>> GetSaleAsync(Guid saleId, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<SaleDetailDto>.Ok(
            new SaleDetailDto(saleId, "INV-2026-000001", DateTimeOffset.Now.AddMinutes(-20), 12.50m, "PAID", "COMPLETED",
                new List<SaleDetailLineDto>
                {
                    new(Guid.Parse("33333333-3333-3333-3333-333333333333"), Guid.Parse("11111111-1111-1111-1111-111111111113"),
                        "بنادول إكسترا 24 قرص", "Panadol Extra 24 tabs", 2m, 1.77m, 0.28m, 3.54m),
                    new(Guid.Parse("33333333-3333-3333-3333-333333333334"), Guid.Parse("11111111-1111-1111-1111-111111111114"),
                        "كونجستال 20 قرص", "Congestal 20 tabs", 1m, 1.80m, 0.23m, 1.80m)
                }),
            200));

    public Task<ApiResult<ReturnResultDto>> CreateSalesReturnAsync(Guid saleId, string? reason,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken)
        => CreateSalesReturnAsync(saleId, reason, "CASH", lines, cancellationToken);

    public Task<ApiResult<ReturnResultDto>> CreateSalesReturnAsync(Guid saleId, string? reason, string refundMethod,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken)
    {
        var results = lines
            .Select(line => new ReturnLineResultDto(line.SaleLineId, line.Quantity, Math.Round(line.Quantity * 1.77m, 2), line.Restockable))
            .ToList();

        var posted = new ReturnResultDto(Guid.NewGuid(), "POSTED", results.Sum(x => x.Refund), results, refundMethod);
        _returns.Insert(0, new SalesReturnRowDto(posted.Id, "RET-2026-" + (_returns.Count + 1).ToString("000000"),
            "INV-2026-000001", DateTimeOffset.Now, string.IsNullOrWhiteSpace(reason) ? "Customer return" : reason,
            posted.TotalRefund, refundMethod, results.Count, "System Administrator", "POSTED"));

        return Task.FromResult(ApiResult<ReturnResultDto>.Ok(posted, 201));
    }

    private readonly List<SalesReturnRowDto> _returns =
    [
        new(Guid.Parse("88888888-8888-8888-8888-888888888881"), "RET-2026-000041", "INV-2026-000128",
            DateTimeOffset.Now.AddDays(-1).AddHours(-2), "Customer returned an unopened pack", 42.50m, "CASH", 2,
            "Mona Adel", "POSTED"),
        new(Guid.Parse("88888888-8888-8888-8888-888888888882"), "RET-2026-000040", "INV-2026-000121",
            DateTimeOffset.Now.AddDays(-2).AddHours(-4), "Wrong item dispensed", 18.00m, "INSTAPAY", 1,
            "Mona Adel", "POSTED"),
        new(Guid.Parse("88888888-8888-8888-8888-888888888883"), "RET-2026-000039", "INV-2026-000117",
            DateTimeOffset.Now.AddDays(-3).AddHours(-1), "Damaged box", 9.75m, "WALLET", 1,
            "Hossam Fathy", "POSTED")
    ];

    public Task<ApiResult<IReadOnlyList<SalesReturnRowDto>>> GetSalesReturnsAsync(DateOnly from, DateOnly to,
        string? invoiceNumber, CancellationToken cancellationToken)
    {
        var matches = _returns
            .Where(row => DateOnly.FromDateTime(row.ReturnedAt.LocalDateTime) >= from
                          && DateOnly.FromDateTime(row.ReturnedAt.LocalDateTime) <= to)
            .Where(row => string.IsNullOrWhiteSpace(invoiceNumber)
                          || row.InvoiceNumber.Contains(invoiceNumber.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<SalesReturnRowDto>>.Ok(matches, 200));
    }

    public virtual Task<ApiResult<SalesReturnDetailDto>> GetSalesReturnAsync(Guid returnId, CancellationToken cancellationToken)
    {
        var header = _returns.FirstOrDefault(row => row.Id == returnId) ?? _returns[0];
        var lines = new List<SalesReturnItemDto>
        {
            new(Guid.Parse("99999999-9999-9999-9999-999999999991"), "Panadol Extra 24 tabs", "بنادول إكسترا 24 قرص",
                "MED-0004", 2m, 3.54m, true),
            new(Guid.Parse("99999999-9999-9999-9999-999999999992"), "Congestal 20 tabs", "كونجستال 20 قرص",
                "MED-0011", 1m, 1.80m, false)
        };

        return Task.FromResult(ApiResult<SalesReturnDetailDto>.Ok(new SalesReturnDetailDto(header.Id,
            header.ReturnNumber, header.InvoiceNumber, header.ReturnedAt, header.Reason, header.TotalRefund,
            header.RefundMethod, header.Status, header.CreatedByName, lines), 200));
    }

    private ShiftDetailDto _shiftDetail = new(Guid.Parse("44444444-4444-4444-4444-444444444444"),
        Guid.Parse("55555555-5555-5555-5555-555555555555"), Guid.Parse("66666666-6666-6666-6666-666666666666"),
        200m, null, null, null, DateTimeOffset.Now.AddHours(-3), null, "OPEN",
        1840.50m, 620.00m, 315.75m, 480.00m, 35.00m, 100.00m, 50.00m, 42.50m, 2055.50m, "System Administrator", null);

    // Newest first, the order GET /cash-movements returns them in.
    private readonly List<CashMovementDto> _movements =
    [
        new(Guid.Parse("77777777-7777-7777-7777-777777777773"), Guid.Parse("44444444-4444-4444-4444-444444444444"),
            "ADJUSTMENT", -50m, "Bank drop", DateTimeOffset.Now.AddMinutes(-40), "System Administrator", "out",
            "Main Till Drawer"),
        new(Guid.Parse("77777777-7777-7777-7777-777777777772"), Guid.Parse("44444444-4444-4444-4444-444444444444"),
            "EXPENSE", -35m, "أكياس تغليف", DateTimeOffset.Now.AddHours(-1), "Mona Adel", "expense",
            "Main Till Drawer"),
        new(Guid.Parse("77777777-7777-7777-7777-777777777771"), Guid.Parse("44444444-4444-4444-4444-444444444444"),
            "ADJUSTMENT", 100m, "عهدة إضافية", DateTimeOffset.Now.AddHours(-2), "System Administrator", "in",
            "Main Till Drawer")
    ];

    public Task<ApiResult<ShiftDetailDto>> GetCurrentShiftDetailAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<ShiftDetailDto>.Ok(_shiftDetail, 200));

    public Task<ApiResult<ShiftDetailDto>> OpenShiftDetailAsync(decimal openingAmount, CancellationToken cancellationToken)
    {
        _shiftDetail = _shiftDetail with { OpeningAmount = openingAmount, Status = "OPEN", ClosedAt = null };
        return Task.FromResult(ApiResult<ShiftDetailDto>.Ok(_shiftDetail, 200));
    }

    public Task<ApiResult<ShiftDetailDto>> CloseShiftAsync(Guid shiftId, decimal actualClosingAmount, CancellationToken cancellationToken)
    {
        var expected = _shiftDetail.ExpectedCash;
        _shiftDetail = _shiftDetail with
        {
            ExpectedClosingAmount = expected,
            ActualClosingAmount = actualClosingAmount,
            Variance = Math.Round(actualClosingAmount - expected, 2),
            Status = "CLOSED",
            ClosedAt = DateTimeOffset.Now
        };

        return Task.FromResult(ApiResult<ShiftDetailDto>.Ok(_shiftDetail, 200));
    }

    public Task<ApiResult<CashMovementDto>> AddCashMovementAsync(string kind, decimal amount, string? reason, Guid? shiftId,
        CancellationToken cancellationToken)
    {
        var signed = string.Equals(kind, "in", StringComparison.OrdinalIgnoreCase) ? amount : -amount;
        var movement = new CashMovementDto(Guid.NewGuid(), _shiftDetail.Id,
            string.Equals(kind, "expense", StringComparison.OrdinalIgnoreCase) ? "EXPENSE" : "ADJUSTMENT",
            signed, reason, DateTimeOffset.Now);
        _movements.Insert(0, movement);
        return Task.FromResult(ApiResult<CashMovementDto>.Ok(movement, 200));
    }

    public Task<ApiResult<IReadOnlyList<CashMovementDto>>> GetCashMovementsAsync(Guid? shiftId,
        CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<CashMovementDto>>.Ok(
            shiftId is null ? _movements.ToList() : _movements.Where(m => m.ShiftId == shiftId).ToList(), 200));

    private static readonly List<ExpenseCategoryDto> _expenseCategories =
    [
        new(Guid.Parse("aaaaaaa1-0000-0000-0000-000000000001"), "Cleaning and supplies", "نظافة ومستلزمات"),
        new(Guid.Parse("aaaaaaa1-0000-0000-0000-000000000002"), "Utilities", "مرافق"),
        new(Guid.Parse("aaaaaaa1-0000-0000-0000-000000000003"), "Staff", "العاملون"),
        new(Guid.Parse("aaaaaaa1-0000-0000-0000-000000000004"), "Delivery", "التوصيل")
    ];

    private readonly List<ExpenseRowDto> _expenses =
    [
        new(Guid.Parse("bbbbbbb1-0000-0000-0000-000000000001"), "EXP-20261222-000041", DateOnly.FromDateTime(DateTime.Now),
            Guid.Parse("aaaaaaa1-0000-0000-0000-000000000001"), "Cleaning and supplies", "نظافة ومستلزمات",
            "Packaging bags and receipt rolls", 35.00m, "CASH", "Main Till Drawer", "Mona Adel", "POSTED", 1),
        new(Guid.Parse("bbbbbbb1-0000-0000-0000-000000000002"), "EXP-20261222-000040", DateOnly.FromDateTime(DateTime.Now.AddDays(-1)),
            Guid.Parse("aaaaaaa1-0000-0000-0000-000000000002"), "Utilities", "مرافق",
            "Electricity meter top-up", 260.00m, "INSTAPAY", null, "System Administrator", "POSTED", 1),
        new(Guid.Parse("bbbbbbb1-0000-0000-0000-000000000003"), "EXP-20261221-000039", DateOnly.FromDateTime(DateTime.Now.AddDays(-2)),
            Guid.Parse("aaaaaaa1-0000-0000-0000-000000000004"), "Delivery", "التوصيل",
            "Motorbike delivery for three orders", 45.00m, "WALLET", null, "Hossam Fathy", "POSTED", 1)
    ];

    private static readonly List<CashContainerDto> _containers =
    [
        new(Guid.Parse("ccccccc1-0000-0000-0000-000000000001"), "Main Till Drawer", "درج الكاشير الرئيسي", "DRAWER"),
        new(Guid.Parse("ccccccc1-0000-0000-0000-000000000002"), "Pharmacy Safe", "خزينة الصيدلية", "PHARMACY_SAFE"),
        new(Guid.Parse("ccccccc1-0000-0000-0000-000000000003"), "Owner Safe", "خزينة المنزل", "OWNER_SAFE")
    ];

    public Task<ApiResult<IReadOnlyList<ExpenseCategoryDto>>> GetExpenseCategoriesAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<ExpenseCategoryDto>>.Ok(_expenseCategories.ToList(), 200));

    public Task<ApiResult<IReadOnlyList<CashContainerDto>>> GetCashContainersAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<CashContainerDto>>.Ok(_containers.ToList(), 200));

    public virtual Task<ApiResult<IReadOnlyList<ExpenseRowDto>>> GetExpensesAsync(DateOnly from, DateOnly to, Guid? categoryId,
        CancellationToken cancellationToken)
    {
        var matches = _expenses
            .Where(row => row.ExpenseDate >= from && row.ExpenseDate <= to)
            .Where(row => categoryId is null || row.CategoryId == categoryId)
            .OrderByDescending(row => row.ExpenseDate)
            .ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<ExpenseRowDto>>.Ok(matches, 200));
    }

    public Task<ApiResult<ExpenseRowDto>> SaveExpenseAsync(Guid? expenseId, ExpenseWriteInput write,
        CancellationToken cancellationToken)
    {
        var category = _expenseCategories.First(category => category.Id == write.CategoryId);
        var container = write.CashContainerId is { } containerId
            ? _containers.FirstOrDefault(c => c.Id == containerId)?.NameEn
            : null;

        var existing = expenseId is { } id ? _expenses.FirstOrDefault(row => row.Id == id) : null;
        var saved = new ExpenseRowDto(existing?.Id ?? Guid.NewGuid(),
            existing?.Number ?? $"EXP-{DateTime.Now:yyyyMMdd}-{(_expenses.Count + 42).ToString("000000")}",
            write.ExpenseDate ?? existing?.ExpenseDate ?? DateOnly.FromDateTime(DateTime.Today), category.Id,
            category.NameEn, category.NameAr, write.Description, write.Amount,
            write.PaymentMethod, container, existing?.CreatedByName ?? "System Administrator", "POSTED",
            (existing?.RowVersion ?? 0) + 1);

        if (existing is null)
        {
            _expenses.Insert(0, saved);
        }
        else
        {
            _expenses[_expenses.IndexOf(existing)] = saved;
        }

        return Task.FromResult(ApiResult<ExpenseRowDto>.Ok(saved, 200));
    }

    private readonly List<SupplierBalanceDto> _supplierBalances =
    [
        new(Guid.Parse("44444444-4444-4444-4444-444444444401"), "SUP-001", "Ibn Sina Pharma", "02 2345 6789",
            0m, 48250.75m, 21000.00m, 27250.75m),
        new(Guid.Parse("44444444-4444-4444-4444-444444444402"), "SUP-002", "Nahdet Misr Distribution", "02 2765 4321",
            -2300.00m, 18400.00m, 18400.00m, -2300.00m),
        new(Guid.Parse("44444444-4444-4444-4444-444444444403"), "SUP-003", "Al Dawaa Medical Supply", "03 487 1122",
            0m, 7600.00m, 3200.00m, 4400.00m)
    ];

    private readonly List<SupplierPaymentDto> _supplierPayments =
    [
        new(Guid.Parse("ddddddd1-0000-0000-0000-000000000001"), "PAY-20261222-000031",
            Guid.Parse("44444444-4444-4444-4444-444444444401"), "Ibn Sina Pharma", DateTimeOffset.Now.AddDays(-1),
            6000.00m, "CASH", "CHQ-8841", "Main Till Drawer", "System Administrator"),
        new(Guid.Parse("ddddddd1-0000-0000-0000-000000000002"), "PAY-20261220-000030",
            Guid.Parse("44444444-4444-4444-4444-444444444403"), "Al Dawaa Medical Supply", DateTimeOffset.Now.AddDays(-2),
            3200.00m, "INSTAPAY", "TRX-90210", null, "Mona Adel")
    ];

    public Task<ApiResult<IReadOnlyList<SupplierBalanceDto>>> GetSupplierBalancesAsync(string? query,
        CancellationToken cancellationToken)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? _supplierBalances.ToList()
            : _supplierBalances.Where(row => row.Name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                                             || row.SupplierCode.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<SupplierBalanceDto>>.Ok(matches, 200));
    }

    public Task<ApiResult<IReadOnlyList<SupplierPaymentDto>>> GetSupplierPaymentsAsync(Guid? supplierId, DateOnly from,
        DateOnly to, CancellationToken cancellationToken)
    {
        var matches = _supplierPayments
            .Where(row => supplierId is null || row.SupplierId == supplierId)
            .Where(row => DateOnly.FromDateTime(row.PaidAt.LocalDateTime) >= from
                          && DateOnly.FromDateTime(row.PaidAt.LocalDateTime) <= to)
            .ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<SupplierPaymentDto>>.Ok(matches, 200));
    }

    public Task<ApiResult<SupplierPaymentDto>> CreateSupplierPaymentAsync(SupplierPaymentInput input,
        CancellationToken cancellationToken)
    {
        var supplier = _supplierBalances.First(row => row.Id == input.SupplierId);
        var container = input.CashContainerId is { } containerId
            ? _containers.FirstOrDefault(c => c.Id == containerId)?.NameEn
            : null;

        var payment = new SupplierPaymentDto(Guid.NewGuid(),
            $"PAY-{DateTime.Now:yyyyMMdd}-{(_supplierPayments.Count + 32).ToString("000000")}",
            supplier.Id, supplier.Name, DateTimeOffset.Now, input.Amount, input.PaymentMethod, input.Reference,
            container, "System Administrator");

        _supplierPayments.Insert(0, payment);

        var index = _supplierBalances.IndexOf(supplier);
        _supplierBalances[index] = supplier with
        {
            Paid = supplier.Paid + input.Amount,
            Owed = supplier.Owed - input.Amount
        };

        return Task.FromResult(ApiResult<SupplierPaymentDto>.Ok(payment, 200));
    }

    private static readonly List<SupplierDto> _suppliers =
    [
        new(Guid.Parse("44444444-4444-4444-4444-444444444401"), "SUP-001", "Ibn Sina Pharma", "02 2345 6789", "100-200-300", 12450.75m),
        new(Guid.Parse("44444444-4444-4444-4444-444444444402"), "SUP-002", "Nahdet Misr Distribution", "02 2765 4321", "100-200-301", -2300.00m),
        new(Guid.Parse("44444444-4444-4444-4444-444444444403"), "SUP-003", "Al Dawaa Medical Supply", "03 487 1122", "100-200-302", 0m)
    ];

    public Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? query, CancellationToken cancellationToken)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? _suppliers
            : _suppliers.Where(supplier =>
                supplier.Name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
                supplier.SupplierCode.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<SupplierDto>>.Ok(matches, 200));
    }

    public Task<ApiResult<GoodsReceiptResultDto>> CreateGoodsReceiptAsync(Guid? supplierId,
        IReadOnlyList<GoodsReceiptLineInput> lines, string? purchaseOrderNumber, string? supplierInvoiceNumber,
        CancellationToken cancellationToken)
    {
        LastReceiptSupplierId = supplierId;
        LastReceiptInvoiceNumber = supplierInvoiceNumber;
        LastReceiptLines = lines;
        return Task.FromResult(ApiResult<GoodsReceiptResultDto>.Ok(
            new GoodsReceiptResultDto(Guid.NewGuid(), "GRN-" + DateTime.Now.ToString("yyyyMMdd") + "-DEMO01", "POSTED", lines.Count),
            200));
    }

    /// <summary>What the last demo receipt carried, so a test can see the supplier, the invoice and the bonus.</summary>
    public Guid? LastReceiptSupplierId { get; private set; }

    public string? LastReceiptInvoiceNumber { get; private set; }

    public IReadOnlyList<GoodsReceiptLineInput> LastReceiptLines { get; private set; } = Array.Empty<GoodsReceiptLineInput>();

    private readonly List<CustomerDto> _customers =
    [
        new(Guid.Parse("88888888-8888-8888-8888-888888888881"), "CUS-00001", "Ahmed Gamal", "01001234567", "Giza, Dokki", 500m, true, 1),
        new(Guid.Parse("88888888-8888-8888-8888-888888888882"), "CUS-00002", "Mona Salah", "01112223334", "Cairo, Nasr City", 0m, true, 1),
        new(Guid.Parse("88888888-8888-8888-8888-888888888883"), "CUS-00003", "Mostafa Kamel", "01098765432", "Alexandria, Sidi Gaber", 1500m, true, 1)
    ];

    public virtual Task<ApiResult<IReadOnlyList<CustomerDto>>> GetCustomersAsync(string? query, CancellationToken cancellationToken)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? _customers
            : _customers.Where(customer =>
                customer.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                customer.CustomerCode.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (customer.Phone?.Contains(query, StringComparison.Ordinal) ?? false)).ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<CustomerDto>>.Ok(matches, 200));
    }

    public Task<ApiResult<CustomerStatementDto>> GetCustomerStatementAsync(Guid customerId, DateOnly from,
        DateOnly to, CancellationToken cancellationToken)
    {
        var customer = _customers.FirstOrDefault(c => c.Id == customerId);
        if (customer is null)
        {
            return Task.FromResult(ApiResult<CustomerStatementDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No customer exists with this identifier.", null), 404));
        }

        var first = new CustomerStatementLineDto(Guid.NewGuid(), DateTimeOffset.Now.AddDays(-12), "SALE", "INV-2026-000031", 320m, 0m, 320m);
        var second = new CustomerStatementLineDto(Guid.NewGuid(), DateTimeOffset.Now.AddDays(-9), "RECEIPT", "RCP-2026-000004", 0m, 120m, 200m);
        var third = new CustomerStatementLineDto(Guid.NewGuid(), DateTimeOffset.Now.AddDays(-2), "SALE", "INV-2026-000047", 180m, 0m, 380m);

        return Task.FromResult(ApiResult<CustomerStatementDto>.Ok(new CustomerStatementDto(customerId, from, to,
            0m, 380m, 500m, 120m, [first, second, third]), 200));
    }

    public Task<ApiResult<DeliveryOrdersPageDto>> GetDeliveryOrdersAsync(string? status, CancellationToken cancellationToken)
    {
        var items = string.IsNullOrWhiteSpace(status)
            ? _deliveryOrders.ToList()
            : _deliveryOrders.Where(x => string.Equals(x.Status, status, StringComparison.OrdinalIgnoreCase)).ToList();

        var counts = new DeliveryOrderCountsDto(
            items.Count(x => x.Status is "PENDING" or "ASSIGNED"),
            items.Count(x => x.Status == "OUT_FOR_DELIVERY"),
            items.Count(x => x.Status == "DELIVERED"));

        return Task.FromResult(ApiResult<DeliveryOrdersPageDto>.Ok(new DeliveryOrdersPageDto(counts, items), 200));
    }

    public Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<CourierDto>>.Ok(_couriers, 200));

    public Task<ApiResult<DeliveryOrderDetailDto>> DispatchDeliveryOrderAsync(Guid id, Guid? courierId,
        CancellationToken cancellationToken)
    {
        var index = _deliveryOrders.FindIndex(x => x.Id == id);
        if (index < 0)
        {
            return Task.FromResult(ApiResult<DeliveryOrderDetailDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No delivery order exists with this identifier.", null), 404));
        }

        var order = _deliveryOrders[index];
        if (order.Status is not ("PENDING" or "ASSIGNED"))
        {
            return Task.FromResult(ApiResult<DeliveryOrderDetailDto>.Fail(
                new ApiErrorBody("INVALID_TRANSITION", $"An order that is {order.Status} cannot be dispatched.", null), 409));
        }

        var courier = courierId ?? order.CourierId;
        var name = _couriers.FirstOrDefault(x => x.Id == courier)?.FullName ?? string.Empty;
        _deliveryOrders[index] = order with
        {
            Status = "OUT_FOR_DELIVERY",
            CourierId = courier,
            CourierName = name,
            DispatchedAt = DateTimeOffset.Now
        };

        return Task.FromResult(ApiResult<DeliveryOrderDetailDto>.Ok(ToDetail(_deliveryOrders[index]), 200));
    }

    public Task<ApiResult<DeliveryOrderDetailDto>> MarkDeliveryOrderDeliveredAsync(Guid id, CancellationToken cancellationToken)
    {
        var index = _deliveryOrders.FindIndex(x => x.Id == id);
        if (index < 0)
        {
            return Task.FromResult(ApiResult<DeliveryOrderDetailDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No delivery order exists with this identifier.", null), 404));
        }

        var order = _deliveryOrders[index];
        if (order.Status != "OUT_FOR_DELIVERY")
        {
            return Task.FromResult(ApiResult<DeliveryOrderDetailDto>.Fail(
                new ApiErrorBody("INVALID_TRANSITION", $"An order that is {order.Status} cannot be marked delivered.", null), 409));
        }

        _deliveryOrders[index] = order with { Status = "DELIVERED", DeliveredAt = DateTimeOffset.Now };
        return Task.FromResult(ApiResult<DeliveryOrderDetailDto>.Ok(ToDetail(_deliveryOrders[index]), 200));
    }

    private static DeliveryOrderDetailDto ToDetail(DeliveryOrderRowDto row) => new(row.Id, row.SaleId, row.InvoiceNumber,
        row.DeliveryAddress, row.DeliveryFee, row.CodAmount, row.Status, row.CourierId, row.CourierName,
        row.DispatchedAt, row.DeliveredAt);

    public Task<ApiResult<ReceivablesPageDto>> GetReceivablesAsync(CancellationToken cancellationToken)
    {
        var rows = new List<ReceivableRowDto>
        {
            new(_customers[0].Id, _customers[0].CustomerCode, _customers[0].FullName, _customers[0].Phone,
                320m, _customers[0].CreditLimit, _customers[0].CreditLimit - 320m, false,
                DateTimeOffset.Now.AddDays(-42), 42, 0m, 0m, 320m, 0m),
            new(_customers[2].Id, _customers[2].CustomerCode, _customers[2].FullName, _customers[2].Phone,
                1500m, _customers[2].CreditLimit, 0m, false,
                DateTimeOffset.Now.AddDays(-8), 8, 1500m, 0m, 0m, 0m)
        };

        return Task.FromResult(ApiResult<ReceivablesPageDto>.Ok(
            new ReceivablesPageDto(rows.Sum(x => x.Balance), rows.Count, rows), 200));
    }

    public Task<ApiResult<CustomerPaymentResultDto>> TakeCustomerPaymentAsync(Guid customerId, decimal amount,
        string method, CancellationToken cancellationToken)
    {
        var customer = _customers.FirstOrDefault(c => c.Id == customerId);
        if (customer is null)
        {
            return Task.FromResult(ApiResult<CustomerPaymentResultDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No customer exists with this identifier.", null), 404));
        }

        return Task.FromResult(ApiResult<CustomerPaymentResultDto>.Ok(new CustomerPaymentResultDto(
            Guid.NewGuid(), "RCP-2026-000001", customerId, customer.FullName, amount, method, 320m,
            320m - amount, null), 200));
    }

    public Task<ApiResult<CustomerDto>> GetCustomerAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = _customers.FirstOrDefault(customer => customer.Id == id);
        return Task.FromResult(found is null
            ? ApiResult<CustomerDto>.Fail(new ApiErrorBody("NOT_FOUND", "No customer exists with this identifier.", null), 404)
            : ApiResult<CustomerDto>.Ok(found, 200));
    }

    public virtual Task<ApiResult<CustomerDto>> SaveCustomerAsync(CustomerWrite customer, CancellationToken cancellationToken)
    {
        if (customer.Id is { } id)
        {
            var index = _customers.FindIndex(existing => existing.Id == id);
            if (index < 0)
            {
                return Task.FromResult(ApiResult<CustomerDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No customer exists with this identifier.", null), 404));
            }

            var updated = _customers[index] with
            {
                FullName = customer.FullName,
                Phone = customer.Phone,
                Address = customer.Address,
                CreditLimit = customer.CreditLimit,
                IsActive = customer.IsActive,
                RowVersion = _customers[index].RowVersion + 1
            };

            _customers[index] = updated;
            return Task.FromResult(ApiResult<CustomerDto>.Ok(updated, 200));
        }

        var code = string.IsNullOrWhiteSpace(customer.CustomerCode)
            ? "CUS-" + (_customers.Count + 1).ToString("D5")
            : customer.CustomerCode!;

        var created = new CustomerDto(Guid.NewGuid(), code, customer.FullName, customer.Phone, customer.Address,
            customer.CreditLimit, customer.IsActive, 1);
        _customers.Add(created);
        return Task.FromResult(ApiResult<CustomerDto>.Ok(created, 201));
    }

    private readonly Dictionary<Guid, ProductEditDto> _products = new();

    private Dictionary<Guid, ProductEditDto> ProductStore()
    {
        if (_products.Count == 0)
        {
            var catalogue = new DemoMedicinesGateway().GetPageAsync(null, 1, 50, CancellationToken.None).Result.Value!;
            foreach (var medicine in catalogue.Items)
            {
                _products[medicine.Id] = new ProductEditDto(medicine.Id, medicine.Sku, medicine.NameEn, medicine.NameAr,
                    medicine.GenericName, medicine.PharmaceuticalForm, medicine.UnitsPerPack, medicine.SellingPrice,
                    medicine.PrescriptionRequired, medicine.ControlledClass, medicine.IsActive, 1);
            }
        }

        return _products;
    }

    /// <summary>
    /// The rows and the counts are the owner's own file (DOC-20261222-WA0012): 38,728 rows, 38,727 to add,
    /// 2,487 rows on a shared barcode (stored as they come, so they are added), 1 row without a price. The runner has no database, so the screen is
    /// photographed with these numbers rather than a live preview.
    /// </summary>
    public Task<ApiResult<ImportPreviewDto>> ImportPreviewAsync(string filePath, string barcodePolicy,
        CancellationToken cancellationToken)
    {
        var rows = new List<ImportPreviewRowDto>
        {
            new(2, "ADD", "1 2 3 cough & cold syrup 125 ml", "hikma", null, null),
            new(3, "ADD", "1 2 3 (one two three) 20 f.c.tabs", "HIKMA PHARMA", "6221000000010", null),
            new(4, "ADD", "1 2 3 (one two three) extra 20 f.c.tabs.", "HIKMA PHARMA", "6221000000027", null),
            new(5, "ADD", "1 2 3 (ONE TWO THREE) SUSP. 120 ML", "HIKMA PHARMA", null, null),
            new(10992, "ERROR", "esmopral 40 mg 14 tablet", "egyptian group for ph", null, "price is empty or not a number.")
        };

        return Task.FromResult(ApiResult<ImportPreviewDto>.Ok(
            new ImportPreviewDto(Path.GetFileName(filePath), 38728, new ImportCountsDto(38727, 0, 0, 1), rows, 2487,
                12649, 10407,
                [
                    new ImportNeedsRowDto(7, "6", "2.5% صبغة يود", null),
                    new ImportNeedsRowDto(23, "22", "5% صبغة يود", null),
                    new ImportNeedsRowDto(24, "23", "9999999999", null)
                ], 15671), 200));
    }

    public Task<ApiResult<ImportBatchResultDto>> ImportBatchAsync(string filePath, int from, int count,
        string barcodePolicy, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<ImportBatchResultDto>.Ok(
            new ImportBatchResultDto(from, count, from + count, from + count < 38728, count, 0, 0, [], 12649, 10407,
                [new ImportNeedsRowDto(7, "6", "2.5% صبغة يود", null)], 15671), 200));

    public Task<ApiResult<ProductEditDto>> GetProductAsync(Guid id, CancellationToken cancellationToken)
    {
        var store = ProductStore();
        return Task.FromResult(store.TryGetValue(id, out var product)
            ? ApiResult<ProductEditDto>.Ok(product, 200)
            : ApiResult<ProductEditDto>.Fail(new ApiErrorBody("NOT_FOUND", "No product exists with this identifier.", null), 404));
    }

    /// <summary>The reason the last demo product save carried, so a test can see the dialog collected one.</summary>
    public string? LastPriceChangeReason { get; private set; }

    /// <summary>The minimum stock the last demo product save carried, so a test can see the field saved.</summary>
    public decimal LastMinimumStock { get; private set; }

    public virtual Task<ApiResult<ProductEditDto>> SaveProductAsync(ProductWrite product, CancellationToken cancellationToken)
    {
        var store = ProductStore();
        if (product.Id is not { } id)
        {
            var created = new ProductEditDto(Guid.NewGuid(), product.Sku, product.NameEn, product.NameAr,
                product.GenericName, product.DosageForm, product.UnitsPerPack, product.SellingPrice,
                product.RequiresRx, product.ControlSchedule, product.IsActive, 1);
            store[created.Id] = created;
            return Task.FromResult(ApiResult<ProductEditDto>.Ok(created, 201));
        }

        if (!store.TryGetValue(id, out var existing))
        {
            return Task.FromResult(ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No product exists with this identifier.", null), 404));
        }

        if (product.RowVersion != existing.RowVersion)
        {
            return Task.FromResult(ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("ROW_VERSION_CONFLICT", "The product was changed by someone else.", null), 409));
        }

        // The demo applies the same rule as the server: a price that moves needs a reason.
        if (product.SellingPrice != existing.SellingPrice && string.IsNullOrWhiteSpace(product.PriceChangeReason))
        {
            return Task.FromResult(ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("PRICE_REASON_REQUIRED", "A price change needs a reason.", null), 400));
        }

        LastPriceChangeReason = product.PriceChangeReason;
        LastMinimumStock = product.MinimumStock;
        var priceMoved = product.SellingPrice != existing.SellingPrice;

        var updated = existing with
        {
            Sku = product.Sku,
            NameEn = product.NameEn,
            NameAr = product.NameAr,
            GenericName = product.GenericName,
            DosageForm = product.DosageForm,
            UnitsPerPack = product.UnitsPerPack,
            SellingPrice = product.SellingPrice,
            RequiresRx = product.RequiresRx,
            ControlSchedule = product.ControlSchedule,
            IsActive = product.IsActive,
            DefaultLocationCode = product.DefaultLocationCode,
            MinimumStock = product.MinimumStock,
            RowVersion = existing.RowVersion + 1,
            LastPrice = priceMoved ? product.SellingPrice : existing.LastPrice,
            PreviousPrice = priceMoved ? existing.SellingPrice : existing.PreviousPrice,
            LastPriceReason = priceMoved ? product.PriceChangeReason : existing.LastPriceReason,
            LastPriceChangedAt = priceMoved ? DateTimeOffset.UtcNow : existing.LastPriceChangedAt
        };

        store[id] = updated;
        return Task.FromResult(ApiResult<ProductEditDto>.Ok(updated, 200));
    }

    public Task<ApiResult<IReadOnlyList<ConsumptionDto>>> GetConsumptionAsync(string? query, bool sortByConsumption,
        CancellationToken cancellationToken)
    {
        var catalogue = new DemoMedicinesGateway().GetPageAsync(query, 1, 50, cancellationToken).Result.Value!;
        var items = catalogue.Items.Select((product, index) => new ConsumptionDto(
            product.Id, product.Sku, product.NameAr, product.NameEn,
            Units30: (index % 5) * 6m, Units90: (index % 5) * 15m,
            PerDay30: Math.Round((index % 5) * 6m / 30m, 3), PerDay90: Math.Round((index % 5) * 15m / 90m, 3),
            LastSaleDate: DateTimeOffset.Now.AddDays(-(index % 9) - 1), OnHand: 40m - (index * 2))).ToList();

        if (sortByConsumption)
        {
            items = items.OrderByDescending(item => item.Units30).ThenBy(item => item.NameEn).ToList();
        }

        return Task.FromResult(ApiResult<IReadOnlyList<ConsumptionDto>>.Ok(items, 200));
    }

    private readonly Dictionary<Guid, decimal> _batchOnHand = new();
    private readonly List<(StockCountDetailDto Count, string? ApprovedBy)> _counts = new();
    private StockCountDetailDto? _stockCount;

    public Task<ApiResult<StockCountDetailDto>> CreateStockCountAsync(IReadOnlyList<StockCountLineInput> lines,
        string? scope, Guid? parentCountId, CancellationToken cancellationToken)
    {
        if (lines.Count == 0)
        {
            return Task.FromResult(ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "A count needs at least one line.", null), 400));
        }

        var rows = lines.Select(line =>
        {
            var snapshot = _batchOnHand.TryGetValue(line.BatchId, out var onHand) ? onHand : line.CountedQuantity;
            return new StockCountLineDto(line.BatchId, snapshot, line.CountedQuantity,
                Math.Round(line.CountedQuantity - snapshot, 3, MidpointRounding.AwayFromZero),
                Reason: line.Reason);
        }).ToList();

        _stockCount = new StockCountDetailDto(
            Guid.NewGuid(),
            "CNT-" + DateTime.Now.ToString("yyyyMMdd") + "-DEMO" + (_counts.Count + 1).ToString("00"),
            "COUNTING",
            scope,
            DateTimeOffset.Now,
            parentCountId,
            parentCountId is null ? null : "CNT-DEMO-PARENT",
            Guid.Parse("77777777-7777-7777-7777-777777777701"),
            rows);

        Remember(_stockCount, null);
        return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(_stockCount, 201));
    }

    /// <summary>The approver the demo count was posted with, so a test can see the screen named one.</summary>
    public Guid? LastApproverId { get; private set; }

    private static readonly List<ApproverDto> _approvers =
    [
        new(Guid.Parse("77777777-7777-7777-7777-777777777701"), "admin", "Ahmed Gomaa"),
        new(Guid.Parse("77777777-7777-7777-7777-777777777702"), "sherif", "Dr. Sherif Kamal"),
        new(Guid.Parse("77777777-7777-7777-7777-777777777703"), "mona", "Mona Salah")
    ];

    public Task<ApiResult<IReadOnlyList<ApproverDto>>> GetApproversAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<ApproverDto>>.Ok(_approvers, 200));

    public Task<ApiResult<StockCountDetailDto>> PostStockCountAsync(Guid stockCountId, Guid? approverId,
        CancellationToken cancellationToken)
    {
        LastApproverId = approverId;

        if (_stockCount is null || _stockCount.Id != stockCountId)
        {
            return Task.FromResult(ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No stock count exists with this identifier.", null), 404));
        }

        if (string.Equals(_stockCount.Status, "APPROVED", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("COUNT_ALREADY_POSTED", "This count has already been posted.", null), 409));
        }

        // A count that found a difference is parked for its approver, exactly as the server does.
        if (_stockCount.Lines.Any(line => line.Difference != 0))
        {
            _stockCount = _stockCount with { Status = "PENDING_APPROVAL" };
            Remember(_stockCount, null);
            return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(_stockCount, 200));
        }

        _stockCount = _stockCount with { Status = "APPROVED" };
        Remember(_stockCount, null);
        return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(_stockCount, 200));
    }

    public Task<ApiResult<StockCountPage>> SearchStockCountsAsync(DateOnly? from, DateOnly? to, string? status,
        string? scope, int page, int pageSize, CancellationToken cancellationToken)
    {
        var rows = _counts
            .Select(entry => new StockCountRowDto(
                entry.Count.Id,
                entry.Count.CountNumber,
                entry.Count.Status,
                entry.Count.Scope,
                entry.Count.CreatedAt,
                string.Equals(entry.Count.Status, "APPROVED", StringComparison.OrdinalIgnoreCase) ? entry.Count.CreatedAt : null,
                _approvers.FirstOrDefault(user => user.Id == entry.Count.CountedByUserId)?.FullName,
                entry.ApprovedBy,
                entry.Count.ParentCountNumber,
                entry.Count.Lines.Count,
                entry.Count.Lines.Count(line => line.Difference != 0),
                entry.Count.Lines.Sum(line => line.Difference)))
            .OrderByDescending(row => row.CreatedAt)
            .AsEnumerable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            rows = rows.Where(row => string.Equals(row.Status, status, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(scope))
        {
            rows = rows.Where(row => (row.Scope ?? string.Empty).Contains(scope, StringComparison.OrdinalIgnoreCase)
                                     || row.CountNumber.Contains(scope, StringComparison.OrdinalIgnoreCase));
        }

        if (from is { } fromDate)
        {
            rows = rows.Where(row => DateOnly.FromDateTime(row.CreatedAt.LocalDateTime) >= fromDate);
        }

        if (to is { } toDate)
        {
            rows = rows.Where(row => DateOnly.FromDateTime(row.CreatedAt.LocalDateTime) <= toDate);
        }

        var items = rows.ToList();
        return Task.FromResult(ApiResult<StockCountPage>.Ok(new StockCountPage(items, page, pageSize, items.Count), 200));
    }

    public Task<ApiResult<StockCountDetailDto>> ApproveStockCountAsync(Guid stockCountId, CancellationToken cancellationToken)
    {
        if (_stockCount is null || _stockCount.Id != stockCountId)
        {
            return Task.FromResult(ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No stock count exists with this identifier.", null), 404));
        }

        if (!string.Equals(_stockCount.Status, "PENDING_APPROVAL", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("NOT_PENDING_APPROVAL", "Only a count waiting for approval can be approved.", null), 409));
        }

        _stockCount = _stockCount with { Status = "APPROVED" };
        var approver = _approvers.FirstOrDefault(candidate => candidate.Id == LastApproverId)?.FullName;
        Remember(_stockCount, approver);
        return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(_stockCount, 200));
    }

    /// <summary>
    /// The demo client keeps the counts it was actually asked to create, so the history shows this session's
    /// counts rather than rows invented for a screenshot.
    /// </summary>
    private void Remember(StockCountDetailDto count, string? approvedBy)
    {
        var index = _counts.FindIndex(entry => entry.Count.Id == count.Id);
        if (index >= 0)
        {
            var keptApprover = approvedBy ?? _counts[index].ApprovedBy;
            _counts[index] = (count, keptApprover);
            return;
        }

        _counts.Add((count, approvedBy));
    }

    public Task<ApiResult<StockCountDetailDto>> GetStockCountAsync(Guid stockCountId, CancellationToken cancellationToken)
    {
        var kept = _counts.FirstOrDefault(entry => entry.Count.Id == stockCountId).Count;
        if (kept is not null)
        {
            return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(kept, 200));
        }

        if (_stockCount is null || _stockCount.Id != stockCountId)
        {
            return Task.FromResult(ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No stock count exists with this identifier.", null), 404));
        }

        return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(_stockCount, 200));
    }


    public Task<ApiResult<IReadOnlyList<SalesSummaryRowDto>>> GetSalesSummaryAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var receipts = new[] { 41, 58, 46, 62, 73, 55, 34 };
        var totals = new[] { 4820.50m, 6310.00m, 5145.75m, 7020.25m, 8115.00m, 6240.50m, 3410.00m };

        var rows = new List<SalesSummaryRowDto>();
        for (var offset = 6; offset >= 0; offset--)
        {
            var day = today.AddDays(-offset);
            if (day < from || day > to)
            {
                continue;
            }

            rows.Add(new SalesSummaryRowDto(day, receipts[offset], totals[offset]));
        }

        return Task.FromResult(ApiResult<IReadOnlyList<SalesSummaryRowDto>>.Ok(rows, 200));
    }

    public Task<ApiResult<IReadOnlyList<StockOnHandRowDto>>> GetStockOnHandAsync(CancellationToken cancellationToken)
    {
        var catalogue = new DemoMedicinesGateway().GetPageAsync(null, 1, 50, cancellationToken).Result.Value!;
        var rows = catalogue.Items
            .Select((product, index) =>
            {
                var onHand = index % 4 == 0 ? 2m + index : Math.Max(0m, 60m - (index * 3));
                var quarantined = index % 5 == 0 ? 3m : 0m;
                var expired = index % 6 == 0 ? 2m : 0m;
                var reserved = index % 7 == 0 ? 1m : 0m;
                var available = Math.Max(0m, onHand - quarantined - expired - reserved);
                return new StockOnHandRowDto(product.Sku, product.NameAr, product.NameEn, onHand, available,
                    quarantined, expired, index % 4 == 0 ? 12m : 10m);
            })
            .ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<StockOnHandRowDto>>.Ok(rows, 200));
    }

    public Task<ApiResult<IReadOnlyList<ProfitRowDto>>> GetProfitAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var revenue = new[] { 4820.50m, 6310.00m, 5145.75m, 7020.25m, 8115.00m, 6240.50m, 3410.00m };
        var refunds = new[] { 0m, 45m, 0m, 120m, 0m, 60m, 0m };
        var receipts = new[] { 41, 58, 46, 62, 73, 55, 34 };

        var rows = new List<ProfitRowDto>();
        for (var offset = 6; offset >= 0; offset--)
        {
            var day = today.AddDays(-offset);
            if (day < from || day > to)
            {
                continue;
            }

            var cost = Math.Round(revenue[offset] * 0.68m, 2);
            rows.Add(new ProfitRowDto(day, receipts[offset], revenue[offset], cost, refunds[offset],
                revenue[offset] - cost - refunds[offset]));
        }

        return Task.FromResult(ApiResult<IReadOnlyList<ProfitRowDto>>.Ok(rows, 200));
    }

    public Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetExpiryAlertsAsync(int days,
        CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var rows = new List<ExpiryAlertDto>
        {
            new("PARA-24", "بنادول إكسترا 24 قرص", "Panadol Extra 24 tabs", "B2408", today.AddDays(11), 18m,
                DemoBatchId("B2408"), 42.5m, BatchStatus("B2408"), 11),
            new("CONG-20", "كونجستال 20 قرص", "Congestal 20 tabs", "B2409", today.AddDays(24), 42m,
                DemoBatchId("B2409"), 18.75m, BatchStatus("B2409"), 24),
            new("AUGM-1G", "أوجمنتين 1 جم 14 قرص", "Augmentin 1g 14 tabs", "B2411", today.AddDays(38), 26m,
                DemoBatchId("B2411"), 96m, BatchStatus("B2411"), 38),
            new("VENT-100", "فنتولين بخاخ 100 ميكروجرام", "Ventolin inhaler 100mcg", "B2413", today.AddDays(52), 9m,
                DemoBatchId("B2413"), 64m, BatchStatus("B2413"), 52),
            new("FLAG-500", "فلاجيل 500 مجم 20 قرص", "Flagyl 500mg 20 tabs", "B2415", today.AddDays(67), 31m,
                DemoBatchId("B2415"), 12.4m, BatchStatus("B2415"), 67),
            new("ZITH-500", "زيثروماكس 500 مجم 3 أقراص", "Zithromax 500mg 3 tabs", "B2417", today.AddDays(84), 14m,
                DemoBatchId("B2417"), 118m, BatchStatus("B2417"), 84)
        };

        var withinWindow = rows.Where(row => row.ExpiryDate.DayNumber - today.DayNumber <= days).ToList();
        return Task.FromResult(ApiResult<IReadOnlyList<ExpiryAlertDto>>.Ok(withinWindow, 200));
    }

    /// <summary>A stable id per batch number so the demo rows can be quarantined and returned like real ones.</summary>
    private static Guid DemoBatchId(string batchNumber) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("batch:" + batchNumber)));

    private string BatchStatus(string batchNumber) =>
        _quarantinedBatches.Contains(batchNumber) ? "QUARANTINED" : "ACTIVE";

    public Task<ApiResult<string>> QuarantineBatchAsync(Guid batchId, string reason, CancellationToken cancellationToken)
    {
        var number = _batchNumbersById.GetValueOrDefault(batchId, string.Empty);
        if (!string.IsNullOrEmpty(number))
        {
            _quarantinedBatches.Add(number);
        }

        // The products screen quarantines a batch by the identifier its own grid carries, which is not one of
        // the numbers above, so the identifier is remembered too.
        _quarantinedIds.Add(batchId);
        return Task.FromResult(ApiResult<string>.Ok("Quarantined", 200));
    }

    public Task<ApiResult<string>> ReleaseBatchAsync(Guid batchId, string reason, CancellationToken cancellationToken)
    {
        var number = _batchNumbersById.GetValueOrDefault(batchId, string.Empty);
        if (!string.IsNullOrEmpty(number))
        {
            _quarantinedBatches.Remove(number);
        }

        _quarantinedIds.Remove(batchId);
        return Task.FromResult(ApiResult<string>.Ok("Released", 200));
    }

    public Task<ApiResult<SupplierReturnDraftDto>> CreateDraftSupplierReturnAsync(Guid batchId, decimal quantity, string reason,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var number = $"PRET-{DateTime.Today:yyyyMMdd}-{_supplierReturnDrafts.Count + 1:000}";
        _supplierReturnDrafts[id] = number;
        return Task.FromResult(ApiResult<SupplierReturnDraftDto>.Ok(
            new SupplierReturnDraftDto(id, number, "DRAFT", 0m), 200));
    }

    public Task<ApiResult<SupplierReturnDraftDto>> PostSupplierReturnAsync(Guid returnId, CancellationToken cancellationToken)
    {
        if (!_supplierReturnDrafts.TryGetValue(returnId, out var number))
        {
            return Task.FromResult(ApiResult<SupplierReturnDraftDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No supplier return with that id.", null), 404));
        }

        return Task.FromResult(ApiResult<SupplierReturnDraftDto>.Ok(
            new SupplierReturnDraftDto(returnId, number, "POSTED", 0m), 200));
    }


    private static Guid StableId(Guid productId, byte suffix)
    {
        var bytes = productId.ToByteArray();
        bytes[^1] ^= suffix;
        return new Guid(bytes);
    }

    public Task<ApiResult<IReadOnlyList<MedicineUnitDto>>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<MedicineUnitDto>>.Ok(
        [
            new MedicineUnitDto(Guid.Parse("11111111-1111-1111-1111-111111111101"), "Piece", "قطعة", 1m, true),
            new MedicineUnitDto(Guid.Parse("11111111-1111-1111-1111-111111111102"), "Strip", "شريط", 10m, false),
            new MedicineUnitDto(Guid.Parse("11111111-1111-1111-1111-111111111103"), "Box", "علبة", 240m, false)
        ], 200));

    public Task<ApiResult<IReadOnlyList<MedicineDto>>> GetAlternativesAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<MedicineDto>>.Ok(Array.Empty<MedicineDto>(), 200));

    public Task<ApiResult<ShiftDto>> GetCurrentShiftAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<ShiftDto>.Ok(new ShiftDto(_shiftId, Guid.NewGuid(), 0m, "OPEN", DateTimeOffset.Now), 200));

    public Task<ApiResult<ShiftDto>> OpenShiftAsync(decimal openingAmount, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<ShiftDto>.Ok(new ShiftDto(_shiftId, Guid.NewGuid(), openingAmount, "OPEN", DateTimeOffset.Now), 200));

    private static readonly Guid PanadolId = Guid.Parse("11111111-1111-1111-1111-111111111113");
    private static readonly Guid AugmentinId = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid TramalId = Guid.Parse("11111111-1111-1111-1111-111111111120");
    private static readonly Guid LyricaId = Guid.Parse("11111111-1111-1111-1111-111111111130");
    private static readonly Guid CataflamId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CongestalId = Guid.Parse("11111111-1111-1111-1111-111111111114");

    private readonly List<PrescriptionDto> _prescriptions =
    [
        new(Guid.Parse("99999999-9999-9999-9999-999999999901"), "RX-2026-000014",
            Guid.Parse("88888888-8888-8888-8888-888888888882"), "Mona Salah", "سلمى محمود",
            "Dr. Hany Farouk", "EG-PH-4471", new DateOnly(2026, 12, 18), new DateOnly(2027, 1, 17), "VALIDATED",
            0, 0, 2, 1, DateTimeOffset.Now.AddHours(-3)),
        new(Guid.Parse("99999999-9999-9999-9999-999999999902"), "RX-2026-000013",
            Guid.Parse("88888888-8888-8888-8888-888888888881"), "Ahmed Gamal", "يوسف عبد الرحمن",
            "Dr. Nabil Sadek", "EG-PH-2207", new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 19), "PENDING",
            1, 0, 2, 0, DateTimeOffset.Now.AddHours(-1)),
        new(Guid.Parse("99999999-9999-9999-9999-999999999903"), "RX-2026-000012", null, null, "هدى سامي",
            "Dr. Rania Adel", "EG-PH-8830", new DateOnly(2026, 11, 2), new DateOnly(2026, 12, 2), "EXPIRED",
            0, 0, 1, 0, DateTimeOffset.Now.AddDays(-2)),
        new(Guid.Parse("99999999-9999-9999-9999-999999999904"), "RX-2026-000011",
            Guid.Parse("88888888-8888-8888-8888-888888888883"), "Mostafa Kamel", "كريم فتحي",
            "Dr. Hany Farouk", "EG-PH-4471", new DateOnly(2026, 12, 9), new DateOnly(2027, 1, 8), "EXHAUSTED",
            0, 0, 1, 1, DateTimeOffset.Now.AddDays(-1))
    ];

    private readonly List<PrescriptionItemDto> _prescriptionItems =
    [
        new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaa01"), PanadolId, "PND-024", "بنادول إكسترا 24 قرص",
            "Panadol Extra 24 tabs", "NONE", false, 2m, 2m, "قرص كل 8 ساعات", "قرص", "كل 8 ساعات", "5 أيام", 118m),
        new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaa02"), AugmentinId, "AUG-1G14", "أوجمنتين 1 جم 14 قرص",
            "Augmentin 1g 14 tabs", "NONE", true, 1m, 0m, "قرص كل 12 ساعة لمدة أسبوع", "قرص", "كل 12 ساعة", "7 أيام", 24m),
        new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaa03"), TramalId, "TRM-50", "ترامال 50 مجم 20 كبسولة",
            "Tramal 50mg 20 caps", "SCHEDULE_2", true, 1m, 0m, "كبسولة عند اللزوم", "كبسولة", "عند اللزوم", "5 أيام", 18m),
        new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaa04"), LyricaId, "LYR-75", "ليريكا 75 مجم 14 كبسولة",
            "Lyrica 75mg 14 caps", "PSYCHOTROPIC", true, 2m, 0m, "كبسولة مساءً", "كبسولة", "مرة يومياً", "30 يوم", 9m),
        new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaa05"), CataflamId, "CTF-50", "كاتافلام 50 مجم 20 قرص",
            "Cataflam 50mg 20 tabs", "NONE", false, 1m, 0m, "قرص بعد الأكل", "قرص", "مرتين يومياً", "5 أيام", 31m),
        new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaa06"), CongestalId, "CNG-20", "كونجستال 20 قرص",
            "Congestal 20 tabs", "NONE", false, 1m, 1m, "قرص كل 8 ساعات", "قرص", "كل 8 ساعات", "3 أيام", 56m)
    ];

    private readonly List<ControlledRegisterEntryDto> _register =
    [
        new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbb01"), 128, DateTimeOffset.Now.AddHours(-2), "SCHEDULE_2",
            1m, "TRM-50", "ترامال 50 مجم 20 كبسولة", "Tramal 50mg 20 caps", "B-TRM-2411", "يوسف عبد الرحمن",
            "Dr. Nabil Sadek", "EG-PH-2207", "Dr. Sherif Kamal", "RX-2026-000009", "INV-2026-000028"),
        new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbb02"), 127, DateTimeOffset.Now.AddHours(-5), "PSYCHOTROPIC",
            2m, "LYR-75", "ليريكا 75 مجم 14 كبسولة", "Lyrica 75mg 14 caps", "B-LYR-2408", "منى إبراهيم",
            "Dr. Hany Farouk", "EG-PH-4471", "Dr. Sherif Kamal", "RX-2026-000008", "INV-2026-000026"),
        new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbb03"), 126, DateTimeOffset.Now.AddDays(-1), "SCHEDULE_2",
            1m, "TRM-50", "ترامال 50 مجم 20 كبسولة", "Tramal 50mg 20 caps", "B-TRM-2411", "عمر حسن",
            "Dr. Rania Adel", "EG-PH-8830", "Dr. Sherif Kamal", "RX-2026-000007", "INV-2026-000021"),
        new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbb04"), 125, DateTimeOffset.Now.AddDays(-2), "SCHEDULE_3",
            3m, "TRM-50", "ترامال 50 مجم 20 كبسولة", "Tramal 50mg 20 caps", "B-TRM-2409", "هدى سامي",
            "Dr. Nabil Sadek", "EG-PH-2207", "Dr. Sherif Kamal", "RX-2026-000005", "INV-2026-000017")
    ];

    public virtual Task<ApiResult<IReadOnlyList<PrescriptionDto>>> GetPrescriptionsAsync(string? query, string? status,
        CancellationToken cancellationToken)
    {
        IEnumerable<PrescriptionDto> matches = _prescriptions;

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            matches = matches.Where(prescription =>
                prescription.PrescriptionNumber.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                prescription.PatientName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                prescription.PrescriberName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (prescription.CustomerName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            matches = matches.Where(prescription => prescription.Status == status.Trim().ToUpperInvariant());
        }

        return Task.FromResult(ApiResult<IReadOnlyList<PrescriptionDto>>.Ok(matches.ToList(), 200));
    }

    public Task<ApiResult<PrescriptionDetailDto>> GetPrescriptionAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(FindPrescription(id));

    public Task<ApiResult<PrescriptionDto>> CreatePrescriptionAsync(PrescriptionWrite write,
        CancellationToken cancellationToken)
    {
        var items = write.Items
            .Select(item =>
            {
                var known = _prescriptionItems.FirstOrDefault(candidate => candidate.MedicineId == item.MedicineId);
                return new PrescriptionItemDto(Guid.NewGuid(), item.MedicineId, known?.Sku ?? "NEW",
                    known?.NameAr ?? "صنف جديد", known?.NameEn ?? "New item", known?.ControlledClass ?? "NONE",
                    known?.RequiresPrescription ?? false, item.PrescribedQuantity, 0m, item.Instructions,
                    item.Dose, item.Frequency, item.Duration, known?.OnHand ?? 0m);
            })
            .ToList();

        var created = new PrescriptionDto(Guid.NewGuid(), "RX-2026-" + (_prescriptions.Count + 15).ToString("D6"),
            write.CustomerId, write.CustomerId is null ? null : "Ahmed Gamal", write.PatientName, write.PrescriberName,
            write.PrescriberLicense, write.IssueDate, write.ValidUntil, "PENDING", write.RefillsAllowed, 0,
            items.Count, 0, DateTimeOffset.Now);

        _prescriptions.Insert(0, created);
        _prescriptionItems.InsertRange(0, items);

        return Task.FromResult(ApiResult<PrescriptionDto>.Ok(created, 201));
    }

    public virtual Task<ApiResult<PrescriptionDetailDto>> DispensePrescriptionAsync(Guid prescriptionId, Guid saleId,
        CancellationToken cancellationToken)
    {
        DispenseCallCount++;
        var found = FindPrescription(prescriptionId);
        if (!found.IsSuccess || found.Value is null)
        {
            return Task.FromResult(found);
        }

        var header = found.Value.Header;
        if (!header.IsDispensable)
        {
            return Task.FromResult(ApiResult<PrescriptionDetailDto>.Fail(
                new ApiErrorBody("PRESCRIPTION_EXHAUSTED", "This prescription cannot be dispensed.", null), 409));
        }

        var items = found.Value.Items;
        foreach (var item in items.Where(item => item.IsControlled))
        {
            _register.Insert(0, new ControlledRegisterEntryDto(Guid.NewGuid(), _register.Count + 126,
                DateTimeOffset.Now, item.ControlledClass, item.PrescribedQuantity ?? item.DispensedQuantity,
                item.Sku, item.NameAr, item.NameEn, "B-DEMO-2412", header.PatientName, header.PrescriberName,
                header.PrescriberLicense, "Dr. Sherif Kamal", header.PrescriptionNumber, "INV-2026-000031"));
        }

        var dispensedItems = items
            .Select(item => item with { DispensedQuantity = item.PrescribedQuantity ?? item.DispensedQuantity })
            .ToList();

        foreach (var item in dispensedItems)
        {
            var position = _prescriptionItems.FindIndex(existing => existing.Id == item.Id);
            if (position >= 0)
            {
                _prescriptionItems[position] = item;
            }
        }

        var updated = header with { Status = "VALIDATED", ItemsComplete = dispensedItems.Count };
        var index = _prescriptions.FindIndex(prescription => prescription.Id == prescriptionId);
        if (index >= 0)
        {
            _prescriptions[index] = updated;
        }

        return Task.FromResult(ApiResult<PrescriptionDetailDto>.Ok(
            new PrescriptionDetailDto(updated, dispensedItems), 200));
    }

    public Task<ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>> GetControlledRegisterAsync(string? query,
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        IEnumerable<ControlledRegisterEntryDto> matches = _register;

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            matches = matches.Where(entry =>
                entry.MedicineName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                entry.PatientName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                entry.PrescriptionNumber.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                entry.InvoiceNumber.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (from is { } start)
        {
            matches = matches.Where(entry => DateOnly.FromDateTime(entry.DispensedAt.DateTime) >= start);
        }

        if (to is { } end)
        {
            matches = matches.Where(entry => DateOnly.FromDateTime(entry.DispensedAt.DateTime) <= end);
        }

        return Task.FromResult(ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>.Ok(matches.ToList(), 200));
    }

    private ApiResult<PrescriptionDetailDto> FindPrescription(Guid id)
    {
        var header = _prescriptions.FirstOrDefault(prescription => prescription.Id == id);
        if (header is null)
        {
            return ApiResult<PrescriptionDetailDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No prescription exists with this identifier.", null), 404);
        }

        return ApiResult<PrescriptionDetailDto>.Ok(new PrescriptionDetailDto(header, ItemsFor(header)), 200);
    }

    private List<PrescriptionItemDto> ItemsFor(PrescriptionDto header) => header.PrescriptionNumber switch
    {
        "RX-2026-000014" =>
        [
            _prescriptionItems[0],
            _prescriptionItems[1]
        ],
        "RX-2026-000013" =>
        [
            _prescriptionItems[2],
            _prescriptionItems[3]
        ],
        "RX-2026-000012" => [_prescriptionItems[4]],
        "RX-2026-000011" => [_prescriptionItems[5]],
        _ => _prescriptionItems.Take(header.ItemCount).ToList()
    };

    /// <summary>Set when the demo till posts a sale, so a test can see the prescription the sale carried.</summary>
    public Guid? LastSalePrescriptionId { get; private set; }

    /// <summary>How many times the demo till asked the server to dispense, so a test can see the call happened.</summary>
    public int DispenseCallCount { get; private set; }

    public Guid? LastSaleId { get; private set; }

    /// <summary>What the last posted sale was worth, so a test can prove the number written is the one confirmed.</summary>
    public decimal LastSaleTotal { get; private set; }

    /// <summary>The lines the last posted sale carried, so a test can prove what was written, not what is left.</summary>
    public IReadOnlyList<SaleLineInput> LastSaleLines { get; private set; } = Array.Empty<SaleLineInput>();

    public virtual Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
        IReadOnlyList<SalePaymentInput> payments, Guid? prescriptionId, Guid? customerId,
        CancellationToken cancellationToken, decimal? discountPercent = null, Guid? saleId = null)
    {
        // The demo till refuses what the server refuses: a controlled medicine leaves only with a prescription.
        if (prescriptionId is null && lines.Any(line => IsControlledBatch(line.BatchId)))
        {
            return Task.FromResult(ApiResult<SaleResultDto>.Fail(
                new ApiErrorBody("PRESCRIPTION_REQUIRED",
                    "This is a controlled medicine and needs a prescription before it can be sold.", null),
                409));
        }

        if (prescriptionId is { } attached)
        {
            var found = FindPrescription(attached);
            if (!found.IsSuccess || found.Value is null)
            {
                return Task.FromResult(ApiResult<SaleResultDto>.Fail(
                    found.Error ?? new ApiErrorBody("NOT_FOUND", "No prescription exists with this identifier.", null),
                    found.StatusCode));
            }

            if (!found.Value.Header.IsDispensable)
            {
                return Task.FromResult(ApiResult<SaleResultDto>.Fail(
                    new ApiErrorBody("PRESCRIPTION_EXHAUSTED", "This prescription cannot be dispensed.", null), 409));
            }
        }

        var newSaleId = saleId ?? Guid.NewGuid();
        LastSaleId = newSaleId;
        LastSaleTotal = payments.Sum(x => x.Amount);
        LastSaleLines = lines;
        LastSalePrescriptionId = prescriptionId;
        return Task.FromResult(ApiResult<SaleResultDto>.Ok(
            new SaleResultDto(newSaleId, "INV-2026-000001", DateTimeOffset.Now,
                payments.Sum(x => x.Amount), "COMPLETED", Array.Empty<SaleLineResultDto>()),
            201));
    }

    public virtual Task<ApiResult<PrescriptionCheckDto>> ValidatePrescriptionAsync(Guid prescriptionId,
        IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken)
    {
        var found = FindPrescription(prescriptionId);
        if (!found.IsSuccess || found.Value is null)
        {
            return Task.FromResult(ApiResult<PrescriptionCheckDto>.Fail(
                found.Error ?? new ApiErrorBody("NOT_FOUND", "No prescription exists with this identifier.", null),
                found.StatusCode));
        }

        var header = found.Value.Header;
        if (!header.IsDispensable)
        {
            return Task.FromResult(ApiResult<PrescriptionCheckDto>.Fail(
                new ApiErrorBody("PRESCRIPTION_EXHAUSTED", "This prescription cannot be dispensed.", null), 409));
        }

        if (lines.Any(line => found.Value.Items.All(item => item.MedicineId != line.MedicineId)))
        {
            return Task.FromResult(ApiResult<PrescriptionCheckDto>.Fail(
                new ApiErrorBody("PRESCRIPTION_MISMATCH", "These items are not on this prescription.", null), 409));
        }

        foreach (var group in lines.GroupBy(line => line.MedicineId))
        {
            var item = found.Value.Items.First(candidate => candidate.MedicineId == group.Key);
            var wanted = group.Sum(line => line.Quantity);
            var prescribed = item.PrescribedQuantity ?? item.DispensedQuantity + wanted;
            if (item.DispensedQuantity + wanted > prescribed)
            {
                return Task.FromResult(ApiResult<PrescriptionCheckDto>.Fail(
                    new ApiErrorBody("OVER_DISPENSED", "The cart takes more than the prescription allows.", null), 409));
            }
        }

        return Task.FromResult(ApiResult<PrescriptionCheckDto>.Ok(
            new PrescriptionCheckDto(true, header.Id, header.PatientName, header.Status), 200));
    }

    private const string AhmedKey = "customer:88888888-8888-8888-8888-888888888881";
    private const string HudaKey = "name:هدى سامي";

    private readonly List<PatientSummaryDto> _patients =
    [
        new(AhmedKey, "Ahmed Gamal", Guid.Parse("88888888-8888-8888-8888-888888888881"), "01001234567", "CUS-00001",
            2, new DateOnly(2026, 12, 18), "حساسية من البنسلين"),
        new(HudaKey, "هدى سامي", null, null, null, 1, new DateOnly(2026, 11, 2), null),
        new("customer:88888888-8888-8888-8888-888888888882", "Mona Salah",
            Guid.Parse("88888888-8888-8888-8888-888888888882"), "01112223334", "CUS-00002", 0, null, null)
    ];

    public Task<ApiResult<IReadOnlyList<PatientSummaryDto>>> SearchPatientsAsync(string? query,
        CancellationToken cancellationToken)
    {
        IEnumerable<PatientSummaryDto> matches = _patients;

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            matches = matches.Where(patient =>
                patient.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (patient.Phone?.Contains(term, StringComparison.Ordinal) ?? false) ||
                (patient.CustomerCode?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return Task.FromResult(ApiResult<IReadOnlyList<PatientSummaryDto>>.Ok(matches.ToList(), 200));
    }

    public Task<ApiResult<PatientCardDto>> GetPatientCardAsync(string key, CancellationToken cancellationToken)
    {
        var summary = _patients.FirstOrDefault(patient => patient.Key == key);
        if (summary is null)
        {
            return Task.FromResult(ApiResult<PatientCardDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No patient matches this card.", null), 404));
        }

        var detail = new PatientDetailDto(summary.Key, summary.Name, summary.CustomerId, summary.Phone,
            summary.CustomerCode, summary.CustomerId is null ? null : "Giza, Dokki", summary.PrescriptionCount,
            summary.LastPrescription, summary.Note);

        List<PatientPrescriptionDto> prescriptions;
        if (key == AhmedKey)
        {
            prescriptions =
            [
                new PatientPrescriptionDto(Guid.Parse("99999999-9999-9999-9999-999999999901"), "RX-2026-000014",
                    new DateOnly(2026, 12, 18), new DateOnly(2027, 1, 17), "VALIDATED", "Dr. Hany Farouk",
                    "EG-PH-4471", 0, 0, 2),
                new PatientPrescriptionDto(Guid.Parse("99999999-9999-9999-9999-999999999904"), "RX-2026-000011",
                    new DateOnly(2026, 12, 9), new DateOnly(2027, 1, 8), "EXHAUSTED", "Dr. Hany Farouk",
                    "EG-PH-4471", 0, 0, 1)
            ];
        }
        else if (key == HudaKey)
        {
            prescriptions =
            [
                new PatientPrescriptionDto(Guid.Parse("99999999-9999-9999-9999-999999999903"), "RX-2026-000012",
                    new DateOnly(2026, 11, 2), new DateOnly(2026, 12, 2), "EXPIRED", "Dr. Rania Adel",
                    "EG-PH-8830", 0, 0, 1)
            ];
        }
        else
        {
            prescriptions = new List<PatientPrescriptionDto>();
        }

        var dispensed = key == AhmedKey
            ? new List<PatientDispensedDto>
            {
                new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "INV-2026-000042", DateTimeOffset.Now.AddDays(-4),
                    "RX-2026-000014", "PND-024", "بنادول إكسترا 24 قرص", "Panadol Extra 24 tabs", 2m, 85.00m,
                    "Dr. Hany Farouk"),
                new(Guid.Parse("22222222-2222-2222-2222-222222222223"), "INV-2026-000031", DateTimeOffset.Now.AddDays(-13),
                    "RX-2026-000011", "TRM-50", "ترامال 50 مجم 20 كبسولة", "Tramal 50mg 20 caps", 1m, 60.00m,
                    "Dr. Hany Farouk")
            }
            : new List<PatientDispensedDto>();

        var controlled = key == AhmedKey
            ? new List<PatientControlledDto>
            {
                new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbb01"), 128, DateTimeOffset.Now.AddDays(-13),
                    "SCHEDULE_2", 1m, "ترامال 50 مجم 20 كبسولة", "Tramal 50mg 20 caps", "B-TRM-2411",
                    "RX-2026-000011", "Dr. Sherif Kamal")
            }
            : new List<PatientControlledDto>();

        return Task.FromResult(ApiResult<PatientCardDto>.Ok(
            new PatientCardDto(detail, prescriptions, dispensed, controlled), 200));
    }

    public Task<ApiResult<bool>> SavePatientNoteAsync(string key, string? note, CancellationToken cancellationToken)
    {
        var index = _patients.FindIndex(patient => patient.Key == key);
        if (index < 0)
        {
            return Task.FromResult(ApiResult<bool>.Fail(
                new ApiErrorBody("NOT_FOUND", "No patient matches this card.", null), 404));
        }

        _patients[index] = _patients[index] with { Note = note };
        return Task.FromResult(ApiResult<bool>.Ok(true, 200));
    }

    /// <summary>
    /// The demo batches come from StableId(productId, suffix), which flips the last byte, so a sale line's
    /// batch maps back to its medicine and the till applies the same controlled-medicine rule as the server.
    /// </summary>
    private bool IsControlledBatch(Guid batchId)
    {
        foreach (var suffix in new byte[] { 1, 2 })
        {
            var bytes = batchId.ToByteArray();
            bytes[^1] ^= suffix;
            var productId = new Guid(bytes);
            if (_prescriptionItems.Any(item => item.MedicineId == productId && item.IsControlled))
            {
                return true;
            }
        }

        return false;
    }

    private readonly List<AdminUserDto> _adminUsers =
    [
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), "admin", "System Administrator", "01000000001", null,
            true, false, null, DateTimeOffset.Now.AddHours(-1), 3, ["Administrator"]),
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), "s.mahmoud", "Sara Mahmoud", "01111111112", "PH-4471",
            true, false, null, DateTimeOffset.Now.AddHours(-4), 2, ["Pharmacist", "Cashier"]),
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003"), "k.hassan", "Karim Hassan", "01222222223", null,
            true, true, null, DateTimeOffset.Now.AddDays(-2), 1, ["Cashier"]),
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000004"), "n.fathy", "Nour Fathy", "01333333334", "PH-5120",
            false, false, DateTimeOffset.Now.AddHours(-30), DateTimeOffset.Now.AddDays(-6), 4, ["Pharmacist"]),
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000005"), "store.keeper", "Mostafa Adel", null, null,
            true, false, null, null, 1, ["Storekeeper"])
    ];

    public Task<ApiResult<AdminUserPage>> GetUsersAsync(string? query, int page, int pageSize, CancellationToken cancellationToken)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? _adminUsers
            : _adminUsers.Where(user =>
                user.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                user.FullName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        var paged = matches.Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult(ApiResult<AdminUserPage>.Ok(
            new AdminUserPage(paged, Math.Max(1, page), pageSize, matches.Count), 200));
    }

    public Task<ApiResult<RoleCatalogDto>> GetRolesAsync(CancellationToken cancellationToken)
    {
        var permissions = new List<AdminPermissionDto>
        {
            new(Guid.NewGuid(), "sales.create", "Sales", "Ring up a sale"),
            new(Guid.NewGuid(), "sales.view", "Sales", "Read sales"),
            new(Guid.NewGuid(), "sales.refund", "Sales", "Post a return"),
            new(Guid.NewGuid(), "medicines.view", "Catalogue", "Read the catalogue"),
            new(Guid.NewGuid(), "medicines.create", "Catalogue", "Create a product"),
            new(Guid.NewGuid(), "medicines.edit", "Catalogue", "Edit a product"),
            new(Guid.NewGuid(), "inventory.view", "Inventory", "Read stock"),
            new(Guid.NewGuid(), "inventory.adjust", "Inventory", "Adjust stock"),
            new(Guid.NewGuid(), "purchases.create", "Purchases", "Raise a purchase order"),
            new(Guid.NewGuid(), "purchases.receive", "Purchases", "Receive stock"),
            new(Guid.NewGuid(), "customers.view", "Customers", "Read customers"),
            new(Guid.NewGuid(), "customers.manage", "Customers", "Create and edit customers"),
            new(Guid.NewGuid(), "finance.view", "Finance", "Read cash movements"),
            new(Guid.NewGuid(), "finance.manage_payments", "Finance", "Record cash movements"),
            new(Guid.NewGuid(), "users.manage", "System", "Manage users, roles and settings"),
            new(Guid.NewGuid(), "settings.manage", "System", "Read and change settings")
        };

        var roles = new List<AdminRoleDto>
        {
            new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001"), "Administrator", "Full access to every module", true,
                permissions.Select(permission => permission.Code).ToList()),
            new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002"), "Pharmacist", "Dispense, advise and receive stock", true,
                ["sales.create", "sales.view", "sales.refund", "medicines.view", "medicines.edit", "inventory.view",
                 "purchases.create", "purchases.receive", "customers.view", "customers.manage"]),
            new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000003"), "Cashier", "Ring up sales and handle returns", false,
                ["sales.create", "sales.view", "medicines.view", "customers.view"]),
            new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000004"), "Storekeeper", "Receive stock and count the shelves", false,
                ["inventory.view", "inventory.adjust", "purchases.receive", "medicines.view"])
        };

        return Task.FromResult(ApiResult<RoleCatalogDto>.Ok(new RoleCatalogDto(roles, permissions), 200));
    }

    private readonly List<SystemSettingDto> _settings =
    [
        new("catalog.ref_price_variance_pct", null, "5.0", "Reference price variance warning threshold percentage", 1, DateTimeOffset.Now.AddDays(-30)),
        new("clinical.interaction_block_severity", null, "\"CONTRAINDICATED\"", "Minimum interaction severity requiring override permission", 1, DateTimeOffset.Now.AddDays(-30)),
        new("currency.code", null, "\"EGP\"", "Branch currency code", 1, DateTimeOffset.Now.AddDays(-30)),
        new("inventory.dead_stock_idle_days", null, "90", "Idle days threshold for dead-stock (rawakid) report", 1, DateTimeOffset.Now.AddDays(-30)),
        new("locale.default", null, "\"ar-EG\"", "Default UI language (ar-EG or en-US)", 1, DateTimeOffset.Now.AddDays(-30)),
        new("pos.cash_rounding_increment", null, "0.00", "Optional cash rounding increment (e.g. 0.05 or 0.25; 0.00 disabled)", 1, DateTimeOffset.Now.AddDays(-30)),
        new("pos.max_cashier_discount_pct", null, "0.00", "Maximum discount % a cashier can apply without approval", 1, DateTimeOffset.Now.AddDays(-30)),
        new("returns.standard_window_days", null, "14", "Default return eligibility window in days", 2, DateTimeOffset.Now.AddDays(-9)),
        new("security.session_idle_timeout_minutes", null, "15", "Default terminal lock/idle timeout in minutes", 1, DateTimeOffset.Now.AddDays(-30))
    ];

    public Task<ApiResult<IReadOnlyList<SystemSettingDto>>> GetSettingsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<SystemSettingDto>>.Ok(
            _settings.OrderBy(setting => setting.Key, StringComparer.Ordinal).ToList(), 200));

    public Task<ApiResult<SystemSettingDto>> UpdateSettingAsync(string key, string valueJson, int rowVersion,
        CancellationToken cancellationToken)
    {
        var index = _settings.FindIndex(setting => setting.Key == key);
        if (index < 0)
        {
            return Task.FromResult(ApiResult<SystemSettingDto>.Fail(
                new ApiErrorBody("SETTING_NOT_FOUND", $"Setting '{key}' not found.", null), 404));
        }

        if (_settings[index].RowVersion != rowVersion)
        {
            return Task.FromResult(ApiResult<SystemSettingDto>.Fail(
                new ApiErrorBody("ROW_VERSION_CONFLICT", "Record was modified by another user.", null), 409));
        }

        var updated = _settings[index] with
        {
            ValueJson = valueJson,
            RowVersion = _settings[index].RowVersion + 1,
            UpdatedAt = DateTimeOffset.Now
        };

        _settings[index] = updated;
        return Task.FromResult(ApiResult<SystemSettingDto>.Ok(updated, 200));
    }
}
