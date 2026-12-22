using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Modules.Identity;

namespace Pharmacy.UnitTests;

internal sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow => now;
}

internal sealed class FakeIdentityDirectory : IIdentityDirectory
{
    public User? User { get; set; }
    public List<string> Permissions { get; } = new();
    public List<string> RoleNames { get; } = new();
    public Guid? DefaultBranchId { get; set; }
    public HashSet<Guid> AllowedBranchIds { get; } = new();
    public List<UserSession> Sessions { get; } = new();
    public List<LoginEvent> Events { get; } = new();
    public int SaveCount { get; private set; }

    public Task<User?> FindByUsernameAsync(string username, CancellationToken cancellationToken) =>
        Task.FromResult(User is not null && User.Username == username ? User : null);

    public Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(User is not null && User.Id == userId ? User : null);

    public Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(Permissions);

    public Task<IReadOnlyList<string>> GetRoleNamesAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(RoleNames);

    public Task<Guid?> GetDefaultBranchIdAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(DefaultBranchId);

    public Task<bool> HasBranchAccessAsync(Guid userId, Guid branchId, CancellationToken cancellationToken) =>
        Task.FromResult(AllowedBranchIds.Contains(branchId));

    public Task CreateSessionAsync(UserSession session, CancellationToken cancellationToken)
    {
        Sessions.Add(session);
        return Task.CompletedTask;
    }

    public Task RecordLoginEventAsync(string username, Guid? userId, string result, string? reason, CancellationToken cancellationToken)
    {
        Events.Add(new LoginEvent { UsernameAttempted = username, UserId = userId, Result = result, Reason = reason });
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        SaveCount++;
        return Task.CompletedTask;
    }

    public Task RegisterFailedLoginAsync(Guid userId, DateTimeOffset now, int maxAttempts,
        TimeSpan lockoutDuration, CancellationToken cancellationToken)
    {
        if (User is null)
        {
            return Task.CompletedTask;
        }

        if (User.LockedUntil is not null && User.LockedUntil <= now)
        {
            User.FailedLoginCount = 0;
            User.LockedUntil = null;
        }

        User.FailedLoginCount++;
        if (User.FailedLoginCount >= maxAttempts)
        {
            User.LockedUntil = now + lockoutDuration;
        }

        return Task.CompletedTask;
    }

    public Task RegisterSuccessfulLoginAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (User is not null)
        {
            User.FailedLoginCount = 0;
            User.LockedUntil = null;
            User.LastLoginAt = now;
            User.UpdatedAt = now;
        }

        return Task.CompletedTask;
    }
}

internal sealed class StubTokenIssuer(DateTimeOffset expiresAt) : ITokenIssuer
{
    public List<string> IssuedPermissions { get; } = new();

    public IssuedToken Issue(User user, IReadOnlyCollection<string> permissions)
    {
        IssuedPermissions.Clear();
        IssuedPermissions.AddRange(permissions);
        return new IssuedToken($"token-for-{user.Username}", expiresAt);
    }
}
