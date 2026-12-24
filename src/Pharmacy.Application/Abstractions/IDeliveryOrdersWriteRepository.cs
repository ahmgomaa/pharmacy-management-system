namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The delivery screen's two moves, in process: sending an order out with a courier, and marking it delivered.
/// Both carry the rules DeliveryOrdersController carried, because a terminal with no server calls this one: a
/// signed-in user holding sales.create, an order on this branch, a courier that exists on it, and only the
/// transitions that make sense - an order that is already delivered cannot be dispatched again, and one that
/// never left cannot be delivered.
/// </summary>
public interface IDeliveryOrdersWriteRepository
{
    Task<DeliveryOrderTransitionResult> DispatchAsync(Guid orderId, Guid branchId, Guid userId, Guid courierId,
        CancellationToken cancellationToken = default);

    Task<DeliveryOrderTransitionResult> DeliverAsync(Guid orderId, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default);
}

/// <summary>The order as the transition left it: what the screen reads back after the write.</summary>
public sealed record DeliveryOrderTransition(Guid Id, string Status, Guid? CourierId, DateTimeOffset? DispatchedAt,
    DateTimeOffset? DeliveredAt);

public sealed record DeliveryOrderTransitionResult(bool Success, DeliveryOrderTransition? Order,
    string? ErrorCode = null, string? ErrorMessage = null, int StatusCode = 200)
{
    public static DeliveryOrderTransitionResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);

    public static DeliveryOrderTransitionResult Ok(DeliveryOrderTransition order) => new(true, order);
}
