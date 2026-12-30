using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Printing;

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

/// <summary>One register row on the registers tab: its code, its name, its drawer and the shift open on it.</summary>
public sealed class AdminRegisterRow(RegisterDto register, Loc loc)
{
    public RegisterDto Register { get; } = register;

    public string RegisterCode => Register.RegisterCode;
    public string RegisterName => Register.RegisterName;
    public string DrawerLabel => Register.DrawerName ?? "—";
    public string ActiveLabel => Register.IsActive ? loc["yes"] : loc["no"];
    public bool IsActive => Register.IsActive;

    /// <summary>Who has the till open on this register, or a dash when it is free.</summary>
    public string ShiftLabel => Register.HasOpenShift ? Register.OpenedByName ?? loc["admin.registers.open"] : "—";
}

/// <summary>
/// One label field as the Printers tab edits it: its name and the four numbers of its box on the
/// 3800 x 1040 label grid. The numbers stay as text so a half-typed value is not lost, and the
/// printing side's own validator decides whether the set may be saved.
/// </summary>
public sealed class LabelFieldRow(LabelFieldBox box) : ObservableObject
{
    private string _x = box.X.ToString("0.#");
    private string _y = box.Y.ToString("0.#");
    private string _width = box.Width.ToString("0.#");
    private string _height = box.Height.ToString("0.#");

    public LabelField Field { get; } = box.Field;

    public string Name => LabelLayoutSettings.Name(Field);

    public string X
    {
        get => _x;
        set => SetProperty(ref _x, value);
    }

    public string Y
    {
        get => _y;
        set => SetProperty(ref _y, value);
    }

    public string Width
    {
        get => _width;
        set => SetProperty(ref _width, value);
    }

    public string Height
    {
        get => _height;
        set => SetProperty(ref _height, value);
    }

    /// <summary>The four numbers as a box, or null when one of them is not a number.</summary>
    public LabelFieldBox? ToBox()
    {
        if (!double.TryParse(X, out var x) || !double.TryParse(Y, out var y) ||
            !double.TryParse(Width, out var width) || !double.TryParse(Height, out var height))
        {
            return null;
        }

        return new LabelFieldBox(Field, x, y, width, height);
    }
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
    private readonly IUpdateChecker? _updateChecker;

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
    private string _labelPrinterName;
    private string _labelWidthMm;
    private string _labelHeightMm;
    private string _updateFeedUrl;
    private bool _telemetryEnabled;
    private string? _latestVersion;
    private bool _updateAvailable;
    private string? _updateMessage;
    private string? _updateLink;
    private string? _connectionResult;
    private string? _errorMessage;
    private string? _noticeMessage;
    private bool _isBusy;
    private AdminRegisterRow? _selectedRegister;
    private string _registerCode = string.Empty;
    private string _registerName = string.Empty;
    private bool _registerIsActive = true;
    private bool _registerIsNew;

    private readonly Pharmacy.Desktop.Core.Data.AdminGateway _admin;

