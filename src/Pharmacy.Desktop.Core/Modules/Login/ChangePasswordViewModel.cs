using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Modules.Login;

/// <summary>
/// The first sign-in's one job: replace the password the installer generated. The screen has no cancel and no
/// way past it - the shell does not open until this returns success - because a generated password that
/// survives the first session is a password every install of this program shares.
/// </summary>
public sealed class ChangePasswordViewModel : ObservableObject
{
    private readonly Func<Guid, string, string, CancellationToken, Task<PasswordChangeResult>> _change;
    private readonly Loc _loc;
    private string _currentPassword = string.Empty;
    private string _newPassword = string.Empty;
    private string _confirmPassword = string.Empty;
    private string? _errorMessage;
    private bool _isBusy;

    public ChangePasswordViewModel(UserSession session, Loc loc,
        Func<Guid, string, string, CancellationToken, Task<PasswordChangeResult>> change)
    {
        Session = session;
        _loc = loc;
        _change = change;
        SubmitCommand = new AsyncRelayCommand(SubmitAsync, () => !IsBusy);
    }

    public UserSession Session { get; }

    /// <summary>Raised once the password is changed and the shell may open.</summary>
    public event EventHandler? Changed;

    public AsyncRelayCommand SubmitCommand { get; }

    public string Title => _loc["changePassword.title"];

    public string Explanation => _loc["changePassword.explanation"];

    public string CurrentPasswordLabel => _loc["changePassword.current"];

    public string NewPasswordLabel => _loc["changePassword.new"];

    public string ConfirmPasswordLabel => _loc["changePassword.confirm"];

    public string SubmitLabel => _loc["changePassword.submit"];

    public string CurrentPassword
    {
        get => _currentPassword;
        set => SetProperty(ref _currentPassword, value);
    }

    public string NewPassword
    {
        get => _newPassword;
        set => SetProperty(ref _newPassword, value);
    }

    public string ConfirmPassword
    {
        get => _confirmPassword;
        set => SetProperty(ref _confirmPassword, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SubmitCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task<bool> SubmitAsync()
    {
        ErrorMessage = null;

        if (string.IsNullOrWhiteSpace(CurrentPassword) || string.IsNullOrWhiteSpace(NewPassword))
        {
            ErrorMessage = _loc["changePassword.failed"];
            return false;
        }

        // Typed twice, because a password nobody can read is a password a typo locks them out of.
        if (!string.Equals(NewPassword, ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = _loc["changePassword.mismatch"];
            return false;
        }

        if (NewPassword.Length < PasswordChange.MinPasswordLength)
        {
            ErrorMessage = _loc["changePassword.tooShort"];
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await _change(Session.UserId, CurrentPassword, NewPassword, CancellationToken.None);
            if (!result.Success)
            {
                ErrorMessage = result.ErrorCode == "INVALID_PASSWORD"
                    ? _loc["changePassword.wrongCurrent"]
                    : result.ErrorMessage ?? _loc["changePassword.failed"];
                return false;
            }

            CurrentPassword = string.Empty;
            NewPassword = string.Empty;
            ConfirmPassword = string.Empty;
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
