using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class CustomersController(PmsDbContext db) : ControllerBase
{
    [HttpGet("/customers")]
    [RequirePermission("customers.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();

        var items = await db.Database.SqlQuery<CustomerRow>($"""
            SELECT c.id AS "Id", c.customer_code AS "CustomerCode", c.full_name AS "FullName", c.phone AS "Phone",
                   c.address AS "Address", c.credit_limit AS "CreditLimit", c.is_active AS "IsActive",
                   c.row_version AS "RowVersion"
            FROM customers c
            WHERE c.deleted_at IS NULL
              AND ({term} IS NULL OR c.full_name ILIKE '%' || {term} || '%'
                   OR c.customer_code ILIKE '%' || {term} || '%'
                   OR c.phone ILIKE '%' || {term} || '%')
            ORDER BY c.full_name
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count });
    }

    [HttpGet("/customers/{id:guid}")]
    [RequirePermission("customers.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var customer = await LoadAsync(id, cancellationToken);
        return customer is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No customer exists with this identifier.")
            : Ok(customer);
    }

    [HttpPost("/customers")]
    [RequirePermission("customers.manage")]
    public async Task<IActionResult> Create([FromBody] CustomerWriteRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A customer needs a name.");
        }

        if (request.CreditLimit < 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The credit limit cannot be negative.");
        }

        var code = string.IsNullOrWhiteSpace(request.CustomerCode)
            ? await NextCodeAsync(cancellationToken)
            : request.CustomerCode.Trim();

        var taken = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM customers WHERE customer_code = {code}")
            .SingleAsync(cancellationToken);

        if (taken > 0)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_CODE", "That customer code is already used.");
        }

        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customers (id, customer_code, full_name, phone, address, credit_limit, is_active)
            VALUES ({id}, {code}, {request.FullName.Trim()}, {request.Phone}, {request.Address}, {request.CreditLimit}, TRUE)
            """, cancellationToken);

        return CreatedAtAction(nameof(Get), new { id }, await LoadAsync(id, cancellationToken));
    }

    [HttpPut("/customers/{id:guid}")]
    [RequirePermission("customers.manage")]
    public async Task<IActionResult> Update(Guid id, [FromBody] CustomerWriteRequest request, CancellationToken cancellationToken)
    {
        var existing = await LoadAsync(id, cancellationToken);
        if (existing is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No customer exists with this identifier.");
        }

        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A customer needs a name.");
        }

        if (request.CreditLimit < 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The credit limit cannot be negative.");
        }

        if (request.RowVersion is not null && request.RowVersion != existing.RowVersion)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ROW_VERSION_CONFLICT",
                "The customer changed since it was loaded.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE customers
            SET full_name = {request.FullName.Trim()},
                phone = {request.Phone},
                address = {request.Address},
                credit_limit = {request.CreditLimit},
                is_active = {request.IsActive ?? true},
                row_version = row_version + 1,
                updated_at = NOW()
            WHERE id = {id}
            """, cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    private async Task<string> NextCodeAsync(CancellationToken cancellationToken)
    {
        var count = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM customers")
            .SingleAsync(cancellationToken);

        return "CUS-" + (count + 1).ToString("D5");
    }

    private async Task<CustomerRow?> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CustomerRow>($"""
            SELECT c.id AS "Id", c.customer_code AS "CustomerCode", c.full_name AS "FullName", c.phone AS "Phone",
                   c.address AS "Address", c.credit_limit AS "CreditLimit", c.is_active AS "IsActive",
                   c.row_version AS "RowVersion"
            FROM customers c
            WHERE c.id = {id} AND c.deleted_at IS NULL
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record CustomerWriteRequest(string? CustomerCode, string FullName, string? Phone, string? Address,
    decimal CreditLimit = 0, bool? IsActive = null, int? RowVersion = null);

public sealed record CustomerRow(Guid Id, string CustomerCode, string FullName, string? Phone, string? Address,
    decimal CreditLimit, bool IsActive, int RowVersion);
