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

        var roleIds = request.RoleIds.Distinct().ToList();
        var branchIds = request.BranchIds.Distinct().ToList();
        if (branchIds.Count == 0 && requestContext.BranchId is not null)
        {
            branchIds.Add(requestContext.BranchId.Value);
        }

        var defaultBranchId = request.DefaultBranchId ?? (branchIds.Count > 0 ? branchIds[0] : (Guid?)null);
        if (defaultBranchId is not null && !branchIds.Contains(defaultBranchId.Value))
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED",
                "The default branch has to be one of the user's branches."));
        }

        // A role or branch that does not exist used to fail the second save with a foreign-key 500,
        // after the user row was already committed: an account with no roles and no branch.
        if (await db.Roles.CountAsync(role => roleIds.Contains(role.Id), cancellationToken) != roleIds.Count)
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED", "One or more roles do not exist."));
        }

        if (await db.Branches.CountAsync(branch => branchIds.Contains(branch.Id), cancellationToken) != branchIds.Count)
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED", "One or more branches do not exist."));
        }

        if (await EscalationAsync(roleIds, cancellationToken) is { } escalation)
        {
            return escalation;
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

        // One transaction around both saves: the user, its roles, its branches and its audit row land
        // together or not at all, so a bad role cannot leave an account with no roles behind.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);

        foreach (var roleId in roleIds)
        {
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = roleId, AssignedBy = requestContext.UserId, AssignedAt = now });
        }

        foreach (var branchId in branchIds)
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
            newValues: new { user.Username, user.FullName, roleIds, branchIds },
            cancellationToken: cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var dto = await BuildSummaryAsync(user, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = user.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateUserRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED", "A full name is required."));
        }

        var roleIds = request.RoleIds.Distinct().ToList();
        var branchIds = request.BranchIds.Distinct().ToList();
        var defaultBranchId = request.DefaultBranchId ?? (branchIds.Count > 0 ? branchIds[0] : (Guid?)null);
        if (defaultBranchId is not null && !branchIds.Contains(defaultBranchId.Value))
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED",
                "The default branch has to be one of the user's branches."));
        }

        if (await db.Roles.CountAsync(role => roleIds.Contains(role.Id), cancellationToken) != roleIds.Count)
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED", "One or more roles do not exist."));
        }

        if (await db.Branches.CountAsync(branch => branchIds.Contains(branch.Id), cancellationToken) != branchIds.Count)
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED", "One or more branches do not exist."));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The administrator set is the resource a demotion touches. Locking those rows means two
        // concurrent demotions cannot each count the other admin and leave the system with none.
        var adminRoleId = await db.Roles.Where(role => role.Name == SystemAdministratorRole)
            .Select(role => role.Id).FirstOrDefaultAsync(cancellationToken);
        if (adminRoleId != Guid.Empty)
        {
            await db.Database.SqlQuery<Guid>($"""
                SELECT u.id AS "Value" FROM users u
                WHERE u.id IN (SELECT ur.user_id FROM user_roles ur WHERE ur.role_id = {adminRoleId})
                  AND u.is_active AND u.deleted_at IS NULL
                FOR UPDATE
                """).ToListAsync(cancellationToken);
        }

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return NotFound(ApiError.For("USER_NOT_FOUND", "User not found."));
        }

        if (user.RowVersion != request.RowVersion)
        {
            await transaction.RollbackAsync(cancellationToken);
            var current = await BuildSummaryAsync(user, cancellationToken);
            return Conflict(ConflictResponse<UserSummaryDto>.RowVersion(user.RowVersion, current));
        }

        var existingRoles = await db.UserRoles.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken);
        var existingBranches = await db.BranchUsers.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken);
        var existingRoleIds = existingRoles.Select(x => x.RoleId).ToList();
        var existingBranchIds = existingBranches.Select(x => x.BranchId).ToList();

        // The caller cannot change a user who holds more than the caller does, and cannot hand out a
        // role with permissions the caller lacks: that is how a user manager became an administrator.
        if (await EscalationAsync(existingRoleIds, cancellationToken) is { } onTarget)
        {
            await transaction.RollbackAsync(cancellationToken);
            return onTarget;
        }

        if (await EscalationAsync(roleIds, cancellationToken) is { } onRequest)
        {
            await transaction.RollbackAsync(cancellationToken);
            return onRequest;
        }

        if (adminRoleId != Guid.Empty && existingRoleIds.Contains(adminRoleId)
            && (!request.IsActive || !roleIds.Contains(adminRoleId)))
        {
            var otherAdmins = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value"
                FROM user_roles ur
                JOIN users u ON u.id = ur.user_id
                WHERE ur.role_id = {adminRoleId} AND ur.user_id <> {id}
                  AND u.is_active AND u.deleted_at IS NULL
                """).SingleAsync(cancellationToken);
            if (otherAdmins == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Conflict(ApiError.For("LAST_ADMIN",
                    "The last active system administrator cannot be disabled or demoted."));
            }
        }

        var oldValues = new
        {
            user.FullName, user.Phone, user.LicenseNumber, user.IsActive,
            roleIds = existingRoleIds, branchIds = existingBranchIds
        };
        var wasActive = user.IsActive;
        var now = clock.UtcNow;

        user.FullName = request.FullName.Trim();
        user.Phone = request.Phone?.Trim();
        user.LicenseNumber = request.LicenseNumber?.Trim();
        user.IsActive = request.IsActive;
        user.RowVersion++;
        user.UpdatedAt = now;

        // Replace role assignments
        db.UserRoles.RemoveRange(existingRoles);
        foreach (var roleId in roleIds)
        {
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = roleId, AssignedBy = requestContext.UserId, AssignedAt = now });
        }

        // Replace branch assignments
        db.BranchUsers.RemoveRange(existingBranches);
        foreach (var branchId in branchIds)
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
            newValues: new
            {
                user.FullName, user.Phone, user.LicenseNumber, user.IsActive,
                roleIds, branchIds, revokedSessions
            },
            cancellationToken: cancellationToken);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Conflict(ApiError.For("ROW_VERSION_CONFLICT", "The user changed since it was loaded."));
        }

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

        // A password reset is a way to become the user. You may only reset someone at or below you.
        var targetRoleIds = await db.UserRoles.Where(x => x.UserId == id).Select(x => x.RoleId)
            .ToListAsync(cancellationToken);
        if (await EscalationAsync(targetRoleIds, cancellationToken) is { } escalation)
        {
            return escalation;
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

    private const string SystemAdministratorRole = "System Administrator";

    /// <summary>
    /// Refuses a request that would grant - or act on - permissions the caller does not hold. Without
    /// it, anyone with users.manage could assign themselves the administrator role or reset the
    /// administrator's password.
    /// </summary>
    private async Task<IActionResult?> EscalationAsync(IReadOnlyCollection<Guid> roleIds,
        CancellationToken cancellationToken)
    {
        if (requestContext.UserId is not { } callerId)
        {
            return Unauthorized(ApiError.For("UNAUTHENTICATED", "Authentication is required."));
        }

        if (roleIds.Count == 0)
        {
            return null;
        }

        var mine = await (from ur in db.UserRoles
                          join rp in db.RolePermissions on ur.RoleId equals rp.RoleId
                          join p in db.Permissions on rp.PermissionId equals p.Id
                          where ur.UserId == callerId
                          select p.Code).Distinct().ToListAsync(cancellationToken);

        var wanted = await (from rp in db.RolePermissions
                            join p in db.Permissions on rp.PermissionId equals p.Id
                            where roleIds.Contains(rp.RoleId)
                            select p.Code).Distinct().ToListAsync(cancellationToken);

        var beyond = wanted.Except(mine, StringComparer.Ordinal).OrderBy(code => code).ToList();
        if (beyond.Count == 0)
        {
            return null;
        }

        return StatusCode(StatusCodes.Status403Forbidden, ApiError.For("FORBIDDEN",
            $"You cannot manage a user with permissions you do not hold: {string.Join(", ", beyond)}."));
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
