using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Returns;

public sealed class ReturnViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly SalesReturnGateway _gateway;
    private readonly Loc _loc;
    private string _receiptNo = string.Empty;
    private string _reason = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;
    private SaleDetailDto? _sale;
    private decimal _postedRefund;
    private string _refundMethod = "CASH";

    public ReturnViewModel(IApiClient apiClient, Loc loc, SalesReturnGateway? gateway = null)
    {
        _apiClient = apiClient;
        _gateway = gateway ?? new SalesReturnGateway(apiClient, null, new SessionContext());
        _loc = loc;

        Lines = new ObservableCollection<ReturnLineItem>();
        FindCommand = new AsyncRelayCommand(FindAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(ReceiptNo));
        PostCommand = new AsyncRelayCommand(PostAsync, () => !IsBusy && RefundTotal > 0);
        ClearCommand = new RelayCommand(Clear, () => Lines.Count > 0);
        AllRestockableCommand = new RelayCommand(() => SetAllRestockable(true), () => Lines.Count > 0);
        NoneRestockableCommand = new RelayCommand(() => SetAllRestockable(false), () => Lines.Count > 0);
    }

    public ObservableCollection<ReturnLineItem> Lines { get; }

    public AsyncRelayCommand FindCommand { get; }
    public AsyncRelayCommand PostCommand { get; }
    public RelayCommand ClearCommand { get; }
    public RelayCommand AllRestockableCommand { get; }
    public RelayCommand NoneRestockableCommand { get; }

    public string ReceiptNo
    {
        get => _receiptNo;
        set
        {
            if (SetProperty(ref _receiptNo, value))
            {
                FindCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Reason
    {
        get => _reason;
        set => SetProperty(ref _reason, value);
    }

    /// <summary>
    /// How the money goes back: cash, InstaPay, wallet, or onto the customer's account for a credit
    /// sale. The till has no card or Visa refund, and the server refuses one.
    /// </summary>
    public string RefundMethod
    {
        get => _refundMethod;
        set => SetProperty(ref _refundMethod, value);
    }

    public string RefundMethodLabel => TenderLabels.Label(_loc, RefundMethod);

    /// <summary>The four tenders the return write can account for. Card and Visa are not among them.</summary>
    public IReadOnlyList<string> RefundMethods => TenderLabels.Methods;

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
                FindCommand.RaiseCanExecuteChanged();
                PostCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public SaleDetailDto? Sale
    {
        get => _sale;
        private set
        {
            if (SetProperty(ref _sale, value))
            {
                OnPropertyChanged(nameof(HasSale));
                OnPropertyChanged(nameof(SaleSummary));
            }
        }
    }

    public bool HasSale => _sale is not null;

    public string SaleSummary => _sale is null
        ? _loc["return.noSale"]
        : _sale.InvoiceNumber + " — " + _loc.FormatMoney(_sale.TotalAmount) + " — " + _sale.SaleDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    private DateTime? _returnDate = CairoTime.Today.ToDateTime(TimeOnly.MinValue);

    /// <summary>
    /// The day the goods came back. It is today unless the return is being typed the morning after, and the
    /// return is recorded on the day the refund belongs to rather than the day somebody got round to it.
    /// </summary>
    public DateTime? ReturnDate
    {
        get => _returnDate;
        set => SetProperty(ref _returnDate, value);
    }

    public decimal RefundTotal => Math.Round(Lines.Sum(line => line.Refund), 2, MidpointRounding.AwayFromZero);

    public string RefundTotalLabel => _loc.FormatMoney(RefundTotal);

    public decimal PostedRefund
    {
        get => _postedRefund;
        private set
        {
            if (SetProperty(ref _postedRefund, value))
            {
                OnPropertyChanged(nameof(PostedRefundLabel));
            }
        }
    }

    public string PostedRefundLabel => _loc.FormatMoney(PostedRefund);

    public async Task FindAsync()
    {
        if (string.IsNullOrWhiteSpace(ReceiptNo))
        {
            return;
        }

        // Pin the receipt the lookup was asked for: if the box changes while the two calls run, the
        // answer belongs to the old number and must not fill the lines under the new one.
        var receiptNo = ReceiptNo.Trim();

        IsBusy = true;
        try
        {
            Lines.Clear();
            Sale = null;
            PostedRefund = 0;

            // The database answers this. Asking the server meant an installed machine could not find the
            // sale it was about to return, and said so in front of the customer.
            var detail = await _gateway.FindSaleAsync(receiptNo, CancellationToken.None);
            if (!detail.IsSuccess || detail.Value is null)
            {
                StatusMessage = DescribeError(detail.Error, "return.notFound");
                return;
            }

            if (!string.Equals(ReceiptNo.Trim(), receiptNo, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Sale = detail.Value;

            // The refund goes back the way the money came in. When a sale was split, the largest payment is
            // the one that decides, and the pharmacist can still choose differently on the picker.
            if (detail.Value.Tenders is { Count: > 0 } tenders)
            {
                RefundMethod = tenders[0];
            }

            foreach (var line in detail.Value.Lines)
            {
                var item = new ReturnLineItem(line);
                item.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName is nameof(ReturnLineItem.Refund) or nameof(ReturnLineItem.Quantity))
                    {
                        RaiseTotals();
                    }
                };
                Lines.Add(item);
            }

            StatusMessage = null;
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void SetAllRestockable(bool restockable)
    {
        foreach (var line in Lines)
        {
            line.Restockable = restockable;
        }
    }

    public void Clear()
    {
        Lines.Clear();
        Sale = null;
        PostedRefund = 0;
        RaiseTotals();
    }

    public async Task<bool> PostAsync()
    {
        if (_sale is null || RefundTotal <= 0)
        {
            return false;
        }

        // Pin the receipt, the reason and the tender before the post: a refund has to land on the sale
        // and the method the operator was looking at, whatever the boxes hold when the answer comes back.
        var saleId = _sale.Id;
        var reason = string.IsNullOrWhiteSpace(Reason) ? null : Reason;
        var refundMethod = RefundMethod;

        IsBusy = true;
        try
        {
            var lines = Lines
                .Where(line => line.Quantity > 0)
                .Select(line => new ReturnLineInput(line.SaleLineId, line.Quantity, line.Restockable))
                .ToList();

            if (lines.Count == 0)
            {
                return false;
            }

            var result = await _gateway.CreateAsync(saleId, reason, refundMethod, lines, CancellationToken.None,
                ReturnDate is { } day ? DateOnly.FromDateTime(day) : null);

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, "return.failed");
                return false;
            }

            PostedRefund = result.Value.TotalRefund;
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["return.posted"] + " " + result.Value.TotalRefund.ToString("0.00") + " EGP — "
                            + TenderLabels.Label(_loc, result.Value.RefundMethod ?? refundMethod);
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(RefundTotal));
        OnPropertyChanged(nameof(RefundTotalLabel));
        PostCommand.RaiseCanExecuteChanged();
        ClearCommand.RaiseCanExecuteChanged();
        AllRestockableCommand.RaiseCanExecuteChanged();
        NoneRestockableCommand.RaiseCanExecuteChanged();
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
}
