using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// One supplier return with its lines, which is what a draft needs before it can be edited: the list route
/// carries the header only, so a screen that opens a draft has nothing to put back in its editor without this.
/// </summary>
[ApiController]
[Authorize]
public sealed class SupplierReturnReadController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/supplier-returns/{id:guid}")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is not { } branchId)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var header = await db.Database.SqlQuery<SupplierReturnHeaderRow>($"""
            SELECT pr.id AS "Id", pr.return_number AS "Number", pr.return_type AS "ReturnType",
                   pr.supplier_id AS "SupplierId", s.name AS "SupplierName", (pr.created_at AT TIME ZONE 'Africa/Cairo')::date AS "ReturnDate",
                   pr.status AS "Status", pr.reason AS "Reason", pr.total_credit_amount AS "TotalCredit"
            FROM purchase_returns pr
            JOIN suppliers s ON s.id = pr.supplier_id
            WHERE pr.id = {id} AND pr.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No supplier return with that id on this branch.");
        }

        var lines = await db.Database.SqlQuery<SupplierReturnLineDetailRow>($"""
            SELECT pri.id AS "Id", pri.batch_id AS "BatchId", b.batch_number AS "BatchNumber",
                   b.medicine_id AS "ProductId", m.name_en AS "ProductName", m.sku AS "Sku",
                   pri.quantity AS "Quantity", pri.credit_amount AS "Credit"
            FROM purchase_return_items pri
            JOIN batches b ON b.id = pri.batch_id
            JOIN medicines m ON m.id = b.medicine_id
            WHERE pri.purchase_return_id = {id}
            ORDER BY m.name_en, b.batch_number
            """).ToListAsync(cancellationToken);

        return Ok(new { header, lines });
    }
}

public sealed record SupplierReturnHeaderRow(Guid Id, string Number, string ReturnType, Guid SupplierId,
    string SupplierName, DateOnly ReturnDate, string Status, string? Reason, decimal TotalCredit);

public sealed record SupplierReturnLineDetailRow(Guid Id, Guid BatchId, string BatchNumber, Guid ProductId,
    string ProductName, string Sku, decimal Quantity, decimal Credit);
