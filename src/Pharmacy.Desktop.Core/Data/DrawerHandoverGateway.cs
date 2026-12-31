using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The shift screen's handover: this terminal's own database, and no server behind it. The expected cash is
/// read by the write itself, so what the screen previewed and what the row says can only differ if the drawer
/// moved in between - and then the row is the truth, because it is the one that was written.
/// </summary>
public sealed class DrawerHandoverGateway(Func<IDrawerHandoverWriter>? writerFactory, SessionContext session)
{
    public async Task<ApiResult<IReadOnlyList<HandoverUser>>> GetUsersAsync(CancellationToken cancellationToken)
    {
        if (writerFactory is null)
        {
            return ApiResult<IReadOnlyList<HandoverUser>>.Fail(new ApiErrorBody("NO_DATABASE",
                "This terminal has no database of its own, so there is nobody to hand the drawer to.", null), 503);
        }

        try
        {
            return ApiResult<IReadOnlyList<HandoverUser>>.Ok(
                await writerFactory().ListUsersAsync(cancellationToken), 200);
        }
        catch (Exception exception)
        {
            return ApiResult<IReadOnlyList<HandoverUser>>.Fail(new ApiErrorBody("DATABASE_ERROR",
                "The list of people could not be read from this terminal's database: "
                + exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<HandoverWriteResult>> RecordAsync(Guid shiftId, Guid incomingUserId,
        decimal countedAmount, string? notes, CancellationToken cancellationToken, Guid? requestId = null)
    {
        if (writerFactory is null || session.UserId is not { } userId || session.BranchId is not { } branchId)
        {
            return ApiResult<HandoverWriteResult>.Fail(new ApiErrorBody("NO_DATABASE",
                "This terminal has no database of its own, so the handover was not recorded. Nothing was written.",
                null), 503);
        }

        try
        {
            var result = await writerFactory().RecordAsync(
                new HandoverWriteRequest(shiftId, branchId, userId, incomingUserId, countedAmount, notes, requestId),
                cancellationToken);

            return result.Success
                ? ApiResult<HandoverWriteResult>.Ok(result, 201)
                : ApiResult<HandoverWriteResult>.Fail(
                    new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST",
                        result.ErrorMessage ?? "The handover was refused.", null), result.StatusCode);
        }
        catch (Exception exception)
        {
            return ApiResult<HandoverWriteResult>.Fail(new ApiErrorBody("HANDOVER_WRITE_FAILED",
                "The handover could not be written to this terminal's database: "
                + exception.GetBaseException().Message, null), 500);
        }
    }
}
