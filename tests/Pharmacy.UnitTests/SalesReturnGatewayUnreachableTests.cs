using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The return screen has one path: this terminal's own database. When it cannot be reached the screen must say
/// which database it tried and what to do about it, rather than quietly asking a server that is not there. The
/// sentence is what these tests hold, not the absence of a call - a pharmacist has a customer in front of them.
/// </summary>
public sealed class SalesReturnGatewayUnreachableTests
{
    private sealed class ClosedSalesReturnRepository : ISalesReturnWriteRepository
    {
        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        // The gateway must not touch these once the database has said it is not there.
        public Task<SalesReturnWriteResult> CreateAsync(SalesReturnWriteRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SalesReturnSale?> FindSaleAsync(Guid branchId, string receipt,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_terminal_with_no_database_says_so_when_the_receipt_is_typed()
    {
        var gateway = new SalesReturnGateway(() => new ClosedSalesReturnRepository(),
            new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

        var result = await gateway.FindSaleAsync("INV-2026-000001", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("cannot reach its own database", result.Error?.Message);
        Assert.Contains("Check that the database is running on this machine", result.Error?.Message);
        Assert.Contains("Nothing was sent to a server", result.Error?.Message);
    }

    [Fact]
    public async Task A_terminal_with_no_database_says_so_when_the_refund_is_posted()
    {
        var gateway = new SalesReturnGateway(() => new ClosedSalesReturnRepository(),
            new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

        var result = await gateway.CreateAsync(Guid.NewGuid(), "opened box", "CASH",
            [new ReturnLineInput(Guid.NewGuid(), 1m, true)], CancellationToken.None, null);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("cannot reach its own database", result.Error?.Message);
        Assert.Contains("Nothing was sent to a server", result.Error?.Message);
    }

    [Fact]
    public async Task A_terminal_with_no_connection_configured_says_which_part_is_missing()
    {
        var gateway = new SalesReturnGateway(null, new SessionContext { BranchId = Guid.NewGuid() });

        var result = await gateway.FindSaleAsync("INV-2026-000001", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("no database connection is configured on this terminal", result.Error?.Message);
    }
}
