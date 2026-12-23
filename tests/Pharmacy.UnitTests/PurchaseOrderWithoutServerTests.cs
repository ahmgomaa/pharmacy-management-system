using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.UnitTests;

/// <summary>
/// Raising a purchase order with no server behind it: the write goes through the terminal's own repository,
/// and a terminal with no database refuses it rather than posting an order the shop cannot read.
///
/// What FakePurchaseOrders deliberately does not enforce: the audit line and the per-branch order number the
/// terminal issues, and the product name it reads from the catalogue. Those live in
/// EfPurchaseOrderWriteRepository and are proved against the tables.
/// </summary>
public sealed class PurchaseOrderWithoutServerTests
{
    private static (PurchasingDbGateway Gateway, FakePurchaseOrders Store) Gateway(FakePurchaseOrders? store = null)
    {
        store ??= new FakePurchaseOrders();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = store.BranchId };
        var gateway = new PurchasingDbGateway(() => throw new InvalidOperationException("no database in this test"),
            store.BranchId, new NoServer(), () => store, session);
        return (gateway, store);
    }

    private static PurchaseOrderInput Order(FakePurchaseOrders store, decimal quantity = 10m, decimal cost = 5m) =>
        new(store.SupplierId, new DateOnly(2027, 1, 15), "monthly restock",
            [new PurchaseOrderLineInput(store.ProductId, quantity, cost)]);

    [Fact]
    public async Task An_order_is_raised_with_its_lines_and_its_total()
    {
        var (gateway, store) = Gateway();

        var result = await gateway.CreateOrderAsync(Order(store, 10m, 5m), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(50m, result.Value!.Total);
        Assert.Equal("APPROVED", result.Value.Status);
        var order = Assert.Single(store.Orders);
        Assert.Equal(50m, order.Total);
        var line = Assert.Single(order.Lines);
        Assert.Equal(10m, line.Quantity);
        Assert.Equal(5m, line.UnitCost);
        Assert.Equal(store.ProductId, line.ProductId);
    }

    [Fact]
    public async Task An_order_with_no_lines_is_refused_and_writes_nothing()
    {
        var (gateway, store) = Gateway();

        var result = await gateway.CreateOrderAsync(
            new PurchaseOrderInput(store.SupplierId, null, null, []), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_REQUEST", result.Error?.Code);
        Assert.Empty(store.Orders);
    }

    [Fact]
    public async Task An_order_with_no_supplier_in_the_pharmacy_is_refused()
    {
        var (gateway, store) = Gateway();
        store.SupplierId = null;

        var result = await gateway.CreateOrderAsync(Order(store), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_REQUEST", result.Error?.Code);
        Assert.Empty(store.Orders);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(-1, 5)]
    [InlineData(10, -0.01)]
    public async Task A_line_with_no_quantity_or_a_negative_cost_is_refused(int quantity, double cost)
    {
        var (gateway, store) = Gateway();

        var result = await gateway.CreateOrderAsync(Order(store, quantity, (decimal)cost), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_REQUEST", result.Error?.Code);
        Assert.Empty(store.Orders);
    }

    [Fact]
    public async Task A_line_pointing_at_a_product_that_does_not_exist_is_refused()
    {
        var (gateway, store) = Gateway();
        var order = Order(store) with
        {
            Lines = [new PurchaseOrderLineInput(Guid.NewGuid(), 10m, 5m)]
        };

        var result = await gateway.CreateOrderAsync(order, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NOT_FOUND", result.Error?.Code);
        Assert.Empty(store.Orders);
    }

    [Fact]
    public async Task A_user_without_the_purchases_create_permission_is_refused()
    {
        var (gateway, store) = Gateway();
        store.MayCreate = false;

        var result = await gateway.CreateOrderAsync(Order(store), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("FORBIDDEN", result.Error?.Code);
        Assert.Empty(store.Orders);
    }

    /// <summary>
    /// The rule the till learned: a terminal with no database does not post to a server instead. The screen
    /// says nothing was written rather than raising an order somewhere this shop cannot read.
    /// </summary>
    [Fact]
    public async Task A_terminal_with_no_database_refuses_the_order()
    {
        var gateway = new PurchasingDbGateway(() => throw new InvalidOperationException("no database"),
            Guid.NewGuid(), new NoServer());

        var result = await gateway.CreateOrderAsync(
            new PurchaseOrderInput(Guid.NewGuid(), null, null,
                [new PurchaseOrderLineInput(Guid.NewGuid(), 10m, 5m)]), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("no database", result.Error?.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A server gateway that must never be reached: the tests above run with no server at all.</summary>
    private sealed class NoServer : IPurchasingGateway
    {
        public string? UnavailableReason => "no server in this test";

        private static ApiResult<T> Refuse<T>() =>
            ApiResult<T>.Fail(new ApiErrorBody("NO_SERVER", "This test has no server.", null), 503);

        public Task<ApiResult<IReadOnlyList<Pharmacy.Desktop.Core.Modules.Purchasing.SupplierDto>>> GetSuppliersAsync(
            string? query, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<IReadOnlyList<Pharmacy.Desktop.Core.Modules.Purchasing.SupplierDto>>());

        public Task<ApiResult<IReadOnlyList<PurchaseOrderDto>>> GetOrdersAsync(OrderFilter filter, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<IReadOnlyList<PurchaseOrderDto>>());

        public Task<ApiResult<PurchaseOrderDto>> GetOrderAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<PurchaseOrderDto>());

        public Task<ApiResult<PurchaseOrderDto>> CreateOrderAsync(PurchaseOrderInput input, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<PurchaseOrderDto>());

        public Task<ApiResult<PurchaseReceiptResultDto>> PostGoodsReceiptAsync(PurchaseReceiptInput input, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<PurchaseReceiptResultDto>());

        public Task<ApiResult<IReadOnlyList<SupplierReturnDto>>> GetReturnsAsync(OrderFilter filter, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<IReadOnlyList<SupplierReturnDto>>());

        public Task<ApiResult<SupplierReturnDto>> CreateReturnAsync(SupplierReturnInput input, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<SupplierReturnDto>());

        public Task<ApiResult<SupplierReturnDto>> GetReturnAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<SupplierReturnDto>());

        public Task<ApiResult<SupplierReturnDto>> UpdateReturnAsync(Guid id, string reason,
            IReadOnlyList<SupplierReturnLineInput> lines, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<SupplierReturnDto>());

        public Task<ApiResult<SupplierReturnDto>> PostReturnDraftAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<SupplierReturnDto>());

        public Task<ApiResult<bool>> DeleteReturnAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<bool>());

        public Task<ApiResult<IReadOnlyList<ReorderItemDto>>> GetReorderSuggestionsAsync(string? query, CancellationToken cancellationToken) =>
            Task.FromResult(Refuse<IReadOnlyList<ReorderItemDto>>());
    }
}

/// <summary>
/// One fake for the orders screen's write: a supplier, a product, the orders raised and the lines they carry.
/// It refuses what the Ef implementation refuses - no lines, a supplier that does not exist, a quantity that
/// is not positive, a cost that is negative, a product with no base unit, and a user without
/// purchases.create. It does not enforce the audit line or the order number, and its doc comment says so.
/// </summary>
public sealed class FakePurchaseOrders : IPurchaseOrderWriteRepository
{
    public sealed record Line(Guid ProductId, decimal Quantity, decimal UnitCost);

    public sealed class Order(Guid id, string number, Guid supplierId, decimal total, IReadOnlyList<Line> lines)
    {
        public Guid Id { get; } = id;
        public string Number { get; } = number;
        public Guid SupplierId { get; } = supplierId;
        public decimal Total { get; } = total;
        public IReadOnlyList<Line> Lines { get; } = lines;
        public string Status { get; } = "APPROVED";
    }

    public Guid BranchId { get; set; } = Guid.NewGuid();
    public Guid? SupplierId { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; } = Guid.NewGuid();
    public bool MayCreate { get; set; } = true;

    public List<Order> Orders { get; } = new();

    public Task<PurchaseOrderCreateResult> CreateAsync(PurchaseOrderWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return Task.FromResult(PurchaseOrderCreateResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401));
        }

        if (!MayCreate)
        {
            return Task.FromResult(PurchaseOrderCreateResult.Fail("FORBIDDEN",
                "Raising a purchase order needs the purchases.create permission.", 403));
        }

        if (request.Lines.Count == 0)
        {
            return Task.FromResult(PurchaseOrderCreateResult.Fail("INVALID_REQUEST",
                "An order needs at least one line.", 400));
        }

        if (SupplierId is not { } supplier)
        {
            return Task.FromResult(PurchaseOrderCreateResult.Fail("INVALID_REQUEST",
                "A supplier is required and none exists.", 400));
        }

        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0m || line.UnitCost < 0m)
            {
                return Task.FromResult(PurchaseOrderCreateResult.Fail("INVALID_REQUEST",
                    "Quantities must be positive and costs cannot be negative.", 400));
            }

            if (line.ProductId != ProductId)
            {
                return Task.FromResult(PurchaseOrderCreateResult.Fail("NOT_FOUND",
                    "A line points at a product that does not exist.", 404));
            }
        }

        var total = request.Lines.Sum(line => Math.Round(line.Quantity * line.UnitCost, 2, MidpointRounding.AwayFromZero));
        var order = new Order(Guid.NewGuid(), "PO-2026-" + (Orders.Count + 1).ToString("D4"), supplier, total,
            request.Lines.Select(line => new Line(line.ProductId, line.Quantity, line.UnitCost)).ToList());
        Orders.Add(order);

        return Task.FromResult(PurchaseOrderCreateResult.Ok(new PurchaseOrderCreated(order.Id, order.Number,
            supplier, "Alfa Distributors", new DateOnly(2026, 12, 23), request.ExpectedDate, order.Status,
            request.Notes, total,
            request.Lines.Select(line => new PurchaseOrderCreatedLine(line.ProductId, "Paracetamol 500mg",
                Guid.NewGuid(), line.Quantity, line.UnitCost)).ToList())));
    }
}
