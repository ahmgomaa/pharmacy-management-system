using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>The orders screen's reads straight from the tables, so the screen works with no server.</summary>
public sealed class EfPurchaseOrderReadRepository(PmsDbContext db) : IPurchaseOrderReadRepository
{
    public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) =>
        db.Database.CanConnectAsync(cancellationToken);

    public async Task<IReadOnlyList<SupplierBalance>> ListSuppliersAsync(string? query,
        CancellationToken cancellationToken = default)
    {
        var pattern = string.IsNullOrWhiteSpace(query) ? null : $"%{query.Trim()}%";
        return await db.Database.SqlQuery<SupplierBalance>($"""
            SELECT s.id AS "Id", s.supplier_code AS "SupplierCode", s.name AS "Name", s.phone AS "Phone",
                   s.tax_number AS "TaxRegNo",
                   (s.opening_balance + coalesce(l.balance, 0))::numeric AS "Balance"
            FROM suppliers s
            LEFT JOIN (
                SELECT supplier_id, sum(credit - debit) AS balance FROM supplier_ledger GROUP BY supplier_id
            ) l ON l.supplier_id = s.id
            WHERE s.is_active
              AND (CAST({pattern} AS text) IS NULL
                   OR s.name ILIKE CAST({pattern} AS text)
                   OR s.supplier_code ILIKE CAST({pattern} AS text))
            ORDER BY s.name
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PurchaseOrderHeader>> ListOrdersAsync(Guid branchId, string? status,
        Guid? supplierId, DateOnly? from, DateOnly? to, int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        var skip = (Math.Max(page, 1) - 1) * Math.Max(pageSize, 1);
        return await db.Database.SqlQuery<PurchaseOrderHeader>($"""
            SELECT po.id AS "Id", po.order_number AS "Number", po.supplier_id AS "SupplierId",
                   s.name AS "SupplierName", po.order_date AS "OrderDate", po.status AS "Status",
                   coalesce(t.total, 0)::numeric AS "Total", coalesce(r.received_total, 0)::numeric AS "ReceivedTotal"
            FROM purchase_orders po
            JOIN suppliers s ON s.id = po.supplier_id
            LEFT JOIN (
                SELECT poi.purchase_order_id, sum(poi.quantity * poi.unit_cost) AS total
                FROM purchase_order_items poi GROUP BY poi.purchase_order_id
            ) t ON t.purchase_order_id = po.id
            LEFT JOIN (
                SELECT poi.purchase_order_id, sum(gri.quantity_received * gri.unit_cost) AS received_total
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                JOIN purchase_order_items poi ON poi.id = gri.purchase_order_item_id
                GROUP BY poi.purchase_order_id
            ) r ON r.purchase_order_id = po.id
            WHERE po.branch_id = {branchId}
              AND (CAST({status} AS text) IS NULL OR po.status = CAST({status} AS text))
              AND (CAST({supplierId} AS uuid) IS NULL OR po.supplier_id = CAST({supplierId} AS uuid))
              AND (CAST({from} AS date) IS NULL OR po.order_date >= CAST({from} AS date))
              AND (CAST({to} AS date) IS NULL OR po.order_date <= CAST({to} AS date))
            ORDER BY po.order_date DESC, po.order_number DESC
            LIMIT {Math.Max(pageSize, 1)} OFFSET {skip}
            """).ToListAsync(cancellationToken);
    }

    public async Task<PurchaseOrderDetail?> GetOrderAsync(Guid branchId, Guid orderId,
        CancellationToken cancellationToken = default)
    {
        var header = await db.Database.SqlQuery<PurchaseOrderHeader>($"""
            SELECT po.id AS "Id", po.order_number AS "Number", po.supplier_id AS "SupplierId", s.name AS "SupplierName",
                   po.order_date AS "OrderDate", po.status AS "Status",
                   coalesce(t.total, 0)::numeric AS "Total",
                   coalesce(rec.received_total, 0)::numeric AS "ReceivedTotal"
            FROM purchase_orders po
            JOIN suppliers s ON s.id = po.supplier_id
            LEFT JOIN (
                SELECT poi.purchase_order_id, sum(poi.quantity * poi.unit_cost) AS total
                FROM purchase_order_items poi GROUP BY poi.purchase_order_id
            ) t ON t.purchase_order_id = po.id
            LEFT JOIN (
                SELECT poi.purchase_order_id, sum(gri.quantity_received * gri.unit_cost) AS received_total
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                JOIN purchase_order_items poi ON poi.id = gri.purchase_order_item_id
                GROUP BY poi.purchase_order_id
            ) rec ON rec.purchase_order_id = po.id
            WHERE po.id = {orderId} AND po.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        var lines = await db.Database.SqlQuery<PurchaseOrderLine>($"""
            SELECT poi.id AS "LineId", poi.medicine_id AS "ProductId", m.name_en AS "ProductName",
                   poi.unit_id AS "UnitId", poi.quantity AS "Quantity", poi.unit_cost AS "UnitCost",
                   coalesce(rec.received, 0)::numeric AS "ReceivedQuantity",
                   (poi.quantity - coalesce(rec.received, 0))::numeric AS "RemainingQuantity"
            FROM purchase_order_items poi
            JOIN medicines m ON m.id = poi.medicine_id
            LEFT JOIN (
                SELECT gri.purchase_order_item_id, sum(gri.quantity_received) AS received
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                GROUP BY gri.purchase_order_item_id
            ) rec ON rec.purchase_order_item_id = poi.id
            WHERE poi.purchase_order_id = {orderId}
            ORDER BY m.name_en
            """).ToListAsync(cancellationToken);

        return new PurchaseOrderDetail(header, lines);
    }
}
