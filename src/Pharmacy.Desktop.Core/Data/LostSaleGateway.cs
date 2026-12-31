using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The till's lost-sale capture: this terminal's own database, and no second path. A terminal without one says
/// so instead of posting the demand to a server the shop cannot read, because a lost sale recorded somewhere
/// else is a buyer who never hears about it.
/// </summary>
public sealed class LostSaleGateway(Func<ILostSaleWriter>? writerFactory, SessionContext session)
{
    public async Task<ApiResult<Guid>> RecordAsync(string requestedName, decimal quantity,
        CancellationToken cancellationToken)
    {
        if (writerFactory is null || session.UserId is not { } userId || session.BranchId is not { } branchId)
        {
            return ApiResult<Guid>.Fail(new ApiErrorBody("NO_DATABASE",
                "This terminal has no database of its own, so the lost sale was not recorded. Nothing was written.",
                null), 503);
        }

        try
        {
            var result = await writerFactory().RecordAsync(
                new LostSaleWriteRequest(branchId, userId, requestedName, quantity), cancellationToken);

            return result.Success
                ? ApiResult<Guid>.Ok(result.LostSaleId, 201)
                : ApiResult<Guid>.Fail(
                    new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST",
                        result.ErrorMessage ?? "The lost sale was refused.", null), result.StatusCode);
        }
        catch (Exception exception)
        {
            return ApiResult<Guid>.Fail(new ApiErrorBody("LOST_SALE_WRITE_FAILED",
                "The lost sale could not be written to this terminal's database: "
                + exception.GetBaseException().Message, null), 500);
        }
    }
}
