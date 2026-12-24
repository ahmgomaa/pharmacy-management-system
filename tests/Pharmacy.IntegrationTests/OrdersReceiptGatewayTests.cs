using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Purchasing;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A delivery booked from the orders screen with no server in the path. The adapter hands the lines to the
/// receiving write, so this asserts the rows that write leaves: the receipt, the batch, the shelf and the
/// supplier's ledger. The receiving screen's own tests already prove the write; this one proves the orders
/// screen reaches it with every field intact, which is what the server used to do for that screen.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class OrdersReceiptGatewayTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task A_delivery_booked_from_the_orders_screen_lands_on_the_shelf_and_in_the_ledger()
    {
        await using var db = NewContext();
        var seed = await ReceivingSeed.CreateAsync(db);
        var batchNumber = "ORD-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var invoice = "INV-ORD-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var owedBefore = await OwedAsync(db, seed.SupplierId);

        var session = new SessionContext { UserId = seed.UserId, BranchId = seed.BranchId };
        var gateway = new PurchasingDbGateway(() => new PmsDbContext(
                new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options),
            seed.BranchId, new NoServerGateway(), session: session,
            receivingWriteRepositoryFactory: () => new EfReceivingWriteRepository(
                new PmsDbContext(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options)));

        var result = await gateway.PostGoodsReceiptAsync(new PurchaseReceiptInput(seed.SupplierId, null, invoice,
            new DateOnly(2026, 12, 20),
            [new PurchaseReceiptLineInput(seed.ProductId, batchNumber, new DateOnly(2030, 1, 1), 10m, 5m, 2m,
                "A-01", "DAY")]), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.StartsWith("GRN-", result.Value!.ReceiptNumber);
        Assert.Equal(1, result.Value.LineCount);

        // The receipt, the invoice behind it and the batch the pack carried. The invoice is its own row, not a
        // column on the receipt: a distributor's invoice can cover a delivery and be paid separately.
        var receipt = await db.Database.SqlQuery<ReceiptRow>($"""
            SELECT r.receipt_number AS "Number", r.status AS "Status"
            FROM goods_receipts r WHERE r.id = {result.Value.Id}
            """).SingleAsync();
        Assert.Equal(result.Value.ReceiptNumber, receipt.Number);
        Assert.Equal("POSTED", receipt.Status);

        var billed = await db.Database.SqlQuery<InvoiceRow>($"""
            SELECT i.invoice_number AS "Number", i.invoice_date AS "Date", i.total_amount AS "Total"
            FROM supplier_invoices i WHERE i.goods_receipt_id = {result.Value.Id}
            """).SingleAsync();
        Assert.Equal(invoice, billed.Number);
        Assert.Equal(new DateOnly(2026, 12, 20), billed.Date);
        Assert.Equal(50m, billed.Total);

        var batch = await db.Database.SqlQuery<BatchRow>($"""
            SELECT b.id AS "Id", b.effective_unit_cost AS "Cost", b.expiration_date AS "Expiry"
            FROM batches b WHERE b.batch_number = {batchNumber} AND b.medicine_id = {seed.ProductId}
            """).SingleAsync();
        Assert.Equal(new DateOnly(2030, 1, 1), batch.Expiry);

        // Ten paid plus two bonus units on the shelf, at the batch's own cost.
        var onHand = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(sb.on_hand), 0)::numeric AS "Value" FROM stock_balances sb
            WHERE sb.batch_id = {batch.Id} AND sb.branch_id = {seed.BranchId}
            """).SingleAsync();
        Assert.Equal(12m, onHand);

        // What the pharmacy now owes the supplier went up by what the delivery cost: ten at five, bonus free.
        var owedAfter = await OwedAsync(db, seed.SupplierId);
        Assert.True(owedAfter > owedBefore,
            $"the supplier was owed {owedBefore:0.00} before the delivery and {owedAfter:0.00} after it");
        var ledger = await db.Database.SqlQuery<LedgerRow>($"""
            SELECT credit AS "Credit", debit AS "Debit" FROM supplier_ledger
            WHERE document_type = 'GOODS_RECEIPT' AND document_id = {result.Value.Id}
            """).SingleOrDefaultAsync();
        Assert.NotNull(ledger);
        Assert.Equal(50m, ledger!.Credit);
    }

    private static Task<decimal> OwedAsync(PmsDbContext db, Guid supplierId) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
            FROM suppliers s
            LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
            WHERE s.id = {supplierId}
            GROUP BY s.opening_balance
            """).SingleAsync();

    /// <summary>A server that must not be reached: any call to it fails the test by name.</summary>
    private sealed class NoServerGateway : IPurchasingGateway
    {
        private static Exception Reached() =>
            new InvalidOperationException("the orders gateway reached the server for a delivery it should have booked locally");

        public Task<ApiResult<PurchaseReceiptResultDto>> PostGoodsReceiptAsync(PurchaseReceiptInput input,
            CancellationToken cancellationToken) => throw Reached();

        public Task<ApiResult<IReadOnlyList<Pharmacy.Desktop.Core.Modules.Purchasing.SupplierDto>>> GetSuppliersAsync(
            string? query, CancellationToken cancellationToken) => throw Reached();

        public Task<ApiResult<IReadOnlyList<PurchaseOrderDto>>> GetOrdersAsync(OrderFilter filter,
            CancellationToken cancellationToken) => throw Reached();

        public Task<ApiResult<PurchaseOrderDto>> GetOrderAsync(Guid id, CancellationToken cancellationToken) =>
            throw Reached();

        public Task<ApiResult<PurchaseOrderDto>> CreateOrderAsync(PurchaseOrderInput input,
            CancellationToken cancellationToken) => throw Reached();

        public Task<ApiResult<IReadOnlyList<SupplierReturnDto>>> GetReturnsAsync(OrderFilter filter,
            CancellationToken cancellationToken) => throw Reached();

        public Task<ApiResult<SupplierReturnDto>> GetReturnAsync(Guid id, CancellationToken cancellationToken) =>
            throw Reached();

        public Task<ApiResult<SupplierReturnDto>> CreateReturnAsync(SupplierReturnInput input,
            CancellationToken cancellationToken) => throw Reached();

        public Task<ApiResult<SupplierReturnDto>> UpdateReturnAsync(Guid id, string reason,
            IReadOnlyList<SupplierReturnLineInput> lines, CancellationToken cancellationToken) => throw Reached();

        public Task<ApiResult<SupplierReturnDto>> PostReturnDraftAsync(Guid id, CancellationToken cancellationToken) =>
            throw Reached();

        public Task<ApiResult<bool>> DeleteReturnAsync(Guid id, CancellationToken cancellationToken) => throw Reached();

        public Task<ApiResult<IReadOnlyList<ReorderItemDto>>> GetReorderSuggestionsAsync(string? query,
            CancellationToken cancellationToken) => throw Reached();
    }

    private sealed record ReceiptRow(string Number, string Status);

    private sealed record InvoiceRow(string Number, DateOnly Date, decimal Total);

    private sealed record BatchRow(Guid Id, decimal Cost, DateOnly Expiry);

    private sealed record LedgerRow(decimal Credit, decimal Debit);
}
