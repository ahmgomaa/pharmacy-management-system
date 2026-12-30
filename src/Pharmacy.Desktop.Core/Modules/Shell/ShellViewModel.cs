using System.Collections.ObjectModel;
using System.ComponentModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Navigation;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Shell;

public sealed class ShellViewModel : ObservableObject, IDisposable
{
    private static readonly (string HeaderKey, (string TitleKey, string ScreenId)[] Items)[] MenuDefinition =
    [
        ("menu.sales", [("menu.sale", "sales.pos"), ("menu.returns", "sales.returns"), ("menu.returnsList", "sales.returnsList"), ("menu.shift", "sales.shift")]),
        ("menu.purchases", [("menu.receiving", "purchases.receiving"), ("menu.purchaseInvoices", "purchases.invoices"), ("menu.orders", "purchases.orders"), ("menu.supplierPayments", "purchases.supplierPayments")]),
        ("menu.inventory", [("menu.products", "catalog.medicines"), ("menu.importItems", "catalog.import"),
            ("menu.stockcount", "inventory.count"), ("menu.expiry", "inventory.expiry")]),
        ("menu.clinical", [("prescription.title", "clinical.prescriptions")]),
        ("menu.shortages", [("menu.shortagesList", "inventory.shortages"), ("menu.shortageRates", "inventory.consumption")]),
        ("menu.customers", [("menu.customersList", "customers.master"), ("menu.receivables", "customers.receivables"), ("menu.delivery", "delivery.orders")]),
        ("menu.suppliers", [("menu.suppliersList", "suppliers.master")]),
        ("menu.finance", [("menu.cash", "finance.cash"), ("menu.expenses", "finance.expenses")]),
        ("menu.reports", [("menu.dashboard", "dashboard.home"), ("menu.reportsList", "reports.center")]),
        ("menu.basicdata", [("menu.basicdata.companies", "basicdata.companies"), ("menu.basicdata.categories", "basicdata.categories"),
            ("menu.basicdata.locations", "basicdata.locations"), ("menu.basicdata.doctors", "basicdata.doctors"),
            ("menu.basicdata.couriers", "basicdata.couriers"), ("menu.basicdata.accounts", "basicdata.accounts")]),
        ("menu.system", [("menu.settings", "settings.general"), ("menu.backup", "system.backup"), ("menu.auditLog", "system.audit")]),
        ("menu.help", [("menu.about", "help.about")])
    ];

    private readonly AppConfig _config;
    private readonly UserSession _session;
    private readonly Loc _loc;
    private readonly Timer _clockTimer;
    private MenuItemViewModel? _selectedMenuItem;
    private bool _isConnected;

