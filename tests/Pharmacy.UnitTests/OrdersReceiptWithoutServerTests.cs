using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.UnitTests;

/// <summary>
/// Booking a delivery from the orders screen with no server behind it. The screen's adapter hands the lines to
/// the receiving write - the same one the receiving screen uses - so a delivery booked from either screen puts
/// the same rows on the shelf, in the supplier's ledger and in the books.
///
/// What FakeReceivingWrites deliberately does not enforce: the stock balances, the batches, the movements, the
/// supplier's ledger and the journal entry. Those are EfReceivingWriteRepository's, and they are proved against
/// the tables. It refuses the rules a receipt is refused for, and it records what it was handed so a test can
/// say the mapping did not lose a field.
/// </summary>
public sealed class OrdersReceiptWithoutServerTests
{
    private static (PurchasingDbGateway Gateway, FakeReceivingWrites Store, NoServer Server) Gateway(
        FakeReceivingWrites? store = null)
    {
        store ??= new FakeReceivingWrites();
        var server = new NoServer();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = store.BranchId };
        var gateway = new PurchasingDbGateway(() => throw new InvalidOperationException("no database in this test"),
            store.BranchId, server, session: session, receivingWriteRepositoryFactory: () => store);
        return (gateway, store, server);
    }

    private static PurchaseReceiptInput Delivery(FakeReceivingWrites store, decimal quantity = 12m) =>
        new(store.SupplierId, "PO-20261224-000001", "INV-7781", new DateOnly(2026, 12, 20),
            [new PurchaseReceiptLineInput(store.ProductId, "B-9901", new DateOnly(2030, 1, 1), quantity, 5m,
                2m, "A-01", "DAY")]);

    [Fact]
    public async Task A_delivery_booked_from_the_orders_screen_reaches_the_receiving_write_whole()
    {
        var (gateway, store, server) = Gateway();

        var result = await gateway.PostGoodsReceiptAsync(Delivery(store), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("GRN-20261224-000001", result.Value!.ReceiptNumber);
        var request = Assert.Single(store.Requests);
        Assert.Equal(store.BranchId, request.BranchId);
        Assert.Equal(store.SupplierId, request.SupplierId);
        Assert.Equal("PO-20261224-000001", request.PurchaseOrderNumber);
        Assert.Equal("INV-7781", request.SupplierInvoiceNumber);
        Assert.Equal(new DateOnly(2026, 12, 20), request.SupplierInvoiceDate);
        var line = Assert.Single(request.Lines);
        Assert.Equal(store.ProductId, line.ProductId);
        Assert.Equal("B-9901", line.BatchNumber);
        Assert.Equal(new DateOnly(2030, 1, 1), line.ExpiryDate);
        Assert.Equal(12m, line.Quantity);
        Assert.Equal(5m, line.UnitCost);
        Assert.Equal(2m, line.BonusQuantity);
        Assert.Equal("A-01", line.LocationCode);
        Assert.Equal("DAY", line.ExpiryPrecision);
        Assert.Equal(0, server.ReceiptCalls);
    }

    [Fact]
    public async Task A_receipt_the_write_refuses_answers_with_the_write_s_own_code()
    {
        var (gateway, store, _) = Gateway();
        store.Refusal = GoodsReceiptWriteResult.Fail("BATCH_EXPIRED", "Batch B-9901 expired on 2025-12-31.", 400);

        var result = await gateway.PostGoodsReceiptAsync(Delivery(store), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("BATCH_EXPIRED", result.Error?.Code);
        Assert.Equal(400, result.StatusCode);
    }

    [Fact]
    public async Task A_write_whose_answer_was_lost_is_not_posted_again()
    {
        var (gateway, store, server) = Gateway();
        store.Throw = new TimeoutException("the database stopped answering");

        var result = await gateway.PostGoodsReceiptAsync(Delivery(store), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("OUTCOME_UNKNOWN", result.Error?.Code);
        Assert.Contains("Check the receiving history", result.Error!.Message);
        Assert.Equal(0, server.ReceiptCalls);
    }

    [Fact]
    public async Task A_terminal_with_no_database_refuses_the_delivery_and_writes_nothing()
    {
        var store = new FakeReceivingWrites();
        var server = new NoServer();
        var gateway = new PurchasingDbGateway(() => throw new InvalidOperationException("no database in this test"),
            store.BranchId, server);

        var result = await gateway.PostGoodsReceiptAsync(Delivery(store), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("Nothing was written", result.Error!.Message);
        Assert.Empty(store.Requests);
        Assert.Equal(0, server.ReceiptCalls);
    }
}

/// <summary>
/// A stand-in for the receiving write that keeps what it was handed and refuses what the real one refuses
/// first: no lines, a quantity that is not positive, a cost that is negative, a batch with no number and a
/// negative bonus. Everything the real one does to the tables is out of its reach, and its class comment says so.
/// </summary>
public sealed class FakeReceivingWrites : IReceivingWriteRepository
{
    public Guid BranchId { get; set; } = Guid.NewGuid();
    public Guid? SupplierId { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; } = Guid.NewGuid();
    public GoodsReceiptWriteResult? Refusal { get; set; }
    public Exception? Throw { get; set; }
    public List<GoodsReceiptWriteRequest> Requests { get; } = new();

    public Task<GoodsReceiptWriteResult> PostAsync(GoodsReceiptWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (Throw is { } thrown)
        {
            throw thrown;
        }

        if (Refusal is { } refusal)
        {
            return Task.FromResult(refusal);
        }

        if (request.Lines.Count == 0)
        {
            return Task.FromResult(GoodsReceiptWriteResult.Fail("INVALID_REQUEST",
                "A receipt needs at least one line.", 400));
        }

        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0m || line.UnitCost < 0m || line.BonusQuantity < 0m)
            {
                return Task.FromResult(GoodsReceiptWriteResult.Fail("INVALID_REQUEST",
                    "Every line needs a positive quantity, a cost that is not negative and a bonus that is not negative.",
                    400));
            }

            if (string.IsNullOrWhiteSpace(line.BatchNumber))
            {
                return Task.FromResult(GoodsReceiptWriteResult.Fail("INVALID_REQUEST",
                    "Every line needs the batch number printed on the pack.", 400));
            }
        }

        Requests.Add(request);
        var number = "GRN-20261224-" + (Requests.Count).ToString("D6");
        return Task.FromResult(new GoodsReceiptWriteResult(true, Guid.NewGuid(), number, "POSTED",
            request.Lines.Count, PurchaseOrderId: Guid.NewGuid(), PurchaseOrderStatus: "RECEIVED"));
    }
}
