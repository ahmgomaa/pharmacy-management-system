using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Prescriptions;

/// <summary>
/// The prescriptions and controlled-register screen. The left tab records prescriptions and dispenses them
/// against a receipt; the right tab is the append-only MED-014 register the dispense writes into.
/// </summary>
public sealed class PrescriptionsViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string _statusFilter = string.Empty;
    private string _receiptNo = string.Empty;
    private string _registerQuery = string.Empty;
    private string _registerFromText = string.Empty;
    private string _registerToText = string.Empty;
    private string? _statusMessage;
    private bool _statusIsError;
    private bool _isBusy;
    private PrescriptionDto? _selected;
    private StatusOption? _selectedStatus;
    private Guid? _itemsFor;

    private readonly Pharmacy.Desktop.Core.Data.PrescriptionGateway? _prescriptions;
    private readonly Pharmacy.Desktop.Core.Data.CatalogueGateway? _catalogue;
    private readonly Pharmacy.Desktop.Core.Data.SaleGateway? _sales;

    public PrescriptionsViewModel(IApiClient apiClient, Loc loc,
        Pharmacy.Desktop.Core.Data.PrescriptionGateway? prescriptions = null,
        Pharmacy.Desktop.Core.Data.CatalogueGateway? catalogue = null,
        Pharmacy.Desktop.Core.Data.SaleGateway? sales = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _prescriptions = prescriptions;
        _catalogue = catalogue;
        _sales = sales;

        Prescriptions = new ObservableCollection<PrescriptionDto>();
        Items = new ObservableCollection<PrescriptionItemDto>();
        Register = new ObservableCollection<ControlledRegisterEntryDto>();
        StatusOptions = new ObservableCollection<StatusOption>();
        BuildStatusOptions();

        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        NewCommand = new RelayCommand(NewPrescription);
        DispenseCommand = new AsyncRelayCommand(DispenseAsync, CanDispense);
        LoadRegisterCommand = new AsyncRelayCommand(LoadRegisterAsync, () => !IsBusy);

        _loc.PropertyChanged += OnLanguageChanged;
    }

    public event Action<PrescriptionEditViewModel>? EditRequested;

    public ObservableCollection<PrescriptionDto> Prescriptions { get; }

    public ObservableCollection<PrescriptionItemDto> Items { get; }

    public ObservableCollection<ControlledRegisterEntryDto> Register { get; }

    public ObservableCollection<StatusOption> StatusOptions { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand NewCommand { get; }

    public AsyncRelayCommand DispenseCommand { get; }

    public AsyncRelayCommand LoadRegisterCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public StatusOption? SelectedStatus
    {
        get => _selectedStatus;
        set
        {
            if (SetProperty(ref _selectedStatus, value))
            {
                StatusFilter = value?.Code ?? string.Empty;
            }
        }
    }

    public string StatusFilter
    {
        get => _statusFilter;
        private set => SetProperty(ref _statusFilter, value);
    }

    public string ReceiptNo
    {
        get => _receiptNo;
        set
        {
            if (SetProperty(ref _receiptNo, value))
            {
                DispenseCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string RegisterQuery
    {
        get => _registerQuery;
        set => SetProperty(ref _registerQuery, value);
    }

    public string RegisterFromText
    {
        get => _registerFromText;
        set => SetProperty(ref _registerFromText, value);
    }

    public string RegisterToText
    {
        get => _registerToText;
        set => SetProperty(ref _registerToText, value);
    }

    public PrescriptionDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedTitle));
                OnPropertyChanged(nameof(RefillsLabel));
                DispenseCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SelectedTitle => _selected is null
        ? _loc["prescription.none"]
        : _selected.PrescriptionNumber + " · " + _selected.PatientName;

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

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetProperty(ref _statusIsError, value);
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SearchCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
                LoadRegisterCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string CountLabel => _loc.Counted(Prescriptions.Count, "prescription.count", "prescription.countOne");

    /// <summary>One item is "1 item", not "1 items": the frame read "1 items" and nobody had to guess.</summary>
    public string ItemsLabel => _loc.Counted(Items.Count, "prescription.itemsUnit", "prescription.itemsUnitOne");

    public string DispensedLabel => Items.Count(item => item.DispensedQuantity > 0) + "/" + Items.Count;

    public string RemainingLabel => Items.Sum(item => item.Remaining).ToString("0.###");

    public string RefillsLabel => _selected?.Refills ?? "-";

    public string RegisterCountLabel => _loc.Counted(Register.Count, "prescription.register.count", "prescription.register.countOne");

    public string RegisterQuantityLabel => Register.Sum(entry => entry.QuantityDispensed).ToString("0.###");

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var keep = Selected?.Id;
            var result = _prescriptions is null
                ? await _apiClient.GetPrescriptionsAsync(SearchText, StatusFilter, CancellationToken.None)
                : await _prescriptions.SearchAsync(SearchText, StatusFilter, 100, CancellationToken.None);
            Prescriptions.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                Items.Clear();
                Selected = null;
                return;
            }

            foreach (var prescription in result.Value)
            {
                Prescriptions.Add(prescription);
            }

            OnPropertyChanged(nameof(CountLabel));
            Selected = (keep is { } id ? Prescriptions.FirstOrDefault(prescription => prescription.Id == id) : null)
                       ?? Prescriptions.FirstOrDefault();
            await LoadItemsAsync(force: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RefreshAsync()
    {
        await LoadAsync();
        await LoadRegisterAsync();
    }

    public async Task LoadItemsAsync(bool force = false)
    {
        if (Selected is null)
        {
            Items.Clear();
            _itemsFor = null;
            RaiseItemLabels();
            return;
        }

        if (!force && _itemsFor == Selected.Id)
        {
            return;
        }

        // The terminal's own copy first: the pane under the list has to fill on an installed machine, where the
        // prescription and its lines are in the database and there is no server to ask.
        var result = _prescriptions is { } prescriptions
            ? await prescriptions.GetDetailAsync(Selected.Id, CancellationToken.None)
            : await _apiClient.GetPrescriptionAsync(Selected.Id, CancellationToken.None);
        Items.Clear();

        if (!result.IsSuccess || result.Value is null)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        foreach (var item in result.Value.Items)
        {
            Items.Add(item);
        }

        _itemsFor = Selected.Id;
        RaiseItemLabels();
    }

    public async Task LoadRegisterAsync()
    {
        IsBusy = true;
        try
        {
            // The register is a legal record kept in the terminal's own table: the screen reads it there.
            var result = _prescriptions is { } prescriptions
                ? await prescriptions.GetRegisterAsync(RegisterQuery, ParseDate(RegisterFromText),
                    ParseDate(RegisterToText), CancellationToken.None)
                : await _apiClient.GetControlledRegisterAsync(RegisterQuery, ParseDate(RegisterFromText),
                    ParseDate(RegisterToText), CancellationToken.None);
            Register.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                return;
            }

            foreach (var entry in result.Value)
            {
                Register.Add(entry);
            }

            OnPropertyChanged(nameof(RegisterCountLabel));
            OnPropertyChanged(nameof(RegisterQuantityLabel));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void NewPrescription()
    {
        // The dialog writes into the terminal's tables: a prescription that can only be read is half a screen.
        var editor = new PrescriptionEditViewModel(_apiClient, _loc, _prescriptions, _catalogue);
        editor.Saved += saved =>
        {
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["prescription.savedNumber"] + " " + saved.PrescriptionNumber;
            StatusIsError = false;
            _ = ReloadAndSelectAsync(saved.Id);
        };
        EditRequested?.Invoke(editor);
    }

    public async Task DispenseAsync()
    {
        if (Selected is null)
        {
            SetError(_loc["prescription.selectFirst"]);
            return;
        }

        if (string.IsNullOrWhiteSpace(ReceiptNo))
        {
            SetError(_loc["prescription.receiptRequired"]);
            return;
        }

        if (!Selected.IsDispensable)
        {
            SetError(_loc["prescription.notDispensable"]);
            return;
        }

        // The receipt is the one this terminal printed a moment ago, so it is looked up in this terminal's own
        // database. Asking the server for it is how a dispense failed on a sale the program had just written:
        // the till posts in process, the receipt search went to the API, and with no server the patient's
        // receipt "did not exist". On a terminal the search is local and a miss stays a miss - the reason the
        // database could not be read is shown instead of being hidden behind a server that is not there.
        IReadOnlyList<SaleSummaryDto>? receiptSales;
        if (_sales is { } sales && sales.BranchId is { } branchId)
        {
            var local = await sales.SearchSalesAsync(branchId, ReceiptNo.Trim(), null, 10, CancellationToken.None);
            if (local is null)
            {
                SetError("This terminal could not read its own sales to find receipt " + ReceiptNo.Trim() + ": " +
                    (sales.UnavailableReason ?? "the database did not answer") + ". Nothing was dispensed.");
                return;
            }

            receiptSales = local
                .Select(row => new SaleSummaryDto(row.Id, row.InvoiceNumber, row.SaleDate, row.TotalAmount, "PAID",
                    row.Status))
                .ToList();
        }
        else
        {
            var fromServer = await _apiClient.FindSalesAsync(ReceiptNo.Trim(), CancellationToken.None);
            receiptSales = fromServer.IsSuccess ? fromServer.Value : null;
        }

        if (receiptSales is null || receiptSales.Count == 0)
        {
            SetError(_loc["prescription.receiptNotFound"]);
            return;
        }

        // The dispense itself runs in this terminal: the sale link, the quantities, the stock the lines came
        // from, the refill counter and the controlled register all move in one transaction inside
        // EfPrescriptionDispenseRepository, which is the same code the API runs. The screen used to post to the
        // server, so an installed terminal could take a patient's money and then not dispense the prescription
        // it had just been paid for.
        var dispensed = _prescriptions is { } prescriptions
            ? await prescriptions.DispenseAsync(Selected.Id, receiptSales[0].Id, CancellationToken.None)
            : await _apiClient.DispensePrescriptionAsync(Selected.Id, receiptSales[0].Id, CancellationToken.None);
        if (!dispensed.IsSuccess || dispensed.Value is null)
        {
            // Loudly, and with the reason: "no in-process path" tells a pharmacist nothing they can act on.
            SetError("This terminal could not dispense " + Selected.PrescriptionNumber + ": " +
                DescribeError(dispensed.Error) + " Nothing was dispensed.");
            return;
        }

        ReceiptNo = string.Empty;
        StatusTone = StatusToneOf.Saved;
        StatusMessage = _loc["prescription.dispensed"];
        StatusIsError = false;
        await LoadAsync();
        await LoadRegisterAsync();
    }

    private async Task ReloadAndSelectAsync(Guid prescriptionId)
    {
        await LoadAsync();
        var created = Prescriptions.FirstOrDefault(prescription => prescription.Id == prescriptionId);
        if (created is not null)
        {
            Selected = created;
            await LoadItemsAsync(force: true);
        }
    }

    private bool CanDispense() => Selected is not null && !string.IsNullOrWhiteSpace(ReceiptNo);

    private void RaiseItemLabels()
    {
        OnPropertyChanged(nameof(ItemsLabel));
        OnPropertyChanged(nameof(DispensedLabel));
        OnPropertyChanged(nameof(RemainingLabel));
        OnPropertyChanged(nameof(RefillsLabel));
    }

    private void BuildStatusOptions()
    {
        var codes = new[] { string.Empty, "PENDING", "VALIDATED", "EXPIRED", "EXHAUSTED", "REJECTED" };
        StatusOptions.Clear();
        foreach (var code in codes)
        {
            StatusOptions.Add(new StatusOption(code, LabelForStatus(code)));
        }

        _selectedStatus = StatusOptions.FirstOrDefault(option => option.Code == _statusFilter) ?? StatusOptions[0];
        OnPropertyChanged(nameof(SelectedStatus));
    }

    private string LabelForStatus(string code) => code switch
    {
        "PENDING" => _loc["prescription.status.pending"],
        "VALIDATED" => _loc["prescription.status.validated"],
        "EXPIRED" => _loc["prescription.status.expired"],
        "EXHAUSTED" => _loc["prescription.status.exhausted"],
        "REJECTED" => _loc["prescription.status.rejected"],
        _ => _loc["prescription.status.all"]
    };

    private static DateOnly? ParseDate(string text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            BuildStatusOptions();
            OnPropertyChanged(nameof(SelectedTitle));
            OnPropertyChanged(nameof(CountLabel));
            OnPropertyChanged(nameof(ItemsLabel));
            OnPropertyChanged(nameof(RegisterCountLabel));
        }
    }

    private void SetError(string message)
    {
        StatusMessage = message;
        StatusIsError = true;
    }

    private string DescribeError(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["prescription.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["prescription.failed"] : error.Message!;
    }
}

public sealed record StatusOption(string Code, string Label);
