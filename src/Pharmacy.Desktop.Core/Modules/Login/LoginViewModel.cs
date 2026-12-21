using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Login;

public sealed class LoginViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly SessionStore _sessionStore;
    private readonly Loc _loc;
    private string _username = string.Empty;
    private string _password = string.Empty;
    private string? _errorMessage;
    private bool _isBusy;

    public LoginViewModel(IApiClient apiClient, SessionStore sessionStore, Loc loc)
    {
        _apiClient = apiClient;
        _sessionStore = sessionStore;
        _loc = loc;
        SignInCommand = new AsyncRelayCommand(SignInAsync, () => !IsBusy);
    }

    public event EventHandler<UserSession>? SignedIn;

    public AsyncRelayCommand SignInCommand { get; }

    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value);
    }

    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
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
                SignInCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(IsIdle));
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public async Task<bool> SignInAsync()
    {
        if (IsBusy)
        {
            return false;
        }

        ErrorMessage = null;

        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            ErrorMessage = _loc["login.failed"];
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await _apiClient.LoginAsync(Username.Trim(), Password, CancellationToken.None);

            if (!result.IsSuccess || result.Value is null)
            {
                ErrorMessage = DescribeError(result.Error);
                return false;
            }

            var response = result.Value;
            var session = new UserSession
            {
                Token = response.Token,
                UserId = response.User.Id,
                Username = response.User.Username,
                FullName = response.User.FullName,
                Permissions = response.Permissions,
                DefaultBranchId = response.DefaultBranchId,
                ExpiresAt = response.ExpiresAt
            };

            _sessionStore.Set(session);
            Password = string.Empty;
            SignedIn?.Invoke(this, session);
            return true;
        }
        catch (HttpRequestException)
        {
            ErrorMessage = _loc["login.offline"];
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string DescribeError(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["login.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["login.failed"] : error.Message!;
    }
}
