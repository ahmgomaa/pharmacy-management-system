using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The return screen's adapter: the database takes the return in process, the server still does while it
/// exists, and a refusal from the database is reported as itself rather than retried over HTTP - a refund
/// posted twice is money out of the drawer twice.
/// </summary>
public sealed class SalesReturnGateway(
    IApiClient apiClient,
    Func<ISalesReturnWriteRepository>? repositoryFactory,
    SessionContext session,
    Func<Pharmacy.Infrastructure.Persistence.PmsDbContext>? contextFactory = null)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// The sale behind a receipt number, read from the terminal's own database. The screen used to ask the
    /// server for this, so on an installed machine the pharmacist typed a receipt number and got nothing back
    /// in front of the customer - the return screen could not even find the sale it was returning.
    /// </summary>
    public async Task<ApiResult<SaleDetailDto>> FindSaleAsync(string receipt, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            return await FindSaleOverHttpAsync(receipt, cancellationToken);
        }

        try
        {
            await using var db = contextFactory();
            var sale = await db.Database.SqlQuery<SaleRow>($"""
                SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                       s.total_amount AS "TotalAmount", s.payment_status AS "PaymentStatus", s.status AS "Status"
                FROM sales s
                WHERE s.branch_id = {branchId} AND s.invoice_number = {receipt.Trim()}
                ORDER BY s.sale_date DESC
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (sale is null)
            {
                return ApiResult<SaleDetailDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No sale matches that receipt number at this branch.", null), 404);
            }

            var lines = await db.Database.SqlQuery<SaleDetailLineDto>($"""
                SELECT si.id AS "Id", si.medicine_id AS "ProductId", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                       si.quantity AS "Units", si.unit_price AS "UnitPrice", si.tax_amount AS "TaxAmount",
                       si.line_total AS "LineTotal"
                FROM sale_items si
                JOIN medicines m ON m.id = si.medicine_id
                WHERE si.sale_id = {sale.Id}
                ORDER BY m.name_en
                """).ToListAsync(cancellationToken);

            var tenders = await db.Database.SqlQuery<string>($"""
                SELECT payment_method AS "Value" FROM sale_payments
                WHERE sale_id = {sale.Id}
                ORDER BY amount DESC
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<SaleDetailDto>.Ok(new SaleDetailDto(sale.Id, sale.InvoiceNumber, sale.SaleDate,
                sale.TotalAmount, sale.PaymentStatus, sale.Status, lines, tenders), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.Message;
            return await FindSaleOverHttpAsync(receipt, cancellationToken);
        }
    }

    private async Task<ApiResult<SaleDetailDto>> FindSaleOverHttpAsync(string receipt, CancellationToken cancellationToken)
    {
        var found = await apiClient.FindSalesAsync(receipt, cancellationToken);
        if (!found.IsSuccess || found.Value is null || found.Value.Count == 0)
        {
            return ApiResult<SaleDetailDto>.Fail(
                found.Error ?? new ApiErrorBody("NOT_FOUND", "No sale matches that receipt number.", null), 404);
        }

        return await apiClient.GetSaleAsync(found.Value[0].Id, cancellationToken);
    }

    private sealed record SaleRow(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
        string PaymentStatus, string Status);

    /// <summary>Whether the database answered the first time this gateway asked.</summary>
    private bool? _databaseAnswered;

    public async Task<ApiResult<ReturnResultDto>> CreateAsync(Guid saleId, string reason, string refundMethod,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken, DateOnly? returnDate = null)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return await apiClient.CreateSalesReturnAsync(saleId, reason, refundMethod, lines, cancellationToken);
        }

        try
        {
            var repository = repositoryFactory();
            _databaseAnswered ??= await repository.CanReadAsync(cancellationToken);
            if (_databaseAnswered is false)
            {
                UnavailableReason = "the database did not answer";
                return await apiClient.CreateSalesReturnAsync(saleId, reason, refundMethod, lines, cancellationToken);
            }

            var result = await repository.CreateAsync(new SalesReturnWriteRequest(branchId, userId, saleId, reason,
                refundMethod,
                lines.Select(line => new SalesReturnWriteLine(line.SaleLineId, line.Quantity, line.Restockable))
                    .ToList(), returnDate, AllowElectronicTenders: true), cancellationToken);

            if (!result.Success)
            {
                return ApiResult<ReturnResultDto>.Fail(
                    new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
            }

            UnavailableReason = null;
            return ApiResult<ReturnResultDto>.Ok(
                new ReturnResultDto(result.ReturnId, result.Status, result.TotalRefund,
                    result.Lines.Select(line => new ReturnLineResultDto(line.SaleLineId, line.Quantity, line.Refund,
                        line.Restockable)).ToList(), result.RefundMethod), 200);
        }
        catch (Exception exception)
        {
            _databaseAnswered = false;
            // The database was reachable and the write failed on it: that is a refusal, not a reason to try
            // the server and post the refund a second time.
            UnavailableReason = exception.Message;
            return ApiResult<ReturnResultDto>.Fail(
                new ApiErrorBody("RETURN_FAILED", exception.Message, null), 500);
        }
    }
}
