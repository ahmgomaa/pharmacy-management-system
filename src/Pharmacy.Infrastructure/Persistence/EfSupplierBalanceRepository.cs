using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The supplier balances, read straight from the terminal's database. The SQL is the same query the API
/// answers with, so a balance cannot mean one thing on the screen and another over HTTP: what the branch
/// received from a supplier, what it paid them, and the opening balance, all as at now.
/// </summary>
public sealed class EfSupplierBalanceRepository(PmsDbContext db) : ISupplierBalanceRepository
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
}
