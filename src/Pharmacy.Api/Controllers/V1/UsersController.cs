using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.Common;
using Pharmacy.Contracts.V1.Users;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers.V1;

[ApiController]
[Route("api/v1/users")]
[Authorize]
[RequirePermission("users.manage")]
public sealed class UsersController(
    PmsDbContext db,
    IPasswordHasher passwordHasher,
    IAuditWriter auditWriter,
    ICurrentRequestContext requestContext,
    IClock clock) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? q = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        var query = db.Users.AsNoTracking().Where(x => x.DeletedAt == null);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(x => EF.Functions.ILike(x.Username, $"%{term}%") || EF.Functions.ILike(x.FullName, $"%{term}%"));
        }

        if (isActive is not null)
        {
            query = query.Where(x => x.IsActive == isActive.Value);
        }

        var total = await query.CountAsync(cancellationToken);
        var users = await query
            .OrderBy(x => x.Username)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var userIds = users.Select(x => x.Id).ToList();
        var rolesByUser = await (from ur in db.UserRoles
                                 join r in db.Roles on ur.RoleId equals r.Id
                                 where userIds.Contains(ur.UserId)
                                 select new { ur.UserId, r.Name })
            .ToListAsync(cancellationToken);
        var branchesByUser = await db.BranchUsers
            .Where(x => userIds.Contains(x.UserId))
            .Select(x => new { x.UserId, x.BranchId })
            .ToListAsync(cancellationToken);

        var items = users.Select(u => new UserSummaryDto(
            u.Id,
            u.Username,
            u.FullName,
            u.Phone,
            u.LicenseNumber,
            u.IsActive,
            u.MustChangePassword,
            u.LockedUntil,
            u.LastLoginAt,
            u.RowVersion,
            rolesByUser.Where(x => x.UserId == u.Id).Select(x => x.Name).OrderBy(x => x).ToList(),
            branchesByUser.Where(x => x.UserId == u.Id).Select(x => x.BranchId).ToList())).ToList();

        return Ok(new PagedResult<UserSummaryDto>(items, page, pageSize, total));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return NotFound(ApiError.For("USER_NOT_FOUND", "User not found."));
        }

        return Ok(await BuildSummaryAsync(user, cancellationToken));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.FullName))
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED", "Username and fullName are required."));
        }

        if (string.IsNullOrWhiteSpace(request.TemporaryPassword) || request.TemporaryPassword.Length < AuthController.MinPasswordLength)
        {
            return BadRequest(ApiError.For("WEAK_PASSWORD", $"Temporary password must be at least {AuthController.MinPasswordLength} characters."));
        }

        var username = request.Username.Trim();
        if (await db.Users.AnyAsync(x => x.Username == username, cancellationToken))
        {
            return Conflict(ApiError.For("USERNAME_EXISTS", $"Username '{username}' is already taken."));
        }

        var now = clock.UtcNow;
        var user = new User
        {
            Username = username,
            FullName = request.FullName.Trim(),
            Phone = request.Phone?.Trim(),
            LicenseNumber = request.LicenseNumber?.Trim(),
            PasswordHash = passwordHasher.Hash(request.TemporaryPassword),
            IsActive = true,
            MustChangePassword = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);

        foreach (var roleId in request.RoleIds.Distinct())
        {
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = roleId, AssignedBy = requestContext.UserId, AssignedAt = now });
        }

        var distinctBranches = request.BranchIds.Distinct().ToList();
        if (distinctBranches.Count == 0 && requestContext.BranchId is not null)
        {
            distinctBranches.Add(requestContext.BranchId.Value);
        }

        var defaultBranchId = request.DefaultBranchId ?? distinctBranches.FirstOrDefault();
        foreach (var branchId in distinctBranches)
        {
            db.BranchUsers.Add(new BranchUser
            {
                UserId = user.Id,
                BranchId = branchId,
                IsDefault = branchId == defaultBranchId,
                CreatedAt = now
            });
        }

        await auditWriter.WriteAsync(
            "USER_CREATED",
            "users",
            user.Id,
            newValues: new { user.Username, user.FullName, roleIds = request.RoleIds, branchIds = distinctBranches },
            cancellationToken: cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        var dto = await BuildSummaryAsync(user, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = user.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateUserRequest request, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return NotFound(ApiError.For("USER_NOT_FOUND", "User not found."));
        }

        if (user.RowVersion != request.RowVersion)
        {
            var current = await BuildSummaryAsync(user, cancellationToken);
            return Conflict(ConflictResponse<UserSummaryDto>.RowVersion(user.RowVersion, current));
        }

        var oldValues = new { user.FullName, user.Phone, user.LicenseNumber, user.IsActive };
        var wasActive = user.IsActive;
        var now = clock.UtcNow;

        user.FullName = request.FullName.Trim();
        user.Phone = request.Phone?.Trim();
        user.LicenseNumber = request.LicenseNumber?.Trim();
        user.IsActive = request.IsActive;
        user.RowVersion++;
        user.UpdatedAt = now;

        // Replace role assignments
        var existingRoles = await db.UserRoles.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken);
        db.UserRoles.RemoveRange(existingRoles);
        foreach (var roleId in request.RoleIds.Distinct())
        {
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = roleId, AssignedBy = requestContext.UserId, AssignedAt = now });
        }

        // Replace branch assignments
        var existingBranches = await db.BranchUsers.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken);
        db.BranchUsers.RemoveRange(existingBranches);
        var distinctBranches = request.BranchIds.Distinct().ToList();
        var defaultBranchId = request.DefaultBranchId ?? distinctBranches.FirstOrDefault();
        foreach (var branchId in distinctBranches)
        {
            db.BranchUsers.Add(new BranchUser
            {
                UserId = user.Id,
                BranchId = branchId,
                IsDefault = branchId == defaultBranchId,
                CreatedAt = now
            });
        }

        // Immediate revocation on disable (§5.1)
        var revokedSessions = 0;
        if (wasActive && !user.IsActive)
        {
            var activeSessions = await db.UserSessions
                .Where(x => x.UserId == user.Id && x.RevokedAt == null)
                .ToListAsync(cancellationToken);

            foreach (var session in activeSessions)
            {
                session.RevokedAt = now;
                session.RevokedReason = "Account disabled by administrator";
            }

            revokedSessions = activeSessions.Count;
        }

        await auditWriter.WriteAsync(
            wasActive && !user.IsActive ? "USER_DISABLED" : "USER_UPDATED",
            "users",
            user.Id,
            oldValues: oldValues,
            newValues: new { user.FullName, user.Phone, user.LicenseNumber, user.IsActive, revokedSessions },
            cancellationToken: cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        return Ok(await BuildSummaryAsync(user, cancellationToken));
    }

    [HttpPost("{id:guid}/reset-password")]
    public async Task<IActionResult> ResetPassword(Guid id, [FromBody] ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.TemporaryPassword) || request.TemporaryPassword.Length < AuthController.MinPasswordLength)
        {
            return BadRequest(ApiError.For("WEAK_PASSWORD", $"Temporary password must be at least {AuthController.MinPasswordLength} characters."));
        }

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return NotFound(ApiError.For("USER_NOT_FOUND", "User not found."));
        }

        var now = clock.UtcNow;
        user.PasswordHash = passwordHasher.Hash(request.TemporaryPassword);
        user.MustChangePassword = true;
        user.FailedLoginCount = 0;
        user.LockedUntil = null;
        user.RowVersion++;
        user.UpdatedAt = now;

        var activeSessions = await db.UserSessions
            .Where(x => x.UserId == user.Id && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var session in activeSessions)
        {
            session.RevokedAt = now;
            session.RevokedReason = "Password reset by administrator";
        }

        await auditWriter.WriteAsync(
            "PASSWORD_RESET",
            "users",
            user.Id,
            newValues: new { revokedSessions = activeSessions.Count },
            cancellationToken: cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task<UserSummaryDto> BuildSummaryAsync(User user, CancellationToken cancellationToken)
    {
        var roles = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           where ur.UserId == user.Id
                           orderby r.Name
                           select r.Name)
            .ToListAsync(cancellationToken);

        var branchIds = await db.BranchUsers
            .Where(x => x.UserId == user.Id)
            .Select(x => x.BranchId)
            .ToListAsync(cancellationToken);

        return new UserSummaryDto(
            user.Id,
            user.Username,
            user.FullName,
            user.Phone,
            user.LicenseNumber,
            user.IsActive,
            user.MustChangePassword,
            user.LockedUntil,
            user.LastLoginAt,
            user.RowVersion,
            roles,
            branchIds);
    }
}
