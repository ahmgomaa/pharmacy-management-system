using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Domain.Modules.Identity;

namespace Pharmacy.Application.Modules.Identity;

public enum LoginStatus
{
    Success,
    InvalidCredentials,
    Locked,
    Disabled
}

public sealed record LoginResult(LoginStatus Status, LoginResponse? Response = null);

public sealed class LoginHandler(
    IIdentityDirectory directory,
    IPasswordHasher passwordHasher,
    ITokenIssuer tokenIssuer,
    ITokenHasher tokenHasher,
    IClock clock)
{
    public const int MaxFailedAttempts = 5;
    public const string OwnerReadOnlyRoleName = "Owner (read-only)";
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    public async Task<LoginResult> HandleAsync(
        LoginRequest request,
        CancellationToken cancellationToken,
        string? workstation = null,
        string? ipAddress = null)
    {
        var user = await directory.FindByUsernameAsync(request.Username, cancellationToken);
        var now = clock.UtcNow;

        if (user is null)
        {
            await directory.RecordLoginEventAsync(request.Username, null, "INVALID_CREDENTIALS", "Unknown username", cancellationToken);
            await directory.SaveChangesAsync(cancellationToken);
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        if (!user.IsActive)
        {
            await directory.RecordLoginEventAsync(request.Username, user.Id, "DISABLED", "Account disabled", cancellationToken);
            await directory.SaveChangesAsync(cancellationToken);
            return new LoginResult(LoginStatus.Disabled);
        }

        if (user.IsLockedAt(now))
        {
            await directory.RecordLoginEventAsync(request.Username, user.Id, "LOCKED", "Account locked", cancellationToken);
            await directory.SaveChangesAsync(cancellationToken);
            return new LoginResult(LoginStatus.Locked);
        }

        if (!passwordHasher.Verify(request.Password, user.PasswordHash))
        {
            // The count and the lockout are written by the directory in one atomic statement, not by
            // incrementing this tracked entity: two parallel guesses would both read the old count.
            await directory.RegisterFailedLoginAsync(user.Id, now, MaxFailedAttempts, LockoutDuration,
                cancellationToken);
            await directory.RecordLoginEventAsync(request.Username, user.Id, "INVALID_CREDENTIALS", "Wrong password", cancellationToken);
            await directory.SaveChangesAsync(cancellationToken);
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        await directory.RegisterSuccessfulLoginAsync(user.Id, now, cancellationToken);

        var permissions = await directory.GetPermissionsAsync(user.Id, cancellationToken);
        var roleNames = await directory.GetRoleNamesAsync(user.Id, cancellationToken);
        var defaultBranchId = await directory.GetDefaultBranchIdAsync(user.Id, cancellationToken);
        var token = tokenIssuer.Issue(user, permissions);

        var isOwnerOnly = roleNames.Count > 0 && roleNames.All(r => string.Equals(r, OwnerReadOnlyRoleName, StringComparison.Ordinal));
        var session = new UserSession
        {
            UserId = user.Id,
            TokenHash = tokenHasher.Hash(token.Token),
            TokenType = isOwnerOnly ? TokenTypes.OwnerReadOnly : TokenTypes.DesktopSession,
            Workstation = workstation,
            IpAddress = ipAddress,
            StartedAt = now,
            LastSeenAt = now,
            ExpiresAt = token.ExpiresAt
        };

        await directory.CreateSessionAsync(session, cancellationToken);
        await directory.RecordLoginEventAsync(request.Username, user.Id, "SUCCESS", null, cancellationToken);
        await directory.SaveChangesAsync(cancellationToken);

        var response = new LoginResponse(
            token.Token,
            token.ExpiresAt,
            new UserDto(user.Id, user.Username, user.FullName),
            permissions,
            defaultBranchId,
            user.MustChangePassword);

        return new LoginResult(LoginStatus.Success, response);
    }
}
