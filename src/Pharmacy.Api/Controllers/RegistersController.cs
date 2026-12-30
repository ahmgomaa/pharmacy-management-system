using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// The registers of a branch: the tills a pharmacy sells from. The design document puts them on the
/// administration screen beside users, printers and backup, and every one of them carries the drawer its
/// shift is opened against. The routes here are what that screen calls when a terminal talks to a server;
/// a terminal with its own database writes the same rows through the same repository.
/// </summary>
[ApiController]
[Authorize]
public sealed class RegistersController(IRegisterRepository registers, ICurrentRequestContext requestContext)
    : ControllerBase
{
    [HttpGet("/registers")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var items = await registers.ListAsync(requestContext.BranchId.Value, cancellationToken);
        return Ok(new { items, totalCount = items.Count });
    }

    [HttpGet("/registers/{id:guid}")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var register = await registers.GetAsync(requestContext.BranchId.Value, id, cancellationToken);
        return register is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No register exists with this identifier.")
            : Ok(register);
    }

    [HttpPost("/registers")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> Create([FromBody] RegisterWriteRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var result = await registers.CreateAsync(requestContext.BranchId.Value, request.RegisterCode,
            request.RegisterName, cancellationToken);

        return result.Success && result.Register is not null
            ? CreatedAtAction(nameof(Get), new { id = result.Register.Id }, result.Register)
            : Failure(result);
    }

    [HttpPut("/registers/{id:guid}")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> Update(Guid id, [FromBody] RegisterUpdateRequest request,
        CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var existing = await registers.GetAsync(requestContext.BranchId.Value, id, cancellationToken);
        if (existing is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No register exists with this identifier.");
        }

        var result = await registers.UpdateAsync(requestContext.BranchId.Value, id,
            request.RegisterName ?? existing.RegisterName, request.IsActive ?? existing.IsActive,
            request.RowVersion, cancellationToken);

        return result.Success && result.Register is not null ? Ok(result.Register) : Failure(result);
    }

    private IActionResult Failure(RegisterWriteResult result) =>
        this.ProblemWithCode(result.StatusCode,
            result.ErrorCode ?? "INVALID_REQUEST",
            result.ErrorMessage ?? "The register could not be saved.");
}

public sealed record RegisterWriteRequest(string RegisterCode, string RegisterName);

public sealed record RegisterUpdateRequest(string? RegisterName = null, bool? IsActive = null, int? RowVersion = null);
