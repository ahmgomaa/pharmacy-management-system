using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The delivery board's adapter to the terminal's own database. Null from a read means there is no database
/// to read - the one case where the screen still asks the server - and <see cref="UnavailableReason"/> says
/// why, so an empty board reads as that rather than as a branch with nothing out for delivery.
/// </summary>
public sealed class DeliveryOrdersGateway(Func<IDeliveryOrdersRepository>? repositoryFactory,
    SessionContext? session = null, Func<IDeliveryOrdersWriteRepository>? writeRepositoryFactory = null)
{
    public string? UnavailableReason { get; private set; }

    public Guid? BranchId => session?.BranchId;

    /// <summary>
    /// Sends an order out with a courier, in the terminal's own tables. Null means this terminal has no database
    /// to write to, which is the one case where the screen still asks its server - a copy without one has always
    /// worked that way, and the screen says which it used.
    /// </summary>
    public async Task<ApiResult<bool>?> DispatchAsync(Guid orderId, Guid courierId,
        CancellationToken cancellationToken)
    {
        if (writeRepositoryFactory is null || BranchId is not { } branchId || session?.UserId is not { } userId)
        {
            return null;
        }

        var result = await writeRepositoryFactory().DispatchAsync(orderId, branchId, userId, courierId,
            cancellationToken);
        return result.Success
            ? ApiResult<bool>.Ok(true, 200)
            : ApiResult<bool>.Fail(new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
    }

    /// <summary>Marks an order delivered, in the terminal's own tables. Null means there is no database to write to.</summary>
    public async Task<ApiResult<bool>?> DeliverAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (writeRepositoryFactory is null || BranchId is not { } branchId || session?.UserId is not { } userId)
        {
            return null;
        }

        var result = await writeRepositoryFactory().DeliverAsync(orderId, branchId, userId, cancellationToken);
        return result.Success
            ? ApiResult<bool>.Ok(true, 200)
            : ApiResult<bool>.Fail(new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
    }

    /// <summary>
    /// The couriers a dispatch can hand the order to, from the terminal's own table. Null means there is no
    /// database to read, which is when the screen asks its server. Without this the dispatch dialog offered no
    /// courier at all on a terminal whose database answers and whose server does not, so nothing could be sent out.
    /// </summary>
    public async Task<IReadOnlyList<Pharmacy.Desktop.Core.Modules.Delivery.CourierDto>?> GetCouriersAsync(
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || BranchId is not { } branchId)
        {
            return null;
        }

        var couriers = await repositoryFactory().GetCouriersAsync(branchId, cancellationToken);
        return couriers
            .Select(courier => new Pharmacy.Desktop.Core.Modules.Delivery.CourierDto(courier.Id, courier.FullName,
                courier.Phone, courier.IsActive))
            .ToList();
    }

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
