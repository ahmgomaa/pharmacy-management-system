using System.Collections.ObjectModel;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>
/// The purchase invoices the pharmacy has been given. Clicking one opens it, and its figures can be corrected -
/// but only by an account that holds purchases.edit, which the database decides when the save reaches it, not
/// the screen. The frame names the user who is signed in so the restriction is visible where it applies.
/// </summary>
public sealed class PurchaseInvoicesViewModel : ObservableObject
{
    private readonly PurchaseInvoiceGateway _gateway;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;
    private PurchaseInvoiceSummary? _selected;
    private PurchaseInvoiceDetail? _opened;
    private decimal _cashPaid;
    private decimal _companyDiscount;
    private decimal? _realPurchasePrice;
    private DateTime? _dueDate;
    private string _notes = string.Empty;

    public PurchaseInvoicesViewModel(PurchaseInvoiceGateway gateway, Loc loc, string? userName = null)
    {
        _gateway = gateway;
        _loc = loc;
        UserName = string.IsNullOrWhiteSpace(userName) ? _loc["purchase.noUser"] : userName!;
        Invoices = new ObservableCollection<PurchaseInvoiceSummary>();
        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        OpenCommand = new AsyncRelayCommand(OpenSelectedAsync, () => _selected is not null && !IsBusy);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => _opened is not null && !IsBusy);
    }

    public ObservableCollection<PurchaseInvoiceSummary> Invoices { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand OpenCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    /// <summary>Who is signed in. The screen says it, because who may edit is the point of the screen.</summary>
    public string UserName { get; }

    public string UserLine => _loc["purchase.signedIn"] + " " + UserName;

    public string Title => _loc["purchase.invoices"];

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public PurchaseInvoiceSummary? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OpenCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public PurchaseInvoiceDetail? Opened
    {
        get => _opened;
        private set
        {
            if (SetProperty(ref _opened, value))
            {
                OnPropertyChanged(nameof(HasOpened));
                OnPropertyChanged(nameof(OpenedTitle));
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasOpened => _opened is not null;

    public string OpenedTitle => _opened is null
        ? string.Empty
        : $"{_opened.InvoiceNumber} - {_opened.SupplierName}";

    public string EnteredByLine => _opened is null
        ? string.Empty
        : _loc["purchase.enteredBy"] + " " + (_opened.EnteredBy ?? "-");

    public string LastEditedLine => _opened?.LastEditedBy is { } edited
        ? _loc["purchase.lastEditedBy"] + " " + edited
        : string.Empty;

    public string TotalLabel => _opened is null ? string.Empty : _loc.FormatMoney(_opened.Total);

    public decimal CashPaid
    {
        get => _cashPaid;
        set => SetProperty(ref _cashPaid, value < 0 ? 0 : value);
    }

    public decimal CompanyDiscount
    {
        get => _companyDiscount;
        set => SetProperty(ref _companyDiscount, value < 0 ? 0 : value);
    }

    public decimal? RealPurchasePrice
    {
        get => _realPurchasePrice;
        set => SetProperty(ref _realPurchasePrice, value);
    }

    public DateTime? DueDate
    {
        get => _dueDate;
        set => SetProperty(ref _dueDate, value);
    }

    public string Notes
    {
        get => _notes;
        set => SetProperty(ref _notes, value ?? string.Empty);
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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SearchCommand.RaiseCanExecuteChanged();
                OpenCommand.RaiseCanExecuteChanged();
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _gateway.ListAsync(SearchText, CancellationToken.None);
            Invoices.Clear();
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = Describe(result.Error);
                return;
            }

            foreach (var invoice in result.Value)
            {
                Invoices.Add(invoice);
            }

            StatusMessage = null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> OpenSelectedAsync()
    {
        if (_selected is not { } row)
        {
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await _gateway.GetAsync(row.Id, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = Describe(result.Error);
                return false;
            }

            Opened = result.Value;
            CashPaid = result.Value.CashPaid;
            CompanyDiscount = result.Value.CompanyDiscount;
            RealPurchasePrice = result.Value.RealPurchasePrice;
            DueDate = result.Value.DueDate is { } due ? due.ToDateTime(TimeOnly.MinValue) : null;
            Notes = result.Value.Notes ?? string.Empty;
            StatusMessage = null;
            OnPropertyChanged(nameof(EnteredByLine));
            OnPropertyChanged(nameof(LastEditedLine));
            OnPropertyChanged(nameof(TotalLabel));
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> SaveAsync()
    {
        if (_opened is not { } opened)
        {
            return false;
        }

        IsBusy = true;
        try
        {
            var edit = new PurchaseInvoiceEdit(opened.Id, CashPaid, CompanyDiscount, RealPurchasePrice,
                DueDate is { } due ? DateOnly.FromDateTime(due) : null,
                string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(), opened.RowVersion);

            var result = await _gateway.SaveAsync(edit, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = Describe(result.Error);
                return false;
            }

            Opened = result.Value;
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["purchase.invoiceSaved"];
            await LoadAsync();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string Describe(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["purchase.invoiceFailed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["purchase.invoiceFailed"] : error.Message!;
    }
}
