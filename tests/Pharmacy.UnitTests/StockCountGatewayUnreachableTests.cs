using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The stock count has one path: this terminal's own database. When it cannot be reached the screen says which
/// database it tried and what to do, rather than asking a server that is not there. A count applied against the
/// wrong stock is a shelf nobody can trust, so the sentence is what these tests hold.
/// </summary>
public sealed class StockCountGatewayUnreachableTests
{
    private sealed class ClosedStockCountRepository : IStockCountWriteRepository
    {
        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<StockCountWriteResult> CreateAsync(StockCountWriteRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<StockCountWriteResult> PostAsync(Guid countId, Guid? approverId, Guid userId, Guid branchId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<StockCountWriteResult> ApproveAsync(Guid countId, Guid userId, Guid branchId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<StockCountDetail?> GetAsync(Guid countId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<StockCountApprover>> GetApproversAsync(
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<StockCountSummaryPage> SearchAsync(Guid branchId, DateOnly? from, DateOnly? to, string? status,
            string? scope, int page, int pageSize, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<StockCountItemPage> SearchItemsAsync(string? term, int page, int pageSize,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static StockCountGateway Closed() => new(() => new ClosedStockCountRepository(), null,
        new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

    [Fact]
    public async Task A_terminal_that_cannot_read_its_database_says_so_when_the_sheet_is_started()
    {
        var result = await Closed().CreateAsync([new StockCountLineInput(Guid.NewGuid(), 3m)], null, null,
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("cannot reach its own database", result.Error?.Message);
        Assert.Contains("Check that the database is running on this machine", result.Error?.Message);
        Assert.Contains("Nothing was sent to a server", result.Error?.Message);
    }

    [Fact]
    public async Task A_terminal_that_cannot_read_its_database_says_so_when_the_history_is_asked_for()
    {
        var result = await Closed().SearchHistoryAsync(null, null, null, null, 1, 50, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        Assert.Contains("cannot reach its own database", result.Error?.Message);
    }

    [Fact]
    public async Task A_terminal_with_no_connection_configured_says_which_part_is_missing()
    {
        var gateway = new StockCountGateway(null, null, new SessionContext { BranchId = Guid.NewGuid() });

        var result = await gateway.SearchItemsAsync("Panadol", 1, 20, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("no database connection is configured on this terminal", result.Error?.Message);
        Assert.Contains("Nothing was sent to a server", result.Error?.Message);
    }
}
