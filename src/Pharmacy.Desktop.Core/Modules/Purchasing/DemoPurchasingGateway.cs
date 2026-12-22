using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>
/// Stands in for the server when the application runs without one: the suppliers, orders and returns a
/// pharmacy in Giza would see, held in memory so creating, receiving and returning behave as they will live.
/// </summary>
public sealed class DemoPurchasingGateway : IPurchasingGateway
{
    private static readonly Guid Ibnsina = Guid.Parse("99999999-0000-0000-0000-000000000001");
    private static readonly Guid Ucp = Guid.Parse("99999999-0000-0000-0000-000000000002");
    private static readonly Guid Ezaby = Guid.Parse("99999999-0000-0000-0000-000000000003");
    private static readonly Guid Multicare = Guid.Parse("99999999-0000-0000-0000-000000000004");

    private static readonly Guid Cataflam = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Augmentin = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid Panadol = Guid.Parse("11111111-1111-1111-1111-111111111113");
    private static readonly Guid Congestal = Guid.Parse("11111111-1111-1111-1111-111111111114");
    private static readonly Guid Voltaren = Guid.Parse("11111111-1111-1111-1111-111111111115");
    private static readonly Guid Zyrtec = Guid.Parse("11111111-1111-1111-1111-111111111117");
    private static readonly Guid Nexium = Guid.Parse("11111111-1111-1111-1111-111111111118");
    private static readonly Guid Ventolin = Guid.Parse("11111111-1111-1111-1111-111111111121");

    private static readonly Guid Unit = Guid.Parse("77777777-0000-0000-0000-000000000001");

    private readonly List<SupplierDto> _suppliers =
    [
        new(Ibnsina, "SUP-0001", "ابن سينا فارما / Ibnsina Pharma", "02 3336 6000", "200-145-887", 4500m, 18450.00m),
        new(Ucp, "SUP-0002", "يونايتد للأدوية / UCP", "02 2414 9000", "201-332-104", 0m, 7320.50m),
        new(Ezaby, "SUP-0003", "العزبي للتوزيع / El-Ezaby Distribution", "02 2754 1000", "199-887-321", 0m, 0m),
        new(Multicare, "SUP-0004", "مالتي كير / MultiCare", "02 2521 7700", "202-664-915", 1200m, 2980.75m)
    ];

    private readonly List<PurchaseOrderDto> _orders;
    private readonly List<SupplierReturnDto> _returns;

