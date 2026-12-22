namespace Pharmacy.Desktop.Core.Infrastructure;

public class DemoApiClient : IApiClient
{
    private readonly DemoMedicinesGateway _medicines = new();
    private readonly Guid _shiftId = Guid.NewGuid();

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
            _batchOnHand[batch.Id] = batch.OnHand;
        }

        return Task.FromResult(ApiResult<IReadOnlyList<BatchDto>>.Ok(batches, 200));
    }

    public Task<ApiResult<IReadOnlyList<SaleSummaryDto>>> FindSalesAsync(string receiptNo, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<SaleSummaryDto>>.Ok(
            string.IsNullOrWhiteSpace(receiptNo)
                ? Array.Empty<SaleSummaryDto>()
                : new List<SaleSummaryDto>
                {
                    new(Guid.Parse("22222222-2222-2222-2222-222222222222"), receiptNo.Trim().ToUpperInvariant(),
                        DateTimeOffset.Now.AddMinutes(-20), 12.50m, "PAID", "COMPLETED")
                },
            200));

    public Task<ApiResult<SaleDetailDto>> GetSaleAsync(Guid saleId, CancellationToken cancellationToken) =>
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
    {
        var results = lines
            .Select(line => new ReturnLineResultDto(line.SaleLineId, line.Quantity, Math.Round(line.Quantity * 1.77m, 2), line.Restockable))
            .ToList();

        return Task.FromResult(ApiResult<ReturnResultDto>.Ok(
            new ReturnResultDto(Guid.NewGuid(), "POSTED", results.Sum(x => x.Refund), results), 201));
    }

    private ShiftDetailDto _shiftDetail = new(Guid.Parse("44444444-4444-4444-4444-444444444444"),
        Guid.Parse("55555555-5555-5555-5555-555555555555"), Guid.Parse("66666666-6666-6666-6666-666666666666"),
        200m, null, null, null, DateTimeOffset.Now.AddHours(-3), null, "OPEN");

    private readonly List<CashMovementDto> _movements =
    [
        new(Guid.Parse("77777777-7777-7777-7777-777777777771"), Guid.Parse("44444444-4444-4444-4444-444444444444"),
            "ADJUSTMENT", 100m, "عهدة إضافية", DateTimeOffset.Now.AddHours(-2)),
        new(Guid.Parse("77777777-7777-7777-7777-777777777772"), Guid.Parse("44444444-4444-4444-4444-444444444444"),
            "EXPENSE", -35m, "أكياس تغليف", DateTimeOffset.Now.AddHours(-1))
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
        var expected = _shiftDetail.OpeningAmount;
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

    public Task<ApiResult<IReadOnlyList<CashMovementDto>>> GetCashMovementsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<CashMovementDto>>.Ok(_movements.ToList(), 200));

    public Task<ApiResult<GoodsReceiptResultDto>> CreateGoodsReceiptAsync(Guid? supplierId,
        IReadOnlyList<GoodsReceiptLineInput> lines, string? purchaseOrderNumber, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<GoodsReceiptResultDto>.Ok(
            new GoodsReceiptResultDto(Guid.NewGuid(), "GRN-" + DateTime.Now.ToString("yyyyMMdd") + "-DEMO01", "POSTED", lines.Count),
            200));

    private readonly List<CustomerDto> _customers =
    [
        new(Guid.Parse("88888888-8888-8888-8888-888888888881"), "CUS-00001", "Ahmed Gamal", "01001234567", "Giza, Dokki", 500m, true, 1),
        new(Guid.Parse("88888888-8888-8888-8888-888888888882"), "CUS-00002", "Mona Salah", "01112223334", "Cairo, Nasr City", 0m, true, 1),
        new(Guid.Parse("88888888-8888-8888-8888-888888888883"), "CUS-00003", "Mostafa Kamel", "01098765432", "Alexandria, Sidi Gaber", 1500m, true, 1)
    ];

    public Task<ApiResult<IReadOnlyList<CustomerDto>>> GetCustomersAsync(string? query, CancellationToken cancellationToken)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? _customers
            : _customers.Where(customer =>
                customer.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                customer.CustomerCode.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (customer.Phone?.Contains(query, StringComparison.Ordinal) ?? false)).ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<CustomerDto>>.Ok(matches, 200));
    }

    public Task<ApiResult<CustomerDto>> GetCustomerAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = _customers.FirstOrDefault(customer => customer.Id == id);
        return Task.FromResult(found is null
            ? ApiResult<CustomerDto>.Fail(new ApiErrorBody("NOT_FOUND", "No customer exists with this identifier.", null), 404)
            : ApiResult<CustomerDto>.Ok(found, 200));
    }

    public Task<ApiResult<CustomerDto>> SaveCustomerAsync(CustomerWrite customer, CancellationToken cancellationToken)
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
    private StockCountDetailDto? _stockCount;

    public Task<ApiResult<StockCountDetailDto>> CreateStockCountAsync(IReadOnlyList<StockCountLineInput> lines,
        string? scope, CancellationToken cancellationToken)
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
                Math.Round(line.CountedQuantity - snapshot, 3, MidpointRounding.AwayFromZero));
        }).ToList();

        _stockCount = new StockCountDetailDto(
            Guid.Parse("99999999-9999-9999-9999-999999999991"),
            "CNT-" + DateTime.Now.ToString("yyyyMMdd") + "-DEMO01",
            "COUNTING",
            scope,
            DateTimeOffset.Now,
            rows);

        return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(_stockCount, 201));
    }

    public Task<ApiResult<StockCountDetailDto>> PostStockCountAsync(Guid stockCountId, CancellationToken cancellationToken)
    {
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

        _stockCount = _stockCount with { Status = "APPROVED" };
        return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(_stockCount, 200));
    }

    public Task<ApiResult<StockCountDetailDto>> GetStockCountAsync(Guid stockCountId, CancellationToken cancellationToken)
    {
        if (_stockCount is null || _stockCount.Id != stockCountId)
        {
            return Task.FromResult(ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No stock count exists with this identifier.", null), 404));
        }

        return Task.FromResult(ApiResult<StockCountDetailDto>.Ok(_stockCount, 200));
    }

    private static Guid StableId(Guid productId, byte suffix)
    {
        var bytes = productId.ToByteArray();
        bytes[^1] ^= suffix;
        return new Guid(bytes);
    }

    public Task<ApiResult<IReadOnlyList<MedicineDto>>> GetAlternativesAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<MedicineDto>>.Ok(Array.Empty<MedicineDto>(), 200));

    public Task<ApiResult<ShiftDto>> GetCurrentShiftAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<ShiftDto>.Ok(new ShiftDto(_shiftId, Guid.NewGuid(), 0m, "OPEN", DateTimeOffset.Now), 200));

    public Task<ApiResult<ShiftDto>> OpenShiftAsync(decimal openingAmount, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<ShiftDto>.Ok(new ShiftDto(_shiftId, Guid.NewGuid(), openingAmount, "OPEN", DateTimeOffset.Now), 200));

    public Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
        IReadOnlyList<SalePaymentInput> payments, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<SaleResultDto>.Ok(
            new SaleResultDto(Guid.NewGuid(), "INV-2026-000001", DateTimeOffset.Now,
                payments.Sum(x => x.Amount), "COMPLETED", Array.Empty<SaleLineResultDto>()),
            201));
}