    public ShellViewModel(AppConfig config, UserSession session, NavigationService navigation, Loc loc,
        IApiClient apiClient, TimeSpan? idleTimeout = null)
    {
        _config = config;
        _session = session;
        _loc = loc;
        Navigation = navigation;
        ApiClient = apiClient;
        Idle = new IdleSignOut(idleTimeout ?? IdleSignOut.DefaultTimeout);

        MenuGroups = new ObservableCollection<MenuGroupViewModel>(
            MenuDefinition.Select(group => new MenuGroupViewModel(group.HeaderKey,
                group.Items.Select(item => new MenuItemViewModel(item.TitleKey, item.TitleKey, item.ScreenId)).ToList())));

        OpenScreenCommand = new RelayCommand<object>(parameter =>
        {
            var screenId = parameter switch
            {
                MenuItemViewModel item => item.ScreenId,
                MenuGroupViewModel group => group.ScreenId,
                string text => text,
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(screenId) && Navigation.Select(screenId))
            {
                SelectMenuFor(screenId);
            }
        });

        navigation.PropertyChanged += OnNavigationChanged;
        loc.PropertyChanged += OnLanguageChanged;

        _clockTimer = new Timer(_ => OnPropertyChanged(nameof(Clock)), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// The terminal's idle timeout for this session. The window feeds it every touch and asks it whether the
    /// session has run out; nothing signs out on its own here, so the rule can be tested without a screen.
    /// </summary>
    public IdleSignOut Idle { get; }

    /// <summary>The person touched the till: a key, a click, a wheel, or the scanner typing a code.</summary>
    public void Touch() => Idle.Touch();

    public RelayCommand<object> OpenScreenCommand { get; }

    public NavigationService Navigation { get; }

    public IApiClient ApiClient { get; }

    public ObservableCollection<MenuGroupViewModel> MenuGroups { get; }

    public IEnumerable<MenuItemViewModel> MenuItems => MenuGroups.SelectMany(group => group.Items);

    public object? CurrentContent => Navigation.CurrentContent;

    public string PharmacyName => _loc.IsArabic ? _config.PharmacyNameAr : _config.PharmacyNameEn;

    public string BranchLine => $"{_loc["header.branch"]}: {_session.DefaultBranchId?.ToString()[..8] ?? "-"}";

    public string RegisterLine => $"{_loc["header.register"]}: {_session.RegisterCode ?? "-"}";

    public string UserLine => $"{_loc["header.user"]}: {_session.FullName}";

    public string ShiftLine => $"{_loc["header.shift"]}: {_session.ExpiresAt.ToLocalTime():HH:mm}";

    public string WorkingDate => $"{_loc["header.date"]}: {_loc.FormatDate(CairoTime.Now.DateTime)}";

    public string Clock => CairoTime.Now.ToString("HH:mm:ss");

    public string VersionLine => $"{_loc["app.version"]} {_config.Version}";

    public string StatusText => _loc["status.alerts.none"];

    public string LanguageLabel => _loc["status.lang.value"];

    public string ConnectionLabel => IsConnected ? _loc["header.online"] : _loc["header.offline"];

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectionLabel));
            }
        }
    }

    public MenuItemViewModel? SelectedMenuItem
    {
        get => _selectedMenuItem;
        set
        {
            if (!SetProperty(ref _selectedMenuItem, value) || value is null)
            {
                return;
            }

            foreach (var item in MenuItems)
            {
                item.IsSelected = ReferenceEquals(item, value);
            }

            Navigation.Select(value.ScreenId);
        }
    }

    public void Start()
    {
        Navigation.StartSession(_session.SessionKey);
        var screenId = Navigation.CurrentId ?? "catalog.medicines";
        SelectMenuFor(screenId);
        _ = RefreshConnectionAsync();
    }

    public void SelectMenuFor(string screenId)
    {
        var match = MenuItems.FirstOrDefault(item => string.Equals(item.ScreenId, screenId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            SelectedMenuItem = match;
        }
    }

    public async Task RefreshConnectionAsync()
    {
        IsConnected = await ApiClient.IsHealthyAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        _clockTimer.Dispose();
        Navigation.PropertyChanged -= OnNavigationChanged;
        _loc.PropertyChanged -= OnLanguageChanged;
    }

    private void OnNavigationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NavigationService.CurrentContent))
        {
            OnPropertyChanged(nameof(CurrentContent));
        }

        if (e.PropertyName == nameof(NavigationService.CurrentId) && Navigation.CurrentId is { Length: > 0 } screenId)
        {
            _ = TelemetryReporter.ScreenChanged(screenId);
        }
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            foreach (var group in MenuGroups)
            {
                group.RefreshTitle();
            }

            OnPropertyChanged(nameof(PharmacyName));
            OnPropertyChanged(nameof(BranchLine));
            OnPropertyChanged(nameof(RegisterLine));
            OnPropertyChanged(nameof(UserLine));
            OnPropertyChanged(nameof(ShiftLine));
            OnPropertyChanged(nameof(WorkingDate));
            OnPropertyChanged(nameof(VersionLine));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(LanguageLabel));
            OnPropertyChanged(nameof(ConnectionLabel));
        }
    }
}
