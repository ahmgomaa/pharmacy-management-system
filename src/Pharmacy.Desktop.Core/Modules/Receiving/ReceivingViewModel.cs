using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Receiving;

public sealed class ReceivingViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly ReceivingGateway _gateway;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string _invoiceNumber = string.Empty;
    private string? _statusMessage;
    private string? _lastReceiptNumber;
    private bool _isBusy;

    public ReceivingViewModel(IApiClient apiClient, Loc loc, ReceivingGateway? gateway = null)
    {
        _apiClient = apiClient;
        _gateway = gateway ?? new ReceivingGateway(apiClient, null, null, new SessionContext());
        _loc = loc;

        Results = new ObservableCollection<MedicineDto>();
        Lines = new ObservableCollection<ReceivingLineItem>();

        SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy);
        QuickAddCommand = new AsyncRelayCommand(QuickAddAsync, () => !IsBusy);
        PostCommand = new AsyncRelayCommand(PostAsync, () => !IsBusy && Lines.Count > 0);
        RemoveLineCommand = new RelayCommand<ReceivingLineItem>(RemoveLine);
        ClearCommand = new RelayCommand(Clear, () => Lines.Count > 0);

        Lines.CollectionChanged += (_, args) =>
        {
            foreach (var line in args.OldItems?.OfType<ReceivingLineItem>() ?? [])
            {
                line.PropertyChanged -= OnLineChanged;
            }

            foreach (var line in args.NewItems?.OfType<ReceivingLineItem>() ?? [])
            {
                line.PropertyChanged += OnLineChanged;
            }

            RaiseTotals();
        };
    }

    /// <summary>
    /// The header follows the lines: a receiver who types a quantity or a cost on a line has changed what the
    /// invoice says, and a total that only moved when a line was added left a posted invoice reading zero.
    /// </summary>
    private void OnLineChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ReceivingLineItem.Quantity)
            or nameof(ReceivingLineItem.UnitCost)
            or nameof(ReceivingLineItem.Bonus)
            or nameof(ReceivingLineItem.SelectedUnit)
            or nameof(ReceivingLineItem.LineCost))
        {
            RaiseTotals();
        }
    }

    public ObservableCollection<MedicineDto> Results { get; }

    /// <summary>
    /// Whether the results panel has anything in it. A count bound to a visibility converter never shows: the
    /// panel stayed collapsed however many products were found, which is why the search looked broken.
    /// </summary>
    public bool HasResults => Results.Count > 0;

    private void RaiseResults()
    {
        OnPropertyChanged(nameof(HasResults));
    }

    public ObservableCollection<SupplierDto> Suppliers { get; } = new();

    private SupplierDto? _selectedSupplier;

    /// <summary>The distributor the delivery came from. A receipt used to book to whichever supplier sorted first.</summary>
    public SupplierDto? SelectedSupplier
    {
        get => _selectedSupplier;
        set
        {
            if (SetProperty(ref _selectedSupplier, value))
            {
                OnPropertyChanged(nameof(SupplierLabel));
                OnPropertyChanged(nameof(SupplierBalanceLabel));
            }
        }
    }

    /// <summary>The shelf the delivery is put on, kept on the header and stamped on every line.</summary>
    private string _shelfLocation = string.Empty;

    public string ShelfLocation
    {
        get => _shelfLocation;
        set
        {
            if (SetProperty(ref _shelfLocation, value))
            {
                foreach (var line in Lines.Where(line => string.IsNullOrWhiteSpace(line.Shelf)))
                {
                    line.Shelf = value;
                }
            }
        }
    }
    public ObservableCollection<ReceivingLineItem> Lines { get; }

    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand QuickAddCommand { get; }
    public AsyncRelayCommand PostCommand { get; }
    public RelayCommand<ReceivingLineItem> RemoveLineCommand { get; }
    public RelayCommand ClearCommand { get; }

    private decimal _cashPaid;
    private decimal _companyDiscount;
    private decimal? _realPurchasePrice;
    private DateTime? _dueDate;
    private string _notes = string.Empty;

    /// <summary>What was handed to the distributor with the delivery. Recorded on the invoice; the drawer
    /// movement itself is the supplier payment path's job.</summary>
    public decimal CashPaid
    {
        get => _cashPaid;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _cashPaid, clamped))
            {
                OnPropertyChanged(nameof(RemainingLabel));
            }
        }
    }

    /// <summary>The distributor's own discount, beside the ordinary one.</summary>
    public decimal CompanyDiscount
    {
        get => _companyDiscount;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _companyDiscount, clamped))
            {
                OnPropertyChanged(nameof(RemainingLabel));
            }
        }
    }

    /// <summary>The price actually negotiated, when it differs from the printed one.</summary>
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

    /// <summary>What is still owed on this invoice after the cash handed over.</summary>
    public string RemainingLabel => _loc.FormatMoney(Math.Max(0m, GrandTotal - CashPaid));

    private string _quickAddText = string.Empty;

    /// <summary>The quick-add box: a barcode or short code typed or scanned straight onto the delivery.</summary>
    public string QuickAddText
    {
        get => _quickAddText;
        set => SetProperty(ref _quickAddText, value);
    }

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

    public string SupplierLabel => SelectedSupplier?.Name ?? _loc["purchase.supplierValue"];

    public string SupplierBalanceLabel => SelectedSupplier is null ? string.Empty : _loc.FormatMoney(SelectedSupplier.Balance);

    public string InvoiceDateLabel => CairoTime.Now.ToString("yyyy-MM-dd");

    public string MachineLabel => Environment.MachineName;

    public string ShiftDateLabel => CairoTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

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

    /// <summary>What the delivery is worth on the shelf at the public price, beside what is paid for it.</summary>
    public decimal RetailTotal => Math.Round(Lines.Sum(line => line.PublicIncl), 2, MidpointRounding.AwayFromZero);

    public string RetailTotalLabel => _loc.FormatMoney(RetailTotal);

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
                // A new line starts as a refusal again: a success followed by a refusal must not paint the
                // refusal green.
                StatusTone = StatusToneOf.Refused;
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

    /// <summary>Fills the supplier picker. A receipt needs a real distributor, not the first row in the table.</summary>
    public async Task LoadSuppliersAsync()
    {
        var suppliers = await _gateway.GetSuppliersAsync(null, CancellationToken.None);
        if (!suppliers.IsSuccess || suppliers.Value is null)
        {
            return;
        }

        Suppliers.Clear();
        foreach (var supplier in suppliers.Value)
        {
            Suppliers.Add(supplier);
        }

        SelectedSupplier ??= Suppliers.FirstOrDefault();
    }

    public async Task SearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchText))
        {
            Results.Clear();
            RaiseResults();
            return;
        }

        IsBusy = true;
        try
        {
            if (_gateway.UnavailableReason is { } unavailable)
            {
                StatusMessage = _loc["sale.databaseUnavailable"] + " " + unavailable;
            }

            var result = await _gateway.GetPageAsync(SearchText, 1, 20, CancellationToken.None);
            Results.Clear();
            RaiseResults();

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["receiving.failed"];
                return;
            }

            foreach (var product in result.Value.Items)
            {
                Results.Add(product);
                RaiseResults();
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

    public void AddProduct(MedicineDto product) => _ = AddProductAsync(product);

    /// <summary>
    /// The quick-add box: the code is looked up in the catalogue and the item goes on the delivery without
    /// opening the search. A code that sits on more than one item puts the matches in the results list instead
    /// of picking one, because the delivery has to name the item that actually arrived.
    /// </summary>
    public async Task<bool> QuickAddAsync()
    {
        var code = QuickAddText?.Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var found = await _gateway.GetByBarcodeAsync(code, CancellationToken.None);
        if (!found.IsSuccess || found.Value is null || found.Value.Count == 0)
        {
            // No barcode matched, so the same box takes a name or a code the way the search does.
            SearchText = code;
            await SearchAsync();
            if (Results.Count == 1)
            {
                await AddProductAsync(Results[0]);
                QuickAddText = string.Empty;
                return true;
            }

            StatusMessage = found.IsSuccess ? _loc["receiving.quickAddNotFound"] : DescribeError(found.Error);
            return false;
        }

        if (found.Value.Count > 1)
        {
            Results.Clear();
            foreach (var match in found.Value)
            {
                Results.Add(match);
            }

            RaiseResults();
            QuickAddText = string.Empty;
            StatusMessage = _loc["receiving.quickAddSeveral"];
            return false;
        }

        await AddProductAsync(found.Value[0]);
        QuickAddText = string.Empty;
        return true;
    }

    /// <summary>
    /// Adds the item and waits for its units, so a caller that renders the line afterwards shows the unit
    /// rather than an empty box.
    /// </summary>
    public async Task AddProductAsync(MedicineDto product)
    {
        var existing = Lines.FirstOrDefault(line => line.ProductId == product.Id);
        if (existing is not null)
        {
            existing.Quantity += 1;
        }
        else
        {
            var line = new ReceivingLineItem(product);
            if (string.IsNullOrWhiteSpace(line.Shelf))
            {
                line.Shelf = ShelfLocation;
            }

            Lines.Add(line);
            await FillUnitsAsync(line);
        }

        StatusMessage = null;
        Results.Clear();

        // The results panel is hidden when it has nothing to show; clearing the list without saying so left an
        // empty grid band drawn above the delivery, with its headers squeezed to two letters.
        RaiseResults();
        SearchText = string.Empty;
        RaiseTotals();
    }

    /// <summary>The line's own shelf wins; the header shelf is the fallback for a line nobody gave one.</summary>
    private string? ShelfFor(ReceivingLineItem line)
    {
        if (!string.IsNullOrWhiteSpace(line.Shelf))
        {
            return line.Shelf.Trim();
        }

        return string.IsNullOrWhiteSpace(ShelfLocation) ? null : ShelfLocation.Trim();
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

        // Pinned before the screen goes busy: the grid re-rendering under IsBusy must not change what the
        // receipt carries after the operator has pressed post.
        var supplierId = SelectedSupplier?.Id;
        var invoiceNumber = string.IsNullOrWhiteSpace(InvoiceNumber) ? null : InvoiceNumber.Trim();
        // What the pharmacy owes, before anything is written: the paid units at their cost, less each line's
        // discount. The bonus is stock and never money.
        var payable = Math.Round(Lines.Sum(line => line.Quantity * line.UnitCost - line.DiscountAmount), 2,
            MidpointRounding.AwayFromZero);
        if (payable <= 0m)
        {
            StatusMessage = _loc["receiving.zeroPayable"];
            return false;
        }

        var lines = Lines
            .Select(line => new GoodsReceiptLineInput(line.ProductId, line.BatchNumber.Trim(), line.Expiry,
                line.BaseQuantity, line.BaseUnitCost, line.Bonus, ShelfFor(line), line.DiscountAmount, line.TaxPercent))
            .ToList();

        IsBusy = true;
        try
        {
            var details = new ReceivingInvoiceDetails(
                DueDate is { } due ? DateOnly.FromDateTime(due) : null,
                CashPaid,
                CompanyDiscount,
                RealPurchasePrice,
                string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
            var result = await _gateway.PostAsync(supplierId, lines, invoiceNumber, CancellationToken.None, details);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
                return false;
            }

            LastReceiptNumber = result.Value.ReceiptNumber;
            StatusMessage = _loc["receiving.saved"] + " " + result.Value.ReceiptNumber;
            StatusTone = StatusToneOf.Saved;
            Lines.Clear();
            InvoiceNumber = string.Empty;
            CashPaid = 0m;
            CompanyDiscount = 0m;
            RealPurchasePrice = null;
            Notes = string.Empty;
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
        OnPropertyChanged(nameof(RetailTotal));
        OnPropertyChanged(nameof(RetailTotalLabel));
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

    /// <summary>
    /// Fills a line's unit list from the catalogue, so a delivery typed in boxes is recorded in boxes. Until it
    /// answers the line counts pieces, which is what it did before there was a choice at all.
    /// </summary>
    private async Task FillUnitsAsync(ReceivingLineItem line)
    {
        var units = await _gateway.GetUnitsAsync(line.ProductId, CancellationToken.None);
        if (!units.IsSuccess || units.Value is null || units.Value.Count == 0)
        {
            return;
        }

        line.SetUnits(units.Value);
        RaiseTotals();
    }
}
