using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The delivery board, read straight from the terminal's database. Both queries are the API's own, so the
/// board cannot show a different order or a different count than the server would have sent it.
/// </summary>
public sealed class EfDeliveryOrdersRepository(PmsDbContext db) : IDeliveryOrdersRepository
{
    public async Task<IReadOnlyList<DeliveryOrderSummary>> GetOrdersAsync(Guid branchId, string? status,
        int pageSize, CancellationToken cancellationToken)
    {
        var wanted = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();

        return await db.Database.SqlQuery<DeliveryOrderSummary>($"""
            SELECT d.id AS "Id", d.sale_id AS "SaleId", s.invoice_number AS "InvoiceNumber",
                   s.total_amount AS "SaleTotal", d.delivery_address AS "DeliveryAddress",
                   d.delivery_fee AS "DeliveryFee", d.cod_amount AS "CodAmount", d.status AS "Status",
                   d.courier_id AS "CourierId", COALESCE(c.full_name, '') AS "CourierName",
                   d.dispatched_at AS "DispatchedAt", d.delivered_at AS "DeliveredAt", s.sale_date AS "SaleDate"
            FROM delivery_orders d
            JOIN sales s ON s.id = d.sale_id
            LEFT JOIN couriers c ON c.id = d.courier_id
            WHERE d.branch_id = {branchId}
              AND (CAST({wanted} AS text) IS NULL OR d.status = CAST({wanted} AS text))
            ORDER BY s.sale_date DESC
            LIMIT {Math.Clamp(pageSize, 1, 200)}
            """).ToListAsync(cancellationToken);
    }

    public async Task<DeliveryOrderCounts> GetCountsAsync(Guid branchId, CancellationToken cancellationToken)
    {
        // The counts are the branch's, not the page's: counting the returned slice hid every older order.
        return await db.Database.SqlQuery<DeliveryOrderCounts>($"""
            SELECT count(*) FILTER (WHERE d.status IN ('PENDING', 'ASSIGNED'))::int AS "Pending",
                   count(*) FILTER (WHERE d.status = 'OUT_FOR_DELIVERY')::int AS "OutForDelivery",
                   count(*) FILTER (WHERE d.status = 'DELIVERED')::int AS "Delivered"
            FROM delivery_orders d
            WHERE d.branch_id = {branchId}
            """).SingleAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DeliveryCourier>> GetCouriersAsync(Guid branchId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<DeliveryCourier>($"""
            SELECT id AS "Id", full_name AS "FullName", phone AS "Phone", is_active AS "IsActive"
            FROM couriers WHERE branch_id = {branchId} ORDER BY full_name
            """).ToListAsync(cancellationToken);
}
