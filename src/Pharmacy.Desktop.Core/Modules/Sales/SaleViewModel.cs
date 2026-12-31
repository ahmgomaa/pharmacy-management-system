using System.Collections.ObjectModel;
using System.Text;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using CairoTime = Pharmacy.Domain.Rules.CairoTime;
using ExpiryDatePolicy = Pharmacy.Domain.Rules.ExpiryDatePolicy;

namespace Pharmacy.Desktop.Core.Modules.Sales;

public sealed class SaleViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    // The name of the customer this sale was actually put on, so typing a different one is recognisable.
    private string? _pickedCustomerName;
    private readonly SaleGateway _gateway;
    private readonly Loc _loc;
    // Where a receipt goes: the printer, or a file in a capture. Null on a till built without one, and then
    // printing says so instead of pretending it printed.
    private readonly IReceiptOutput? _receiptOutput;
    // The lost-sale log's write. Null on a till built without one, and then the capture says why it wrote
    // nothing rather than reporting a demand it never recorded.
    private readonly LostSaleGateway? _lostSales;
    // The sale being corrected, when the till is in edit mode. Null the rest of the time.
    private SaleEditDetail? _editing;
    private string _searchText = string.Empty;
    private string _customerName = string.Empty;
    private decimal? _creditAvailable;
    private bool _isBlacklisted;
    private string? _statusMessage;
    private bool _isBusy;
    private decimal _discount;
    private decimal? _discountPercent;
    private bool _syncingDiscount;

    /// <summary>
    /// The sale being paid for, held from the first press of Pay until it is answered. A second press sends
    /// the same id, so the write answers with the sale already posted instead of posting another one.
    /// </summary>
    private Guid? _attemptId;

    /// <summary>True while a payment is being posted: the code-behind calls PayAsync directly, past the command's guard.</summary>
    private bool _paying;
    private decimal _tendered;
    private bool _isSplitTender;
    private string _paymentMethod = "CASH";
    private ShiftDto? _shift;
    private string? _lastReceipt;
    private List<SaleLineItem>? _held;
    private string _prescriptionQuery = string.Empty;
    private PrescriptionDto? _prescription;

    public SaleViewModel(IApiClient apiClient, Loc loc, string userName = "", SaleGateway? gateway = null,
        IReceiptOutput? receiptOutput = null, LostSaleGateway? lostSales = null)
    {
        _apiClient = apiClient;
        _receiptOutput = receiptOutput;
        _lostSales = lostSales;
        _gateway = gateway ?? new SaleGateway(null, new SessionContext());
        _loc = loc;
        ReceiverLabel = string.IsNullOrWhiteSpace(userName) ? "-" : userName;
        UserLabel = ReceiverLabel;

        Results = new ObservableCollection<MedicineDto>();
        // The results panel is shown from a bool, because a count bound straight to Visibility never
        // shows it: the converter reads a number, fails, and collapses the panel that carries the list.
        Results.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasResults));
        Alternatives = new ObservableCollection<MedicineDto>();
        Cart = new ObservableCollection<SaleLineItem>();

        SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy);
        PayCommand = new AsyncRelayCommand(() => PayAsync(), () => !IsBusy && Cart.Count > 0);
        ConfirmCommand = new RelayCommand(() => Confirm());
        RemoveLineCommand = new RelayCommand<SaleLineItem>(RemoveLine);
        HoldCommand = new RelayCommand(Hold, () => Cart.Count > 0);
        ResumeCommand = new RelayCommand(Resume, () => _held is not null);
        ClearCommand = new RelayCommand(ClearCart, () => Cart.Count > 0);
        FindPrescriptionCommand = new AsyncRelayCommand(FindPrescriptionAsync);
        PrintReceiptCommand = new AsyncRelayCommand(PrintLastReceiptAsync, () => HasReceipt);
        LostSaleCommand = new AsyncRelayCommand(RecordLostSaleAsync, () => !IsBusy);
        AddSplitTenderCommand = new RelayCommand(() => AddSplitTender());
        RemoveSplitTenderCommand = new RelayCommand<SplitTenderRow>(RemoveSplitTender);

        Cart.CollectionChanged += (_, _) =>
        {
            SyncRows();
            RaiseTotals();
        };

        SyncRows();
    }

    public event Action? ExitRequested;

    public ObservableCollection<SaleEntryRow> Rows { get; } = new();

    public const int VisibleRows = 14;

    public ObservableCollection<MedicineDto> Results { get; }

    /// <summary>Whether there are results to list, which is what shows the results panel.</summary>
    public bool HasResults => Results.Count > 0;
    public ObservableCollection<MedicineDto> Alternatives { get; }
    public ObservableCollection<SaleLineItem> Cart { get; }

    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand PayCommand { get; }

    public RelayCommand ConfirmCommand { get; }
    public RelayCommand<SaleLineItem> RemoveLineCommand { get; }
    public RelayCommand HoldCommand { get; }
    public RelayCommand ResumeCommand { get; }
    public RelayCommand ClearCommand { get; }

    public AsyncRelayCommand FindPrescriptionCommand { get; }

    /// <summary>Adds a tender row to a sale paid in more than one form, and drops one.</summary>
    /// <summary>Prints the receipt of the sale just written, and of any sale by its invoice number.</summary>
    public AsyncRelayCommand PrintReceiptCommand { get; }

    /// <summary>Records what a customer asked for and the shelf did not have.</summary>
    public AsyncRelayCommand LostSaleCommand { get; }

    /// <summary>Whether the till is correcting a posted sale rather than writing a new one.</summary>
    public bool IsEditing => _editing is not null;

    public string EditingLabel => _editing is null
        ? string.Empty
        : _loc["sale.editing"] + " " + _editing.InvoiceNumber;

    public RelayCommand AddSplitTenderCommand { get; }
    public RelayCommand<SplitTenderRow> RemoveSplitTenderCommand { get; }

    /// <summary>The prescription attached to this invoice, if any. Sent with the sale and dispensed after it.</summary>
    public Guid? PrescriptionId => _prescription?.Id;

    public bool HasPrescription => _prescription is not null;

    public string PrescriptionQuery
    {
        get => _prescriptionQuery;
        set => SetProperty(ref _prescriptionQuery, value);
    }

    public string PrescriptionLabel => _prescription is null
        ? _loc["sale.noPrescription"]
        : _prescription.PrescriptionNumber + " · " + _prescription.PatientName;

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public string CustomerName
    {
        get => _customerName;
        set
        {
            if (!SetProperty(ref _customerName, value))
            {
                return;
            }

            // Typing a name is not picking an account. If the text no longer says the customer this sale was
            // put on, the sale goes back to a walk-in: no id to charge and no credit to show, because the only
            // thing that changed is what is written on the screen.
            if (CustomerId is not null && !string.Equals(value, _pickedCustomerName, StringComparison.Ordinal))
            {
                CustomerId = null;
                CreditAvailable = null;
                IsBlacklisted = false;
                _pickedCustomerName = null;
                OnPropertyChanged(nameof(CanPayOnCredit));

                // The credit left the sale with the customer, so the tender goes back to cash rather than
                // staying on an account nobody is on.
                if (IsCredit)
                {
                    InvoiceType = "cash";
                }
            }

            OnPropertyChanged(nameof(CustomerLabel));
        }
    }

    public string CustomerLabel => string.IsNullOrWhiteSpace(CustomerName) ? _loc["sale.walkIn"] : CustomerName;

    /// <summary>The customer a credit sale is on; null until one is picked.</summary>
    public Guid? CustomerId { get; private set; }

    /// <summary>
    /// The customer search behind the name box. It reads the terminal's database, so the till can name the
    /// customer a credit sale is on with no server - the box used to be free text that set no customer at all,
    /// and a credit sale was refused for a customer the cashier could see on the screen.
    /// </summary>
    public CustomerPickerViewModel? CustomerPicker { get; private set; }

    private Pharmacy.Desktop.Core.Data.PrescriptionGateway? _prescriptions;
    private Pharmacy.Desktop.Core.Data.CatalogueGateway? _catalogue;

    /// <summary>The catalogue the till reads in process, for the credit balance behind a credit sale.</summary>
    public void AttachCatalogue(Pharmacy.Desktop.Core.Data.CatalogueGateway catalogue) => _catalogue = catalogue;

    /// <summary>The prescription search reads the terminal's database: a pharmacy has to check a prescription
    /// at the counter with no server.</summary>
    public void AttachPrescriptionGateway(Pharmacy.Desktop.Core.Data.PrescriptionGateway gateway) =>
        _prescriptions = gateway;

    public void AttachCustomerPicker(CustomerPickerViewModel picker)
    {
        CustomerPicker = picker;
        picker.RowsChanged += () =>
        {
            OnPropertyChanged(nameof(CustomerPicker));
            OnPropertyChanged(nameof(HasCustomerMatches));
        };
    }

    public bool HasCustomerMatches => CustomerPicker is { Rows.Count: > 0 };

    /// <summary>Raised by the view after a search, because the rows are filled behind its back.</summary>
    public void CustomerMatchesChanged()
    {
        OnPropertyChanged(nameof(CustomerPicker));
        OnPropertyChanged(nameof(HasCustomerMatches));
    }

    /// <summary>Takes the customer the cashier picked from the matches under the name box.</summary>
    public bool ApplyPickedCustomer(CustomerDto? customer)
    {
        if (customer is null)
        {
            return false;
        }

        ApplyCustomer(customer);
        return true;
    }

    /// <summary>The credit the picked customer has left: limit less what is outstanding.</summary>
    public decimal? CreditAvailable
    {
        get => _creditAvailable;
        private set
        {
            if (SetProperty(ref _creditAvailable, value))
            {
                OnPropertyChanged(nameof(CreditLabel));
            }
        }
    }

    /// <summary>
    /// The customer row carries the blacklist, because it is a fact about the customer and not a surprise the
    /// write springs after the cashier has taken the money: a blacklisted customer has no credit to show.
    /// </summary>
    public bool IsBlacklisted
    {
        get => _isBlacklisted;
        private set
        {
            if (SetProperty(ref _isBlacklisted, value))
            {
                OnPropertyChanged(nameof(CreditLabel));
            }
        }
    }

    public string CreditLabel => IsBlacklisted
        ? _loc["sale.blacklisted"]
        : CreditAvailable is { } left
            ? _loc["sale.creditAvailable"] + ": " + _loc.FormatMoney(left)
            : string.Empty;

    public void ApplyCustomer(CustomerDto customer) => _ = ApplyCustomerAsync(customer);

    /// <summary>
    /// Puts the sale on a customer and settles their credit before anything can be charged to it. The credit
    /// starts unknown rather than at the limit: a till that shows the whole limit while the ledger is still
    /// being read will take a sale the customer cannot cover, and the pharmacy carries the difference. A caller
    /// that needs the figure - a screen, or the capture - awaits this instead of racing it.
    /// </summary>
    public async Task ApplyCustomerAsync(CustomerDto customer)
    {
        // The name is remembered before it is written, so the setter above can tell a picked customer from a
        // typed one without clearing what this method is about to set.
        _pickedCustomerName = customer.FullName;
        CustomerName = customer.FullName;
        CustomerId = customer.Id;
        OnPropertyChanged(nameof(CanPayOnCredit));
        CreditAvailable = null;
        IsBlacklisted = customer.IsBlacklisted;

        // A blacklisted customer has no credit to show, so the ledger is not read for one: the refusal comes
        // from the customer row, before the money and before the read.
        if (IsBlacklisted)
        {
            return;
        }

        await RefreshCreditAsync(customer);
    }

    private async Task RefreshCreditAsync(CustomerDto customer)
    {
        // The terminal's own ledger answers this first: a credit sale that cannot work out the credit left is
        // refused at the counter, in front of the customer.
        if (_catalogue is { } catalogue
            && await catalogue.GetCustomerBalanceAsync(customer.Id, CancellationToken.None) is { } owed)
        {
            if (CustomerId == customer.Id)
            {
                CreditAvailable = CreditPolicy.Available(customer.CreditLimit, owed);
            }

            return;
        }

        // The till does not ask a server for the customer's statement any more. The receivables screen reads the
        // same ledger from the terminal's own tables, and two places reading one ledger is how they drift - the
        // till showed a limit while the screen showed another. With no ledger to read, the credit is unknown, and
        // an unknown credit is refused at the counter with its own sentence rather than guessed at.
        if (CustomerId == customer.Id)
        {
            CreditAvailable = null;
        }
    }

    /// <summary>
    /// The discount as money. Typing here moves the percent; typing the percent moves this. The two are kept
    /// in agreement from the rounded amount, so a half percent of 45.00 shows as 0.23 and 0.23 shows as 0.51 -
    /// never a pair that disagree by a fils.
    /// </summary>
    public decimal Discount
    {
        get => _discount;
        set
        {
            var clean = value < 0 ? 0m : Math.Round(value, 2, MidpointRounding.AwayFromZero);
            if (SetProperty(ref _discount, clean))
            {
                SyncPercentFromDiscount();
                RaiseTotals();
            }
        }
    }

    /// <summary>
    /// The discount as a percentage, editable the same way. An empty box is no discount, not a parse failure.
    /// </summary>
    public decimal? DiscountPercent
    {
        get => _discountPercent;
        set
        {
            var clean = value is null or < 0 ? 0m : Math.Round(value.Value, 2, MidpointRounding.AwayFromZero);
            if (SetProperty(ref _discountPercent, clean))
            {
                SyncDiscountFromPercent();
                RaiseTotals();
            }
        }
    }

    /// <summary>The percent for the money on screen. Guarded so the pair cannot chase each other.</summary>
    private void SyncPercentFromDiscount()
    {
        if (_syncingDiscount)
        {
            return;
        }

        _syncingDiscount = true;
        try
        {
            var percent = Subtotal <= 0 ? 0m : Math.Round(_discount / Subtotal * 100, 2, MidpointRounding.AwayFromZero);
            if (SetProperty(ref _discountPercent, percent, nameof(DiscountPercent)))
            {
                // The label follows the same number.
            }
        }
        finally
        {
            _syncingDiscount = false;
        }
    }

    /// <summary>The money for the percent on screen, derived from the rounded amount so the pair agrees.</summary>
    private void SyncDiscountFromPercent()
    {
        if (_syncingDiscount)
        {
            return;
        }

        _syncingDiscount = true;
        try
        {
            var amount = Math.Round(Subtotal * (_discountPercent ?? 0m) / 100m, 2, MidpointRounding.AwayFromZero);
            if (SetProperty(ref _discount, amount, nameof(Discount)))
            {
                // Show the percent the money actually came to, so the two cells never disagree.
                var shown = Subtotal <= 0 ? 0m : Math.Round(amount / Subtotal * 100, 2, MidpointRounding.AwayFromZero);
                SetProperty(ref _discountPercent, shown, nameof(DiscountPercent));
            }
        }
        finally
        {
            _syncingDiscount = false;
        }
    }

    public string PaymentMethod
    {
        get => _paymentMethod;
        set => SetProperty(ref _paymentMethod, value);
    }

    public decimal Tendered
    {
        get => _tendered;
        set
        {
            if (SetProperty(ref _tendered, value))
            {
                OnPropertyChanged(nameof(Change));
                OnPropertyChanged(nameof(ChangeLabel));
                OnPropertyChanged(nameof(ConfirmChangeLabel));
            }
        }
    }

    /// <summary>
    /// The tenders of a sale the customer pays in more than one form. Empty, and unused, unless the cashier
    /// turns split payment on; the single tender path is unchanged for the ordinary cash sale.
    /// </summary>
    public ObservableCollection<SplitTenderRow> SplitTenders { get; } = new();

    /// <summary>True when this sale is being taken in more than one tender.</summary>
    public bool IsSplitTender
    {
        get => _isSplitTender;
        set
        {
            if (!SetProperty(ref _isSplitTender, value))
            {
                return;
            }

            // Turning it on with nothing on the sheet gives the cashier a row already carrying what is due,
            // so the split path is usable without typing the whole total again.
            if (value && SplitTenders.Count == 0)
            {
                AddSplitTender();
            }

            RaiseSplitTotals();
        }
    }

    /// <summary>The money on the split rows.</summary>
    public decimal SplitTendered => Math.Round(SplitTenders.Sum(row => row.Amount), 2, MidpointRounding.AwayFromZero);

    /// <summary>What the rows still leave uncovered, or how far past the total they go. Zero means covered.</summary>
    public decimal SplitDifference => Math.Round(Total - SplitTendered, 2, MidpointRounding.AwayFromZero);

    /// <summary>The line beside the split rows: what is still due, or what is over.</summary>
    public string SplitRemainingLabel => SplitDifference >= 0m
        ? _loc["sale.splitRemaining"] + " " + _loc.FormatMoney(SplitDifference)
        : _loc["sale.splitOver"] + " " + _loc.FormatMoney(-SplitDifference);

    /// <summary>Adds a row, defaulting to whatever is still uncovered so the sheet stays easy to complete.</summary>
    public void AddSplitTender(string method = "CASH")
    {
        var row = new SplitTenderRow(method, Math.Max(0m, SplitDifference));
        row.PropertyChanged += (_, _) => RaiseSplitTotals();
        SplitTenders.Add(row);
        RaiseSplitTotals();
    }

    public void RemoveSplitTender(SplitTenderRow row)
    {
        if (SplitTenders.Remove(row))
        {
            RaiseSplitTotals();
        }
    }

    private void RaiseSplitTotals()
    {
        OnPropertyChanged(nameof(SplitTendered));
        OnPropertyChanged(nameof(SplitDifference));
        OnPropertyChanged(nameof(SplitRemainingLabel));
    }

    public decimal Subtotal => Math.Round(Cart.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero);

    public decimal Total => Math.Max(0, Math.Round(Subtotal - Discount, 2, MidpointRounding.AwayFromZero));

    /// <summary>
    /// What the customer gets back, and nothing else: a tender below the net is a short sale, so the change
    /// goes negative and the cashier sees how much is still due. It used to be clamped at zero - "the change
    /// is the larger of the tender and the total, less the total" - which read 0.00 on a short tender and made
    /// a sale that had not been paid for look settled.
    /// </summary>
    public decimal Change => Math.Round(Tendered - Total, 2, MidpointRounding.AwayFromZero);

    public string SubtotalLabel => _loc.FormatMoney(Subtotal);
    public string TotalLabel => _loc.FormatMoney(Total);
    public string ChangeLabel => _loc.FormatMoney(Change);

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
                PayCommand.RaiseCanExecuteChanged();
                LostSaleCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanResume => _held is not null;

    public string? LastReceipt
    {
        get => _lastReceipt;
        private set
        {
            if (SetProperty(ref _lastReceipt, value))
            {
                OnPropertyChanged(nameof(HasReceipt));
                PrintReceiptCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasReceipt => !string.IsNullOrWhiteSpace(LastReceipt);

    public ShiftDto? Shift => _shift;

    public string InvoiceNo => string.IsNullOrWhiteSpace(_lastInvoiceNumber) ? "—" : _lastInvoiceNumber;

    public string DateLabel => CairoTime.Now.ToString("yyyy-MM-dd");

    public string TimeLabel => CairoTime.Now.ToString("HH:mm:ss");

    public string BoxLabel => _loc["sale.boxValue"];

    public string MachineLabel => Environment.MachineName;

    public string EditorLabel => "1";

    public string PharmacyLabel => _loc["sale.pharmacyValue"];

    private string _invoiceType = "cash";

    public string InvoiceType
    {
        get => _invoiceType;
        set
        {
            if (SetProperty(ref _invoiceType, value))
            {
                PaymentMethod = value switch
                {
                    "instapay" => "INSTAPAY",
                    "wallet" => "WALLET",
                    "credit" => "CREDIT",
                    _ => "CASH"
                };
                OnPropertyChanged(nameof(IsCash));
                OnPropertyChanged(nameof(IsInstapay));
                OnPropertyChanged(nameof(IsWallet));
                OnPropertyChanged(nameof(IsCredit));
            }
        }
    }

    public bool IsCash
    {
        get => _invoiceType == "cash";
        set
        {
            if (value)
            {
                InvoiceType = "cash";
            }
        }
    }

    public bool IsInstapay
    {
        get => _invoiceType == "instapay";
        set
        {
            if (value)
            {
                InvoiceType = "instapay";
            }
        }
    }

    public bool IsWallet
    {
        get => _invoiceType == "wallet";
        set
        {
            if (value)
            {
                InvoiceType = "wallet";
            }
        }
    }

    /// <summary>
    /// Whether the till may take this sale on credit. A credit sale is somebody's account, and with no customer
    /// picked there is nobody to owe it: the tender is refused where it is chosen, so the counter sees the
    /// refusal at the toggle rather than after the money is due.
    /// </summary>
    public bool CanPayOnCredit => CustomerId is not null;

    public bool IsCredit
    {
        get => _invoiceType == "credit";
        set
        {
            if (value && !CanPayOnCredit)
            {
                // The toggle asked to turn on and cannot: say so, so the segmented control redraws on cash
                // instead of holding a tender the till will not take.
                OnPropertyChanged(nameof(IsCredit));
                OnPropertyChanged(nameof(IsCash));
                return;
            }

            if (value)
            {
                InvoiceType = "credit";
            }
        }
    }

    public int TotalUnits => (int)Math.Round(Cart.Sum(line => line.Units), MidpointRounding.AwayFromZero);

    public string TotalUnitsLabel => TotalUnits.ToString();

    public string ShiftDateLabel => CairoTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    public string ReceiverLabel { get; }

    public string UserLabel { get; }


    private string? _lastInvoiceNumber;

    private SaleLineItem? _selectedLine;

    public SaleLineItem? SelectedLine
    {
        get => _selectedLine;
        set
        {
            if (SetProperty(ref _selectedLine, value))
            {
                OnPropertyChanged(nameof(AvailableQuantityLabel));
            }
        }
    }

    /// <summary>The available quantity of the line under the cursor, nothing else: the tile is sized for a number.</summary>
    public string AvailableQuantityLabel => _selectedLine is null
        ? _loc["sale.availableNone"]
        : _selectedLine.OnHand.ToString("0.###");

    public string Notes
    {
        get => _notes;
        set => SetProperty(ref _notes, value);
    }

    private string _notes = string.Empty;

    public string DiscPercentLabel => Subtotal <= 0 ? "0.00" : (Discount / Subtotal * 100).ToString("0.00");

    public string DiscLabel => _loc.FormatMoney(Discount);

    public string NetLabel => _loc.FormatMoney(Total);

    public RelayCommand ExitCommand => _exitCommand ??= new RelayCommand(() => ExitRequested?.Invoke());

    private RelayCommand? _exitCommand;

    public string ShiftLabel => _shift is null ? _loc["sale.noShift"] : _loc["sale.shiftOpen"];

    public async Task EnsureShiftAsync()
    {
        // A terminal that could not reach its database says so instead of quietly working from the server.
        if (_gateway.UnavailableReason is { } unavailable)
        {
            StatusMessage = _loc["sale.databaseUnavailable"] + " " + unavailable;
        }

        try
        {
            // A failed read is not "no shift is open": the first one may have been a dropped connection, and
            // opening on that guess is what made the database refuse a second open shift. Retry once.
            var current = await _gateway.GetCurrentShiftAsync(CancellationToken.None);
            if (!current.IsSuccess)
            {
                current = await _gateway.GetCurrentShiftAsync(CancellationToken.None);
            }

            if (current.IsSuccess)
            {
                _shift = current.Value;
                OnPropertyChanged(nameof(ShiftLabel));
                return;
            }

            var opened = await _gateway.OpenShiftAsync(0m, CancellationToken.None);
            if (opened.IsSuccess)
            {
                _shift = opened.Value;
                OnPropertyChanged(nameof(ShiftLabel));
                return;
            }

            // The open was refused, and the likeliest reason is that a shift is open now - someone opened the
            // register between the read and the insert. Read again and work on that shift; only if there
            // really is none does the cashier see the refusal.
            var afterRefusal = await _gateway.GetCurrentShiftAsync(CancellationToken.None);
            if (afterRefusal.IsSuccess)
            {
                _shift = afterRefusal.Value;
                OnPropertyChanged(nameof(ShiftLabel));
                return;
            }

            StatusMessage = DescribeError(opened.Error);
        }
        catch (Exception exception)
        {
            // The till's own load must never leave the screen blank: the exception lands in the status line
            // and the till stays usable.
            _shift = null;
            StatusMessage = _loc["sale.shiftFailed"] + " " + exception.GetBaseException().Message;
            OnPropertyChanged(nameof(ShiftLabel));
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
            var result = await _gateway.GetPageAsync(SearchText, 1, 20, CancellationToken.None);
            Results.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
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

    public async Task<bool> AddProductAsync(MedicineDto product)
    {
        var batches = await _gateway.GetBatchesAsync(product.Id, CancellationToken.None);
        if (!batches.IsSuccess || batches.Value is null)
        {
            StatusMessage = DescribeError(batches.Error);
            return false;
        }

        // Expired batches are not stock: the sale path refuses them, so offering them here only blocked the
        // fresh batch behind them. MONTH batches stay sellable through the end of their month.
        var today = CairoTime.Today;
        var usable = batches.Value
            .Where(x => string.Equals(x.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase)
                        && x.OnHand > 0
                        && ExpiryDatePolicy.GetEffectiveLastSellableDay(x.ExpiryDate, x.ExpiryPrecision) >= today)
            .ToList();

        // The item's balance is the real on-hand across every sellable batch, not just the batch we sell from.
        var onHandTotal = usable.Sum(x => x.OnHand);

        var packSize = product.UnitsPerPack is > 0 ? product.UnitsPerPack.Value : 1;
        string? shortBatchNote = null;
        var sellable = usable
            .OrderBy(x => ExpiryDatePolicy.GetEffectiveLastSellableDay(x.ExpiryDate, x.ExpiryPrecision))
            .ThenBy(x => x.ExpiryDate)
            .ToList();

        // The earliest-expiring batch that can actually cover the pack being sold. Taking the earliest one
        // regardless meant a single loose strip on the shelf blocked selling a box of the same medicine, and
        // the error the till gave named no way out.
        var batch = sellable.FirstOrDefault(x => x.OnHand >= packSize);

        if (batch is null && sellable.Count > 0)
        {
            // Nothing covers the pack whole: sell from the fullest batch and say what the shelf actually has,
            // so the cashier can offer pieces or take a part pack instead of staring at a refusal.
            batch = sellable.OrderByDescending(x => x.OnHand).First();
            shortBatchNote = _loc["sale.shortBatch"] + " "
                + string.Join(", ", sellable.Select(x => x.BatchNumber + " " + x.OnHand.ToString("0.###")));
        }

        if (batch is null)
        {
            StatusMessage = _loc["sale.noStock"];
            return false;
        }

        var unitPrice = Math.Round(product.SellingPrice / packSize, 2, MidpointRounding.AwayFromZero);

        var existing = Cart.FirstOrDefault(line => line.BatchId == batch.Id);
        if (existing is not null)
        {
            existing.Units += 1;
        }
        else
        {
            var line = new SaleLineItem(product.Id, product.NameAr, product.NameEn, batch.Id, batch.BatchNumber,
                batch.ExpiryDate, unitPrice, 1, packSize) { OnHand = onHandTotal, Sku = product.Sku };

            var units = await _gateway.GetUnitsAsync(product.Id, CancellationToken.None);
            if (units.IsSuccess && units.Value is { Count: > 0 })
            {
                line.SetUnits(units.Value
                    .Select(unit => new SaleUnitOption(unit.Id, unit.NameEn, unit.Conversion, unit.IsBaseUnit))
                    .OrderBy(unit => unit.Conversion)
                    .ToList(), preferPack: true);
            }

            Cart.Add(line);
            Renumber();
        }

        StatusMessage = shortBatchNote;
        if (shortBatchNote is not null)
        {
            // The item went on the cart; the note is that the shelf holds less than a whole pack of it. That is
            // something to look at, not a refusal.
            StatusTone = StatusToneOf.Warned;
        }

        Results.Clear();
        SearchText = string.Empty;
        Renumber();
        RaiseTotals();
        return true;
    }

    public async Task LoadAlternativesAsync(SaleLineItem line)
    {
        Alternatives.Clear();

        var local = _catalogue is { BranchId: { } branchId } shelf
            ? await shelf.GetAlternativesAsync(line.ProductId, branchId, CancellationToken.None)
            : null;

        if (local is not null)
        {
            foreach (var alternative in local)
            {
                Alternatives.Add(new MedicineDto(alternative.Id, alternative.Sku, alternative.NameAr,
                    alternative.NameEn, null, alternative.PharmaceuticalForm, null, alternative.UnitsPerPack,
                    alternative.SellingPrice, alternative.RequiresRx, alternative.ControlSchedule ?? string.Empty,
                    true));
            }
        }
        else
        {
            var result = await _apiClient.GetAlternativesAsync(line.ProductId, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
                return;
            }

            foreach (var product in result.Value)
            {
                Alternatives.Add(product);
            }
        }

        if (Alternatives.Count == 0)
        {
            StatusMessage = _loc["sale.noAlternatives"];
        }
    }

    public void RemoveLine(SaleLineItem? line)
    {
        if (line is null)
        {
            return;
        }

        Cart.Remove(line);
        Renumber();
        RaiseTotals();
    }

    public void RemoveLastLine()
    {
        if (Cart.Count > 0)
        {
            Cart.RemoveAt(Cart.Count - 1);
            Renumber();
        }
    }

    public void ClearCart()
    {
        Cart.Clear();
        Discount = 0;
        Tendered = 0;
        // The next sale starts on one tender again: a split sheet left behind would put the next customer's
        // money on rows nobody set.
        SplitTenders.Clear();
        IsSplitTender = false;
        RaiseSplitTotals();
        RaiseTotals();
    }

    public void Hold()
    {
        if (Cart.Count == 0)
        {
            return;
        }

        _held = Cart.ToList();
        Cart.Clear();
        StatusMessage = _loc["sale.held"];
        StatusTone = StatusToneOf.Saved;
        OnPropertyChanged(nameof(CanResume));
        ResumeCommand.RaiseCanExecuteChanged();
    }

    public void Resume()
    {
        if (_held is null)
        {
            return;
        }

        var lines = _held;
        _held = null;
        Cart.Clear();
        foreach (var line in lines)
        {
            Cart.Add(line);
        }

        StatusMessage = _loc["sale.resumed"];
        StatusTone = StatusToneOf.Saved;
        OnPropertyChanged(nameof(CanResume));
        ResumeCommand.RaiseCanExecuteChanged();
        RaiseTotals();
    }

    private bool _isConfirming;
    private bool _isConfirmed;
    private string? _confirmedFingerprint;

    /// <summary>
    /// The total and the change are on the screen and waiting for the pharmacist's OK. Nothing is written until
    /// the OK is pressed and then the save key: the number he confirms is the number that gets written.
    /// </summary>
    public bool IsConfirming
    {
        get => _isConfirming;
        private set
        {
            if (SetProperty(ref _isConfirming, value))
            {
                OnPropertyChanged(nameof(HasConfirmation));
            }
        }
    }

    public bool HasConfirmation => _isConfirming;

    /// <summary>The OK: the pharmacist has seen the total and the change, and the sale may be written.</summary>
    public bool Confirm()
    {
        if (Cart.Count == 0)
        {
            return false;
        }

        IsConfirming = true;
        _isConfirmed = true;

        // What he confirmed, not just that he confirmed something: the lines, what they cost, the discount, the
        // tender and the money in hand. A cart that moves after this no longer matches, and the OK goes back up.
        _confirmedFingerprint = Fingerprint();
        StatusMessage = _loc["sale.confirmed"];
        StatusTone = StatusToneOf.Saved;
        return true;
    }

    public string ConfirmTotalLabel => _loc.FormatMoney(Total);

    // The band and the strip must agree: a band that clamps a short tender to 0.00 tells the pharmacist
    // the sale is settled when the drawer is still short.
    public string ConfirmChangeLabel => _loc.FormatMoney(Change);

    /// <summary>
    /// F10 or Esc on a document saves it - but only after the OK. Called before the OK, it puts the total on the
    /// screen and writes nothing.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (!_isConfirmed)
        {
            Confirm();
            return false;
        }

        // The cart moved after the OK: what is on the screen is not what he agreed to, so nothing is written and
        // the OK comes back for the new number. Writing either number silently is the failure this guards.
        if (!string.Equals(_confirmedFingerprint, Fingerprint(), StringComparison.Ordinal))
        {
            _isConfirmed = false;
            IsConfirming = true;
            StatusMessage = _loc["sale.cartChanged"];
            return false;
        }

        return await PayAsync();
    }

    /// <summary>
    /// The sale as the pharmacist confirmed it. Two sales with the same fingerprint are the same document, so a
    /// changed quantity, a changed price, a changed discount or a different tender all read as a different one.
    /// </summary>
    private string Fingerprint()
    {
        var lines = string.Join(";", Cart.Select(line =>
            string.Join(":", line.ProductId, line.BatchId, line.Units.ToString("0.###"),
                line.UnitPrice.ToString("0.00"))));
        // A split sheet is part of what was confirmed: a row typed or removed after the OK changes the money
        // being posted, so it has to take the confirmation back up with it, like a changed line or tender.
        var split = IsSplitTender
            ? string.Join(";", SplitTenders.Select(row => string.Join(":", row.Method, row.Amount.ToString("0.00"))))
            : string.Empty;
        return string.Join("|", lines, Discount.ToString("0.00"), (DiscountPercent ?? 0m).ToString("0.####"),
            Total.ToString("0.00"), PaymentMethod,
            Tendered.ToString("0.00"), IsSplitTender ? "SPLIT" : "SINGLE", split);
    }

    public async Task<bool> PayAsync()
    {
        if (Cart.Count == 0)
        {
            return false;
        }

        // Two presses of F9 are two calls to this method, and the command's CanExecute guard does not stand
        // between them when the window calls it straight. The second one returns without posting.
        if (_paying)
        {
            return false;
        }

        // The total is shown and the OK has not been pressed: the till shows the number and waits, it does not
        // post on the same key that opened it.
        if (!_isConfirmed)
        {
            Confirm();
            return false;
        }

        _paying = true;
        try
        {
            return await PayOnceAsync();
        }
        finally
        {
            _paying = false;
        }
    }

    private async Task<bool> PayOnceAsync()
    {

        if (_shift is null)
        {
            await EnsureShiftAsync();
        }

        if (_shift is null)
        {
            StatusMessage = _loc["sale.noShift"];
            return false;
        }

        // Read the tender and the money before anything can touch the UI: setting IsBusy re-runs layout,
        // the segmented control re-asserts Cash, and a credit or wallet sale would post as cash.
        var tender = PaymentMethod;
        var tendered = Tendered;
        var total = Total;
        // A split sale is covered by its rows, and the rows are read here with the tender for the same
        // reason: a repaint must not change what this press of Pay posts.
        var splitRows = IsSplitTender
            ? SplitTenders.Where(row => row.Amount > 0m).Select(row => (row.Method, row.Amount)).ToList()
            : [];
        var split = splitRows.Count > 0;

        // Cash is paid with the notes in hand. A tender below the net is a short sale: refused here, before
        // anything is written, rather than posted with the payment raised to the total behind the cashier's
        // back - which is what Math.Max(tendered, total) did, so the drawer was credited money nobody took.
        // Credit is the one tender where the customer owes the rest, and it is checked below.
        if (!split && !string.Equals(tender, "CREDIT", StringComparison.OrdinalIgnoreCase) && tendered < total)
        {
            StatusMessage = _loc["sale.shortTender"] + " " + _loc.FormatMoney(total - tendered);
            return false;
        }

        // A credit sale needs a customer to owe it, and it cannot pass the credit they have left.
        if (!split && tender == "CREDIT")
        {
            // The same decision the write makes, in the same order, from one place: no customer, then a
            // blacklist, then an unread balance, then the limit. Unknown is not "the whole limit": until the
            // ledger has answered, this sale cannot be allowed to put money on the account, because nobody
            // knows what is already on it. A blacklisted customer is refused here rather than at the write,
            // because the till knows it from the customer row and the cashier should hear it before the money.
            if (CreditPolicy.Refuse(total, CustomerId is not null, IsBlacklisted, CreditAvailable)
                is { } refusal)
            {
                StatusMessage = refusal switch
                {
                    CreditPolicy.CustomerRequired => _loc["sale.creditNeedsCustomer"],
                    CreditPolicy.CustomerBlacklisted => _loc["sale.creditBlacklisted"],
                    CreditPolicy.CreditUnknown => _loc["sale.creditUnknown"],
                    _ => _loc["sale.creditLimit"] + " " + _loc["sale.creditAvailable"] + ": "
                        + _loc.FormatMoney(CreditAvailable ?? 0m)
                };
                return false;
            }
        }

        IsBusy = true;
        try
        {
            var snapshot = Cart.ToList();
            var lines = snapshot.Select(line => new SaleLineInput(line.BatchId, line.Units,
                line.SelectedUnit.Id == Guid.Empty ? null : line.SelectedUnit.Id)).ToList();
            // What was actually handed over. Credit is the exception: the customer owes the total, and the
            // tender box is not part of that sale. A split sale hands over its rows instead, and they have to
            // cover the total exactly: the write allocates each tender against what is still owed, so a short
            // sheet would be refused there, and this says which way it is short before the write is attempted.
            List<SalePaymentInput> payments;
            if (split)
            {
                if (splitRows.Any(row => string.Equals(row.Method, "CREDIT", StringComparison.OrdinalIgnoreCase)))
                {
                    StatusMessage = _loc["sale.splitCredit"];
                    return false;
                }

                var covered = Math.Round(splitRows.Sum(row => row.Amount), 2, MidpointRounding.AwayFromZero);
                if (Math.Abs(covered - total) > 0.005m)
                {
                    StatusMessage = _loc["sale.splitMismatch"] + " "
                        + _loc.FormatMoney(covered) + " / " + _loc.FormatMoney(total);
                    return false;
                }

                payments = splitRows.Select(row => new SalePaymentInput(row.Method, row.Amount)).ToList();
            }
            else
            {
                var paid = string.Equals(tender, "CREDIT", StringComparison.OrdinalIgnoreCase) ? total : tendered;
                payments = new List<SalePaymentInput> { new(tender, paid) };
            }

            // The pre-check runs before the money is taken, so a cart that does not fit the prescription is
            // refused here instead of after the receipt exists.
            if (_prescription is { } attached)
            {
                var cartLines = snapshot
                    .GroupBy(line => line.ProductId)
                    .Select(group => new PrescriptionCartLineInput(group.Key, group.Sum(line => line.Units)))
                    .ToList();
                var check = _prescriptions is null
                    ? await _apiClient.ValidatePrescriptionAsync(attached.Id, cartLines, CancellationToken.None)
                    : await _prescriptions.ValidateAsync(attached.Id, cartLines, CancellationToken.None);
                if (!check.IsSuccess)
                {
                    StatusMessage = _loc["sale.prescriptionCheckFailed"] + " " + DescribeError(check.Error);
                    return false;
                }
            }

            // The same attempt id goes with every retry of this payment, and a new one only once the sale is
            // through, so a dropped connection or a second press cannot post the invoice twice.
            _attemptId ??= Guid.NewGuid();
            var result = _editing is { } correcting
                ? await _gateway.UpdateSaleAsync(correcting.SaleId, correcting.RowVersion, lines, payments, CustomerId,
                    CancellationToken.None, DiscountPercent)
                : await _gateway.CreateSaleAsync(_shift.Id, lines, payments, PrescriptionId, CustomerId,
                    CancellationToken.None, _attemptId, DiscountPercent);
            if (!result.IsSuccess || result.Value is null)
            {
                // A refused permission is not a failed save: it says which permission is missing, in the
                // cashier's own language, instead of the server's English or a generic failure.
                StatusMessage = result.Error?.Code switch
                {
                    "PRESCRIPTION_REQUIRED" => _loc["sale.prescriptionRequired"],
                    "FORBIDDEN" => _loc["sale.needsSalesCreate"],
                    "SALE_CHANGED" => _loc["sale.editChanged"],
                    _ => DescribeError(result.Error)
                };
                return false;
            }

            // The sale is posted: the next one is a different sale and needs its own id.
            _attemptId = null;
            _lastInvoiceNumber = result.Value.InvoiceNumber;
            OnPropertyChanged(nameof(InvoiceNo));
            LastReceipt = BuildReceipt(result.Value, snapshot, payments);
            StatusMessage = _editing is null
                ? _loc["sale.saved"] + " " + result.Value.InvoiceNumber
                : _loc["sale.corrected"] + " " + result.Value.InvoiceNumber;
            StatusTone = StatusToneOf.Saved;
            if (_editing is not null)
            {
                _editing = null;
                OnPropertyChanged(nameof(IsEditing));
                OnPropertyChanged(nameof(EditingLabel));
            }

            ClearCart();

            // The dispense was written inside the sale's own transaction, so there is nothing left to dispense
            // here: an invoice that committed already carries the prescription link and its register entry, and
            // one whose dispense was refused never posted at all. Dispensing again here would be a second answer
            // to whether the medicine went out.
            if (_prescription is { } dispensed)
            {
                StatusMessage = StatusMessage + " · " + _loc["sale.prescriptionAttached"] + " " + dispensed.PrescriptionNumber;
                StatusTone = StatusToneOf.Info;
                ClearPrescription();
            }

            await RefreshBalancesAsync(snapshot);
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>After a sale posts, the balances on screen must match the shelf again.</summary>
    private async Task RefreshBalancesAsync(IReadOnlyList<SaleLineItem> sold)
    {
        var today = CairoTime.Today;
        foreach (var line in sold)
        {
            var batches = await _gateway.GetBatchesAsync(line.ProductId, CancellationToken.None);
            if (!batches.IsSuccess || batches.Value is null)
            {
                continue;
            }

            var onHand = batches.Value
                .Where(batch => string.Equals(batch.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase)
                                && ExpiryDatePolicy.GetEffectiveLastSellableDay(batch.ExpiryDate, batch.ExpiryPrecision) >= today)
                .Sum(batch => batch.OnHand);
            line.SetOnHand(onHand);
        }

        SyncRows();
    }

    /// <summary>
    /// Sends the receipt of the sale just written to the printer. The text was built from the sale and its
    /// tenders when it was written, so what prints is what was posted, not what the screen holds now.
    /// </summary>
    public async Task<bool> PrintLastReceiptAsync()
    {
        if (string.IsNullOrWhiteSpace(LastReceipt))
        {
            StatusMessage = _loc["sale.printNothing"];
            return false;
        }

        return await PrintAsync(_lastInvoiceNumber ?? _loc["sale.printJob"], LastReceipt!);
    }

    /// <summary>
    /// Reprints a written sale by its invoice number. The sheet comes back from the terminal's own tables, so
    /// an old invoice prints its own lines and its own tenders - including the two tenders of a split sale -
    /// rather than whatever is on the till now.
    /// </summary>
    public async Task<bool> ReprintAsync(string invoiceNumber)
    {
        if (string.IsNullOrWhiteSpace(invoiceNumber))
        {
            StatusMessage = _loc["sale.reprintNeedsNumber"];
            return false;
        }

        var result = await _gateway.GetReceiptAsync(invoiceNumber.Trim(), CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            StatusMessage = DescribeError(result.Error);
            StatusTone = StatusToneOf.Refused;
            return false;
        }

        var printed = await PrintAsync(result.Value.InvoiceNumber, ReceiptText.Build(result.Value, _loc));
        if (printed)
        {
            StatusMessage = _loc["sale.reprinted"] + " " + result.Value.InvoiceNumber;
            StatusTone = StatusToneOf.Saved;
        }

        return printed;
    }

    private async Task<bool> PrintAsync(string jobName, string text)
    {
        if (_receiptOutput is null)
        {
            StatusMessage = _loc["sale.printNoPrinter"];
            StatusTone = StatusToneOf.Refused;
            return false;
        }

        var printed = await _receiptOutput.PrintAsync(jobName, text, CancellationToken.None);
        StatusMessage = printed ? _loc["sale.printed"] : _loc["sale.printCancelled"];
        StatusTone = printed ? StatusToneOf.Saved : StatusToneOf.Info;
        return printed;
    }

    /// <summary>
    /// Loads a posted sale onto the till so it can be corrected. The lines come back in base units at the price
    /// they were sold at, because that is what the invoice says; the correction is then priced by the till's own
    /// rules when it is posted. A sale that cannot be corrected - a return against it, a dispensed prescription,
    /// a closed shift - is refused here with the reason, before the cart is touched.
    /// </summary>
    public async Task<bool> LoadForEditAsync(string invoiceNumber)
    {
        if (string.IsNullOrWhiteSpace(invoiceNumber))
        {
            StatusMessage = _loc["sale.editNeedsNumber"];
            StatusTone = StatusToneOf.Refused;
            return false;
        }

        IsBusy = true;
        try
        {
            var found = await _gateway.FindForEditAsync(invoiceNumber.Trim(), CancellationToken.None);
            if (!found.IsSuccess || found.Value is null)
            {
                StatusMessage = DescribeError(found.Error);
                StatusTone = StatusToneOf.Refused;
                return false;
            }

            var sale = found.Value;
            if (sale.HasReturn)
            {
                StatusMessage = _loc["sale.editHasReturn"];
                StatusTone = StatusToneOf.Refused;
                return false;
            }

            if (sale.HasPrescription)
            {
                StatusMessage = _loc["sale.editHasPrescription"];
                StatusTone = StatusToneOf.Refused;
                return false;
            }

            if (sale.ShiftStatus is not ("OPEN" or "REOPENED"))
            {
                StatusMessage = _loc["sale.editShiftClosed"];
                StatusTone = StatusToneOf.Refused;
                return false;
            }

            Cart.Clear();
            foreach (var line in sale.Lines)
            {
                // A sale line stores its price per unit sold and its quantity in base units, so the two do not
                // multiply: a box of twenty sold at the box price is twenty units at a twentieth of it. The line
                // total is what the invoice charged, so the base-unit price is read back from it.
                var baseUnitPrice = line.Quantity > 0m
                    ? Math.Round(line.LineTotal / line.Quantity, 2, MidpointRounding.AwayFromZero)
                    : line.UnitPrice;
                var item = new SaleLineItem(line.ProductId, line.NameAr, line.NameEn,
                    line.BatchId ?? Guid.Empty, line.BatchNumber ?? string.Empty, line.ExpiryDate, baseUnitPrice,
                    line.Quantity, line.UnitsPerPack) { OnHand = line.Quantity };
                Cart.Add(item);
            }

            _editing = sale;
            CustomerId = sale.CustomerId;
            DiscountPercent = sale.DiscountPercent;
            OnPropertyChanged(nameof(IsEditing));
            OnPropertyChanged(nameof(EditingLabel));
            SyncRows();
            StatusTone = StatusToneOf.Info;
            StatusMessage = _loc["sale.editing"] + " " + sale.InvoiceNumber + " — " + _loc["sale.editHint"];
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Leaves the correction without writing anything.</summary>
    public void CancelEdit()
    {
        if (_editing is null)
        {
            return;
        }

        _editing = null;
        Cart.Clear();
        DiscountPercent = 0m;
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(EditingLabel));
        SyncRows();
        StatusMessage = _loc["sale.editCancelled"];
        StatusTone = StatusToneOf.Info;
    }

    /// <summary>
    /// Records what a customer asked for and the shelf did not have. The name is what the cashier typed into the
    /// search box, because that is where they were standing when they found out: the item is not on the shelf and
    /// often not in the catalogue either, which is why it was lost rather than sold. The quantity is one, the
    /// way a counter writes down "someone asked for this" - a demand report counts the requests, not the boxes.
    /// </summary>
    public async Task<bool> RecordLostSaleAsync()
    {
        var name = (SearchText ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            StatusMessage = _loc["sale.lostSaleNeedsName"];
            StatusTone = StatusToneOf.Refused;
            return false;
        }

        if (_lostSales is null)
        {
            StatusMessage = _loc["sale.lostSaleNoDatabase"];
            StatusTone = StatusToneOf.Refused;
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await _lostSales.RecordAsync(name, 1m, CancellationToken.None);
            if (!result.IsSuccess)
            {
                StatusMessage = DescribeError(result.Error);
                StatusTone = StatusToneOf.Refused;
                return false;
            }

            StatusMessage = _loc["sale.lostSaleRecorded"] + " " + name;
            StatusTone = StatusToneOf.Saved;

            // The search box was the request; it is recorded now, so the till goes back to the next customer
            // rather than leaving a name nobody is going to search for again.
            SearchText = string.Empty;
            Results.Clear();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The tenders as the receipt shows them: what each one put on the invoice, and - for cash - the notes
    /// handed over and the change. A cash sale's payment is sent as the notes, and the write applies only what
    /// the invoice needs, so printing the sent amount said "paid 2000.00" on a 93.01 sale.
    /// </summary>
    private IReadOnlyList<SaleReceiptPayment> Tenders(IReadOnlyList<SalePaymentInput> payments, decimal total)
    {
        var tenders = new List<SaleReceiptPayment>();
        var remaining = total;
        foreach (var payment in payments)
        {
            var applied = Math.Round(Math.Min(payment.Amount, remaining), 2, MidpointRounding.AwayFromZero);
            var cash = string.Equals(payment.Method, "CASH", StringComparison.OrdinalIgnoreCase);
            var handed = cash && payments.Count == 1 ? Math.Round(Tendered, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
            tenders.Add(new SaleReceiptPayment(payment.Method, applied, handed,
                handed is { } tendered ? Math.Round(tendered - applied, 2, MidpointRounding.AwayFromZero) : null));
            remaining = Math.Max(0m, remaining - applied);
        }

        return tenders;
    }

    public string BuildReceipt(SaleResultDto sale, IReadOnlyList<SaleLineItem> lines,
        IReadOnlyList<SalePaymentInput> payments)
    {
        // The tenders come from the list that was sent to the write, so a split sale prints both of them and a
        // cash sale prints the notes handed over and the change. The old builder printed the tender box's
        // numbers, which after a split sale described money nobody had taken.
        var receipt = new SaleReceipt(
            sale.InvoiceNumber,
            sale.SaleDate,
            string.IsNullOrWhiteSpace(CustomerName) ? null : CustomerName,
            Math.Round(lines.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero),
            Discount,
            0m,
            0m,
            sale.TotalAmount,
            lines.Select(line => new SaleReceiptLine(line.NameAr, line.NameEn, line.Units, line.UnitPrice,
                line.LineTotal)).ToList(),
            Tenders(payments, sale.TotalAmount));

        return ReceiptText.Build(receipt, _loc);
    }

    /// <summary>Keeps a fixed block of rows on screen so the next line can be typed straight in.</summary>
    public void SyncRows()
    {
        while (Rows.Count > Cart.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }

        for (var index = 0; index < Cart.Count; index++)
        {
            if (index < Rows.Count)
            {
                if (!ReferenceEquals(Rows[index].Line, Cart[index]))
                {
                    Rows[index].Fill(Cart[index]);
                }
            }
            else
            {
                var row = new SaleEntryRow();
                row.Fill(Cart[index]);
                row.RowChanged += RaiseTotals;
                Rows.Add(row);
            }
        }

        while (Rows.Count < VisibleRows)
        {
            var empty = new SaleEntryRow();
            empty.RowChanged += RaiseTotals;
            Rows.Add(empty);
        }
    }

    /// <summary>Typing a code into a row and pressing Enter looks the item up and fills that row.</summary>
    public async Task<bool> CommitRowAsync(SaleEntryRow row)
    {
        if (row.Line is not null)
        {
            return true;
        }

        var code = row.Code.Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        // A scanner types the code and then Enter, which is exactly what a cashier does, so a scanned
        // label takes this same path. The code is looked up as a barcode first, because that is what the
        // label carries, and only then as a catalogue search.
        var matches = await _gateway.GetByBarcodeMatchesAsync(code, CancellationToken.None);
        if (matches.Count > 1)
        {
            // Two products can carry the same supplier barcode. Nothing is added: the till lists them
            // and the operator says which one was handed over.
            Results.Clear();
            foreach (var match in matches)
            {
                Results.Add(match);
            }

            StatusMessage = _loc["sale.barcodeShared"];
            StatusTone = StatusToneOf.Info;
            row.Error = StatusMessage;
            return false;
        }

        if (matches.Count == 1)
        {
            var addedFromBarcode = await AddProductAsync(matches[0]);
            if (!addedFromBarcode)
            {
                row.Error = StatusMessage ?? _loc["sale.noStock"];
            }

            return addedFromBarcode;
        }

        var found = await _gateway.GetPageAsync(code, 1, 5, CancellationToken.None);
        if (!found.IsSuccess && found.Error?.Code == "NO_DATABASE")
        {
            // Not "no such item": the till could not read its own shelf, and that is what it says.
            row.Error = _gateway.UnreachableSentence;
            StatusMessage = _gateway.UnreachableSentence;
            StatusTone = StatusToneOf.Refused;
            return false;
        }

        // Exact code only. A prefix that happened to match some product used to add that product to the
        // cart, so a mistyped code sold the wrong medicine.
        var product = found.IsSuccess && found.Value is not null
            ? found.Value.Items.FirstOrDefault(item =>
                string.Equals(item.Sku, code, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Sku.Replace("MED-", string.Empty), code, StringComparison.OrdinalIgnoreCase))
            : null;

        if (product is null)
        {
            row.Error = _loc["sale.codeNotFound"];
            StatusMessage = _loc["sale.codeNotFound"];
            return false;
        }

        var added = await AddProductAsync(product);
        if (!added)
        {
            row.Error = StatusMessage ?? _loc["sale.noStock"];
        }

        return added;
    }

    public void ClearRow(SaleEntryRow row)
    {
        if (row.Line is { } line)
        {
            Cart.Remove(line);
        }
        else
        {
            row.Clear();
        }
    }

    private void Renumber()
    {
        for (var index = 0; index < Cart.Count; index++)
        {
            Cart[index].LineNumber = index + 1;
        }
    }

    private void RaiseTotals()
    {
        // The tender box starts at the exact amount, so pressing Pay without typing is exact cash and the
        // strip reads a change of zero rather than the whole net as change due. A cashier who types the notes
        // received overwrites it, and anything below the net is refused at Pay rather than posted short.
        if (Tendered <= 0 && Total > 0)
        {
            Tendered = Total;
        }

        OnPropertyChanged(nameof(Subtotal));
        OnPropertyChanged(nameof(SubtotalLabel));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(TotalLabel));
        OnPropertyChanged(nameof(Change));
        OnPropertyChanged(nameof(ChangeLabel));
        // The band that asks for the OK shows the money too: a stale label there asks the pharmacist to
        // confirm a number the cart no longer holds, which is the same lie as posting it.
        OnPropertyChanged(nameof(ConfirmTotalLabel));
        OnPropertyChanged(nameof(ConfirmChangeLabel));
        OnPropertyChanged(nameof(DiscPercentLabel));
        SyncPercentFromDiscount();
        OnPropertyChanged(nameof(TotalUnits));
        OnPropertyChanged(nameof(TotalUnitsLabel));
        OnPropertyChanged(nameof(DiscLabel));
        OnPropertyChanged(nameof(NetLabel));
        RaiseSplitTotals();
        PayCommand.RaiseCanExecuteChanged();
        HoldCommand.RaiseCanExecuteChanged();
        ClearCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Looks a prescription up by number, patient, prescriber or customer and attaches the first dispensable
    /// match to the invoice. An expired or exhausted prescription is refused with the reason, not attached.
    /// </summary>
    public async Task<bool> FindPrescriptionAsync()
    {
        var term = PrescriptionQuery.Trim();
        if (term.Length == 0)
        {
            ClearPrescription();
            return false;
        }

        var found = _prescriptions is null
            ? await _apiClient.GetPrescriptionsAsync(term, null, CancellationToken.None)
            : await _prescriptions.SearchAsync(term, null, 20, CancellationToken.None);
        if (!found.IsSuccess || found.Value is null)
        {
            StatusMessage = DescribeError(found.Error);
            return false;
        }

        var match = found.Value.FirstOrDefault(prescription => prescription.IsDispensable);
        if (match is null)
        {
            StatusMessage = found.Value.Count == 0
                ? _loc["sale.prescriptionNotFound"]
                : _loc["sale.prescriptionNotDispensable"];
            return false;
        }

        AttachPrescription(match);
        return true;
    }

    public void AttachPrescription(PrescriptionDto prescription)
    {
        _prescription = prescription;
        PrescriptionQuery = prescription.PrescriptionNumber;
        StatusMessage = _loc["sale.prescriptionAttached"] + " " + prescription.PrescriptionNumber +
                        " · " + prescription.PatientName;
        StatusTone = StatusToneOf.Info;
        OnPropertyChanged(nameof(PrescriptionId));
        OnPropertyChanged(nameof(HasPrescription));
        OnPropertyChanged(nameof(PrescriptionLabel));
    }

    public void ClearPrescription()
    {
        if (_prescription is null)
        {
            return;
        }

        _prescription = null;
        PrescriptionQuery = string.Empty;
        OnPropertyChanged(nameof(PrescriptionId));
        OnPropertyChanged(nameof(HasPrescription));
        OnPropertyChanged(nameof(PrescriptionLabel));
    }

    private string DescribeError(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["sale.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["sale.failed"] : error.Message!;
    }
}
