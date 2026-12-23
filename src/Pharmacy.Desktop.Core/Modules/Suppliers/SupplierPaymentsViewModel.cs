using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Suppliers;

/// <summary>
/// What each supplier is owed and the payments that bring the balance down. A payment comes out of
/// the drawer or a safe (cash), or is a label for an InstaPay or wallet transfer; there is no card.
/// </summary>
/// <summary>A drawer or safe in the source picker, named in the reader's language.</summary>
public sealed record PaymentSourceOption(Guid Id, string Label)
{
    public override string ToString() => Label;
}

public sealed class SupplierPaymentsViewModel : ObservableObject
{
    private static readonly string[] AllowedMethods = ["CASH", "INSTAPAY", "WALLET"];

    private readonly IApiClient _apiClient;
    // The terminal's own database, when this copy of the program sits on one. Null on a machine that only
    // talks to a server, and then the screen asks the server as it always did.
    private readonly Pharmacy.Desktop.Core.Data.SupplierPaymentsGateway? _local;
    private readonly Loc _loc;
    private readonly Func<DateOnly> _today;
    private string _searchText = string.Empty;
    private string _fromText;
    private string _toText;
    private SupplierBalanceRow? _selected;
    private decimal _amount;
    private string _method = "CASH";
    private string _reference = string.Empty;
    private PaymentSourceOption? _container;
    private string? _statusMessage;
    private bool _isBusy;

    public SupplierPaymentsViewModel(IApiClient apiClient, Loc loc, Func<DateOnly>? today = null,
        Pharmacy.Desktop.Core.Data.SupplierPaymentsGateway? local = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _local = local;
        // The pharmacy's day, not the machine's: a till whose clock is on UTC opened the payments list on the
        // wrong day, so a payment booked after midnight Cairo was outside the window it reloaded.
        _today = today ?? (() => CairoTime.Today);

        var todayValue = _today();
        _fromText = FormatDate(todayValue.AddDays(-30));
        _toText = FormatDate(todayValue);

        Suppliers = new ObservableCollection<SupplierBalanceRow>();
        Payments = new ObservableCollection<SupplierPaymentRow>();
        Containers = new ObservableCollection<PaymentSourceOption>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        PayCommand = new AsyncRelayCommand(PayAsync, () => !IsBusy && Selected is not null);
    }

    public ObservableCollection<SupplierBalanceRow> Suppliers { get; }

    public ObservableCollection<SupplierPaymentRow> Payments { get; }

