using Pharmacy.Application.Modules.Identity;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Login;

public sealed class LoginViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly SessionStore _sessionStore;
    private readonly Loc _loc;
    private readonly Func<string, string, CancellationToken, Task<LoginResult>>? _localSignIn;
    private readonly bool _serverConfigured;
    private string _username = string.Empty;
    private string _password = string.Empty;
    private string? _errorMessage;
    private bool _isBusy;

    /// <param name="localSignIn">
    /// Who the person is, read from the terminal's own database. The installed program has no server, so this
    /// is the path it signs in on; the API's rules run unchanged, over the database instead of over HTTP.
    /// </param>
    /// <param name="serverConfigured">
    /// Whether an API address was actually set up. When it was not, the server is never asked: a terminal that
    /// has no server must not spend its sign-in on a connection that cannot answer.
    /// </param>
    public LoginViewModel(IApiClient apiClient, SessionStore sessionStore, Loc loc,
        Func<string, string, CancellationToken, Task<LoginResult>>? localSignIn = null, bool serverConfigured = true)
    {
        _apiClient = apiClient;
        _sessionStore = sessionStore;
        _loc = loc;
        _localSignIn = localSignIn;
        _serverConfigured = serverConfigured;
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
            var session = await ReadSignInAsync();
            if (session is null)
            {
                return false;
            }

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

    /// <summary>
    /// Who the person is: the database the terminal sits on when it has no server, the server when it has one.
    /// A server that answers and refuses is believed; a server that cannot be reached is not, because that is
    /// every machine installed from the guide.
    /// </summary>
    private async Task<UserSession?> ReadSignInAsync()
    {
        ApiErrorBody? serverError = null;

        if (_serverConfigured)
        {
            try
            {
                var result = await _apiClient.LoginAsync(Username.Trim(), Password, CancellationToken.None);
                if (result.IsSuccess && result.Value is { } signedIn)
                {
                    return new UserSession
                    {
                        Token = signedIn.Token,
                        UserId = signedIn.User.Id,
                        Username = signedIn.User.Username,
                        FullName = signedIn.User.FullName,
                        Permissions = signedIn.Permissions,
                        DefaultBranchId = signedIn.DefaultBranchId,
                        ExpiresAt = signedIn.ExpiresAt,
                        MustChangePassword = signedIn.MustChangePassword
                    };
                }

                if (result.StatusCode is >= 400 and < 500)
                {
                    ErrorMessage = DescribeError(result.Error);
                    return null;
                }

                serverError = result.Error;
            }
            catch (HttpRequestException)
            {
                // Nothing answered on the API address. That is the installed machine, and the database is next.
            }
        }

        if (_localSignIn is not null)
        {
            LoginResult local;
            try
            {
                local = await _localSignIn(Username.Trim(), Password, CancellationToken.None);
            }
            catch (Exception exception)
            {
                ErrorMessage = exception.GetBaseException().Message;
                return null;
            }

            switch (local.Status)
            {
                case LoginStatus.Success when local.Response is { } signedIn:
                    return new UserSession
                    {
                        Token = signedIn.Token,
                        UserId = signedIn.User.Id,
                        Username = signedIn.User.Username,
                        FullName = signedIn.User.FullName,
                        Permissions = signedIn.Permissions,
                        DefaultBranchId = signedIn.DefaultBranchId,
                        ExpiresAt = signedIn.ExpiresAt,
                        MustChangePassword = signedIn.MustChangePassword
                    };
                case LoginStatus.Locked:
                    ErrorMessage = _loc["login.locked"];
                    return null;
                case LoginStatus.Disabled:
                    ErrorMessage = _loc["login.disabled"];
                    return null;
                default:
                    ErrorMessage = _loc["login.failed"];
                    return null;
            }
        }

        ErrorMessage = serverError is null ? _loc["login.offline"] : DescribeError(serverError);
        return null;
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