    public AdminViewModel(IApiClient apiClient, Loc loc, string apiBaseUrl, string version = "0.0.0",
        IUpdateChecker? updateChecker = null, ClientSettingsStore? clientSettingsStore = null,
        Pharmacy.Desktop.Core.Data.AdminGateway? admin = null)
    {
        _apiClient = apiClient;
        _admin = admin ?? new Pharmacy.Desktop.Core.Data.AdminGateway(null, new Pharmacy.Desktop.Core.Data.SessionContext());
        _loc = loc;
        _clientSettingsStore = clientSettingsStore ?? new ClientSettingsStore();
        _clientSettings = _clientSettingsStore.Load();
        _updateChecker = updateChecker ?? CreateChecker(_clientSettings.UpdateFeedUrl);
        CurrentVersion = version;

        Users = new ObservableCollection<AdminUserRow>();
        Roles = new ObservableCollection<AdminRoleDto>();
        Permissions = new ObservableCollection<AdminPermissionDto>();
        RolePermissions = new ObservableCollection<AdminPermissionDto>();
        Settings = new ObservableCollection<SystemSettingDto>();
        Registers = new ObservableCollection<AdminRegisterRow>();
        Printers = new ObservableCollection<string>();
        LabelFields = new ObservableCollection<LabelFieldRow>();
        SetLabelFields(_clientSettings.LabelFields);

        _apiBaseUrl = string.IsNullOrWhiteSpace(_clientSettings.ApiBaseUrl) ? apiBaseUrl : _clientSettings.ApiBaseUrl;
        _timeoutSeconds = _clientSettings.TimeoutSeconds.ToString();
        _labelPrinterName = _clientSettings.LabelPrinterName;
        _labelWidthMm = _clientSettings.LabelWidthMm.ToString("0.#");
        _labelHeightMm = _clientSettings.LabelHeightMm.ToString("0.#");
        _updateFeedUrl = _clientSettings.UpdateFeedUrl;
        _telemetryEnabled = _clientSettings.TelemetryEnabled;

        LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        SearchUsersCommand = new AsyncRelayCommand(SearchUsersAsync, () => !IsBusy);
        PreviousPageCommand = new AsyncRelayCommand(() => GoToPageAsync(_page - 1), () => !IsBusy && _page > 1);
        NextPageCommand = new AsyncRelayCommand(() => GoToPageAsync(_page + 1), () => !IsBusy && _page < TotalPages);
        SaveSettingCommand = new AsyncRelayCommand(SaveSettingAsync, () => !IsBusy && _selectedSetting is not null);
        SaveClientSettingsCommand = new RelayCommand(SaveClientSettings);
        TestConnectionCommand = new AsyncRelayCommand(TestConnectionAsync, () => !IsBusy);
        CheckUpdateCommand = new AsyncRelayCommand(CheckUpdateAsync, () => !IsBusy);
        TelemetryToggleCommand = new RelayCommand(() => TelemetryEnabled = !TelemetryEnabled);
        NewRegisterCommand = new RelayCommand(StartNewRegister);
        SaveRegisterCommand = new AsyncRelayCommand(SaveRegisterAsync, () => !IsBusy);
    }

    private static IUpdateChecker? CreateChecker(string feedUrl) =>
        string.IsNullOrWhiteSpace(feedUrl)
            ? null
            : new UpdateService(new HttpClient { Timeout = TimeSpan.FromSeconds(15) }, feedUrl);

    public ObservableCollection<AdminUserRow> Users { get; }
    public ObservableCollection<AdminRoleDto> Roles { get; }
    public ObservableCollection<AdminPermissionDto> Permissions { get; }
    public ObservableCollection<AdminPermissionDto> RolePermissions { get; }
    public ObservableCollection<SystemSettingDto> Settings { get; }

    /// <summary>The tills of this branch. A pharmacy with one counter has one; a second counter is added here.</summary>
    public ObservableCollection<AdminRegisterRow> Registers { get; }

    /// <summary>The printers Windows reports, handed in by the view because only it can ask.</summary>
    public ObservableCollection<string> Printers { get; }

    /// <summary>The six label fields and where each sits on the label, edited here and validated by the printing side.</summary>
    public ObservableCollection<LabelFieldRow> LabelFields { get; }

    /// <summary>The layout in words, the way the printing side describes a box.</summary>
    public string LabelLayoutSummary => string.Join("; ", LabelFields.Select(row => LabelLayoutSettings.Describe(
        new LabelFieldBox(row.Field,
            double.TryParse(row.X, out var x) ? x : 0,
            double.TryParse(row.Y, out var y) ? y : 0,
            double.TryParse(row.Width, out var width) ? width : 0,
            double.TryParse(row.Height, out var height) ? height : 0))));

    public AsyncRelayCommand LoadCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand SearchUsersCommand { get; }
    public AsyncRelayCommand PreviousPageCommand { get; }
    public AsyncRelayCommand NextPageCommand { get; }
    public AsyncRelayCommand SaveSettingCommand { get; }
    public RelayCommand SaveClientSettingsCommand { get; }
    public AsyncRelayCommand TestConnectionCommand { get; }
    public AsyncRelayCommand CheckUpdateCommand { get; }
    public RelayCommand TelemetryToggleCommand { get; }
    public RelayCommand NewRegisterCommand { get; }
    public AsyncRelayCommand SaveRegisterCommand { get; }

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

