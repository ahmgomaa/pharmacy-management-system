using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Contracts.V1.Users;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers.V1;

[ApiController]
[Route("api/v1/roles")]
[Authorize]
[RequirePermission("users.manage")]
public sealed class RolesController(PmsDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken);
        var grants = await (from rp in db.RolePermissions
                            join p in db.Permissions on rp.PermissionId equals p.Id
                            select new { rp.RoleId, p.Code })
            .ToListAsync(cancellationToken);

        var permissions = await db.Permissions.AsNoTracking()
            .OrderBy(x => x.Module).ThenBy(x => x.Code)
            .Select(x => new PermissionDto(x.Id, x.Code, x.Module, x.Description))
            .ToListAsync(cancellationToken);

        var result = roles.Select(r => new RoleDto(
            r.Id,
            r.Name,
            r.Description,
            r.IsReadOnly,
            grants.Where(g => g.RoleId == r.Id).Select(g => g.Code).OrderBy(x => x).ToList())).ToList();

        return Ok(new { roles = result, permissions });
    }
}
