using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The expense screen's reads, in process. The same two statements the API runs, so the two cannot answer
/// differently about what a branch spent.
/// </summary>
public sealed class EfExpenseReadRepository(PmsDbContext db) : IExpenseReadRepository
{
    public async Task<IReadOnlyList<ExpenseCategorySummary>> GetCategoriesAsync(CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ExpenseCategorySummary>($"""
            SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr"
            FROM expense_categories c
            WHERE c.is_active
            ORDER BY c.name_en
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ExpenseSummary>> GetExpensesAsync(Guid branchId, DateOnly from, DateOnly to,
        Guid? categoryId, int pageSize, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ExpenseSummary>($"""
            SELECT e.id AS "Id", e.expense_number AS "Number", e.expense_date AS "ExpenseDate",
                   e.category_id AS "CategoryId", c.name_en AS "CategoryNameEn", c.name_ar AS "CategoryNameAr",
                   e.description AS "Description", e.amount AS "Amount", e.payment_method AS "PaymentMethod",
                   cc.name_en AS "ContainerName", u.full_name AS "CreatedByName", e.status AS "Status",
                   e.row_version AS "RowVersion", e.cash_container_id AS "CashContainerId"
            FROM expenses e
            JOIN expense_categories c ON c.id = e.category_id
            LEFT JOIN cash_containers cc ON cc.id = e.cash_container_id
            JOIN users u ON u.id = e.created_by
            WHERE e.branch_id = {branchId}
              AND e.expense_date BETWEEN {from} AND {to}
              AND (CAST({categoryId} AS uuid) IS NULL OR e.category_id = CAST({categoryId} AS uuid))
            ORDER BY e.expense_date DESC, e.created_at DESC
            LIMIT {Math.Clamp(pageSize, 1, 200)}
            """).ToListAsync(cancellationToken);
}