    public ObservableCollection<PaymentSourceOption> Containers { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand PayCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public string FromText
    {
        get => _fromText;
        set => SetProperty(ref _fromText, value);
    }

    public string ToText
    {
        get => _toText;
        set => SetProperty(ref _toText, value);
    }

    public SupplierBalanceRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedLabel));
                OnPropertyChanged(nameof(OwedLabel));
                PayCommand.RaiseCanExecuteChanged();
                _ = LoadPaymentsAsync();
            }
        }
    }

    /// <summary>Why the terminal's own database did not answer the last read, or null when it did.</summary>
    public string? LocalUnavailableReason => _local?.UnavailableReason;

    public string SelectedLabel => Selected is null ? _loc["supplier.payments.noSelection"] : Selected.Name;

    public string OwedLabel => Selected is null
        ? _loc.FormatMoney(0)
        : Selected.Owed < 0m
            ? _loc["supplier.payments.credit"] + " " + _loc.FormatMoney(Math.Abs(Selected.Owed))
            : _loc.FormatMoney(Selected.Owed);

    public decimal Amount
    {
        get => _amount;
        set => SetProperty(ref _amount, value);
    }

    public string Method
    {
        get => _method;
        set
        {
            if (SetProperty(ref _method, value))
            {
                OnPropertyChanged(nameof(IsCash));
            }
        }
    }

    public bool IsCash => _method == "CASH";

    public string Reference
    {
        get => _reference;
        set => SetProperty(ref _reference, value);
    }

    public PaymentSourceOption? Container
    {
        get => _container;
        set => SetProperty(ref _container, value);
    }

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
                RefreshCommand.RaiseCanExecuteChanged();
                PayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsEmpty => Suppliers.Count == 0;

    public string EmptyMessage => _loc["supplier.payments.empty"];

    public string CountLabel => Suppliers.Count.ToString(CultureInfo.InvariantCulture);

    public string PurchasedLabel => _loc.FormatMoney(Suppliers.Sum(row => row.Purchased));

    public string PaidLabel => _loc.FormatMoney(Suppliers.Sum(row => row.Paid));

    public string TotalOwedLabel => _loc.FormatMoney(Suppliers.Sum(row => row.Owed));

    public string CreditHint => _loc["supplier.payments.credit"];

    public string Hint => _loc["supplier.payments.hint"];

    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            // The drawers and safes are rows in the terminal's own database too, so a cash payment's source is
            // read from here first; a copy with no database asks the server, as it always did.
            if (Containers.Count == 0)
            {
                var localContainers = _local is null
                    ? null
                    : await _local.GetContainersAsync(CancellationToken.None);
                if (localContainers is not null)
                {
                    foreach (var container in localContainers)
                    {
                        Containers.Add(new PaymentSourceOption(container.Id,
                            _loc.IsArabic ? container.NameAr : container.NameEn));
                    }

                    Container = Containers.FirstOrDefault();
                }
                else
                {
                    var containers = await _apiClient.GetCashContainersAsync(CancellationToken.None);
                    if (containers.IsSuccess && containers.Value is not null)
                    {
                        foreach (var container in containers.Value)
                        {
                            Containers.Add(new PaymentSourceOption(container.Id,
                                _loc.IsArabic ? container.NameAr : container.NameEn));
                        }

                        Container = Containers.FirstOrDefault();
                    }
                }
            }

            // The terminal's own tables first: the pharmacy's machine holds every supplier it deals with, and
            // asking the server for what is already here is the debt the capture counts. The server is the
            // fallback for a copy of the program that has no database of its own.
            var keep = Selected?.Id;
            Suppliers.Clear();

            var localBalances = _local is null
                ? null
                : await _local.GetBalancesAsync(SearchText, 200, CancellationToken.None);
            if (localBalances is not null)
            {
                foreach (var summary in localBalances)
                {
                    Suppliers.Add(new SupplierBalanceRow(
                        new SupplierBalanceDto(summary.Id, summary.SupplierCode, summary.Name, summary.Phone,
                            summary.OpeningBalance, summary.Purchased, summary.Paid, summary.Owed), _loc));
                }

                Selected = Suppliers.FirstOrDefault(row => row.Id == keep) ?? Suppliers.FirstOrDefault();
                StatusMessage = null;
                RaiseTotals();
                return;
            }

            var balances = await _apiClient.GetSupplierBalancesAsync(SearchText, CancellationToken.None);
            if (!balances.IsSuccess || balances.Value is null)
            {
                StatusMessage = DescribeError(balances.Error, "supplier.payments.failed");
                RaiseTotals();
                return;
            }

            foreach (var row in balances.Value)
            {
                Suppliers.Add(new SupplierBalanceRow(row, _loc));
            }

            Selected = Suppliers.FirstOrDefault(row => row.Id == keep) ?? Suppliers.FirstOrDefault();
            StatusMessage = null;
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadPaymentsAsync()
    {
        if (Selected is null || !TryReadRange(out var from, out var to))
        {
            Payments.Clear();
            return;
        }

        // The supplier is read before the await: the row the reader clicks can change while the read is in
        // flight, and the list that lands has to belong to the supplier it was asked for.
        var supplierId = Selected.Id;
        var local = _local is null
            ? null
            : await _local.GetPaymentsAsync(supplierId, from, to, 200, CancellationToken.None);
        Payments.Clear();
        if (local is not null)
        {
            foreach (var summary in local)
            {
                Payments.Add(new SupplierPaymentRow(
                    new SupplierPaymentDto(summary.Id, summary.Number, summary.SupplierId, summary.SupplierName,
                        summary.PaidAt, summary.Amount, summary.PaymentMethod, summary.Reference,
                        summary.ContainerName, summary.CreatedByName), _loc));
            }

            return;
        }

        var result = await _apiClient.GetSupplierPaymentsAsync(supplierId, from, to, CancellationToken.None);
        if (result.IsSuccess && result.Value is not null)
        {
            foreach (var payment in result.Value)
            {
                Payments.Add(new SupplierPaymentRow(payment, _loc));
            }
        }
    }

    /// <summary>The payment the terminal wrote, in the shape the screen lists.</summary>
    private static SupplierPaymentDto ToDto(Pharmacy.Application.Abstractions.SupplierPaymentSummary payment) =>
        new(payment.Id, payment.Number, payment.SupplierId, payment.SupplierName, payment.PaidAt, payment.Amount,
            payment.PaymentMethod, payment.Reference, payment.ContainerName, payment.CreatedByName);

    public async Task<bool> PayAsync()
    {
        if (Selected is null)
        {
            StatusMessage = _loc["supplier.payments.noSelection"];
            return false;
        }

        if (Amount <= 0)
        {
            StatusMessage = _loc["supplier.payments.amountPositive"];
            return false;
        }

        if (!AllowedMethods.Contains(Method))
        {
            StatusMessage = _loc["supplier.payments.badMethod"];
            return false;
        }

        SupplierPaymentDto? recorded = null;
        IsBusy = true;
        try
        {
            var input = new SupplierPaymentInput(Selected.Id, Amount, Method,
                string.IsNullOrWhiteSpace(Reference) ? null : Reference.Trim(),
                Method == "CASH" ? Container?.Id : null);

            // In process when the terminal has a database of its own: the payment, the drawer movement, the
            // supplier's ledger and the books go in together, and a terminal without one refuses rather than
            // posting money this shop cannot see leave.
            if (_local is not null)
            {
                var written = await _local.PayAsync(input.SupplierId, input.Amount, input.PaymentMethod,
                    input.Reference, input.CashContainerId, input.Notes, CancellationToken.None);
                if (!written.Success || written.Written is null)
                {
                    StatusMessage = written.ErrorMessage ?? _loc["supplier.payments.failed"];
                    StatusTone = StatusToneOf.Refused;
                    return false;
                }

                recorded = ToDto(written.Written.Payment);
            }
            else
            {
                var paid = await _apiClient.CreateSupplierPaymentAsync(input, CancellationToken.None);
                if (!paid.IsSuccess || paid.Value is null)
                {
                    StatusMessage = DescribeError(paid.Error, "supplier.payments.failed");
                    return false;
                }

                recorded = paid.Value;
            }
            Payments.Insert(0, new SupplierPaymentRow(recorded, _loc));
            Amount = 0;
            Reference = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }

        // The window is read when the screen opens. A payment booked after midnight - the till is open at
        // midnight - falls outside it, and the list would reload without the row the terminal just wrote. The
        // end of the window moves to the day the payment was booked.
        if (recorded is not null
            && DateOnly.TryParseExact(ToText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var windowEnd) && CairoTime.Today > windowEnd)
        {
            ToText = FormatDate(CairoTime.Today);
        }

        // Reload outside the busy guard so the balances come back with the payment in, and reload the payments
        // so the list is settled before this returns. The confirmation is set after both: LoadAsync clears the
        // status line, and a payment confirmation that a refresh wipes is no confirmation at all.
        await LoadAsync();
        await LoadPaymentsAsync();
        if (recorded is not null)
        {
            StatusMessage = _loc["supplier.payments.saved"] + " " + _loc.FormatMoney(recorded.Amount);
            StatusTone = StatusToneOf.Saved;
        }

        return recorded is not null;
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(PurchasedLabel));
        OnPropertyChanged(nameof(PaidLabel));
        OnPropertyChanged(nameof(TotalOwedLabel));
    }

    private bool TryReadRange(out DateOnly from, out DateOnly to)
    {
        from = default;
        to = default;

        var hasFrom = DateOnly.TryParseExact(FromText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out from);
        var hasTo = DateOnly.TryParseExact(ToText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out to);

        return hasFrom && hasTo && from <= to;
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

    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>One supplier with what was bought, what was paid and what is still owed.</summary>
public sealed class SupplierBalanceRow(SupplierBalanceDto row, Loc loc)
{
    public Guid Id { get; } = row.Id;

    public string SupplierCode { get; } = row.SupplierCode;

    public string Name { get; } = row.Name;

    public string? Phone { get; } = row.Phone;

    public decimal Purchased { get; } = row.Purchased;

    public decimal Paid { get; } = row.Paid;

    public decimal Owed { get; } = row.Owed;

    /// <summary>A supplier owed less than nothing is in credit, and the row says so rather than showing a minus.</summary>
    public bool OwedIsCredit { get; } = row.Owed < 0m;

    public string PurchasedLabel { get; } = loc.FormatMoney(row.Purchased);

    public string PaidLabel { get; } = loc.FormatMoney(row.Paid);

    public string OwedLabel { get; } = row.Owed < 0m
        ? loc["supplier.payments.credit"] + " " + loc.FormatMoney(Math.Abs(row.Owed))
        : loc.FormatMoney(row.Owed);
}

/// <summary>One payment to a supplier, with where it came from and who recorded it.</summary>
public sealed class SupplierPaymentRow(SupplierPaymentDto row, Loc loc)
{
    public Guid Id { get; } = row.Id;

    public string Number { get; } = row.Number;

    public string SupplierName { get; } = row.SupplierName;

    public DateTime PaidAt { get; } = CairoTime.AsPharmacyTime(row.PaidAt);

    public decimal Amount { get; } = row.Amount;

    public string AmountLabel { get; } = loc.FormatMoney(row.Amount);

    public string Method { get; } = row.PaymentMethod switch
    {
        "CASH" => loc["tender.cash"],
        "INSTAPAY" => loc["tender.instapay"],
        "WALLET" => loc["tender.wallet"],
        _ => row.PaymentMethod
    };

    public string? Reference { get; } = row.Reference;

    public string Source { get; } = row.PaymentMethod == "CASH"
        ? (string.IsNullOrWhiteSpace(row.ContainerName) ? loc["tender.cash"] : row.ContainerName!)
        : row.PaymentMethod switch
        {
            "INSTAPAY" => loc["tender.instapay"],
            "WALLET" => loc["tender.wallet"],
            _ => row.PaymentMethod
        };

    public string? CreatedByName { get; } = row.CreatedByName;
}
