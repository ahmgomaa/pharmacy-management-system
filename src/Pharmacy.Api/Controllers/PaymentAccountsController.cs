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
public sealed class PaymentAccountsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/payment-accounts")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] string? kind = null,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var wanted = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim().ToUpperInvariant();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<PaymentAccountRow>($"""
            SELECT a.id AS "Id", a.name AS "Name", a.kind AS "Kind", a.account_number AS "AccountNumber",
                   a.holder_name AS "HolderName", a.is_active AS "IsActive", a.row_version AS "RowVersion"
            FROM payment_accounts a
            WHERE a.branch_id = {branchId}
              AND ({wanted} IS NULL OR a.kind = {wanted})
              AND ({term} IS NULL OR a.name ILIKE '%' || {term} || '%'
                   OR a.account_number ILIKE '%' || {term} || '%'
                   OR a.holder_name ILIKE '%' || {term} || '%')
            ORDER BY a.kind, a.name
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    [HttpGet("/payment-accounts/{id:guid}")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var account = await LoadAsync(id, requestContext.BranchId.Value, cancellationToken);
        return account is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No payment account exists with this identifier.")
            : Ok(account);
    }

    [HttpPost("/payment-accounts")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Create([FromBody] PaymentAccountWriteRequest request,
        CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A bank or wallet needs a name.");
        }

        var kind = NormalizeKind(request.Kind);
        if (kind is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The kind must be BANK or WALLET.");
        }

        var branchId = requestContext.BranchId.Value;
        var name = request.Name.Trim();
        if (await NameTakenAsync(name, branchId, null, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_NAME",
                "A bank or wallet with that name already exists.");
        }

        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payment_accounts (id, branch_id, name, kind, account_number, holder_name, is_active)
            VALUES ({id}, {branchId}, {name}, {kind}, {Clean(request.AccountNumber)}, {Clean(request.HolderName)}, TRUE)
            """, cancellationToken);

        return CreatedAtAction(nameof(Get), new { id }, await LoadAsync(id, branchId, cancellationToken));
    }

    [HttpPut("/payment-accounts/{id:guid}")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Update(Guid id, [FromBody] PaymentAccountWriteRequest request,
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
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No payment account exists with this identifier.");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A bank or wallet needs a name.");
        }

        var kind = NormalizeKind(request.Kind);
        if (kind is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The kind must be BANK or WALLET.");
        }

        var name = request.Name.Trim();
        if (await NameTakenAsync(name, branchId, id, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_NAME",
                "A bank or wallet with that name already exists.");
        }

        if (request.RowVersion is not null && request.RowVersion != existing.RowVersion)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ROW_VERSION_CONFLICT",
                "The bank or wallet changed since it was loaded.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE payment_accounts
            SET name = {name},
                kind = {kind},
                account_number = {Clean(request.AccountNumber)},
                holder_name = {Clean(request.HolderName)},
                is_active = {request.IsActive ?? existing.IsActive},
                row_version = row_version + 1,
                updated_at = NOW()
            WHERE id = {id}
            """, cancellationToken);

        return Ok(await LoadAsync(id, branchId, cancellationToken));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeKind(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            return null;
        }

        var upper = kind.Trim().ToUpperInvariant();
        return upper is "BANK" or "WALLET" ? upper : null;
    }

    private async Task<bool> NameTakenAsync(string name, Guid branchId, Guid? exceptId, CancellationToken cancellationToken)
    {
        var taken = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM payment_accounts
            WHERE branch_id = {branchId} AND lower(name) = lower({name})
              AND ({exceptId}::uuid IS NULL OR id <> {exceptId}::uuid)
            """).SingleAsync(cancellationToken);

        return taken > 0;
    }

    private async Task<PaymentAccountRow?> LoadAsync(Guid id, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<PaymentAccountRow>($"""
            SELECT a.id AS "Id", a.name AS "Name", a.kind AS "Kind", a.account_number AS "AccountNumber",
                   a.holder_name AS "HolderName", a.is_active AS "IsActive", a.row_version AS "RowVersion"
            FROM payment_accounts a
            WHERE a.id = {id} AND a.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record PaymentAccountWriteRequest(string Name, string? Kind = null, string? AccountNumber = null,
    string? HolderName = null, bool? IsActive = null, int? RowVersion = null);

public sealed record PaymentAccountRow(Guid Id, string Name, string Kind, string? AccountNumber, string? HolderName,
    bool IsActive, int RowVersion);
