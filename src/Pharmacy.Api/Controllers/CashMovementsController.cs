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

        var branchId = requestContext.BranchId.Value;
        var shift = await db.Database.SqlQuery<ShiftCashState>($"""
            SELECT s.id AS "Id", s.cash_container_id AS "ContainerId", s.status AS "Status"
            FROM cash_sessions s
            WHERE s.branch_id = {branchId}
              AND (CAST({request.ShiftId} AS uuid) IS NULL OR s.id = CAST({request.ShiftId} AS uuid))
              AND s.status = 'OPEN'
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

        return Ok(new
        {
            id = movementId,
            shiftId = shift.Id,
            kind,
            amount = signedAmount,
            movementType,
            reason = request.Reason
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
                   m.amount AS "Amount", m.description AS "Description", m.created_at AS "CreatedAt"
            FROM cash_movements m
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

public sealed record CashMovementRow(Guid Id, Guid? ShiftId, string MovementType, decimal Amount, string? Description, DateTimeOffset CreatedAt);
