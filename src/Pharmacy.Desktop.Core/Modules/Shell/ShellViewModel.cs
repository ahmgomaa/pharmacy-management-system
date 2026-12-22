using System.Collections.ObjectModel;
using System.ComponentModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Navigation;

namespace Pharmacy.Desktop.Core.Modules.Shell;

public sealed class ShellViewModel : ObservableObject, IDisposable
{
    private static readonly (string Id, string TitleKey, string ScreenId)[] MenuDefinition =
    [
        ("sales", "menu.sales", "sales.pos"),
        ("returns", "menu.returns", "sales.returns"),
        ("shift", "menu.shift", "sales.shift"),
        ("receiving", "menu.receiving", "purchases.receiving"),
        ("purchases", "menu.purchases", "purchases.orders"),
        ("inventory", "menu.inventory", "catalog.medicines"),
        ("shortages", "menu.shortages", "inventory.shortages"),
        ("customers", "menu.customers", "customers.master"),
        ("suppliers", "menu.suppliers", "suppliers.master"),
        ("finance", "menu.finance", "finance.cash"),
        ("reports", "menu.reports", "reports.center"),
        ("settings", "menu.settings", "settings.general")
    ];

    private readonly AppConfig _config;
    private readonly UserSession _session;
    private readonly Loc _loc;
    private readonly Timer _clockTimer;
    private MenuItemViewModel? _selectedMenuItem;
    private bool _isConnected;

    public ShellViewModel(AppConfig config, UserSession session, NavigationService navigation, Loc loc, IApiClient apiClient)
    {
        _config = config;
        _session = session;
        _loc = loc;
        Navigation = navigation;
        ApiClient = apiClient;

        MenuItems = new ObservableCollection<MenuItemViewModel>(
            MenuDefinition.Select(item => new MenuItemViewModel(item.Id, item.TitleKey, item.ScreenId)));

        SelectMenuCommand = new RelayCommand<MenuItemViewModel>(item =>
        {
            if (item is not null)
            {
                SelectedMenuItem = item;
            }
        });

        navigation.PropertyChanged += OnNavigationChanged;
        loc.PropertyChanged += OnLanguageChanged;

        _clockTimer = new Timer(_ => OnPropertyChanged(nameof(Clock)), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    public RelayCommand<MenuItemViewModel> SelectMenuCommand { get; }

    public NavigationService Navigation { get; }

    public IApiClient ApiClient { get; }

    public ObservableCollection<MenuItemViewModel> MenuItems { get; }

    public object? CurrentContent => Navigation.CurrentContent;

    public string PharmacyName => _loc.IsArabic ? _config.PharmacyNameAr : _config.PharmacyNameEn;

    public string BranchLine => $"{_loc["header.branch"]}: {_session.DefaultBranchId?.ToString()[..8] ?? "-"}";

    public string RegisterLine => $"{_loc["header.register"]}: POS-1";

    public string UserLine => $"{_loc["header.user"]}: {_session.FullName}";

    public string ShiftLine => $"{_loc["header.shift"]}: {_session.ExpiresAt.ToLocalTime():HH:mm}";

    public string WorkingDate => $"{_loc["header.date"]}: {_loc.FormatDate(DateTime.Now)}";

    public string Clock => DateTime.Now.ToString("HH:mm:ss");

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
        var screenId = Navigation.CurrentId ?? MenuDefinition[2].ScreenId;
        SelectMenuFor(screenId);
        _ = RefreshConnectionAsync();
    }

    public void SelectMenuFor(string screenId)
    {
        var match = MenuItems.FirstOrDefault(item => string.Equals(item.ScreenId, screenId, StringComparison.OrdinalIgnoreCase))
                    ?? MenuItems.FirstOrDefault();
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
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            foreach (var item in MenuItems)
            {
                item.RefreshTitle();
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
