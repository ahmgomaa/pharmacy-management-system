using PMS.Application.Modules.Identity;
using PMS.Contracts.V1.Auth;
using PMS.Domain.Modules.Identity;
using PMS.Infrastructure.Security;

namespace PMS.UnitTests;

public sealed class LoginHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 20, 0, 0, TimeSpan.Zero);
    private static readonly Argon2idPasswordHasher Hasher = new();

    private static (LoginHandler Handler, FakeIdentityDirectory Directory) CreateHandler()
    {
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

        var handler = new LoginHandler(directory, Hasher, new StubTokenIssuer(Now.AddHours(8)), new FixedClock(Now));
        return (handler, directory);
    }

    [Fact]
    public async Task Valid_credentials_return_a_token_permissions_and_branch()
    {
        var (handler, directory) = CreateHandler();

        var result = await handler.HandleAsync(new LoginRequest("admin", "Admin#2026"), CancellationToken.None);

        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.NotNull(result.Response);
        Assert.Equal("token-for-admin", result.Response!.Token);
        Assert.Equal(new[] { "users.manage" }, result.Response.Permissions);
        Assert.Equal(directory.DefaultBranchId, result.Response.DefaultBranchId);
        Assert.Equal("SUCCESS", directory.Events.Single().Result);
    }

    [Fact]
    public async Task Wrong_password_is_rejected_and_counted()
    {
        var (handler, directory) = CreateHandler();

        var result = await handler.HandleAsync(new LoginRequest("admin", "wrong"), CancellationToken.None);

        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.Equal(1, directory.User!.FailedLoginCount);
        Assert.Equal("INVALID_CREDENTIALS", directory.Events.Single().Result);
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
    public async Task Disabled_account_is_refused_even_with_the_right_password()
    {
        var (handler, directory) = CreateHandler();
        directory.User!.IsActive = false;

        var result = await handler.HandleAsync(new LoginRequest("admin", "Admin#2026"), CancellationToken.None);

        Assert.Equal(LoginStatus.Disabled, result.Status);
    }

    [Fact]
    public async Task Unknown_username_is_rejected_without_creating_a_session()
    {
        var (handler, directory) = CreateHandler();

        var result = await handler.HandleAsync(new LoginRequest("ghost", "Admin#2026"), CancellationToken.None);

        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.Null(directory.User!.LockedUntil);
        Assert.Equal(0, directory.User.FailedLoginCount);
    }
}
