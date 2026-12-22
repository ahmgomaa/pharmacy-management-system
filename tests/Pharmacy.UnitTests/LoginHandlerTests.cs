using Pharmacy.Application.Modules.Identity;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.UnitTests;

public sealed class LoginHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 20, 0, 0, TimeSpan.Zero);
    private static readonly Argon2idPasswordHasher Hasher = new();
    private static readonly Sha256TokenHasher TokenHasher = new();

    private static (LoginHandler Handler, FakeIdentityDirectory Directory) CreateHandler(DateTimeOffset? now = null)
    {
        var clockNow = now ?? Now;
        var directory = new FakeIdentityDirectory
        {
            User = new User
            {
                Username = "admin",
                FullName = "System Administrator",
                PasswordHash = Hasher.Hash("Admin#2026")
            },
            DefaultBranchId = Guid.NewGuid()
        };
        directory.Permissions.Add("users.manage");
        directory.RoleNames.Add("System Administrator");

        var handler = new LoginHandler(
            directory,
            Hasher,
            new StubTokenIssuer(clockNow.AddHours(8)),
            TokenHasher,
            new FixedClock(clockNow));
        return (handler, directory);
    }

    [Fact]
    public async Task Valid_credentials_return_a_token_permissions_branch_and_persist_hashed_session()
    {
        var (handler, directory) = CreateHandler();

        var result = await handler.HandleAsync(new LoginRequest("admin", "Admin#2026"), CancellationToken.None, "POS-1", "127.0.0.1");

        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.NotNull(result.Response);
        Assert.Equal("token-for-admin", result.Response!.Token);
        Assert.Equal(new[] { "users.manage" }, result.Response.Permissions);
        Assert.Equal(directory.DefaultBranchId, result.Response.DefaultBranchId);
        Assert.Equal("SUCCESS", directory.Events.Single().Result);

        var session = Assert.Single(directory.Sessions);
        Assert.Equal(TokenTypes.DesktopSession, session.TokenType);
        Assert.Equal(TokenHasher.Hash("token-for-admin"), session.TokenHash);
        Assert.Equal("POS-1", session.Workstation);
    }

    [Fact]
    public async Task Owner_read_only_user_receives_owner_scoped_session_type()
    {
        var (handler, directory) = CreateHandler();
        directory.RoleNames.Clear();
        directory.RoleNames.Add(LoginHandler.OwnerReadOnlyRoleName);
        directory.Permissions.Clear();
        directory.Permissions.Add("owner.view_summary");

        var result = await handler.HandleAsync(new LoginRequest("admin", "Admin#2026"), CancellationToken.None);

        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.Equal(TokenTypes.OwnerReadOnly, Assert.Single(directory.Sessions).TokenType);
    }

    [Fact]
    public async Task Wrong_password_is_rejected_and_counted()
    {
        var (handler, directory) = CreateHandler();

        var result = await handler.HandleAsync(new LoginRequest("admin", "wrong"), CancellationToken.None);

        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.Equal(1, directory.User!.FailedLoginCount);
        Assert.Equal("INVALID_CREDENTIALS", directory.Events.Single().Result);
        Assert.Empty(directory.Sessions);
    }

    [Fact]
    public async Task Five_failed_attempts_lock_the_account()
    {
        var (handler, directory) = CreateHandler();

        for (var attempt = 0; attempt < LoginHandler.MaxFailedAttempts; attempt++)
        {
            await handler.HandleAsync(new LoginRequest("admin", "wrong"), CancellationToken.None);
        }

        Assert.Equal(Now + LoginHandler.LockoutDuration, directory.User!.LockedUntil);

        var blocked = await handler.HandleAsync(new LoginRequest("admin", "Admin#2026"), CancellationToken.None);

        Assert.Equal(LoginStatus.Locked, blocked.Status);
    }

    [Fact]
    public async Task An_expired_lockout_starts_the_count_over()
    {
        // The lockout ran out a minute ago. One wrong password must count once, not lock again at once.
        var (handler, directory) = CreateHandler(Now.AddMinutes(16));
        directory.User!.FailedLoginCount = LoginHandler.MaxFailedAttempts;
        directory.User.LockedUntil = Now + LoginHandler.LockoutDuration;

        var result = await handler.HandleAsync(new LoginRequest("admin", "wrong"), CancellationToken.None);

        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.Equal(1, directory.User.FailedLoginCount);
        Assert.Null(directory.User.LockedUntil);
    }

    [Fact]
    public async Task Disabled_account_is_refused_even_with_the_right_password()
    {
        var (handler, directory) = CreateHandler();
        directory.User!.IsActive = false;

        var result = await handler.HandleAsync(new LoginRequest("admin", "Admin#2026"), CancellationToken.None);

        Assert.Equal(LoginStatus.Disabled, result.Status);
        Assert.Empty(directory.Sessions);
    }

    [Fact]
    public async Task Unknown_username_is_rejected_without_creating_a_session()
    {
        var (handler, directory) = CreateHandler();

        var result = await handler.HandleAsync(new LoginRequest("ghost", "Admin#2026"), CancellationToken.None);

        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.Null(directory.User!.LockedUntil);
        Assert.Equal(0, directory.User.FailedLoginCount);
        Assert.Empty(directory.Sessions);
    }
}