    public DemoPurchasingGateway()
    {
        _orders =
        [
            Order("aaaaaaaa-0000-0000-0000-000000000021", "PO-20261221-6E5C13", Ucp, "يونايتد للأدوية / UCP",
                new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 25), "APPROVED", "طلب الأسبوع",
                (Augmentin, "أوغمنتين 1 جم 14 قرص", 24m, 44.50m, 0m),
                (Ventolin, "فنتولين بخاخ 100 ميكروجرام", 12m, 41.20m, 0m),
                (Zyrtec, "زيرتك 10 مجم 10 قرص", 30m, 27.80m, 0m)),
            Order("aaaaaaaa-0000-0000-0000-000000000020", "PO-20261220-8A3F55", Ibnsina, "ابن سينا فارما / Ibnsina Pharma",
                new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 24), "PENDING_APPROVAL", "أصناف ناقصة",
                (Panadol, "بنادول إكسترا 24 قرص", 48m, 31.00m, 0m),
                (Congestal, "كونجستال 20 قرص", 36m, 25.60m, 0m)),
            Order("aaaaaaaa-0000-0000-0000-000000000019", "PO-20261218-4F2A91", Ibnsina, "ابن سينا فارما / Ibnsina Pharma",
                new DateOnly(2026, 12, 18), new DateOnly(2026, 12, 21), "PARTIALLY_RECEIVED", "استكمال ديسمبر",
                (Nexium, "نيكسيوم 40 مجم 14 قرص", 20m, 121.00m, 8m),
                (Cataflam, "كاتافلام 50 مجم 20 قرص", 30m, 63.40m, 30m),
                (Voltaren, "فولتارين 50 مجم 20 قرص", 24m, 55.10m, 0m)),
            Order("aaaaaaaa-0000-0000-0000-000000000018", "PO-20261215-9C1D07", Ucp, "يونايتد للأدوية / UCP",
                new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 19), "RECEIVED", null,
                (Augmentin, "أوغمنتين 1 جم 14 قرص", 18m, 44.50m, 18m),
                (Zyrtec, "زيرتك 10 مجم 10 قرص", 24m, 27.80m, 24m)),
            Order("aaaaaaaa-0000-0000-0000-000000000017", "PO-20261210-2B7E44", Ezaby, "العزبي للتوزيع / El-Ezaby Distribution",
                new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 12), "RECEIVED", "أمر سريع",
                (Panadol, "بنادول إكسترا 24 قرص", 60m, 30.75m, 60m),
                (Congestal, "كونجستال 20 قرص", 40m, 25.40m, 40m)),
            Order("aaaaaaaa-0000-0000-0000-000000000016", "PO-20261208-1D9B22", Multicare, "مالتي كير / MultiCare",
                new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 11), "RECEIVED", null,
                (Ventolin, "فنتولين بخاخ 100 ميكروجرام", 10m, 41.90m, 10m))
        ];

        _returns =
        [
            new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000031"), "PRET-20261217-3A8C21", "EXPIRY", Ibnsina,
                "ابن سينا فارما / Ibnsina Pharma", new DateOnly(2026, 12, 17), "POSTED", 594.20m,
                ReturnLines(("B2608", "نيكسيوم 40 مجم 14 قرص", 4m, 121.00m), ("B2503", "فولتارين 50 مجم 20 قرص", 2m, 55.10m))),
            new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000032"), "PRET-20261205-7B2E90", "STANDARD", Ucp,
                "يونايتد للأدوية / UCP", new DateOnly(2026, 12, 5), "POSTED", 133.50m,
                ReturnLines(("B2601", "أوغمنتين 1 جم 14 قرص", 3m, 44.50m)))
        ];

        _returns.Insert(0, new SupplierReturnDto(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000033"),
            "PRET-20261221-5C4D10", "STANDARD", Multicare, "مالتي كير / MultiCare", new DateOnly(2026, 12, 21),
            "DRAFT", 44.50m, ReturnLines(("B2604", "فنتولين بخاخ 100 ميكروجرام", 1m, 44.50m)))
        {
            Reason = "علبة تالفة / Damaged carton"
        });
    }

    public Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? query, CancellationToken cancellationToken)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? _suppliers
            : _suppliers.Where(supplier => supplier.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<SupplierDto>>.Ok(matches, 200));
    }

    public Task<ApiResult<IReadOnlyList<PurchaseOrderDto>>> GetOrdersAsync(OrderFilter filter, CancellationToken cancellationToken)
    {
        IEnumerable<PurchaseOrderDto> matches = _orders;

        if (!string.IsNullOrWhiteSpace(filter.Status))
        {
            matches = matches.Where(order => string.Equals(order.Status, filter.Status, StringComparison.OrdinalIgnoreCase));
        }

        if (filter.SupplierId is { } supplierId)
        {
            matches = matches.Where(order => order.SupplierId == supplierId);
        }

        if (filter.From is { } from)
        {
            matches = matches.Where(order => order.OrderDate >= from);
        }

        if (filter.To is { } to)
        {
            matches = matches.Where(order => order.OrderDate <= to);
        }

        return Task.FromResult(ApiResult<IReadOnlyList<PurchaseOrderDto>>.Ok(matches.ToList(), 200));
    }

    public Task<ApiResult<PurchaseOrderDto>> GetOrderAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = _orders.FirstOrDefault(order => order.Id == id);
        return Task.FromResult(found is null
            ? ApiResult<PurchaseOrderDto>.Fail(new ApiErrorBody("NOT_FOUND", "The purchase order does not exist.", null), 404)
            : ApiResult<PurchaseOrderDto>.Ok(found, 200));
    }

    public Task<ApiResult<PurchaseOrderDto>> CreateOrderAsync(PurchaseOrderInput input, CancellationToken cancellationToken)
    {
        var supplier = _suppliers.FirstOrDefault(candidate => candidate.Id == input.SupplierId) ?? _suppliers[0];
        var number = "PO-" + DateTime.Now.ToString("yyyyMMdd") + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var lines = input.Lines.Select(line => new PurchaseOrderLineDto(Guid.NewGuid(), line.ProductId, string.Empty,
            Unit, line.Quantity, line.UnitCost, 0m, line.Quantity)).ToList();

        var order = new PurchaseOrderDto(Guid.NewGuid(), number, supplier.Id, supplier.Name,
            DateOnly.FromDateTime(DateTime.Today), input.ExpectedDate, "APPROVED", input.Notes,
            Math.Round(lines.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero), 0m, lines);

        _orders.Insert(0, order);
        return Task.FromResult(ApiResult<PurchaseOrderDto>.Ok(order, 201));
    }

    public Task<ApiResult<PurchaseReceiptResultDto>> PostGoodsReceiptAsync(PurchaseReceiptInput input,
        CancellationToken cancellationToken)
    {
        var order = _orders.FirstOrDefault(candidate => string.Equals(candidate.Number, input.PurchaseOrderNumber,
            StringComparison.OrdinalIgnoreCase));

        if (order is not null)
        {
            var index = _orders.IndexOf(order);
            var updated = order.Lines.Select(line =>
            {
                var taken = input.Lines.Where(receipt => receipt.ProductId == line.ProductId).Sum(receipt => receipt.Quantity);
                if (taken <= 0)
                {
                    return line;
                }

                var received = Math.Min(line.Quantity, line.ReceivedQuantity + taken);
                return line with { ReceivedQuantity = received, RemainingQuantity = Math.Max(0m, line.Quantity - received) };
            }).ToList();

            var outstanding = updated.Sum(line => line.Remaining);
            _orders[index] = order with
            {
                Lines = updated,
                Status = outstanding <= 0 ? "RECEIVED" : "PARTIALLY_RECEIVED"
            };
        }

        var receipt = new PurchaseReceiptResultDto(Guid.NewGuid(),
            "GRN-" + DateTime.Now.ToString("yyyyMMdd") + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            "POSTED", input.Lines.Count);

        return Task.FromResult(ApiResult<PurchaseReceiptResultDto>.Ok(receipt, 200));
    }

    public Task<ApiResult<IReadOnlyList<SupplierReturnDto>>> GetReturnsAsync(OrderFilter filter, CancellationToken cancellationToken)
    {
        var matches = _returns.AsEnumerable();
        if (filter.SupplierId is { } supplierId)
        {
            matches = matches.Where(item => item.SupplierId == supplierId);
        }

        return Task.FromResult(ApiResult<IReadOnlyList<SupplierReturnDto>>.Ok(matches.ToList(), 200));
    }

    public Task<ApiResult<SupplierReturnDto>> CreateReturnAsync(SupplierReturnInput input, CancellationToken cancellationToken)
    {
        var supplier = _suppliers.FirstOrDefault(candidate => candidate.Id == input.SupplierId) ?? _suppliers[0];
        var number = "PRET-" + DateTime.Now.ToString("yyyyMMdd") + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var lines = input.Lines.Select(line => new SupplierReturnLineDto(Guid.NewGuid(), line.BatchId,
            "B" + DateTime.Now.ToString("yyMM"), string.Empty, line.Quantity, Math.Round(line.Quantity * 30m, 2))).ToList();

        var created = new SupplierReturnDto(Guid.NewGuid(), number, input.ReturnType, supplier.Id, supplier.Name,
            DateOnly.FromDateTime(DateTime.Today), input.Draft ? "DRAFT" : "POSTED",
            Math.Round(lines.Sum(line => line.Credit), 2, MidpointRounding.AwayFromZero), lines);

        _returns.Insert(0, created);
        return Task.FromResult(ApiResult<SupplierReturnDto>.Ok(created, 201));
    }

    public Task<ApiResult<SupplierReturnDto>> GetReturnAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = _returns.FirstOrDefault(item => item.Id == id);
        return Task.FromResult(found is null
            ? ApiResult<SupplierReturnDto>.Fail(new ApiErrorBody("NOT_FOUND", "No supplier return with that id.", null), 404)
            : ApiResult<SupplierReturnDto>.Ok(found, 200));
    }

    public Task<ApiResult<SupplierReturnDto>> UpdateReturnAsync(Guid id, string reason,
        IReadOnlyList<SupplierReturnLineInput> lines, CancellationToken cancellationToken)
    {
        var index = _returns.FindIndex(item => item.Id == id);
        if (index < 0)
        {
            return Task.FromResult(ApiResult<SupplierReturnDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No supplier return with that id.", null), 404));
        }

        if (!_returns[index].IsDraft)
        {
            return Task.FromResult(ApiResult<SupplierReturnDto>.Fail(
                new ApiErrorBody("NOT_A_DRAFT", "Only a draft can be edited.", null), 409));
        }

        var mapped = lines.Select(line => new SupplierReturnLineDto(Guid.NewGuid(), line.BatchId, "B" + DateTime.Now.ToString("yyMM"),
            string.Empty, line.Quantity, Math.Round(line.Quantity * 30m, 2))).ToList();
        var updated = _returns[index] with
        {
            Lines = mapped,
            TotalCredit = Math.Round(mapped.Sum(line => line.Credit), 2, MidpointRounding.AwayFromZero)
        };

        _returns[index] = updated;
        return Task.FromResult(ApiResult<SupplierReturnDto>.Ok(updated, 200));
    }

    public Task<ApiResult<SupplierReturnDto>> PostReturnDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        var index = _returns.FindIndex(item => item.Id == id);
        if (index < 0)
        {
            return Task.FromResult(ApiResult<SupplierReturnDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No supplier return with that id.", null), 404));
        }

        if (!_returns[index].IsDraft)
        {
            return Task.FromResult(ApiResult<SupplierReturnDto>.Fail(
                new ApiErrorBody("NOT_A_DRAFT", "Only a draft can be posted.", null), 409));
        }

        var posted = _returns[index] with { Status = "POSTED" };
        _returns[index] = posted;
        return Task.FromResult(ApiResult<SupplierReturnDto>.Ok(posted, 200));
    }

    public Task<ApiResult<bool>> DeleteReturnAsync(Guid id, CancellationToken cancellationToken)
    {
        var index = _returns.FindIndex(item => item.Id == id);
        if (index < 0)
        {
            return Task.FromResult(ApiResult<bool>.Fail(new ApiErrorBody("NOT_FOUND", "No supplier return with that id.", null), 404));
        }

        if (!_returns[index].IsDraft)
        {
            return Task.FromResult(ApiResult<bool>.Fail(new ApiErrorBody("NOT_A_DRAFT", "Only a draft can be deleted.", null), 409));
        }

        _returns.RemoveAt(index);
        return Task.FromResult(ApiResult<bool>.Ok(true, 204));
    }

    private static PurchaseOrderDto Order(string id, string number, Guid supplierId, string supplierName, DateOnly orderDate,
        DateOnly expectedDate, string status, string? notes,
        params (Guid ProductId, string Name, decimal Quantity, decimal UnitCost, decimal Received)[] lines)
    {
        var mapped = lines.Select(line => new PurchaseOrderLineDto(Guid.NewGuid(), line.ProductId, line.Name, Unit,
            line.Quantity, line.UnitCost, line.Received, Math.Max(0m, line.Quantity - line.Received))).ToList();

        return new PurchaseOrderDto(Guid.Parse(id), number, supplierId, supplierName, orderDate, expectedDate, status, notes,
            Math.Round(mapped.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero), 0m, mapped);
    }

    private static IReadOnlyList<SupplierReturnLineDto> ReturnLines(
        params (string BatchNumber, string Name, decimal Quantity, decimal UnitCost)[] lines) =>
        lines.Select(line => new SupplierReturnLineDto(Guid.NewGuid(),
            Guid.NewGuid(), line.BatchNumber, line.Name, line.Quantity,
            Math.Round(line.Quantity * line.UnitCost, 2, MidpointRounding.AwayFromZero))).ToList();
    private readonly List<ReorderItemDto> _reorder =
    [
        new(Cataflam, "MED-0001", "كاتافلام 50 مجم 20 قرص", "Cataflam 50mg 20 tabs", 30m, 6m, 42m, 126m, 1.4m, 1.4m, 20, 63.40m, Ibnsina,
            "ابن سينا فارما / Ibnsina Pharma"),
        new(Panadol, "MED-0003", "بنادول إكسترا 24 قرص", "Panadol Extra 24 tabs", 48m, 18m, 96m, 240m, 3.2m, 2.667m, 24, 31.00m, Ibnsina,
            "ابن سينا فارما / Ibnsina Pharma"),
        new(Congestal, "MED-0004", "كونجستال 20 قرص", "Congestal 20 tabs", 36m, 12m, 30m, 84m, 1m, 0.933m, 20, 25.60m, Ibnsina,
            "ابن سينا فارما / Ibnsina Pharma"),
        new(Augmentin, "MED-0002", "أوغمنتين 1 جم 14 قرص", "Augmentin 1g 14 tabs", 24m, 8m, 18m, 66m, 0.6m, 0.733m, 14, 44.50m, Ucp,
            "يونايتد للأدوية / UCP"),
        new(Zyrtec, "MED-0007", "زيرتك 10 مجم 10 قرص", "Zyrtec 10mg 10 tabs", 30m, 4m, 0m, 30m, 0m, 0.333m, 10, 27.80m, Ucp,
            "يونايتد للأدوية / UCP"),
        new(Ventolin, "MED-0011", "فنتولين بخاخ 100 ميكروجرام", "Ventolin inhaler 100mcg", 12m, 3m, 6m, 12m, 0.2m, 0.133m, 1, 41.90m, Multicare,
            "مالتي كير / MultiCare")
    ];

    public Task<ApiResult<IReadOnlyList<ReorderItemDto>>> GetReorderSuggestionsAsync(string? query, CancellationToken cancellationToken)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? _reorder
            : _reorder.Where(item => item.NameEn.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                     item.NameAr.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                     item.Sku.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        return Task.FromResult(ApiResult<IReadOnlyList<ReorderItemDto>>.Ok(matches, 200));
    }
}