    public string RolePermissionCountLabel =>
        _loc.Counted(RolePermissions.Count, "admin.roles.permissionCount", "admin.roles.permissionCountOne");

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

    public string LabelPrinterName
    {
        get => _labelPrinterName;
        set => SetProperty(ref _labelPrinterName, value);
    }

    public string LabelWidthMm
    {
        get => _labelWidthMm;
        set
        {
            if (SetProperty(ref _labelWidthMm, value))
            {
                OnPropertyChanged(nameof(LabelSizeLabel));
            }
        }
    }

    public string LabelHeightMm
    {
        get => _labelHeightMm;
        set
        {
            if (SetProperty(ref _labelHeightMm, value))
            {
                OnPropertyChanged(nameof(LabelSizeLabel));
            }
        }
    }

    /// <summary>The roll as one line, the same shape a label spec shows: 50 × 30 mm.</summary>
    public string LabelSizeLabel => LabelWidthMm + " × " + LabelHeightMm + " " + _loc["admin.printer.mm"];

    public string UpdateFeedUrl
    {
        get => _updateFeedUrl;
        set => SetProperty(ref _updateFeedUrl, value);
    }

    public string CurrentVersion { get; }

    public string? LatestVersion
    {
        get => _latestVersion;
        private set => SetProperty(ref _latestVersion, value);
    }

    public bool UpdateAvailable
    {
        get => _updateAvailable;
        private set => SetProperty(ref _updateAvailable, value);
    }

    public string? UpdateMessage
    {
        get => _updateMessage;
        private set
        {
            if (SetProperty(ref _updateMessage, value))
            {
                OnPropertyChanged(nameof(HasUpdateMessage));
            }
        }
    }

    public bool HasUpdateMessage => !string.IsNullOrWhiteSpace(UpdateMessage);

    public string? UpdateLink
    {
        get => _updateLink;
        private set
        {
            if (SetProperty(ref _updateLink, value))
            {
                OnPropertyChanged(nameof(HasUpdateLink));
            }
        }
    }

    public bool HasUpdateLink => !string.IsNullOrWhiteSpace(UpdateLink);

    public bool TelemetryEnabled
    {
        get => _telemetryEnabled;
        set
        {
            if (!SetProperty(ref _telemetryEnabled, value))
            {
                return;
            }

            OnPropertyChanged(nameof(TelemetryStateLabel));
            SaveTelemetryChoice();
        }
    }

    public string TelemetryStateLabel => _telemetryEnabled ? _loc["admin.telemetry.on"] : _loc["admin.telemetry.off"];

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
        await LoadRegistersAsync();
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
            // The accounts this terminal holds: the screen that changes them was asking a server for them.
            var result = await _admin.GetUsersAsync(UserQuery, Math.Max(1, page), _pageSize, CancellationToken.None);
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
        var result = await _admin.GetRolesAsync(CancellationToken.None);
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
        var result = await _admin.GetSettingsAsync(CancellationToken.None);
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

        if (!double.TryParse(LabelWidthMm, out var labelWidth) || labelWidth < 10 || labelWidth > 200)
        {
            ErrorMessage = _loc["admin.printer.labelSizeRange"];
            return;
        }

        if (!double.TryParse(LabelHeightMm, out var labelHeight) || labelHeight < 10 || labelHeight > 200)
        {
            ErrorMessage = _loc["admin.printer.labelSizeRange"];
            return;
        }

        if (!Uri.TryCreate(ApiBaseUrl, UriKind.Absolute, out _))
        {
            ErrorMessage = _loc["admin.connection.invalidUrl"];
            return;
        }

        var boxes = new List<LabelFieldBox>();
        foreach (var row in LabelFields)
        {
            if (row.ToBox() is not { } box)
            {
                ErrorMessage = _loc["admin.printer.layoutNumber"];
                return;
            }

            boxes.Add(box);
        }

        // The printing side owns the rules: the same check decides here and at print time.
        var layout = LabelLayoutSettings.Validate(boxes);
        if (!layout.IsValid)
        {
            ErrorMessage = _loc["admin.printer.layoutInvalid"] + " " + layout.Message;
            return;
        }

