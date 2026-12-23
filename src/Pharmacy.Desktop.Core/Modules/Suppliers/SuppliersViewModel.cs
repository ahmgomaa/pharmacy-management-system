using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Suppliers;

/// <summary>
/// The suppliers the pharmacy buys from, with what each is owed. It is the list a buyer reads at the counter
/// before ordering: who they deal with, how to reach them, and the balance that says whether the last delivery
/// was paid for. The read is the terminal's own, through the same repository the payments screen uses, so a
/// balance cannot mean one thing here and another there.
/// </summary>
public sealed class SuppliersViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly SupplierPaymentsGateway? _gateway;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;

    public SuppliersViewModel(IApiClient apiClient, Loc loc, SupplierPaymentsGateway? gateway = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _gateway = gateway;
        Rows = new ObservableCollection<SupplierRow>();
        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
    }

    public ObservableCollection<SupplierRow> Rows { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool IsEmpty => Rows.Count == 0;

    public string CountLabel => _loc.Counted(Rows.Count, "suppliers.rows", "suppliers.rowsOne");

    public decimal OwedTotal => Rows.Sum(row => row.Owed);

    public string OwedTotalLabel => _loc.FormatMoney(OwedTotal);

    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
        // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
        StatusMessage = null;
        try
        {
            IReadOnlyList<SupplierBalanceSummary>? local = null;
            if (_gateway is { } gateway)
            {
                local = await gateway.GetBalancesAsync(SearchText, 200, CancellationToken.None);
                if (local is null)
                {
                    // On a terminal the read is this database's and it stays that way: falling through to a
                    // server that is not there would show an empty list as if the pharmacy had no suppliers.
                    StatusMessage = "This terminal could not read its own suppliers: " +
                        (gateway.UnavailableReason ?? "the database did not answer") + ".";
                    Rows.Clear();
                    NotifyTotals();
                    return;
                }
            }

            if (local is null)
            {
                // No database on this terminal at all: say so, rather than asking a server this build no
                // longer has. The list is a read of the branch's own suppliers.
                StatusMessage = _loc["suppliers.loadFailed"];
                Rows.Clear();
                NotifyTotals();
                return;
            }

            Rows.Clear();
            foreach (var supplier in local)
            {
                Rows.Add(new SupplierRow(supplier, _loc));
            }

            NotifyTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void NotifyTotals()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(OwedTotal));
        OnPropertyChanged(nameof(OwedTotalLabel));
    }
}

/// <summary>One supplier as the list shows it: who they are, how to reach them, and what is owed.</summary>
public sealed class SupplierRow(SupplierBalanceSummary supplier, Loc loc)
{
    public string Code => supplier.SupplierCode;

    public string Name => supplier.Name;

    public string Phone => string.IsNullOrWhiteSpace(supplier.Phone) ? "—" : supplier.Phone!;

    public decimal Purchased => supplier.Purchased;

    public decimal Paid => supplier.Paid;

    public decimal Owed => supplier.Owed;

    public string OwedLabel => loc.FormatMoney(supplier.Owed);
}
