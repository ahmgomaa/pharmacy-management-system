using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Receiving;

public sealed class ReceivingViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string _invoiceNumber = string.Empty;
    private string? _statusMessage;
    private string? _lastReceiptNumber;
    private bool _isBusy;

    public ReceivingViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Results = new ObservableCollection<MedicineDto>();
        Lines = new ObservableCollection<ReceivingLineItem>();

        SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy);
        PostCommand = new AsyncRelayCommand(PostAsync, () => !IsBusy && Lines.Count > 0);
        RemoveLineCommand = new RelayCommand<ReceivingLineItem>(RemoveLine);
        ClearCommand = new RelayCommand(Clear, () => Lines.Count > 0);

        Lines.CollectionChanged += (_, _) => RaiseTotals();
    }

    public ObservableCollection<MedicineDto> Results { get; }
    public ObservableCollection<ReceivingLineItem> Lines { get; }

    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand PostCommand { get; }
    public RelayCommand<ReceivingLineItem> RemoveLineCommand { get; }
    public RelayCommand ClearCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public string InvoiceNumber
    {
        get => _invoiceNumber;
        set => SetProperty(ref _invoiceNumber, value);
    }

    public decimal TotalCost => Math.Round(Lines.Sum(line => line.LineCost), 2, MidpointRounding.AwayFromZero);

    public string Serial => "1";

    public string StoreLabel => _loc["purchase.storeValue"];

    public string PharmacyLabel => _loc["sale.pharmacyValue"];

    public string SupplierLabel => _loc["purchase.supplierValue"];

    public string SupplierBalanceLabel => string.Empty;

    public string InvoiceDateLabel => DateTime.Now.ToString("yyyy-MM-dd");

    public string MachineLabel => Environment.MachineName;

    public string ShiftDateLabel => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    private decimal _discountValue;

    public decimal DiscountValue
    {
        get => _discountValue;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _discountValue, clamped))
            {
                RaiseTotals();
            }
        }
    }

    private decimal _extraTaxPercent;

    public decimal ExtraTaxPercent
    {
        get => _extraTaxPercent;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _extraTaxPercent, clamped))
            {
                RaiseTotals();
            }
        }
    }

    public decimal GrandTotal => Math.Round(
        Math.Max(0, TotalCost - DiscountValue) * (1 + (ExtraTaxPercent / 100m)), 2, MidpointRounding.AwayFromZero);

    public string GrandTotalLabel => _loc.FormatMoney(GrandTotal);

    public string TotalCostLabel => _loc.FormatMoney(TotalCost);

    public int TotalUnits => (int)Math.Round(Lines.Sum(line => line.Quantity), MidpointRounding.AwayFromZero);

    public string? LastReceiptNumber
    {
        get => _lastReceiptNumber;
        private set
        {
            if (SetProperty(ref _lastReceiptNumber, value))
            {
                OnPropertyChanged(nameof(HasReceipt));
            }
        }
    }

    public bool HasReceipt => !string.IsNullOrWhiteSpace(LastReceiptNumber);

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
                PostCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task SearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchText))
        {
            Results.Clear();
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _apiClient.GetPageAsync(SearchText, 1, 20, CancellationToken.None);
            Results.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["receiving.failed"];
                return;
            }

            foreach (var product in result.Value.Items)
            {
                Results.Add(product);
            }

            if (Results.Count == 0)
            {
                StatusMessage = _loc["sale.noResults"];
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void AddProduct(MedicineDto product)
    {
        var existing = Lines.FirstOrDefault(line => line.ProductId == product.Id);
        if (existing is not null)
        {
            existing.Quantity += 1;
        }
        else
        {
            Lines.Add(new ReceivingLineItem(product));
        }

        StatusMessage = null;
        Results.Clear();
        SearchText = string.Empty;
        RaiseTotals();
    }

    public void RemoveLine(ReceivingLineItem? line)
    {
        if (line is not null)
        {
            Lines.Remove(line);
            RaiseTotals();
        }
    }

    public void Clear()
    {
        Lines.Clear();
        LastReceiptNumber = null;
        RaiseTotals();
    }

    public async Task<bool> PostAsync()
    {
        if (Lines.Count == 0)
        {
            return false;
        }

        if (Lines.Any(line => string.IsNullOrWhiteSpace(line.BatchNumber)))
        {
            StatusMessage = _loc["receiving.batchRequired"];
            return false;
        }

        if (Lines.Any(line => line.Quantity <= 0))
        {
            StatusMessage = _loc["receiving.quantityRequired"];
            return false;
        }

        IsBusy = true;
        try
        {
            var lines = Lines
                .Select(line => new GoodsReceiptLineInput(line.ProductId, line.BatchNumber.Trim(), line.Expiry,
                    line.Quantity, line.UnitCost))
                .ToList();

            var result = await _apiClient.CreateGoodsReceiptAsync(null, lines, InvoiceNumber, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
                return false;
            }

            LastReceiptNumber = result.Value.ReceiptNumber;
            StatusMessage = _loc["receiving.saved"] + " " + result.Value.ReceiptNumber;
            Lines.Clear();
            InvoiceNumber = string.Empty;
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(GrandTotal));
        OnPropertyChanged(nameof(GrandTotalLabel));
        OnPropertyChanged(nameof(TotalCost));
        OnPropertyChanged(nameof(TotalCostLabel));
        OnPropertyChanged(nameof(TotalUnits));
        PostCommand.RaiseCanExecuteChanged();
        ClearCommand.RaiseCanExecuteChanged();
    }

    private string DescribeError(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["receiving.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["receiving.failed"] : error.Message!;
    }
}
