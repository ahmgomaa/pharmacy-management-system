using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Returns;

/// <summary>
/// Sales returns over a date range: the original invoice, the items returned, the reason, the
/// refund method and the total. Opening a row reads the return's lines from the server.
/// </summary>
public sealed class ReturnsListViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly Func<DateOnly> _today;
    private string _fromText;
    private string _toText;
    private string _invoiceFilter = string.Empty;
    private ReturnRow? _selected;
    private string? _statusMessage;
    private bool _isBusy;

    private readonly Pharmacy.Desktop.Core.Data.SalesReturnGateway? _returns;

    public ReturnsListViewModel(IApiClient apiClient, Loc loc, Func<DateOnly>? today = null,
        Pharmacy.Desktop.Core.Data.SalesReturnGateway? returns = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _returns = returns;
        _today = today ?? (() => CairoTime.Today);

        var todayValue = _today();
        _fromText = FormatDate(todayValue.AddDays(-30));
        _toText = FormatDate(todayValue);

        Returns = new ObservableCollection<ReturnRow>();
        RunCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        OpenCommand = new AsyncRelayCommand(LoadDetailAsync, () => !IsBusy && Selected is not null);
    }

    public ObservableCollection<ReturnRow> Returns { get; }

    public AsyncRelayCommand RunCommand { get; }

    public AsyncRelayCommand OpenCommand { get; }

    /// <summary>Raised with the return the operator opened, so the view can show it.</summary>
    public event EventHandler<SalesReturnDetailDto>? ReturnOpened;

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

    public string InvoiceFilter
    {
        get => _invoiceFilter;
        set => SetProperty(ref _invoiceFilter, value);
    }

    public ReturnRow? Selected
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
                RunCommand.RaiseCanExecuteChanged();
                OpenCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsEmpty => Returns.Count == 0;

    public string EmptyMessage => _loc["returns.list.empty"];

    public string CountLabel => Returns.Count.ToString(CultureInfo.InvariantCulture);

    public string ItemsLabel => Returns.Sum(row => row.ItemCount).ToString(CultureInfo.InvariantCulture);

    public string TotalLabel => _loc.FormatMoney(Returns.Sum(row => row.TotalRefund));

    public string Hint => _loc["returns.list.hint"];

    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryReadRange(out var from, out var to))
        {
            // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
            // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
            StatusMessage = _loc["returns.list.badDate"];
            return;
        }

        IsBusy = true;
        try
        {
            // The terminal's own returns first: the return itself is written in process, so the list of them
            // cannot be a server read on an installed machine.
            var result = _returns is { } returns
                ? await returns.ListAsync(from, to,
                    string.IsNullOrWhiteSpace(InvoiceFilter) ? null : InvoiceFilter, CancellationToken.None)
                : await _apiClient.GetSalesReturnsAsync(from, to,
                    string.IsNullOrWhiteSpace(InvoiceFilter) ? null : InvoiceFilter, CancellationToken.None);

            Returns.Clear();
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, "returns.list.failed");
                RaiseTotals();
                return;
            }

            foreach (var row in result.Value)
            {
                Returns.Add(new ReturnRow(row, TenderLabel(row.RefundMethod), _loc));
            }

            Selected = Returns.FirstOrDefault();
            StatusMessage = null;
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<SalesReturnDetailDto?> LoadDetailAsync()
    {
        // Pin the row: the list can be reloaded while the fetch runs, and the dialog must open on the
        // return the operator picked, not on whatever is selected when the answer lands.
        if (Selected is not { } selected)
        {
            return null;
        }

        IsBusy = true;
        try
        {
            var detail = _returns is { } returns
                ? await returns.GetAsync(selected.Id, CancellationToken.None)
                : await _apiClient.GetSalesReturnAsync(selected.Id, CancellationToken.None);
            if (!detail.IsSuccess || detail.Value is null)
            {
                StatusMessage = DescribeError(detail.Error, "returns.list.failed");
                return null;
            }

            StatusMessage = null;
            ReturnOpened?.Invoke(this, detail.Value);
            return detail.Value;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string TenderLabel(string? method) => TenderLabels.Label(_loc, method);

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(ItemsLabel));
        OnPropertyChanged(nameof(TotalLabel));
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

/// <summary>One return in the list, with the money and method already in the reader's language.</summary>
public sealed class ReturnRow(SalesReturnRowDto row, string methodLabel, Loc loc)
{
    public Guid Id { get; } = row.Id;

    public string Number { get; } = row.ReturnNumber;

    public string InvoiceNumber { get; } = row.InvoiceNumber;

    public DateTime ReturnedAt { get; } = CairoTime.AsPharmacyTime(row.ReturnedAt);

    public string Reason { get; } = row.Reason;

    public string Method { get; } = methodLabel;

    public int ItemCount { get; } = row.ItemCount;

    public decimal TotalRefund { get; } = row.TotalRefund;

    public string TotalLabel { get; } = loc.FormatMoney(row.TotalRefund);

    public string? CreatedByName { get; } = row.CreatedByName;
}

/// <summary>The four tenders the till takes, named in the reader's language.</summary>
public static class TenderLabels
{
    public static string Label(Loc loc, string? method) => (method ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "CASH" => loc["tender.cash"],
        "INSTAPAY" => loc["tender.instapay"],
        "WALLET" => loc["tender.wallet"],
        "CREDIT" => loc["tender.credit"],
        _ => method ?? string.Empty
    };

    /// <summary>The tenders a screen may offer. Card and Visa are not among them.</summary>
    public static IReadOnlyList<string> Methods { get; } = ["CASH", "INSTAPAY", "WALLET", "CREDIT"];
}
