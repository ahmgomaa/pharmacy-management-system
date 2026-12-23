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

    public async Task<IReadOnlyList<SupplierReturnSummary>> ListReturnsAsync(Guid branchId, Guid? supplierId,
        DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var skip = (Math.Max(page, 1) - 1) * Math.Max(pageSize, 1);
        return await db.Database.SqlQuery<SupplierReturnSummary>($"""
            SELECT pr.id AS "Id", pr.return_number AS "Number", pr.return_type AS "ReturnType",
                   pr.supplier_id AS "SupplierId", s.name AS "SupplierName", (pr.created_at AT TIME ZONE 'Africa/Cairo')::date AS "ReturnDate",
                   pr.status AS "Status", pr.total_credit_amount AS "TotalCredit"
            FROM purchase_returns pr
            JOIN suppliers s ON s.id = pr.supplier_id
            WHERE pr.branch_id = {branchId}
              AND (CAST({supplierId} AS uuid) IS NULL OR pr.supplier_id = CAST({supplierId} AS uuid))
              AND (CAST({from} AS date) IS NULL OR (pr.created_at AT TIME ZONE 'Africa/Cairo')::date >= CAST({from} AS date))
              AND (CAST({to} AS date) IS NULL OR (pr.created_at AT TIME ZONE 'Africa/Cairo')::date <= CAST({to} AS date))
            ORDER BY pr.created_at DESC
            LIMIT {Math.Max(pageSize, 1)} OFFSET {skip}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ReorderSuggestionRow>> ListReorderSuggestionsAsync(Guid branchId, string? term,
        int limit, CancellationToken cancellationToken = default)
    {
        var search = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
        return await db.Database.SqlQuery<ReorderSuggestionRow>($"""
            WITH sold AS (
                SELECT si.medicine_id,
                       sum(si.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '30 days') AS qty30,
                       sum(si.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '90 days') AS qty90
                FROM sale_items si
                JOIN sales s ON s.id = si.sale_id
                WHERE s.branch_id = {branchId} AND s.status = 'COMPLETED'
                GROUP BY si.medicine_id
            ),
            returned AS (
                SELECT si.medicine_id,
                       sum(sri.quantity) FILTER (WHERE sr.posted_at >= NOW() - INTERVAL '30 days') AS qty30,
                       sum(sri.quantity) FILTER (WHERE sr.posted_at >= NOW() - INTERVAL '90 days') AS qty90
                FROM sales_return_items sri
                JOIN sales_returns sr ON sr.id = sri.sales_return_id
                JOIN sale_items si ON si.id = sri.sale_item_id
                WHERE sr.branch_id = {branchId} AND sr.status = 'POSTED'
                GROUP BY si.medicine_id
            ),
            available AS (
                SELECT b.medicine_id,
                       coalesce(sum(CASE WHEN b.status = 'ACTIVE' AND b.expiration_date >= CURRENT_DATE
                                         THEN sb.on_hand - sb.reserved ELSE 0 END), 0)::numeric AS qty
                FROM batches b
                JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                GROUP BY b.medicine_id
            ),
            last_delivery AS (
                SELECT DISTINCT ON (gri.medicine_id)
                       gri.medicine_id, gri.effective_unit_cost, gr.supplier_id, gr.posted_at
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                ORDER BY gri.medicine_id, gr.posted_at DESC
            )
            SELECT m.id AS "ProductId", m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   m.minimum_stock AS "MinimumStock",
                   coalesce(available.qty, 0)::numeric AS "Available",
                   (coalesce(sold.qty30, 0) - coalesce(returned.qty30, 0))::numeric AS "Units30",
                   (coalesce(sold.qty90, 0) - coalesce(returned.qty90, 0))::numeric AS "Units90",
                   round(((coalesce(sold.qty30, 0) - coalesce(returned.qty30, 0)) / 30.0)::numeric, 3) AS "PerDay30",
                   round(((coalesce(sold.qty90, 0) - coalesce(returned.qty90, 0)) / 90.0)::numeric, 3) AS "PerDay90",
                   coalesce(m.units_per_pack, 1)::int AS "PackSize",
                   coalesce(last_delivery.effective_unit_cost, latest.effective_unit_cost, 0)::numeric AS "LastCost",
                   coalesce(last_delivery.supplier_id, latest.supplier_id) AS "LastSupplierId",
                   s.name AS "LastSupplierName"
            FROM medicines m
            LEFT JOIN sold ON sold.medicine_id = m.id
            LEFT JOIN returned ON returned.medicine_id = m.id
            LEFT JOIN available ON available.medicine_id = m.id
            LEFT JOIN last_delivery ON last_delivery.medicine_id = m.id
            LEFT JOIN LATERAL (
                SELECT b.effective_unit_cost, b.supplier_id
                FROM batches b
                WHERE b.medicine_id = m.id
                ORDER BY b.expiration_date DESC, b.batch_number DESC
                LIMIT 1
            ) latest ON TRUE
            LEFT JOIN suppliers s ON s.id = coalesce(last_delivery.supplier_id, latest.supplier_id)
            WHERE m.is_active
              AND m.minimum_stock > 0
              AND coalesce(available.qty, 0) < m.minimum_stock
              AND (CAST({search} AS text) IS NULL
                   OR m.name_ar ILIKE '%' || CAST({search} AS text) || '%'
                   OR m.name_en ILIKE '%' || CAST({search} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({search} AS text) || '%')
            ORDER BY s.name NULLS LAST, m.name_en
            LIMIT {Math.Clamp(limit, 1, 200)}
            """).ToListAsync(cancellationToken);
    }
}
