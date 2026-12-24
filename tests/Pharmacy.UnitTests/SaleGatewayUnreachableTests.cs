using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The till has one path: this terminal's own database. When it cannot be reached the screen must say so - which
/// database was tried, and what to do - rather than quietly asking a server that is not there, and the sentence is
/// what these tests hold, not the absence of a call.
/// </summary>
public sealed class SaleGatewayUnreachableTests
{
    private sealed class ClosedSaleRepository : ISaleRepository
    {
        public string Target => "127.0.0.1:55432/pms";

        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        // The gateway must not touch any of these once the database has said it is not there.
        public Task<IReadOnlyList<SaleSummary>> SearchSalesAsync(Guid branchId, string? receiptNo, Guid? customerId,
            int limit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_terminal_with_no_database_says_so_and_names_what_it_could_not_reach()
    {
        var gateway = new SaleGateway(() => new ClosedSaleRepository(),
            new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

        var result = await gateway.GetCurrentShiftAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("cannot reach its own database", result.Error?.Message);
        Assert.Contains("127.0.0.1:55432/pms", result.Error?.Message);
        Assert.Contains("Check that the database is running on this machine", result.Error?.Message);
        Assert.Contains("Nothing was sent to a server", result.Error?.Message);
    }

    [Fact]
    public async Task A_terminal_with_no_database_configured_says_that_instead()
    {
        var gateway = new SaleGateway(null, new SessionContext { BranchId = Guid.NewGuid() });

        var result = await gateway.GetBatchesAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("no database connection is configured on this terminal", result.Error?.Message);
    }
}
