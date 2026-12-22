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

    /// <summary>
    /// Counts one failed password attempt for the user and locks the account at the limit. It is one
    /// atomic statement on purpose: parallel attempts that each read the count and write it back
    /// overwrite each other, and a brute force gets more tries than the limit says.
    /// </summary>
    Task RegisterFailedLoginAsync(Guid userId, DateTimeOffset now, int maxAttempts, TimeSpan lockoutDuration,
        CancellationToken cancellationToken);

    /// <summary>Clears the failure count and the lockout after a successful password.</summary>
    Task RegisterSuccessfulLoginAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
