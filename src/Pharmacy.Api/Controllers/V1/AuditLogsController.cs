using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.Common;
using Pharmacy.Contracts.V1.Audit;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers.V1;

[ApiController]
[Route("api/v1/audit-logs")]
[Authorize]
[RequirePermission("audit.view")]
public sealed class AuditLogsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? entityName = null,
        [FromQuery] string? action = null,
        [FromQuery] Guid? userId = null,
        [FromQuery] string? result = null,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return BadRequest(ApiError.For("BRANCH_REQUIRED", "A branch is required to read its audit log."));
        }

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        // The audit log is branch-scoped like the data it audits: a branch administrator reads
        // their own branch's trail, not every branch's.
        var branchId = requestContext.BranchId.Value;
        var query = db.AuditLogs.AsNoTracking().Where(x => x.BranchId == branchId).AsQueryable();

        if (!string.IsNullOrWhiteSpace(entityName))
            query = query.Where(x => x.EntityName == entityName);
        if (!string.IsNullOrWhiteSpace(action))
            query = query.Where(x => x.Action == action);
        if (userId is not null)
            query = query.Where(x => x.UserId == userId.Value);
        if (!string.IsNullOrWhiteSpace(result))
            query = query.Where(x => x.Result == result);
        if (from is not null)
            query = query.Where(x => x.CreatedAt >= from.Value);
        if (to is not null)
            query = query.Where(x => x.CreatedAt <= to.Value);

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(x => x.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new AuditLogDto(
                x.Id,
                x.BranchId,
                x.UserId,
                x.Action,
                x.EntityName,
                x.EntityId,
                x.OldValuesJson,
                x.NewValuesJson,
                x.Result,
                x.SessionId,
                x.ApproverId,
                x.ApprovalRequestId,
                x.Workstation,
                x.IpAddress,
                x.CreatedAt))
            .ToListAsync(cancellationToken);

        return Ok(new PagedResult<AuditLogDto>(items, page, pageSize, total));
    }
}
