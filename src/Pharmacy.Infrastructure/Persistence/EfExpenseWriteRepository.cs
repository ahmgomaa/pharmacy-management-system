using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// An expense, written straight into the tables: the expense row, the drawer movement for cash, the books'
/// entry and the audit line, in one transaction. It carries the rules ExpensesController carries, because a
/// terminal with no server calls this one: a source that is not cash, InstaPay or wallet is refused, a
/// description and a positive amount are required, the category must exist, and cash leaves a drawer that
/// belongs to this branch and, when that drawer is the open shift's, to that shift.
/// </summary>
public sealed class EfExpenseWriteRepository(PmsDbContext db) : IExpenseWriteRepository
{
    private static readonly string[] AllowedMethods = ["CASH", "INSTAPAY", "WALLET"];

    public async Task<ExpenseSaveResult> SaveAsync(ExpenseSaveRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return ExpenseSaveResult.Fail("NOT_ALLOWED", "A signed-in user and a branch are required.", 401);
        }

        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.FinanceManageExpenses,
                cancellationToken))
        {
            return ExpenseSaveResult.Fail("FORBIDDEN", "Booking an expense needs the finance.manage_expenses permission.", 403);
        }

        var method = NormaliseMethod(request.PaymentMethod);
        if (method is null)
        {
            return ExpenseSaveResult.Fail("INVALID_TENDER",
                $"{request.PaymentMethod} is not a source this pharmacy books expenses against. Use cash, InstaPay or wallet.",
                400);
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return ExpenseSaveResult.Fail("INVALID_REQUEST", "An expense needs a description.", 400);
        }

        if (request.Amount <= 0m)
        {
            return ExpenseSaveResult.Fail("INVALID_REQUEST", "The amount must be greater than zero.", 400);
        }

        if (!await CategoryExistsAsync(request.CategoryId, cancellationToken))
        {
            return ExpenseSaveResult.Fail("NOT_FOUND", "No expense category exists with this identifier.", 404);
        }

        var container = await ResolveContainerAsync(request.BranchId, method, request.CashContainerId,
            cancellationToken);
        if (container.Error is not null)
        {
            return ExpenseSaveResult.Fail("INVALID_REQUEST", container.Error, 400);
        }

        return request.Id is { } id
            ? await UpdateAsync(id, request, method, container, cancellationToken)
            : await CreateAsync(request, method, container, cancellationToken);
    }

    private async Task<ExpenseSaveResult> CreateAsync(ExpenseSaveRequest request, string method,
        (Guid? ContainerId, Guid? ShiftId, string? Error) container, CancellationToken cancellationToken)
    {
        var expenseId = Guid.NewGuid();
        var number = $"EXP-{CairoTime.Today:yyyyMMdd}-{expenseId.ToString("N")[..6].ToUpperInvariant()}";
        var expenseDate = request.ExpenseDate;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO expenses (id, branch_id, category_id, expense_number, description, amount, expense_date,
                                  payment_method, cash_container_id, cash_session_id, created_by, status, approved_by, approved_at)
            VALUES ({expenseId}, {request.BranchId}, {request.CategoryId}, {number}, {request.Description.Trim()},
                    {request.Amount}, {expenseDate}, {method}, {container.ContainerId}, {container.ShiftId},
                    {request.UserId}, 'POSTED', {request.UserId}, NOW())
            """, cancellationToken);

        if (method == "CASH" && container.ContainerId is { } drawer)
        {
            await InsertMovementAsync(request.BranchId, drawer, container.ShiftId, -request.Amount, expenseId,
                request.Description.Trim(), request.UserId, cancellationToken);
        }

        // The books: the expense is a cost and the money left the drawer (or the bank) for it.
        var expenseAccount = await db.Database.SqlQuery<string?>($"""
            SELECT a.account_code AS "Value"
            FROM expense_categories c JOIN accounts a ON a.id = c.account_id
            WHERE c.id = {request.CategoryId}
            """).SingleOrDefaultAsync(cancellationToken);

        var paidFrom = method == "CASH" ? JournalWriter.Cash : "1020";
        await new JournalWriter(db).PostAsync(request.BranchId, request.UserId, "EXPENSE", expenseId,
            "Expense " + number,
            [
                new JournalLine(expenseAccount ?? "5095", request.Amount, 0m, request.Description.Trim()),
                new JournalLine(paidFrom, 0m, request.Amount, request.Description.Trim())
            ], cancellationToken);

        await AuditSql.WriteAsync(db, request.BranchId, request.UserId, "EXPENSE_POSTED", "expenses", expenseId,
            new { number, amount = request.Amount, method, shiftId = container.ShiftId }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var saved = await LoadAsync(expenseId, request.BranchId, cancellationToken);
        return saved is null
            ? ExpenseSaveResult.Fail("NOT_FOUND", "The expense was not written.", 500)
            : ExpenseSaveResult.Ok(saved);
    }

    private async Task<ExpenseSaveResult> UpdateAsync(Guid id, ExpenseSaveRequest request, string method,
        (Guid? ContainerId, Guid? ShiftId, string? Error) container, CancellationToken cancellationToken)
    {
        var existing = await LoadAsync(id, request.BranchId, cancellationToken);
        if (existing is null)
        {
            return ExpenseSaveResult.Fail("NOT_FOUND", "No expense exists with this identifier.", 404);
        }

        if (request.RowVersion is { } version && version != existing.RowVersion)
        {
            return ExpenseSaveResult.Fail("STALE_ROW",
                "This expense changed since it was opened. Reload it and try again.", 409);
        }

        if (existing.Status is "CANCELLED")
        {
            return ExpenseSaveResult.Fail("INVALID_REQUEST", "A cancelled expense cannot be edited.", 409);
        }

        var expenseDate = request.ExpenseDate;
        var wasCash = existing.PaymentMethod == "CASH";
        var sameContainer = existing.CashContainerId == container.ContainerId;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE expenses
            SET category_id = {request.CategoryId}, description = {request.Description.Trim()}, amount = {request.Amount},
                expense_date = {expenseDate}, payment_method = {method}, cash_container_id = {container.ContainerId},
                cash_session_id = {container.ShiftId}, row_version = row_version + 1
            WHERE id = {id} AND branch_id = {request.BranchId}
            """, cancellationToken);

        // The cash ledger is append-only, so a correction is a new movement, never an edit of the movement the
        // expense posted. A correction that stays in the same drawer posts the difference; one that moves to
        // another container or another method reverses the old cash and posts the new.
        if (wasCash && sameContainer && method == "CASH" && existing.CashContainerId is { } kept)
        {
            var delta = existing.Amount - request.Amount;
            if (delta != 0m)
            {
                await InsertMovementAsync(request.BranchId, kept, container.ShiftId, delta, id,
                    "Correction: " + request.Description.Trim(), request.UserId, cancellationToken);
            }
        }
        else
        {
            if (wasCash && existing.CashContainerId is { } previous)
            {
                await InsertMovementAsync(request.BranchId, previous, existing.CashSessionId, existing.Amount, id,
                    "Reversal: " + existing.Description, request.UserId, cancellationToken);
            }

            if (method == "CASH" && container.ContainerId is { } drawer)
            {
                await InsertMovementAsync(request.BranchId, drawer, container.ShiftId, -request.Amount, id,
                    request.Description.Trim(), request.UserId, cancellationToken);
            }
        }

        await AuditSql.WriteAsync(db, request.BranchId, request.UserId, "EXPENSE_UPDATED", "expenses", id,
            new { amount = request.Amount, method }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var saved = await LoadAsync(id, request.BranchId, cancellationToken);
        return saved is null
            ? ExpenseSaveResult.Fail("NOT_FOUND", "The expense was not written.", 500)
            : ExpenseSaveResult.Ok(saved);
    }

    private static string? NormaliseMethod(string? method)
    {
        var normalised = (method ?? "CASH").Trim().ToUpperInvariant();
        return AllowedMethods.Contains(normalised) ? normalised : null;
    }

    private async Task<bool> CategoryExistsAsync(Guid categoryId, CancellationToken cancellationToken)
    {
        var count = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM expense_categories WHERE id = {categoryId} AND is_active
            """).SingleAsync(cancellationToken);

        return count > 0;
    }

    /// <summary>
    /// The drawer, safe or wallet an expense leaves. Cash leaves a cash container and, when that container is
    /// the drawer of an open shift, it belongs to that shift so the close reconciles.
    /// </summary>
    private async Task<(Guid? ContainerId, Guid? ShiftId, string? Error)> ResolveContainerAsync(
        Guid branchId, string method, Guid? requestedContainerId, CancellationToken cancellationToken)
    {
        if (method != "CASH")
        {
            return (null, null, null);
        }

        var containerId = requestedContainerId;
        if (containerId is { } requested)
        {
            var belongs = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cash_containers
                WHERE id = {requested} AND branch_id = {branchId} AND is_active
                """).SingleAsync(cancellationToken);

            if (belongs == 0)
            {
                return (null, null, "That cash container does not belong to this branch.");
            }
        }

        var openShift = await db.Database.SqlQuery<OpenDrawer>($"""
            SELECT s.id AS "ShiftId", s.cash_container_id AS "ContainerId"
            FROM cash_sessions s
            WHERE s.branch_id = {branchId} AND s.status IN ('OPEN', 'REOPENED')
            ORDER BY s.opened_at DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (containerId is null)
        {
            containerId = openShift?.ContainerId ?? await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM cash_containers
                WHERE branch_id = {branchId} AND container_type = 'DRAWER' AND is_active
                ORDER BY name_en
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (containerId == Guid.Empty)
            {
                return (null, null, null);
            }
        }

        var shiftId = openShift is not null && openShift.ContainerId == containerId ? openShift.ShiftId : (Guid?)null;
        return (containerId, shiftId, null);
    }

    private Task InsertMovementAsync(Guid branchId, Guid containerId, Guid? shiftId, decimal signedAmount,
        Guid expenseId, string description, Guid userId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_movements (branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                        reference_type, reference_id, description, created_by)
            VALUES ({branchId}, {containerId}, {shiftId}, 'EXPENSE', {signedAmount}, 'EXPENSE', {expenseId},
                    {description}, {userId})
            """, cancellationToken);

    private async Task<ExpenseSaved?> LoadAsync(Guid id, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ExpenseSaved>($"""
            SELECT e.id AS "Id", e.expense_number AS "Number", e.expense_date AS "ExpenseDate",
                   e.category_id AS "CategoryId", c.name_en AS "CategoryNameEn", c.name_ar AS "CategoryNameAr",
                   e.description AS "Description", e.amount AS "Amount", e.payment_method AS "PaymentMethod",
                   cc.name_en AS "ContainerName", u.full_name AS "CreatedByName", e.status AS "Status",
                   e.row_version AS "RowVersion", e.cash_container_id AS "CashContainerId",
                   e.cash_session_id AS "CashSessionId"
            FROM expenses e
            JOIN expense_categories c ON c.id = e.category_id
            LEFT JOIN cash_containers cc ON cc.id = e.cash_container_id
            LEFT JOIN users u ON u.id = e.created_by
            WHERE e.id = {id} AND e.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    private sealed record OpenDrawer(Guid ShiftId, Guid ContainerId);
}
