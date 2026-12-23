using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The purchase invoice list and its editor, against the terminal's own database. There is no server in the
/// finished program, so this is the whole path: the list, the invoice the editor opens, and the save that asks
/// the database whether this account may change a posted invoice.
/// </summary>
public sealed class PurchaseInvoiceGateway(Func<IPurchaseInvoiceRepository>? repositoryFactory,
    SessionContext? session = null)
{
    public string? UnavailableReason { get; private set; }

    public Guid? BranchId => session?.BranchId;

    public async Task<ApiResult<IReadOnlyList<PurchaseInvoiceSummary>>> ListAsync(string? term,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session?.BranchId is not { } branchId)
        {
            return ApiResult<IReadOnlyList<PurchaseInvoiceSummary>>.Fail(
                new ApiErrorBody("NO_DATABASE", "This terminal has no database configured.", null), 500);
        }

        try
        {
            return ApiResult<IReadOnlyList<PurchaseInvoiceSummary>>.Ok(
                await repositoryFactory().ListAsync(branchId, term, 200, cancellationToken), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return ApiResult<IReadOnlyList<PurchaseInvoiceSummary>>.Fail(
                new ApiErrorBody("DATABASE_ERROR", UnavailableReason, null), 503);
        }
    }

    public async Task<ApiResult<PurchaseInvoiceDetail>> GetAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session?.BranchId is not { } branchId)
        {
            return ApiResult<PurchaseInvoiceDetail>.Fail(
                new ApiErrorBody("NO_DATABASE", "This terminal has no database configured.", null), 500);
        }

        try
        {
            var invoice = await repositoryFactory().GetAsync(invoiceId, branchId, cancellationToken);
            return invoice is null
                ? ApiResult<PurchaseInvoiceDetail>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No purchase invoice exists with this identifier.", null), 404)
                : ApiResult<PurchaseInvoiceDetail>.Ok(invoice, 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return ApiResult<PurchaseInvoiceDetail>.Fail(
                new ApiErrorBody("DATABASE_ERROR", UnavailableReason, null), 503);
        }
    }

    public async Task<ApiResult<PurchaseInvoiceDetail>> SaveAsync(PurchaseInvoiceEdit edit,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session?.UserId is not { } userId)
        {
            return ApiResult<PurchaseInvoiceDetail>.Fail(
                new ApiErrorBody("NOT_SIGNED_IN", "Nobody is signed in, so nothing can be changed.", null), 401);
        }

        try
        {
            var result = await repositoryFactory().UpdateAsync(edit, userId, cancellationToken);
            return result.Success && result.Invoice is not null
                ? ApiResult<PurchaseInvoiceDetail>.Ok(result.Invoice, result.StatusCode)
                : ApiResult<PurchaseInvoiceDetail>.Fail(
                    new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return ApiResult<PurchaseInvoiceDetail>.Fail(
                new ApiErrorBody("DATABASE_ERROR", UnavailableReason, null), 503);
        }
    }
}
