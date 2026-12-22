using System.Collections.ObjectModel;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>One account row on the users tab.</summary>
public sealed class AdminUserRow(AdminUserDto user, Loc loc)
{
    public AdminUserDto User { get; } = user;

    public string Username => User.Username;
    public string FullName => User.FullName;
    public string Phone => User.Phone ?? "—";
    public string RolesLabel => User.Roles.Count == 0 ? "—" : string.Join(", ", User.Roles);
    public string ActiveLabel => User.IsActive ? loc["yes"] : loc["no"];
    public bool IsActive => User.IsActive;
    public string MustChangeLabel => User.MustChangePassword ? loc["yes"] : loc["no"];
    public string LastLoginLabel => User.LastLoginAt is { } at ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";
    public string LockedLabel => User.LockedUntil is { } until ? until.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";
}

/// <summary>
/// The administration screen: the accounts, the roles with their grants, the system settings, and
/// the terminal's own connection and printer settings. Reads go to the users, roles and settings
/// controllers; the only write is a setting update, which carries the row version back.
/// </summary>
public sealed class AdminViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly ClientSettingsStore _clientSettingsStore;
    private readonly ClientSettings _clientSettings;

    private string _userQuery = string.Empty;
    private int _page = 1;
    private int _pageSize = 25;
    private int _totalUsers;
    private AdminUserRow? _selectedUser;
    private AdminRoleDto? _selectedRole;
    private SystemSettingDto? _selectedSetting;
    private string _settingValue = string.Empty;
    private string _apiBaseUrl;
    private string _timeoutSeconds;
    private string _printerName;
    private string _copies;
    private string _paperWidthMm;
    private string? _connectionResult;
    private string? _errorMessage;
    private string? _noticeMessage;
    private bool _isBusy;

    public AdminViewModel(IApiClient apiClient, Loc loc, string apiBaseUrl, ClientSettingsStore? clientSettingsStore = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _clientSettingsStore = clientSettingsStore ?? new ClientSettingsStore();
        _clientSettings = _clientSettingsStore.Load();

        Users = new ObservableCollection<AdminUserRow>();
        Roles = new ObservableCollection<AdminRoleDto>();
        Permissions = new ObservableCollection<AdminPermissionDto>();
        RolePermissions = new ObservableCollection<AdminPermissionDto>();
        Settings = new ObservableCollection<SystemSettingDto>();

        _apiBaseUrl = string.IsNullOrWhiteSpace(_clientSettings.ApiBaseUrl) ? apiBaseUrl : _clientSettings.ApiBaseUrl;
        _timeoutSeconds = _clientSettings.TimeoutSeconds.ToString();
        _printerName = _clientSettings.PrinterName;
        _copies = _clientSettings.Copies.ToString();
        _paperWidthMm = _clientSettings.PaperWidthMm.ToString();

        LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        SearchUsersCommand = new AsyncRelayCommand(SearchUsersAsync, () => !IsBusy);
        PreviousPageCommand = new AsyncRelayCommand(() => GoToPageAsync(_page - 1), () => !IsBusy && _page > 1);
        NextPageCommand = new AsyncRelayCommand(() => GoToPageAsync(_page + 1), () => !IsBusy && _page < TotalPages);
        SaveSettingCommand = new AsyncRelayCommand(SaveSettingAsync, () => !IsBusy && _selectedSetting is not null);
        SaveClientSettingsCommand = new RelayCommand(SaveClientSettings);
        TestConnectionCommand = new AsyncRelayCommand(TestConnectionAsync, () => !IsBusy);
    }

    public ObservableCollection<AdminUserRow> Users { get; }
    public ObservableCollection<AdminRoleDto> Roles { get; }
    public ObservableCollection<AdminPermissionDto> Permissions { get; }
    public ObservableCollection<AdminPermissionDto> RolePermissions { get; }
    public ObservableCollection<SystemSettingDto> Settings { get; }

    public AsyncRelayCommand LoadCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand SearchUsersCommand { get; }
    public AsyncRelayCommand PreviousPageCommand { get; }
    public AsyncRelayCommand NextPageCommand { get; }
    public AsyncRelayCommand SaveSettingCommand { get; }
    public RelayCommand SaveClientSettingsCommand { get; }
    public AsyncRelayCommand TestConnectionCommand { get; }

    public string ClientSettingsPath => _clientSettingsStore.Path;

    public string UserQuery
    {
        get => _userQuery;
        set => SetProperty(ref _userQuery, value);
    }

    public int Page
    {
        get => _page;
        private set
        {
            if (SetProperty(ref _page, value))
            {
                OnPropertyChanged(nameof(PageLabel));
                PreviousPageCommand.RaiseCanExecuteChanged();
                NextPageCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int TotalPages => _pageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((double)_totalUsers / _pageSize));

    public string PageLabel => _loc["admin.users.page"] + " " + Page + " " + _loc["admin.users.of"] + " " + TotalPages;

    public string UsersCountLabel => _totalUsers + " " + _loc["admin.users.count"];

    public AdminUserRow? SelectedUser
    {
        get => _selectedUser;
        set => SetProperty(ref _selectedUser, value);
    }

    public AdminRoleDto? SelectedRole
    {
        get => _selectedRole;
        set
        {
            if (!SetProperty(ref _selectedRole, value))
            {
                return;
            }

            RolePermissions.Clear();
            if (_selectedRole is not null)
            {
                var granted = _selectedRole.Permissions.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var permission in Permissions.Where(permission => granted.Contains(permission.Code)))
                {
                    RolePermissions.Add(permission);
                }
            }

            OnPropertyChanged(nameof(RolePermissionCountLabel));
        }
    }

    public string RolePermissionCountLabel => RolePermissions.Count + " " + _loc["admin.roles.permissionCount"];

    public SystemSettingDto? SelectedSetting
    {
        get => _selectedSetting;
        set
        {
            if (SetProperty(ref _selectedSetting, value))
            {
                SettingValue = value?.ValueJson ?? string.Empty;
                SaveSettingCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SettingValue
    {
        get => _settingValue;
        set => SetProperty(ref _settingValue, value);
    }

    public string ApiBaseUrl
    {
        get => _apiBaseUrl;
        set => SetProperty(ref _apiBaseUrl, value);
    }

    public string TimeoutSeconds
    {
        get => _timeoutSeconds;
        set => SetProperty(ref _timeoutSeconds, value);
    }

    public string PrinterName
    {
        get => _printerName;
        set => SetProperty(ref _printerName, value);
    }

    public string Copies
    {
        get => _copies;
        set => SetProperty(ref _copies, value);
    }

    public string PaperWidthMm
    {
        get => _paperWidthMm;
        set => SetProperty(ref _paperWidthMm, value);
    }

    public string? ConnectionResult
    {
        get => _connectionResult;
        private set
        {
            if (SetProperty(ref _connectionResult, value))
            {
                OnPropertyChanged(nameof(HasConnectionResult));
            }
        }
    }

    public bool HasConnectionResult => !string.IsNullOrWhiteSpace(ConnectionResult);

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

    public string? NoticeMessage
    {
        get => _noticeMessage;
        private set
        {
            if (SetProperty(ref _noticeMessage, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => !string.IsNullOrWhiteSpace(NoticeMessage);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                LoadCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
                SearchUsersCommand.RaiseCanExecuteChanged();
                PreviousPageCommand.RaiseCanExecuteChanged();
                NextPageCommand.RaiseCanExecuteChanged();
                SaveSettingCommand.RaiseCanExecuteChanged();
                TestConnectionCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task LoadAsync()
    {
        await LoadUsersAsync();
        await LoadRolesAsync();
        await LoadSettingsAsync();
    }

    public async Task RefreshAsync()
    {
        ErrorMessage = null;
        NoticeMessage = null;
        await LoadAsync();
    }

    public async Task SearchUsersAsync()
    {
        Page = 1;
        await LoadUsersAsync();
    }

    public Task GoToPageAsync(int page) => LoadUsersAsync(page);

    public async Task LoadUsersAsync(int page = 1)
    {
        IsBusy = true;
        try
        {
            var result = await _apiClient.GetUsersAsync(UserQuery, Math.Max(1, page), _pageSize, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                ErrorMessage = DescribeError(result.Error, "admin.loadFailed");
                return;
            }

            Users.Clear();
            foreach (var user in result.Value.Items)
            {
                Users.Add(new AdminUserRow(user, _loc));
            }

            _totalUsers = result.Value.TotalCount;
            Page = result.Value.Page;
            OnPropertyChanged(nameof(TotalPages));
            OnPropertyChanged(nameof(PageLabel));
            OnPropertyChanged(nameof(UsersCountLabel));
            ErrorMessage = null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadRolesAsync()
    {
        var result = await _apiClient.GetRolesAsync(CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            ErrorMessage = DescribeError(result.Error, "admin.loadFailed");
            return;
        }

        Roles.Clear();
        foreach (var role in result.Value.Roles)
        {
            Roles.Add(role);
        }

        Permissions.Clear();
        foreach (var permission in result.Value.Permissions)
        {
            Permissions.Add(permission);
        }

        SelectedRole = Roles.FirstOrDefault();
    }

    public async Task LoadSettingsAsync()
    {
        var result = await _apiClient.GetSettingsAsync(CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            ErrorMessage = DescribeError(result.Error, "admin.loadFailed");
            return;
        }

        var selectedKey = SelectedSetting?.Key;
        Settings.Clear();
        foreach (var setting in result.Value)
        {
            Settings.Add(setting);
        }

        SelectedSetting = Settings.FirstOrDefault(setting => setting.Key == selectedKey) ?? Settings.FirstOrDefault();
    }

    public async Task SaveSettingAsync()
    {
        if (_selectedSetting is null)
        {
            ErrorMessage = _loc["admin.settings.selectFirst"];
            return;
        }

        try
        {
            using var _ = JsonDocument.Parse(SettingValue);
        }
        catch (JsonException)
        {
            ErrorMessage = _loc["admin.settings.invalidJson"];
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _apiClient.UpdateSettingAsync(_selectedSetting.Key, SettingValue, _selectedSetting.RowVersion,
                CancellationToken.None);

            if (!result.IsSuccess || result.Value is null)
            {
                ErrorMessage = result.Error?.Code == "ROW_VERSION_CONFLICT"
                    ? _loc["admin.settings.conflict"]
                    : DescribeError(result.Error, "admin.settings.failed");

                if (result.Error?.Code == "ROW_VERSION_CONFLICT")
                {
                    await LoadSettingsAsync();
                }

                return;
            }

            var index = Settings.IndexOf(_selectedSetting);
            if (index >= 0)
            {
                Settings[index] = result.Value;
            }

            ErrorMessage = null;
            NoticeMessage = _loc["admin.settings.saved"];
            SelectedSetting = result.Value;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void SaveClientSettings()
    {
        if (!int.TryParse(TimeoutSeconds, out var timeout) || timeout < 5 || timeout > 300)
        {
            ErrorMessage = _loc["admin.connection.timeoutRange"];
            return;
        }

        if (!int.TryParse(Copies, out var copies) || copies < 1 || copies > 10)
        {
            ErrorMessage = _loc["admin.printer.copiesRange"];
            return;
        }

        if (!int.TryParse(PaperWidthMm, out var width) || width < 40 || width > 120)
        {
            ErrorMessage = _loc["admin.printer.widthRange"];
            return;
        }

        if (!Uri.TryCreate(ApiBaseUrl, UriKind.Absolute, out _))
        {
            ErrorMessage = _loc["admin.connection.invalidUrl"];
            return;
        }

        var settings = new ClientSettings
        {
            ApiBaseUrl = ApiBaseUrl.Trim(),
            TimeoutSeconds = timeout,
            PrinterName = PrinterName.Trim(),
            Copies = copies,
            PaperWidthMm = width
        };

        if (!_clientSettingsStore.TrySave(settings, out var failure))
        {
            ErrorMessage = failure ?? _loc["admin.clientSettingsFailed"];
            return;
        }

        ErrorMessage = null;
        NoticeMessage = _loc["admin.clientSettingsSaved"];
    }

    public async Task TestConnectionAsync()
    {
        IsBusy = true;
        try
        {
            var healthy = await _apiClient.IsHealthyAsync(CancellationToken.None);
            ConnectionResult = healthy ? _loc["admin.connection.ok"] : _loc["admin.connection.down"];
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void ReportPrinterMissing()
    {
        NoticeMessage = null;
        ErrorMessage = _loc["admin.printer.notFound"];
    }

    public void ReportPrintResult(bool sent)
    {
        if (sent)
        {
            ErrorMessage = null;
            NoticeMessage = _loc["admin.printer.printed"];
        }
        else
        {
            NoticeMessage = null;
            ErrorMessage = _loc["admin.printer.failed"];
        }
    }

    private string DescribeError(ApiErrorBody? error, string fallbackKey)
    {
        if (error is null)
        {
            return _loc[fallbackKey];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc[fallbackKey] : error.Message!;
    }
}
