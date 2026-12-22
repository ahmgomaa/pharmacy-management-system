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
public sealed class SalesController(PmsDbContext db, ICurrentRequestContext requestContext,
    ISaleWriteRepository saleWriter) : ControllerBase
{
    [HttpPost("/sales")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Create([FromBody] SaleRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var branchId = requestContext.BranchId.Value;
        var result = await saleWriter.CreateAsync(new SaleWriteRequest(
            request.ShiftId, branchId, requestContext.UserId.Value,
            request.Lines.Select(line => new SaleWriteLine(line.BatchId, line.Units, line.UnitId)).ToList(),
            request.Payments.Select(payment =>
                new SaleWritePayment(payment.Method, payment.Amount, payment.TenderedAmount, payment.ChangeAmount)).ToList(),
            SaleId: request.SaleId,
            PrescriptionId: request.PrescriptionId,
            DiscountPercent: request.DiscountPercent,
            CustomerId: request.CustomerId), cancellationToken);

        if (!result.Success)
        {
            return this.ProblemWithCode(result.FailureStatusCode, result.ErrorCode ?? "INVALID_REQUEST",
                result.ErrorMessage ?? "The sale was refused.");
        }

        var detail = await LoadAsync(result.SaleId, branchId, cancellationToken);
        return detail is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "The saved sale could not be read back.")
            : CreatedAtAction(nameof(Get), new { id = result.SaleId }, detail);
    }

    [HttpGet("/sales")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> List(
        [FromQuery] string? receiptNo = null,
        [FromQuery] Guid? posId = null,
        [FromQuery] Guid? customerId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (page - 1) * pageSize;
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<SaleRow>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                   s.subtotal AS "Subtotal", s.discount_percent AS "DiscountPercent",
                   s.discount_amount AS "DiscountAmount",
                   s.total_amount AS "TotalAmount", s.payment_status AS "PaymentStatus", s.status AS "Status",
                   s.cash_session_id AS "ShiftId", s.register_id AS "RegisterId"
            FROM sales s
            WHERE s.branch_id = {branchId}
              -- A null receipt number used to compare NULL = '' and match nothing, so asking for a branch's
              -- sales with no receipt returned an empty list rather than the sales. Both null and empty mean
              -- "no filter", which is what every caller without a receipt in hand actually wants.
              AND (CAST({receiptNo} AS text) IS NULL OR {receiptNo} = '' OR s.invoice_number = {receiptNo})
              AND (CAST({posId} AS uuid) IS NULL OR s.register_id = CAST({posId} AS uuid))
              AND (CAST({customerId} AS uuid) IS NULL OR s.customer_id = CAST({customerId} AS uuid))
            ORDER BY s.sale_date DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM sales s
            WHERE s.branch_id = {branchId}
              AND (CAST({receiptNo} AS text) IS NULL OR {receiptNo} = '' OR s.invoice_number = {receiptNo})
              AND (CAST({posId} AS uuid) IS NULL OR s.register_id = CAST({posId} AS uuid))
              AND (CAST({customerId} AS uuid) IS NULL OR s.customer_id = CAST({customerId} AS uuid))
            """).SingleAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = total });
    }

    [HttpGet("/sales/{id:guid}")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var sale = await LoadAsync(id, requestContext.BranchId.Value, cancellationToken);
        return sale is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No sale exists with this identifier.")
            : Ok(sale);
    }

    private async Task<SaleDetail?> LoadAsync(Guid id, Guid branchId, CancellationToken cancellationToken)
    {
        var sale = await db.Database.SqlQuery<SaleRow>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                   s.subtotal AS "Subtotal", s.discount_percent AS "DiscountPercent",
                   s.discount_amount AS "DiscountAmount",
                   s.total_amount AS "TotalAmount", s.payment_status AS "PaymentStatus", s.status AS "Status",
                   s.cash_session_id AS "ShiftId", s.register_id AS "RegisterId"
            FROM sales s WHERE s.id = {id} AND s.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            return null;
        }

        var lines = await db.Database.SqlQuery<SaleLineRow>($"""
            SELECT si.id AS "Id", si.medicine_id AS "ProductId", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   si.quantity AS "Units", si.unit_price AS "UnitPrice", si.tax_amount AS "TaxAmount",
                   si.line_total AS "LineTotal"
            FROM sale_items si
            JOIN medicines m ON m.id = si.medicine_id
            WHERE si.sale_id = {id}
            ORDER BY si.line_total DESC
            """).ToListAsync(cancellationToken);

        return new SaleDetail(sale.Id, sale.InvoiceNumber, sale.SaleDate, sale.Subtotal, sale.DiscountPercent,
            sale.DiscountAmount, sale.TotalAmount, sale.PaymentStatus, sale.Status, sale.ShiftId, sale.RegisterId, lines);
    }
}

public sealed record SaleRequest(
    Guid? SaleId,
    Guid ShiftId,
    IReadOnlyList<SaleLineRequest> Lines,
    IReadOnlyList<SalePaymentRequest> Payments,
    Guid? PrescriptionId = null,
    decimal? DiscountPercent = null,
    Guid? CustomerId = null);

public sealed record SaleLineRequest(Guid BatchId, decimal Units, string? Gtin = null, string? Serial = null,
    Guid? UnitId = null);

public sealed record SalePaymentRequest(string Method, decimal Amount, decimal? TenderedAmount = null,
    decimal? ChangeAmount = null);

public sealed record SaleRow(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal Subtotal,
    decimal DiscountPercent, decimal DiscountAmount, decimal TotalAmount,
    string PaymentStatus, string Status, Guid ShiftId, Guid RegisterId);

public sealed record SaleLineRow(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units,
    decimal UnitPrice, decimal TaxAmount, decimal LineTotal);

public sealed record SaleDetail(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal Subtotal,
    decimal DiscountPercent, decimal DiscountAmount, decimal TotalAmount,
    string PaymentStatus, string Status, Guid ShiftId, Guid RegisterId, IReadOnlyList<SaleLineRow> Lines);
