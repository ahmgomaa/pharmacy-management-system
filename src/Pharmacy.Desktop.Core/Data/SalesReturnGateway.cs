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
    SessionContext session)
{
    public string? UnavailableReason { get; private set; }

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
