using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class ExpensesController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    // An expense leaves the drawer, the safe or a wallet. A card or Visa is not a source this
    // pharmacy books expenses against, so it is refused instead of stored.
    private static readonly string[] AllowedMethods = ["CASH", "INSTAPAY", "WALLET"];

    [HttpGet("/expense-categories")]
    [RequirePermission("finance.view")]
    public async Task<IActionResult> Categories(CancellationToken cancellationToken)
    {
        var items = await db.Database.SqlQuery<ExpenseCategoryRow>($"""
            SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr"
            FROM expense_categories c
            WHERE c.is_active
            ORDER BY c.name_en
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    [HttpGet("/expenses")]
    [RequirePermission("finance.view")]
    public async Task<IActionResult> List(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] Guid? categoryId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var windowFrom = from ?? CairoTime.Today.AddDays(-30);
        var windowTo = to ?? CairoTime.Today;

        var items = await db.Database.SqlQuery<ExpenseRow>($"""
            SELECT e.id AS "Id", e.expense_number AS "Number", e.expense_date AS "ExpenseDate",
                   e.category_id AS "CategoryId", c.name_en AS "CategoryNameEn", c.name_ar AS "CategoryNameAr",
                   e.description AS "Description", e.amount AS "Amount", e.payment_method AS "PaymentMethod",
                   cc.name_en AS "ContainerName", u.full_name AS "CreatedByName", e.status AS "Status",
                   e.row_version AS "RowVersion", e.cash_container_id AS "CashContainerId",
                   e.cash_session_id AS "CashSessionId"
            FROM expenses e
            JOIN expense_categories c ON c.id = e.category_id
            LEFT JOIN cash_containers cc ON cc.id = e.cash_container_id
            JOIN users u ON u.id = e.created_by
            WHERE e.branch_id = {branchId}
              AND e.expense_date BETWEEN {windowFrom} AND {windowTo}
              AND (CAST({categoryId} AS uuid) IS NULL OR e.category_id = CAST({categoryId} AS uuid))
            ORDER BY e.expense_date DESC, e.created_at DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count, from = windowFrom, to = windowTo });
    }

    [HttpPost("/expenses")]
    [RequirePermission("finance.manage_expenses")]
    public async Task<IActionResult> Create([FromBody] ExpenseWrite request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var method = NormaliseMethod(request.PaymentMethod);
        if (method is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_TENDER",
                $"{request.PaymentMethod} is not a source this pharmacy books expenses against. Use cash, InstaPay or wallet.");
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "An expense needs a description.");
        }

        if (request.Amount <= 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The amount must be greater than zero.");
        }

        var branchId = requestContext.BranchId.Value;
        if (request.RequestId is { } retried
            && await ExistingExpenseAsync(branchId, retried, cancellationToken) is { } already)
        {
            return Ok(already);
        }

        if (!await CategoryExistsAsync(request.CategoryId, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No expense category exists with this identifier.");
        }

        var container = await ResolveContainerAsync(branchId, method, request.CashContainerId, cancellationToken);
        if (container.Error is not null)
        {
            return container.ErrorCode == "NO_OPEN_SHIFT"
                ? this.ProblemWithCode(StatusCodes.Status409Conflict, "NO_OPEN_SHIFT", container.Error)
                : this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", container.Error);
        }

        var expenseId = Guid.NewGuid();
        var number = $"EXP-{CairoTime.Today:yyyyMMdd}-{expenseId.ToString("N")[..6].ToUpperInvariant()}";
        var expenseDate = request.ExpenseDate ?? CairoTime.Today;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO expenses (id, branch_id, category_id, expense_number, description, amount, expense_date,
                                      payment_method, cash_container_id, cash_session_id, created_by, status, approved_by, approved_at, request_id)
                VALUES ({expenseId}, {branchId}, {request.CategoryId}, {number}, {request.Description.Trim()},
                        {request.Amount}, {expenseDate}, {method}, {container.ContainerId}, {container.ShiftId},
                        {requestContext.UserId.Value}, 'POSTED', {requestContext.UserId.Value}, NOW(), {request.RequestId})
                """, cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == "23505")
        {
            await transaction.RollbackAsync(cancellationToken);
            return request.RequestId is { } raced
                   && await ExistingExpenseAsync(branchId, raced, cancellationToken) is { } first
                ? Ok(first)
                : this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_EXPENSE", "That expense was already booked.");
        }

        if (method == "CASH" && container.ContainerId is { } drawer)
        {
            await InsertMovementAsync(branchId, drawer, container.ShiftId, -request.Amount, expenseId,
                request.Description.Trim(), requestContext.UserId.Value, cancellationToken);
        }

        // The books: the expense is a cost and the money left the drawer (or the bank) for it.
        var expenseAccount = await ExpenseAccountAsync(request.CategoryId, cancellationToken);

        var paidFrom = method == "CASH" ? JournalWriter.Cash : JournalWriter.Bank;
        await new JournalWriter(db).PostAsync(branchId, requestContext.UserId.Value, "EXPENSE", expenseId,
            "Expense " + number,
            [
                new JournalLine(expenseAccount, request.Amount, 0m, request.Description.Trim()),
                new JournalLine(paidFrom, 0m, request.Amount, request.Description.Trim())
            ], cancellationToken);

        await AuditSql.WriteAsync(db, branchId, requestContext.UserId.Value, "EXPENSE_POSTED", "expenses", expenseId,
            new { number, amount = request.Amount, method, shiftId = container.ShiftId }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(await LoadAsync(expenseId, branchId, cancellationToken));
    }

    [HttpPut("/expenses/{id:guid}")]
    [RequirePermission("finance.manage_expenses")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ExpenseWrite request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var method = NormaliseMethod(request.PaymentMethod);
        if (method is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_TENDER",
                $"{request.PaymentMethod} is not a source this pharmacy books expenses against. Use cash, InstaPay or wallet.");
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "An expense needs a description.");
        }

        if (request.Amount <= 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The amount must be greater than zero.");
        }

        var branchId = requestContext.BranchId.Value;
        var existing = await LoadAsync(id, branchId, cancellationToken);
        if (existing is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No expense exists with this identifier.");
        }

        if (request.RowVersion is { } version && version != existing.RowVersion)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "STALE_ROW",
                "This expense changed since it was opened. Reload it and try again.");
        }

        if (existing.Status is "CANCELLED")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "INVALID_REQUEST", "A cancelled expense cannot be edited.");
        }

        if (!await CategoryExistsAsync(request.CategoryId, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No expense category exists with this identifier.");
        }

        var container = await ResolveContainerAsync(branchId, method, request.CashContainerId, cancellationToken);
        if (container.Error is not null)
        {
            return container.ErrorCode == "NO_OPEN_SHIFT"
                ? this.ProblemWithCode(StatusCodes.Status409Conflict, "NO_OPEN_SHIFT", container.Error)
                : this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", container.Error);
        }

        var expenseDate = request.ExpenseDate ?? existing.ExpenseDate;
        var wasCash = existing.PaymentMethod == "CASH";
        var sameContainer = existing.CashContainerId == container.ContainerId;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var written = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE expenses
            SET category_id = {request.CategoryId}, description = {request.Description.Trim()}, amount = {request.Amount},
                expense_date = {expenseDate}, payment_method = {method}, cash_container_id = {container.ContainerId},
                cash_session_id = {container.ShiftId}, row_version = row_version + 1
            WHERE id = {id} AND branch_id = {branchId}
              AND row_version = coalesce({request.RowVersion}::int, row_version)
            """, cancellationToken);

        if (written == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "STALE_ROW",
                "This expense changed since it was opened. Reload it and try again.");
        }

        // The cash ledger is append-only, so a correction is a new movement, never an edit of the
        // movement the expense posted. A correction that stays in the same drawer posts the difference;
        // one that moves to another container or another method reverses the old cash and posts the new.
        if (wasCash && sameContainer && method == "CASH" && existing.CashContainerId is { } kept)
        {
            var delta = existing.Amount - request.Amount;
            if (delta != 0m)
            {
                await InsertMovementAsync(branchId, kept, container.ShiftId, delta, id,
                    "Correction: " + request.Description.Trim(), requestContext.UserId.Value, cancellationToken);
            }
        }
        else
        {
            if (wasCash && existing.CashContainerId is { } previous)
            {
                await InsertMovementAsync(branchId, previous, existing.CashSessionId, existing.Amount, id,
                    "Reversal: " + existing.Description, requestContext.UserId.Value, cancellationToken);
            }

            if (method == "CASH" && container.ContainerId is { } drawer)
            {
                await InsertMovementAsync(branchId, drawer, container.ShiftId, -request.Amount, id,
                    request.Description.Trim(), requestContext.UserId.Value, cancellationToken);
            }
        }

        // The books move with the drawer. The journal is append-only like the cash ledger: the old entry is
        // reversed and the corrected one posted, so a correction cannot leave the books and the drawer apart.
        var changed = existing.Amount != request.Amount || existing.PaymentMethod != method
                      || existing.CashContainerId != container.ContainerId
                      || existing.CategoryId != request.CategoryId;
        if (changed)
        {
            var account = await ExpenseAccountAsync(request.CategoryId, cancellationToken);
            var oldPaidFrom = wasCash ? JournalWriter.Cash : JournalWriter.Bank;
            var newPaidFrom = method == "CASH" ? JournalWriter.Cash : JournalWriter.Bank;

            await new JournalWriter(db).PostAsync(branchId, requestContext.UserId.Value, "EXPENSE", id,
                "Reversal of expense " + existing.Number,
                [
                    new JournalLine(oldPaidFrom, existing.Amount, 0m, "Reversal: " + existing.Description),
                    new JournalLine(account, 0m, existing.Amount, "Reversal: " + existing.Description)
                ], cancellationToken);

            await new JournalWriter(db).PostAsync(branchId, requestContext.UserId.Value, "EXPENSE", id,
                "Correction of expense " + existing.Number,
                [
                    new JournalLine(account, request.Amount, 0m, request.Description.Trim()),
                    new JournalLine(newPaidFrom, 0m, request.Amount, request.Description.Trim())
                ], cancellationToken);
        }

        await AuditSql.WriteAsync(db, branchId, requestContext.UserId.Value, "EXPENSE_UPDATED", "expenses", id,
            new { amount = request.Amount, method }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(await LoadAsync(id, branchId, cancellationToken));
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
    /// The drawer, safe or wallet an expense leaves. Cash leaves a cash container and, when that
    /// container is the drawer of an open shift, it belongs to that shift so the close reconciles.
    /// </summary>
    private async Task<(Guid? ContainerId, Guid? ShiftId, string? Error, string? ErrorCode)> ResolveContainerAsync(
        Guid branchId, string method, Guid? requestedContainerId, CancellationToken cancellationToken)
    {
        if (method != "CASH")
        {
            return (null, null, null, null);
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
                return (null, null, "That cash container does not belong to this branch.", "INVALID_REQUEST");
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
            // Cash leaves a drawer, and a drawer belongs to a shift. Money that leaves neither cannot be
            // counted at closing, so it is refused rather than booked against a drawer with no session.
            if (openShift is null)
            {
                return (null, null, "No shift is open for this branch.", "NO_OPEN_SHIFT");
            }

            containerId = openShift.ContainerId;
        }

        var shiftId = openShift is not null && openShift.ContainerId == containerId ? openShift.ShiftId : (Guid?)null;
        return (containerId, shiftId, null, null);
    }

    private Task InsertMovementAsync(Guid branchId, Guid containerId, Guid? shiftId, decimal signedAmount,
        Guid expenseId, string description, Guid userId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_movements (branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                        reference_type, reference_id, description, created_by)
            VALUES ({branchId}, {containerId}, {shiftId}, 'EXPENSE', {signedAmount}, 'EXPENSE', {expenseId},
                    {description}, {userId})
            """, cancellationToken);

    private async Task<ExpenseRow?> LoadAsync(Guid id, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ExpenseRow>($"""
            SELECT e.id AS "Id", e.expense_number AS "Number", e.expense_date AS "ExpenseDate",
                   e.category_id AS "CategoryId", c.name_en AS "CategoryNameEn", c.name_ar AS "CategoryNameAr",
                   e.description AS "Description", e.amount AS "Amount", e.payment_method AS "PaymentMethod",
                   cc.name_en AS "ContainerName", u.full_name AS "CreatedByName", e.status AS "Status",
                   e.row_version AS "RowVersion", e.cash_container_id AS "CashContainerId",
                   e.cash_session_id AS "CashSessionId"
            FROM expenses e
            JOIN expense_categories c ON c.id = e.category_id
            LEFT JOIN cash_containers cc ON cc.id = e.cash_container_id
            JOIN users u ON u.id = e.created_by
            WHERE e.id = {id} AND e.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    /// <summary>The account this category books against, or the cash-over/short account when it has none.</summary>
    private async Task<string> ExpenseAccountAsync(Guid categoryId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<string?>($"""
            SELECT a.account_code AS "Value"
            FROM expense_categories c JOIN accounts a ON a.id = c.account_id
            WHERE c.id = {categoryId}
            """).SingleOrDefaultAsync(cancellationToken) ?? JournalWriter.CashOverShort;

    /// <summary>The expense already booked for this request id, or null: a retry answers with it.</summary>
    private async Task<ExpenseRow?> ExistingExpenseAsync(Guid branchId, Guid requestId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ExpenseRow>($"""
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
            WHERE e.branch_id = {branchId} AND e.request_id = {requestId}
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

    private sealed record OpenDrawer(Guid ShiftId, Guid ContainerId);
}

public sealed record ExpenseWrite(
    Guid CategoryId,
    string? Description,
    decimal Amount,
    DateOnly? ExpenseDate = null,
    string? PaymentMethod = null,
    Guid? CashContainerId = null,
    int? RowVersion = null,
    Guid? RequestId = null);

public sealed record ExpenseRow(
    Guid Id,
    string Number,
    DateOnly ExpenseDate,
    Guid CategoryId,
    string CategoryNameEn,
    string CategoryNameAr,
    string Description,
    decimal Amount,
    string PaymentMethod,
    string? ContainerName,
    string? CreatedByName,
    string Status,
    int RowVersion,
    Guid? CashContainerId = null,
    Guid? CashSessionId = null);

public sealed record ExpenseCategoryRow(Guid Id, string NameEn, string NameAr);
