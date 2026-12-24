using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The delivery screen's two moves written straight into the tables, carrying the rules the controller carried:
/// sales.create, an order on the caller's branch, a courier that exists on it, and only the transitions that
/// make sense. The status is in the UPDATE's WHERE clause as well as in the check above it, so two people
/// pressing dispatch at once cannot both move the order: the second update matches no rows and says so.
/// </summary>
public sealed class EfDeliveryOrdersWriteRepository(PmsDbContext db) : IDeliveryOrdersWriteRepository
{
    public async Task<DeliveryOrderTransitionResult> DispatchAsync(Guid orderId, Guid branchId, Guid userId,
        Guid courierId, CancellationToken cancellationToken = default)
    {
        if (await RefuseAsync(branchId, userId, cancellationToken) is { } refused)
        {
            return refused;
        }

        var order = await LoadAsync(orderId, branchId, cancellationToken);
        if (order is null)
        {
            return DeliveryOrderTransitionResult.Fail("NOT_FOUND",
                "No delivery order exists with this identifier.", 404);
        }

        if (order.Status is not ("PENDING" or "ASSIGNED"))
        {
            return DeliveryOrderTransitionResult.Fail("INVALID_TRANSITION",
                $"An order that is {order.Status} cannot be dispatched.", 409);
        }

        var courier = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM couriers WHERE id = {courierId} AND branch_id = {branchId}
            """).SingleAsync(cancellationToken);
        if (courier == 0)
        {
            return DeliveryOrderTransitionResult.Fail("NOT_FOUND",
                "No courier exists with this identifier for this branch.", 404);
        }

        var dispatchedAt = CairoTime.Now.UtcDateTime;
        var moved = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE delivery_orders
            SET status = 'OUT_FOR_DELIVERY', courier_id = {courierId}, dispatched_at = {dispatchedAt},
                row_version = row_version + 1
            WHERE id = {orderId} AND branch_id = {branchId} AND status IN ('PENDING', 'ASSIGNED')
            """, cancellationToken);

        if (moved == 0)
        {
            return DeliveryOrderTransitionResult.Fail("INVALID_TRANSITION",
                "That order was dispatched or delivered by someone else while this request was running.", 409);
        }

        await AuditSql.WriteAsync(db, branchId, userId, "DELIVERY_DISPATCHED", "delivery_orders", orderId,
            new { courierId, dispatchedAt }, cancellationToken);

        return DeliveryOrderTransitionResult.Ok(new DeliveryOrderTransition(orderId, "OUT_FOR_DELIVERY", courierId,
            dispatchedAt, null));
    }

    public async Task<DeliveryOrderTransitionResult> DeliverAsync(Guid orderId, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (await RefuseAsync(branchId, userId, cancellationToken) is { } refused)
        {
            return refused;
        }

        var order = await LoadAsync(orderId, branchId, cancellationToken);
        if (order is null)
        {
            return DeliveryOrderTransitionResult.Fail("NOT_FOUND",
                "No delivery order exists with this identifier.", 404);
        }

        if (order.Status != "OUT_FOR_DELIVERY")
        {
            return DeliveryOrderTransitionResult.Fail("INVALID_TRANSITION",
                $"An order that is {order.Status} cannot be marked delivered.", 409);
        }

        var deliveredAt = CairoTime.Now.UtcDateTime;
        var moved = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE delivery_orders
            SET status = 'DELIVERED', delivered_at = {deliveredAt}, row_version = row_version + 1
            WHERE id = {orderId} AND branch_id = {branchId} AND status = 'OUT_FOR_DELIVERY'
            """, cancellationToken);

        if (moved == 0)
        {
            return DeliveryOrderTransitionResult.Fail("INVALID_TRANSITION",
                "That order was marked delivered by someone else while this request was running.", 409);
        }

        await AuditSql.WriteAsync(db, branchId, userId, "DELIVERY_DELIVERED", "delivery_orders", orderId,
            new { deliveredAt }, cancellationToken);

        return DeliveryOrderTransitionResult.Ok(new DeliveryOrderTransition(orderId, "DELIVERED", order.CourierId,
            order.DispatchedAt, deliveredAt));
    }

    /// <summary>The permission and the branch, refused the way the controller's attribute refused them.</summary>
    private async Task<DeliveryOrderTransitionResult?> RefuseAsync(Guid branchId, Guid userId,
        CancellationToken cancellationToken)
    {
        if (branchId == Guid.Empty || userId == Guid.Empty)
        {
            return DeliveryOrderTransitionResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401);
        }

        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.SalesCreate, cancellationToken))
        {
            return DeliveryOrderTransitionResult.Fail("FORBIDDEN",
                "Moving a delivery order needs the sales.create permission.", 403);
        }

        return null;
    }

    private async Task<OrderRow?> LoadAsync(Guid orderId, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<OrderRow>($"""
            SELECT id AS "Id", status AS "Status", courier_id AS "CourierId", dispatched_at AS "DispatchedAt"
            FROM delivery_orders WHERE id = {orderId} AND branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    private sealed record OrderRow(Guid Id, string Status, Guid? CourierId, DateTimeOffset? DispatchedAt);
}
