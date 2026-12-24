using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The expiry screen asks the database first and the server second. A session whose branch matches nothing
/// in that database must not turn into "nothing expires": the server is asked, and only when it also has
/// nothing is the answer an empty one.
/// </summary>
public sealed class ExpiryGatewayTests
{
    private sealed class EmptyRepository(bool branchKnown = false) : IExpiryRepository
    {
        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        /// <summary>Whether this database knows the session's branch: the one thing that decides whether an
        /// empty shelf is an answer or a wrong branch.</summary>
        public Task<bool> BranchExistsAsync(Guid branchId, CancellationToken cancellationToken = default) =>
            Task.FromResult(branchKnown);

        public Task<IReadOnlyList<ExpiryBatch>> GetAlertsAsync(Guid branchId, int days,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ExpiryBatch>>([]);

        public Task<ExpiryActionResult> QuarantineAsync(Guid batchId, Guid userId, Guid branchId, string? reason,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ExpiryActionResult> ReleaseAsync(Guid batchId, Guid userId, Guid branchId, string? reason,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task A_branch_this_database_does_not_know_says_so_rather_than_showing_an_empty_shelf()
    {
        // The session's branch matches nothing here: the terminal is pointed at the wrong database, or the
        // session was built by hand. There is no server left to ask, and an empty expiry list would read as
        // "nothing is expiring" in a pharmacy that may be full of stock.
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new ExpiryGateway(() => new EmptyRepository(), session);

        var result = await gateway.GetAlertsAsync(90, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("WRONG_DATABASE", result.Error?.Code);
        Assert.Contains("has no branch with the session's id", result.Error?.Message);
        Assert.Contains("Check that the terminal is pointed at this pharmacy's database", result.Error?.Message);
        Assert.Contains("Nothing was sent to a server", result.Error?.Message);
    }

    [Fact]
    public async Task An_empty_shelf_on_a_branch_this_database_knows_does_not_ask_the_server()
    {
        // The screen's branch is in this database, so an empty list is the answer. Asking a server that an
        // installed machine does not have turned an empty shelf into a failed request on every open.
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new ExpiryGateway(() => new EmptyRepository(branchKnown: true), session);

        var result = await gateway.GetAlertsAsync(90, CancellationToken.None);

        // The demo client has rows to give, so an empty answer can only mean it was never asked.
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value!);
    }
}
