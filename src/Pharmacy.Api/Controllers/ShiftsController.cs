using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class ShiftsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/shifts/open")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Open([FromBody] OpenShiftRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.OpeningAmount < 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The opening amount cannot be negative.");
        }

        var branchId = requestContext.BranchId.Value;
        var registerId = request.RegisterId ?? await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM registers WHERE branch_id = {branchId} AND is_active ORDER BY register_code LIMIT 1")
            .FirstOrDefaultAsync(cancellationToken);

        if (registerId == Guid.Empty)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NO_REGISTER", "No active register exists for this branch.");
        }

        var open = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cash_sessions WHERE register_id = {registerId} AND status = 'OPEN'")
            .FirstOrDefaultAsync(cancellationToken);
        if (open != Guid.Empty)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "SHIFT_ALREADY_OPEN", "This register already has an open shift.");
        }

        var containerId = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cash_containers WHERE branch_id = {branchId} AND register_id = {registerId} AND container_type = 'DRAWER' AND is_active ORDER BY name_en LIMIT 1")
            .FirstOrDefaultAsync(cancellationToken);
        if (containerId == Guid.Empty)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NO_CASH_CONTAINER", "No cash drawer is configured for this register.");
        }

        var shiftId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_sessions (id, branch_id, register_id, cash_container_id, opened_by, opening_amount, status)
            VALUES ({shiftId}, {branchId}, {registerId}, {containerId}, {requestContext.UserId.Value}, {request.OpeningAmount}, 'OPEN')
            """, cancellationToken);

        return Ok(await LoadAsync(shiftId, cancellationToken));
    }

    [HttpPost("/shifts/{id:guid}/close")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Close(Guid id, [FromBody] CloseShiftRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user is required.");
        }

        var shift = await LoadAsync(id, cancellationToken);
        if (shift is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No shift exists with this identifier.");
        }

        if (shift.Status != "OPEN")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "SHIFT_ALREADY_CLOSED", "This shift is already closed.");
        }

        if (request.ActualClosingAmount < 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The closing amount cannot be negative.");
        }

        var cashSales = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value"
            FROM sale_payments
            WHERE cash_session_id = {id} AND payment_method = 'CASH'
            """).SingleAsync(cancellationToken);

        // Expected cash includes the signed cash movements of the shift: pay-ins add, pay-outs and expenses subtract.
        var cashMovements = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value"
            FROM cash_movements
            WHERE cash_session_id = {id}
            """).SingleAsync(cancellationToken);

        var expected = shift.OpeningAmount + cashSales + cashMovements;
        var variance = request.ActualClosingAmount - expected;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cash_sessions
            SET status = 'CLOSED',
                closed_by = {requestContext.UserId.Value},
                closed_at = NOW(),
                expected_closing_amount = {expected},
                actual_closing_amount = {request.ActualClosingAmount},
                variance = {variance},
                row_version = row_version + 1
            WHERE id = {id}
            """, cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    [HttpGet("/shifts/current")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> Current([FromQuery] Guid? registerId, CancellationToken cancellationToken)
    {
        var branchId = requestContext.BranchId;
        if (branchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var shift = await db.Database.SqlQuery<ShiftRow>($"""
            SELECT s.id AS "Id", s.register_id AS "RegisterId", s.branch_id AS "BranchId",
                   s.opening_amount AS "OpeningAmount", s.expected_closing_amount AS "ExpectedClosingAmount",
                   s.actual_closing_amount AS "ActualClosingAmount", s.variance AS "Variance",
                   s.opened_at AS "OpenedAt", s.closed_at AS "ClosedAt", s.status AS "Status",
                   s.row_version AS "RowVersion",
                   coalesce(t.cash_total, 0)::numeric AS "CashTotal",
                   coalesce(t.instapay_total, 0)::numeric AS "InstapayTotal",
                   coalesce(t.wallet_total, 0)::numeric AS "WalletTotal",
                   coalesce(t.credit_total, 0)::numeric AS "CreditTotal",
                   coalesce(m.expenses_total, 0)::numeric AS "ExpensesTotal",
                   coalesce(m.cash_in_total, 0)::numeric AS "CashInTotal",
                   coalesce(m.cash_out_total, 0)::numeric AS "CashOutTotal",
                   coalesce(m.refund_total, 0)::numeric AS "RefundTotal",
                   coalesce(m.movements_total, 0)::numeric AS "MovementsTotal",
                   (s.opening_amount + coalesce(t.cash_total, 0) + coalesce(m.movements_total, 0))::numeric AS "ExpectedCash",
                   coalesce(ob.full_name, ob.username) AS "OpenedByName",
                   coalesce(cb.full_name, cb.username) AS "ClosedByName"
            FROM cash_sessions s
            LEFT JOIN (
                SELECT cash_session_id,
                       sum(amount) FILTER (WHERE payment_method = 'CASH') AS cash_total,
                       sum(amount) FILTER (WHERE payment_method = 'INSTAPAY') AS instapay_total,
                       sum(amount) FILTER (WHERE payment_method = 'WALLET') AS wallet_total,
                       sum(amount) FILTER (WHERE payment_method = 'CREDIT') AS credit_total
                FROM sale_payments
                GROUP BY cash_session_id
            ) t ON t.cash_session_id = s.id
            LEFT JOIN (
                SELECT cash_session_id,
                       sum(amount) FILTER (WHERE movement_type = 'EXPENSE' AND amount < 0) * -1 AS expenses_total,
                       sum(amount) FILTER (WHERE movement_type = 'ADJUSTMENT' AND amount > 0) AS cash_in_total,
                       sum(amount) FILTER (WHERE movement_type = 'ADJUSTMENT' AND amount < 0) AS cash_out_total,
                       sum(amount) FILTER (WHERE movement_type = 'CASH_REFUND') * -1 AS refund_total,
                       sum(amount) AS movements_total
                FROM cash_movements
                GROUP BY cash_session_id
            ) m ON m.cash_session_id = s.id
            LEFT JOIN users ob ON ob.id = s.opened_by
            LEFT JOIN users cb ON cb.id = s.closed_by
            WHERE s.branch_id = {branchId.Value}
              AND s.status = 'OPEN'
              AND (CAST({registerId} AS uuid) IS NULL OR s.register_id = CAST({registerId} AS uuid))
            ORDER BY s.opened_at DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        return shift is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NO_OPEN_SHIFT", "No shift is open for this register.")
            : Ok(shift);
    }

    private Task<ShiftRow?> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<ShiftRow>($"""
            SELECT s.id AS "Id", s.register_id AS "RegisterId", s.branch_id AS "BranchId",
                   s.opening_amount AS "OpeningAmount", s.expected_closing_amount AS "ExpectedClosingAmount",
                   s.actual_closing_amount AS "ActualClosingAmount", s.variance AS "Variance",
                   s.opened_at AS "OpenedAt", s.closed_at AS "ClosedAt", s.status AS "Status",
                   s.row_version AS "RowVersion",
                   coalesce(t.cash_total, 0)::numeric AS "CashTotal",
                   coalesce(t.instapay_total, 0)::numeric AS "InstapayTotal",
                   coalesce(t.wallet_total, 0)::numeric AS "WalletTotal",
                   coalesce(t.credit_total, 0)::numeric AS "CreditTotal",
                   coalesce(m.expenses_total, 0)::numeric AS "ExpensesTotal",
                   coalesce(m.cash_in_total, 0)::numeric AS "CashInTotal",
                   coalesce(m.cash_out_total, 0)::numeric AS "CashOutTotal",
                   coalesce(m.refund_total, 0)::numeric AS "RefundTotal",
                   coalesce(m.movements_total, 0)::numeric AS "MovementsTotal",
                   (s.opening_amount + coalesce(t.cash_total, 0) + coalesce(m.movements_total, 0))::numeric AS "ExpectedCash",
                   coalesce(ob.full_name, ob.username) AS "OpenedByName",
                   coalesce(cb.full_name, cb.username) AS "ClosedByName"
            FROM cash_sessions s
            LEFT JOIN (
                SELECT cash_session_id,
                       sum(amount) FILTER (WHERE payment_method = 'CASH') AS cash_total,
                       sum(amount) FILTER (WHERE payment_method = 'INSTAPAY') AS instapay_total,
                       sum(amount) FILTER (WHERE payment_method = 'WALLET') AS wallet_total,
                       sum(amount) FILTER (WHERE payment_method = 'CREDIT') AS credit_total
                FROM sale_payments
                GROUP BY cash_session_id
            ) t ON t.cash_session_id = s.id
            LEFT JOIN (
                SELECT cash_session_id,
                       sum(amount) FILTER (WHERE movement_type = 'EXPENSE' AND amount < 0) * -1 AS expenses_total,
                       sum(amount) FILTER (WHERE movement_type = 'ADJUSTMENT' AND amount > 0) AS cash_in_total,
                       sum(amount) FILTER (WHERE movement_type = 'ADJUSTMENT' AND amount < 0) AS cash_out_total,
                       sum(amount) FILTER (WHERE movement_type = 'CASH_REFUND') * -1 AS refund_total,
                       sum(amount) AS movements_total
                FROM cash_movements
                GROUP BY cash_session_id
            ) m ON m.cash_session_id = s.id
            LEFT JOIN users ob ON ob.id = s.opened_by
            LEFT JOIN users cb ON cb.id = s.closed_by
            WHERE s.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record OpenShiftRequest(Guid? RegisterId = null, decimal OpeningAmount = 0);

public sealed record CloseShiftRequest(decimal ActualClosingAmount);

public sealed record ShiftRow(
    Guid Id,
    Guid RegisterId,
    Guid BranchId,
    decimal OpeningAmount,
    decimal? ExpectedClosingAmount,
    decimal? ActualClosingAmount,
    decimal? Variance,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt,
    string Status,
    int RowVersion,
    decimal CashTotal,
    decimal InstapayTotal,
    decimal WalletTotal,
    decimal CreditTotal,
    decimal ExpensesTotal = 0m,
    decimal CashInTotal = 0m,
    decimal CashOutTotal = 0m,
    decimal RefundTotal = 0m,
    decimal MovementsTotal = 0m,
    decimal ExpectedCash = 0m,
    string? OpenedByName = null,
    string? ClosedByName = null);
