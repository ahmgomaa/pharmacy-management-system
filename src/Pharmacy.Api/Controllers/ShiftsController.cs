using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class ShiftsController(IShiftRepository shifts, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/shifts/open")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Open([FromBody] OpenShiftRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.OpeningAmount < 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The opening amount cannot be negative.");
        }

        var result = await shifts.OpenAsync(requestContext.BranchId.Value, requestContext.UserId.Value,
            request.RegisterId, request.OpeningAmount, cancellationToken);

        return result.Success && result.Shift is not null ? Ok(result.Shift) : Failure(result);
    }

    [HttpPost("/shifts/{id:guid}/close")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Close(Guid id, [FromBody] CloseShiftRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        // A shift belongs to one branch. Closing another branch's drawer from this terminal is exactly the
        // cross-branch write the audit proved, so a shift outside the caller's branch answers as if absent.
        var shift = await shifts.GetAsync(id, cancellationToken);
        if (shift is null || shift.BranchId != requestContext.BranchId.Value)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No shift exists with this identifier.");
        }

        if (request.ActualClosingAmount < 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The closing amount cannot be negative.");
        }

        var result = await shifts.CloseAsync(id, requestContext.UserId.Value, request.ActualClosingAmount,
            cancellationToken);

        return result.Success && result.Shift is not null ? Ok(result.Shift) : Failure(result);
    }

    [HttpGet("/shifts/current")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> Current([FromQuery] Guid? registerId, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var shift = await shifts.GetCurrentAsync(requestContext.BranchId.Value, registerId, cancellationToken);
        return shift is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NO_OPEN_SHIFT", "No shift is open for this register.")
            : Ok(shift);
    }

    private IActionResult Failure(ShiftWriteResult result) =>
        this.ProblemWithCode(result.StatusCode, result.ErrorCode ?? "INVALID_REQUEST",
            result.ErrorMessage ?? "The shift could not be written.");
}

public sealed record OpenShiftRequest(Guid? RegisterId = null, decimal OpeningAmount = 0);

public sealed record CloseShiftRequest(decimal ActualClosingAmount);
