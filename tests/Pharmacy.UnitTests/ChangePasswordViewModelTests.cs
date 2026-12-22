using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Login;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.UnitTests;

/// <summary>
/// The first sign-in cannot be walked past. The screen is the only thing between a generated password and the
/// rest of the program, so what it does on a wrong, short, mismatched or refused password matters more than
/// what it does when everything is right.
/// </summary>
public sealed class ChangePasswordViewModelTests
{
    private static UserSession Session(bool mustChange = true) => new()
    {
        Token = "t",
        UserId = Guid.NewGuid(),
        Username = "pharmacist",
        FullName = "Pharmacist",
        Permissions = [],
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        MustChangePassword = mustChange
    };

    private static ChangePasswordViewModel ViewModel(Func<Guid, string, string, CancellationToken, Task<PasswordChangeResult>> change) =>
        new(Session(), Loc.Instance, change);

    [Fact]
    public async Task A_wrong_current_password_keeps_the_person_on_the_screen()
    {
        var raised = false;
        var vm = ViewModel((_, _, _, _) => Task.FromResult(PasswordChangeResult.Fail("INVALID_PASSWORD", "no", 401)));
        vm.Changed += (_, _) => raised = true;

        vm.CurrentPassword = "Seeded#2026";
        vm.NewPassword = "Chosen#2026";
        vm.ConfirmPassword = "Chosen#2026";

        Assert.False(await vm.SubmitAsync());
        Assert.False(raised);
        Assert.True(vm.HasError);
        Assert.Contains("incorrect", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Two_different_new_passwords_are_refused_before_the_database_is_asked()
    {
        var called = false;
        var vm = ViewModel((_, _, _, _) =>
        {
            called = true;
            return Task.FromResult(new PasswordChangeResult(true));
        });

        vm.CurrentPassword = "Seeded#2026";
        vm.NewPassword = "Chosen#2026";
        vm.ConfirmPassword = "Chosen#2027";

        Assert.False(await vm.SubmitAsync());
        Assert.False(called);
        Assert.Contains("match", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_short_password_is_refused_without_reaching_the_database()
    {
        var called = false;
        var vm = ViewModel((_, _, _, _) =>
        {
            called = true;
            return Task.FromResult(new PasswordChangeResult(true));
        });

        vm.CurrentPassword = "Seeded#2026";
        vm.NewPassword = "short";
        vm.ConfirmPassword = "short";

        Assert.False(await vm.SubmitAsync());
        Assert.False(called);
    }

    [Fact]
    public async Task A_changed_password_is_what_lets_the_shell_open()
    {
        var raised = false;
        var vm = ViewModel((_, _, _, _) => Task.FromResult(new PasswordChangeResult(true)));
        vm.Changed += (_, _) => raised = true;

        vm.CurrentPassword = "Seeded#2026";
        vm.NewPassword = "Chosen#2026";
        vm.ConfirmPassword = "Chosen#2026";

        Assert.True(await vm.SubmitAsync());
        Assert.True(raised);

        // And the fields are emptied, so a password is not left on a screen in a busy pharmacy.
        Assert.Equal(string.Empty, vm.CurrentPassword);
        Assert.Equal(string.Empty, vm.NewPassword);
    }
}
