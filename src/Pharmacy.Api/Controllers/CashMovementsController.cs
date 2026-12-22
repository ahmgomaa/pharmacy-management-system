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
public sealed class CashMovementsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/cash-movements")]
    [RequirePermission("finance.manage_payments")]
    public async Task<IActionResult> Create([FromBody] CashMovementRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Amount <= 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The amount must be greater than zero.");
        }

        var kind = (request.Kind ?? string.Empty).Trim().ToLowerInvariant();
        if (kind is not ("in" or "out" or "expense"))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The kind must be in, out or expense.");
        }

        // A drawer movement is a claim about money that left or joined the till, so it always says why.
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A cash movement needs a reason.");
        }

        var branchId = requestContext.BranchId.Value;
        var shift = await db.Database.SqlQuery<ShiftCashState>($"""
            SELECT s.id AS "Id", s.cash_container_id AS "ContainerId", s.status AS "Status"
            FROM cash_sessions s
            WHERE s.branch_id = {branchId}
              AND (CAST({request.ShiftId} AS uuid) IS NULL OR s.id = CAST({request.ShiftId} AS uuid))
              AND s.status IN ('OPEN', 'REOPENED')
            ORDER BY s.opened_at DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (shift is null)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NO_OPEN_SHIFT", "No shift is open for this branch.");
        }

        var movementType = kind switch
        {
            "expense" => "EXPENSE",
            _ => "ADJUSTMENT"
        };
        var signedAmount = kind == "in" ? request.Amount : -request.Amount;

        var movementId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_movements (id, branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                        reference_type, reference_id, description, created_by)
            VALUES ({movementId}, {branchId}, {shift.ContainerId}, {shift.Id}, {movementType}, {signedAmount},
                    'CASH_MOVEMENT', {movementId}, {request.Reason}, {requestContext.UserId.Value})
            """, cancellationToken);

        var createdByName = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(full_name, username) AS "Value" FROM users WHERE id = {requestContext.UserId.Value}
            """).FirstOrDefaultAsync(cancellationToken);

        return Ok(new
        {
            id = movementId,
            shiftId = shift.Id,
            kind,
            amount = signedAmount,
            movementType,
            reason = request.Reason,
            createdAt = DateTimeOffset.UtcNow,
            createdByName
        });
    }

    [HttpGet("/cash-containers")]
    [RequirePermission("finance.view")]
    public async Task<IActionResult> Containers(CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var items = await db.Database.SqlQuery<CashContainerRow>($"""
            SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr", c.container_type AS "ContainerType"
            FROM cash_containers c
            WHERE c.branch_id = {branchId} AND c.is_active
            ORDER BY CASE c.container_type WHEN 'DRAWER' THEN 0 WHEN 'PHARMACY_SAFE' THEN 1 ELSE 2 END, c.name_en
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    [HttpGet("/cash-movements")]
    [RequirePermission("finance.view")]
    public async Task<IActionResult> List([FromQuery] Guid? shiftId, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var items = await db.Database.SqlQuery<CashMovementRow>($"""
            SELECT m.id AS "Id", m.cash_session_id AS "ShiftId", m.movement_type AS "MovementType",
                   m.amount AS "Amount", m.description AS "Description", m.created_at AS "CreatedAt",
                   coalesce(u.full_name, u.username) AS "CreatedByName",
                   CASE
                       WHEN m.movement_type = 'EXPENSE' AND m.amount > 0 THEN 'in'
                       WHEN m.movement_type = 'EXPENSE' THEN 'expense'
                       WHEN m.movement_type = 'CASH_REFUND' THEN 'refund'
                       WHEN m.amount > 0 THEN 'in'
                       ELSE 'out'
                   END AS "Kind",
                   cc.name_en AS "ContainerName"
            FROM cash_movements m
            LEFT JOIN users u ON u.id = m.created_by
            LEFT JOIN cash_containers cc ON cc.id = m.cash_container_id
            WHERE m.branch_id = {branchId}
              AND (CAST({shiftId} AS uuid) IS NULL OR m.cash_session_id = CAST({shiftId} AS uuid))
            ORDER BY m.created_at DESC
            LIMIT 200
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    private sealed record ShiftCashState(Guid Id, Guid ContainerId, string Status);
}

public sealed record CashMovementRequest(string? Kind, decimal Amount, string? Reason = null, Guid? ShiftId = null);

public sealed record CashContainerRow(Guid Id, string NameEn, string NameAr, string ContainerType);

public sealed record CashMovementRow(Guid Id, Guid? ShiftId, string MovementType, decimal Amount, string? Description,
    DateTimeOffset CreatedAt, string? CreatedByName = null, string? Kind = null, string? ContainerName = null);
