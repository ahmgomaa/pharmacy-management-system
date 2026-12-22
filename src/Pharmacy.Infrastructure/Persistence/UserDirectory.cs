using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Modules.Identity;

namespace Pharmacy.Infrastructure.Persistence;

public sealed class UserDirectory(PmsDbContext db, IClock clock) : IIdentityDirectory
{
    public Task<User?> FindByUsernameAsync(string username, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(x => x.Username == username && x.DeletedAt == null, cancellationToken);

    public Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(x => x.Id == userId && x.DeletedAt == null, cancellationToken);

    public async Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, CancellationToken cancellationToken) =>
        await (from userRole in db.UserRoles
               join rolePermission in db.RolePermissions on userRole.RoleId equals rolePermission.RoleId
               join permission in db.Permissions on rolePermission.PermissionId equals permission.Id
               where userRole.UserId == userId
               select permission.Code)
            .Distinct()
            .OrderBy(code => code)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> GetRoleNamesAsync(Guid userId, CancellationToken cancellationToken) =>
        await (from userRole in db.UserRoles
               join role in db.Roles on userRole.RoleId equals role.Id
               where userRole.UserId == userId
               select role.Name)
            .Distinct()
            .OrderBy(name => name)
            .ToListAsync(cancellationToken);

    public async Task<Guid?> GetDefaultBranchIdAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.BranchUsers
            .Where(x => x.UserId == userId && x.IsDefault)
            .Select(x => (Guid?)x.BranchId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<bool> HasBranchAccessAsync(Guid userId, Guid branchId, CancellationToken cancellationToken) =>
        db.BranchUsers.AnyAsync(x => x.UserId == userId && x.BranchId == branchId, cancellationToken);

    public Task CreateSessionAsync(UserSession session, CancellationToken cancellationToken)
    {
        db.UserSessions.Add(session);
        return Task.CompletedTask;
    }

    public Task RecordLoginEventAsync(string username, Guid? userId, string result, string? reason, CancellationToken cancellationToken)
    {
        db.LoginEvents.Add(new LoginEvent
        {
            UserId = userId,
            UsernameAttempted = username,
            Result = result,
            Reason = reason,
            OccurredAt = clock.UtcNow
        });

        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
