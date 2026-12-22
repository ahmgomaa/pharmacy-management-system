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
public sealed class CouriersController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/couriers")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<CourierRow>($"""
            SELECT c.id AS "Id", c.full_name AS "FullName", c.phone AS "Phone", c.is_active AS "IsActive",
                   c.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM delivery_orders d WHERE d.courier_id = c.id) AS "DeliveryCount"
            FROM couriers c
            WHERE c.branch_id = {branchId}
              AND ({term} IS NULL OR c.full_name ILIKE '%' || {term} || '%'
                   OR c.phone ILIKE '%' || {term} || '%')
            ORDER BY c.full_name
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    [HttpGet("/couriers/{id:guid}")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var courier = await LoadAsync(id, requestContext.BranchId.Value, cancellationToken);
        return courier is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No courier exists with this identifier.")
            : Ok(courier);
    }

    [HttpPost("/couriers")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Create([FromBody] CourierWriteRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A courier needs a name.");
        }

        if (string.IsNullOrWhiteSpace(request.Phone))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A courier needs a phone number.");
        }

        var branchId = requestContext.BranchId.Value;
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO couriers (id, branch_id, full_name, phone, is_active)
            VALUES ({id}, {branchId}, {request.FullName.Trim()}, {request.Phone.Trim()}, TRUE)
            """, cancellationToken);

        return CreatedAtAction(nameof(Get), new { id }, await LoadAsync(id, branchId, cancellationToken));
    }

    [HttpPut("/couriers/{id:guid}")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Update(Guid id, [FromBody] CourierWriteRequest request,
        CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var existing = await LoadAsync(id, branchId, cancellationToken);
        if (existing is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No courier exists with this identifier.");
        }

        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A courier needs a name.");
        }

        if (string.IsNullOrWhiteSpace(request.Phone))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A courier needs a phone number.");
        }

        if (request.RowVersion is not null && request.RowVersion != existing.RowVersion)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ROW_VERSION_CONFLICT",
                "The courier changed since it was loaded.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE couriers
            SET full_name = {request.FullName.Trim()},
                phone = {request.Phone.Trim()},
                is_active = {request.IsActive ?? existing.IsActive},
                row_version = row_version + 1
            WHERE id = {id}
            """, cancellationToken);

        return Ok(await LoadAsync(id, branchId, cancellationToken));
    }

    private async Task<CourierRow?> LoadAsync(Guid id, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CourierRow>($"""
            SELECT c.id AS "Id", c.full_name AS "FullName", c.phone AS "Phone", c.is_active AS "IsActive",
                   c.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM delivery_orders d WHERE d.courier_id = c.id) AS "DeliveryCount"
            FROM couriers c
            WHERE c.id = {id} AND c.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record CourierWriteRequest(string FullName, string? Phone = null, bool? IsActive = null,
    int? RowVersion = null);

public sealed record CourierRow(Guid Id, string FullName, string Phone, bool IsActive, int RowVersion,
    int DeliveryCount);
