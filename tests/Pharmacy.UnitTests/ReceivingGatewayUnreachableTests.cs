using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// Receiving has one path too. A delivery that cannot reach the terminal's database is not booked anywhere, and
/// the sentence says which database was tried and what to do - a storekeeper holding a delivery note needs that,
/// not an exception, and a write that quietly went to a server would put stock on a shelf nobody can see.
/// </summary>
public sealed class ReceivingGatewayUnreachableTests
{
    private sealed class ClosedReceivingRepository : IReceivingRepository
    {
        public string Target => "127.0.0.1:55432/pms";

        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<IReadOnlyList<ReceivingSupplier>> ListSuppliersAsync(string? term,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RecordingWriteRepository : IReceivingWriteRepository
    {
        public GoodsReceiptWriteRequest? Posted { get; private set; }

        public Task<GoodsReceiptWriteResult> PostAsync(GoodsReceiptWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            Posted = request;
            return Task.FromResult(new GoodsReceiptWriteResult(true, Guid.NewGuid(), "GRN-1", "POSTED", 1));
        }
    }

    [Fact]
    public async Task A_delivery_that_cannot_reach_the_database_is_not_booked_and_the_screen_says_why()
    {
        var gateway = new ReceivingGateway(null, () => new ClosedReceivingRepository(),
            new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

        var result = await gateway.PostAsync(null,
            [new GoodsReceiptLineInput(Guid.NewGuid(), "B2401", new DateOnly(2027, 1, 1), 10m, 5m)], null,
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("cannot reach its own database", result.Error?.Message);
        Assert.Contains("no database connection is configured on this terminal", result.Error?.Message);
        Assert.Contains("Nothing was sent to a server", result.Error?.Message);
    }

    [Fact]
    public async Task The_supplier_list_says_the_same_thing_instead_of_answering_empty()
    {
        var gateway = new ReceivingGateway(null, () => new ClosedReceivingRepository(),
            new SessionContext { BranchId = Guid.NewGuid() });

        var result = await gateway.GetSuppliersAsync(null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("Check that the database is running on this machine", result.Error?.Message);
    }
}
