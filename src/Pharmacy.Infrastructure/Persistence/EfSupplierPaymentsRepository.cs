using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The supplier payments screen's reads, taken straight from the terminal's database. Each query is the one
/// the API answers with, so a balance, a payment or a source cannot mean one thing on the screen and another
/// over HTTP: what the branch received from a supplier, what it paid them, and the drawer the cash left.
/// </summary>
public sealed class EfSupplierPaymentsRepository(PmsDbContext db) : ISupplierPaymentsRepository
{
    public async Task<IReadOnlyList<SupplierBalanceSummary>> GetBalancesAsync(Guid branchId, string? query,
        int pageSize, CancellationToken cancellationToken)
    {
        var search = query?.Trim() ?? string.Empty;
        pageSize = Math.Clamp(pageSize, 1, 200);

        return await db.Database.SqlQuery<SupplierBalanceSummary>($"""
            SELECT s.id AS "Id", s.supplier_code AS "SupplierCode", s.name AS "Name", s.phone AS "Phone",
                   s.opening_balance AS "OpeningBalance",
                   coalesce(bought.total, 0)::numeric AS "Purchased",
                   coalesce(paid.total, 0)::numeric AS "Paid",
                   (s.opening_balance + coalesce(bought.total, 0) - coalesce(paid.total, 0))::numeric AS "Owed"
            FROM suppliers s
            LEFT JOIN (
                SELECT gr.supplier_id,
                       sum(gri.quantity_received * gri.unit_cost - gri.discount_amount) AS total
                FROM goods_receipts gr
                JOIN goods_receipt_items gri ON gri.goods_receipt_id = gr.id
                WHERE gr.branch_id = {branchId} AND gr.status = 'POSTED'
                GROUP BY gr.supplier_id
            ) bought ON bought.supplier_id = s.id
            LEFT JOIN (
                SELECT p.supplier_id, sum(p.amount) AS total
                FROM payments p
                WHERE p.branch_id = {branchId} AND p.payment_direction = 'SUPPLIER_OUT'
                GROUP BY p.supplier_id
            ) paid ON paid.supplier_id = s.id
            WHERE s.is_active
              AND ({search} = '' OR s.name ILIKE '%' || {search} || '%' OR s.supplier_code ILIKE '%' || {search} || '%')
            ORDER BY (s.opening_balance + coalesce(bought.total, 0) - coalesce(paid.total, 0)) DESC, s.name
            LIMIT {pageSize}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SupplierPaymentSummary>> GetPaymentsAsync(Guid branchId, Guid? supplierId,
        DateOnly from, DateOnly to, int pageSize, CancellationToken cancellationToken)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);

        // A Cairo business day, not a UTC one: payment_date is a timestamp, so the window is worked out in
        // Cairo and compared against the timestamp itself rather than against a cast date.
        var windowStart = CairoTime.StartOfDayUtc(from);
        var windowEnd = CairoTime.StartOfDayUtc(to.AddDays(1));

        return await db.Database.SqlQuery<SupplierPaymentSummary>($"""
            SELECT p.id AS "Id", p.payment_number AS "Number", p.supplier_id AS "SupplierId", s.name AS "SupplierName",
                   p.payment_date AS "PaidAt", p.amount AS "Amount", p.payment_method AS "PaymentMethod",
                   p.reference_number AS "Reference", cc.name_en AS "ContainerName",
                   coalesce(u.full_name, u.username) AS "CreatedByName"
            FROM payments p
            JOIN suppliers s ON s.id = p.supplier_id
            LEFT JOIN cash_containers cc ON cc.id = p.cash_container_id
            LEFT JOIN users u ON u.id = p.created_by
            WHERE p.branch_id = {branchId}
              AND p.payment_direction = 'SUPPLIER_OUT'
              AND p.payment_date >= {windowStart} AND p.payment_date < {windowEnd}
              AND (CAST({supplierId} AS uuid) IS NULL OR p.supplier_id = CAST({supplierId} AS uuid))
            ORDER BY p.payment_date DESC
            LIMIT {pageSize}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CashContainerSummary>> GetContainersAsync(Guid branchId,
        CancellationToken cancellationToken)
    {
        return await db.Database.SqlQuery<CashContainerSummary>($"""
            SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr", c.container_type AS "ContainerType"
            FROM cash_containers c
            WHERE c.branch_id = {branchId} AND c.is_active
            ORDER BY CASE c.container_type WHEN 'DRAWER' THEN 0 WHEN 'PHARMACY_SAFE' THEN 1 ELSE 2 END, c.name_en
            """).ToListAsync(cancellationToken);
    }
}