        var settings = new ClientSettings
        {
            ApiBaseUrl = ApiBaseUrl.Trim(),
            TimeoutSeconds = timeout,
            LabelPrinterName = LabelPrinterName.Trim(),
            LabelWidthMm = labelWidth,
            LabelHeightMm = labelHeight,
            LabelFields = boxes,
            UpdateFeedUrl = UpdateFeedUrl.Trim(),
            TelemetryEndpoint = _clientSettings.TelemetryEndpoint,
            TelemetryEnabled = TelemetryEnabled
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
            // The question a terminal can answer is about the database beside the program, so that is what is
            // asked, and the answer names it. There is no server left to test instead.
            var local = await _admin.ProbeDatabaseAsync(CancellationToken.None);
            ConnectionResult = local.Answered
                ? string.Format(_loc["admin.connection.local"], local.Database, local.Where)
                : _loc["admin.connection.localDown"];
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Called by the view with what Windows reports, because only the view can ask.</summary>
    public void SetPrinters(IEnumerable<string> printers)
    {
        Printers.Clear();
        foreach (var printer in printers.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name))
        {
            Printers.Add(printer);
        }

        OnPropertyChanged(nameof(PrinterCountLabel));
    }

    public string PrinterCountLabel =>
        _loc.Counted(Printers.Count, "admin.printer.installed", "admin.printer.installedOne");

    /// <summary>
    /// Fills the six rows from a stored layout. A stored layout that does not carry all six fields is
    /// replaced by the reference one, so the screen always edits a complete set.
    /// </summary>
    public void SetLabelFields(IReadOnlyList<LabelFieldBox>? boxes)
    {
        var source = boxes is { Count: > 0 } ? boxes : LabelLayoutSettings.Defaults;
        LabelFields.Clear();
        foreach (var reference in LabelLayoutSettings.Defaults)
        {
            LabelFields.Add(new LabelFieldRow(source.FirstOrDefault(box => box.Field == reference.Field) ?? reference));
        }

        OnPropertyChanged(nameof(LabelLayoutSummary));
    }

