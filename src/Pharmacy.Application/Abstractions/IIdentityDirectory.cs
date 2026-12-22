using Pharmacy.Domain.Modules.Identity;

namespace Pharmacy.Application.Abstractions;

public interface IIdentityDirectory
{
    Task<User?> FindByUsernameAsync(string username, CancellationToken cancellationToken);
    Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetRoleNamesAsync(Guid userId, CancellationToken cancellationToken);
    Task<Guid?> GetDefaultBranchIdAsync(Guid userId, CancellationToken cancellationToken);
    Task<bool> HasBranchAccessAsync(Guid userId, Guid branchId, CancellationToken cancellationToken);
    Task CreateSessionAsync(UserSession session, CancellationToken cancellationToken);
    Task RecordLoginEventAsync(string username, Guid? userId, string result, string? reason, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
