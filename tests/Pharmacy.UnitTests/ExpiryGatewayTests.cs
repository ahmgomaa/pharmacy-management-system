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
    private sealed class EmptyRepository : IExpiryRepository
    {
        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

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
    public async Task A_branch_that_matches_nothing_falls_back_to_the_server()
    {
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new ExpiryGateway(new DemoApiClient(), () => new EmptyRepository(), session);

        var result = await gateway.GetAlertsAsync(90, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotEmpty(result.Value!);
    }
}