    public async Task CheckUpdateAsync()
    {
        if (_updateChecker is null)
        {
            UpdateAvailable = false;
            LatestVersion = null;
            UpdateLink = null;
            UpdateMessage = string.IsNullOrWhiteSpace(UpdateFeedUrl)
                ? _loc["admin.update.notConfigured"]
                : _loc["admin.update.unavailable"];
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _updateChecker.CheckAsync(CurrentVersion, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                UpdateAvailable = false;
                LatestVersion = null;
                UpdateLink = null;
                UpdateMessage = _loc["admin.update.unavailable"];
                return;
            }

            LatestVersion = result.Value.Version;
            UpdateAvailable = UpdateService.IsNewer(CurrentVersion, result.Value.Version);
            UpdateLink = UpdateAvailable ? result.Value.DownloadUrl : null;
            UpdateMessage = UpdateAvailable
                ? _loc["admin.update.available"]
                : _loc["admin.update.current"];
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

    private void SaveTelemetryChoice()
    {
        var settings = _clientSettingsStore.Load() with { TelemetryEnabled = _telemetryEnabled };
        if (_clientSettingsStore.TrySave(settings, out _))
        {
            ErrorMessage = null;
            NoticeMessage = _loc["admin.telemetry.saved"];
        }
        else
        {
            NoticeMessage = null;
            ErrorMessage = _loc["admin.clientSettingsFailed"];
        }
    }

    // ---- Registers -------------------------------------------------------------------------------

    public AdminRegisterRow? SelectedRegister
    {
        get => _selectedRegister;
        set
        {
            if (!SetProperty(ref _selectedRegister, value) || value is null)
            {
                return;
            }

            // A row picked from the grid fills the form with what the register is now; the code is the
            // register's identity on every invoice behind it, so it is shown but not edited.
            _registerIsNew = false;
            RegisterCode = value.RegisterCode;
            RegisterName = value.RegisterName;
            RegisterIsActive = value.IsActive;
            OnPropertyChanged(nameof(RegisterFormTitle));
            OnPropertyChanged(nameof(CanEditRegisterCode));
        }
    }

    /// <summary>The code the till prints on an invoice. Set when a register is added, and read-only after.</summary>
    public string RegisterCode
    {
        get => _registerCode;
        set => SetProperty(ref _registerCode, value);
    }

    public string RegisterName
    {
        get => _registerName;
        set => SetProperty(ref _registerName, value);
    }

    public bool RegisterIsActive
    {
        get => _registerIsActive;
        set => SetProperty(ref _registerIsActive, value);
    }

    public bool CanEditRegisterCode => _registerIsNew;

    public string RegisterFormTitle => _registerIsNew || _selectedRegister is null
        ? _loc["admin.registers.new"]
        : _loc["admin.registers.edit"];

    public async Task LoadRegistersAsync()
    {
        var result = await _admin.GetRegistersAsync(CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            ErrorMessage = DescribeError(result.Error, "admin.loadFailed");
            return;
        }

        var selected = _selectedRegister?.Register.RegisterCode;
        Registers.Clear();
        foreach (var register in result.Value)
        {
            Registers.Add(new AdminRegisterRow(register, _loc));
        }

        SelectedRegister = Registers.FirstOrDefault(row => row.RegisterCode == selected);
        ErrorMessage = null;
    }

    /// <summary>Clears the form for a new register: the next counter, with its code free to type.</summary>
    public void StartNewRegister()
    {
        _selectedRegister = null;
        _registerIsNew = true;
        RegisterCode = NextRegisterCode();
        RegisterName = string.Empty;
        RegisterIsActive = true;
        OnPropertyChanged(nameof(SelectedRegister));
        OnPropertyChanged(nameof(RegisterFormTitle));
        OnPropertyChanged(nameof(CanEditRegisterCode));
        ErrorMessage = null;
        NoticeMessage = null;
    }

    /// <summary>
    /// The next free POS-n, the naming the seed already uses. It is a suggestion the operator can overwrite,
    /// not a rule: the unique index on the branch decides.
    /// </summary>
    private string NextRegisterCode()
    {
        var used = Registers
            .Select(row => row.RegisterCode)
            .Where(code => code.StartsWith("POS-", StringComparison.OrdinalIgnoreCase))
            .Select(code => int.TryParse(code[4..], out var number) ? number : 0)
            .DefaultIfEmpty(0)
            .Max();

        return "POS-" + (used + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task SaveRegisterAsync()
    {
        if (string.IsNullOrWhiteSpace(RegisterCode) || string.IsNullOrWhiteSpace(RegisterName))
        {
            ErrorMessage = _loc["admin.registers.needCodeAndName"];
            return;
        }

        IsBusy = true;
        try
        {
            var editing = !_registerIsNew ? _selectedRegister : null;
            var result = editing is null
                ? await _admin.CreateRegisterAsync(RegisterCode, RegisterName, CancellationToken.None)
                : await _admin.UpdateRegisterAsync(editing.Register.Id, RegisterName, RegisterIsActive,
                    editing.Register.RowVersion, CancellationToken.None);

            if (!result.IsSuccess || result.Value is null)
            {
                ErrorMessage = result.Error?.Code switch
                {
                    "DUPLICATE_REGISTER" => _loc["admin.registers.duplicate"],
                    "REGISTER_IN_SHIFT" => _loc["admin.registers.inShift"],
                    "ROW_VERSION_CONFLICT" => _loc["admin.registers.conflict"],
                    "NOT_ALLOWED" => _loc["admin.registers.notAllowed"],
                    _ => DescribeError(result.Error, "admin.registers.failed")
                };

                if (result.Error?.Code is "ROW_VERSION_CONFLICT" or "REGISTER_IN_SHIFT")
                {
                    await LoadRegistersAsync();
                }

                return;
            }

            ErrorMessage = null;
            NoticeMessage = _loc["admin.registers.saved"];
            await LoadRegistersAsync();
            SelectedRegister = Registers.FirstOrDefault(row => row.Register.Id == result.Value.Id);
        }
        finally
        {
            IsBusy = false;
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
