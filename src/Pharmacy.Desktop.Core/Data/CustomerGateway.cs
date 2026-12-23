using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Receivables;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The customers screen's writes. In process when the terminal has a database of its own; a terminal without
/// one is refused rather than posting to a server, for the same reason the till refuses a sale it cannot write:
/// a customer saved on a server this shop cannot read is a customer the till will not find at the counter.
/// </summary>
public sealed class CustomerGateway(
    IApiClient apiClient,
    Func<ICustomerWriteRepository>? writeRepositoryFactory,
    SessionContext session)
{
    /// <summary>Creates or updates a customer, and answers with the row as it now stands.</summary>
    public async Task<ApiResult<CustomerDto>> SaveAsync(CustomerWrite write, CancellationToken cancellationToken)
    {
        if (writeRepositoryFactory is null || session.UserId is not { } userId)
        {
            return NoDatabase<CustomerDto>();
        }

        var repository = writeRepositoryFactory();
        var result = await repository.SaveAsync(
            new CustomerSaveRequest(write.Id, write.CustomerCode, write.FullName, write.Phone, write.Address,
                write.CreditLimit, write.IsActive, write.RowVersion),
            userId, cancellationToken);

        if (!result.Success || result.Customer is not { } saved)
        {
            return ApiResult<CustomerDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
        }

        return ApiResult<CustomerDto>.Ok(
            new CustomerDto(saved.Id, saved.CustomerCode, saved.FullName, saved.Phone, saved.Address,
                saved.CreditLimit, saved.IsActive, saved.RowVersion, saved.IsBlacklisted),
            result.StatusCode == 0 ? 200 : result.StatusCode);
    }

    /// <summary>Takes a payment against what the customer owes, and answers with the receipt.</summary>
    public async Task<ApiResult<CustomerPaymentResultDto>> TakePaymentAsync(Guid customerId, decimal amount,
        string method, CancellationToken cancellationToken, Guid? requestId = null)
    {
        if (writeRepositoryFactory is null || session.UserId is not { } userId || session.BranchId is not { } branchId)
        {
            return NoDatabase<CustomerPaymentResultDto>();
        }

        var repository = writeRepositoryFactory();
        var result = await repository.TakePaymentAsync(
            new CustomerReceiptRequest(customerId, amount, method, branchId, userId, RequestId: requestId),
            cancellationToken);

        if (!result.Success)
        {
            return ApiResult<CustomerPaymentResultDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
        }

        return ApiResult<CustomerPaymentResultDto>.Ok(
            new CustomerPaymentResultDto(result.PaymentId, result.PaymentNumber, result.CustomerId,
                result.CustomerName, result.Amount, result.Method, result.BalanceBefore, result.BalanceAfter,
                result.ShiftId),
            200);
    }

    /// <summary>Reads that the terminal already answers in process; here so the screen keeps one entry point.</summary>
    public bool HasOwnDatabase => writeRepositoryFactory is not null;

    private static ApiResult<T> NoDatabase<T>() =>
        ApiResult<T>.Fail(
            new ApiErrorBody("NO_DATABASE",
                "This terminal has no database of its own, so nothing was written. Nothing was saved.",
                null), 503);
}
