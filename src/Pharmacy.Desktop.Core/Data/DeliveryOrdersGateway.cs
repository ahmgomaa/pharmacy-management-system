using Pharmacy.Application.Abstractions;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The delivery board's adapter to the terminal's own database. Null from a read means there is no database
/// to read - the one case where the screen still asks the server - and <see cref="UnavailableReason"/> says
/// why, so an empty board reads as that rather than as a branch with nothing out for delivery.
/// </summary>
public sealed class DeliveryOrdersGateway(Func<IDeliveryOrdersRepository>? repositoryFactory,
    SessionContext? session = null)
{
    public string? UnavailableReason { get; private set; }

    public Guid? BranchId => session?.BranchId;

    public async Task<IReadOnlyList<DeliveryOrderSummary>?> GetOrdersAsync(string? status, int pageSize,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || BranchId is not { } branchId)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetOrdersAsync(branchId, status, pageSize, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    public async Task<DeliveryOrderCounts?> GetCountsAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || BranchId is not { } branchId)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetCountsAsync(branchId, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }
}
