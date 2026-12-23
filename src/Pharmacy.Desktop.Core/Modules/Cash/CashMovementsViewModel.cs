using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Cash;

/// <summary>
/// The cash a shift moves: pay in, pay out and the expenses booked against the drawer, each with
/// its reason and the person who moved it.
/// </summary>
public sealed class CashMovementsViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly ShiftGateway _gateway;
    private readonly Loc _loc;
    private ShiftDetailDto? _shift;
    private string _kind = "in";
    private decimal _amount;
    private string _reason = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;

    public CashMovementsViewModel(IApiClient apiClient, Loc loc, ShiftGateway? gateway = null)
    {
        _apiClient = apiClient;
        _gateway = gateway ?? new ShiftGateway(apiClient, null, new SessionContext());
        _loc = loc;

        Movements = new ObservableCollection<MovementRow>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        AddCommand = new AsyncRelayCommand(AddAsync, () => !IsBusy && IsOpen);
    }

    public ObservableCollection<MovementRow> Movements { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand AddCommand { get; }

    public ShiftDetailDto? Shift
    {
        get => _shift;
        private set
        {
            if (SetProperty(ref _shift, value))
            {
                OnPropertyChanged(nameof(HasShift));
                OnPropertyChanged(nameof(IsOpen));
                OnPropertyChanged(nameof(ShiftLabel));
                AddCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasShift => _shift is not null;

    public bool IsOpen => _shift is { Status: "OPEN" };

    public string ShiftLabel => _shift is null
        ? _loc["shift.none"]
        : _loc["shift.openedAt"] + " " + _shift.OpenedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
          + (string.IsNullOrWhiteSpace(_shift.OpenedByName) ? string.Empty : " — " + _shift.OpenedByName);

    public string Kind
    {
        get => _kind;
        set => SetProperty(ref _kind, value);
    }

    public decimal Amount
    {
        get => _amount;
        set => SetProperty(ref _amount, value);
    }

    public string Reason
    {
        get => _reason;
        set => SetProperty(ref _reason, value);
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
                AddCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsEmpty => Movements.Count == 0;

    public string EmptyMessage => _loc["cash.empty"];

    public string InLabel => _loc.FormatMoney(Movements.Where(row => row.Amount > 0).Sum(row => row.Amount));

    public string OutLabel => _loc.FormatMoney(-Movements.Where(row => row.Amount < 0).Sum(row => row.Amount));

    public string NetLabel => _loc.FormatMoney(Movements.Sum(row => row.Amount));

    public string Hint => _loc["cash.hint"];

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var current = await _gateway.GetCurrentShiftDetailAsync(CancellationToken.None);
            Shift = current.IsSuccess ? current.Value : null;

            var movements = await _gateway.GetCashMovementsAsync(Shift?.Id, CancellationToken.None);
            Movements.Clear();
            if (movements.IsSuccess && movements.Value is not null)
            {
                foreach (var movement in movements.Value)
                {
                    Movements.Add(new MovementRow(movement, KindLabel(movement), _loc));
                }
            }

            if (!current.IsSuccess && current.Error?.Code is not "NO_OPEN_SHIFT")
            {
                StatusMessage = DescribeError(current.Error, "cash.failed");
            }

            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> AddAsync()
    {
        if (Amount <= 0)
        {
            StatusMessage = _loc["cash.amountPositive"];
            return false;
        }

        if (string.IsNullOrWhiteSpace(Reason))
        {
            StatusMessage = _loc["cash.reasonRequired"];
            return false;
        }

        IsBusy = true;
        try
        {
            var movement = await _gateway.AddCashMovementAsync(Kind, Amount, Reason.Trim(), Shift?.Id,
                CancellationToken.None);

            if (!movement.IsSuccess || movement.Value is null)
            {
                StatusMessage = DescribeError(movement.Error, "cash.failed");
                return false;
            }

            Movements.Insert(0, new MovementRow(movement.Value, KindLabel(movement.Value), _loc));
            Amount = 0;
            Reason = string.Empty;
            StatusMessage = _loc["cash.saved"];
            StatusTone = StatusToneOf.Saved;
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string KindLabel(CashMovementDto movement)
    {
        var kind = movement.Kind;
        if (string.IsNullOrWhiteSpace(kind))
        {
            kind = movement.MovementType == "EXPENSE" ? "expense"
                : movement.MovementType == "CASH_REFUND" ? "refund"
                : movement.Amount >= 0 ? "in" : "out";
        }

        return kind switch
        {
            "in" => _loc["shift.kind.in"],
            "out" => _loc["shift.kind.out"],
            "expense" => _loc["shift.kind.expense"],
            "refund" => _loc["shift.kind.refund"],
            _ => movement.MovementType
        };
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(InLabel));
        OnPropertyChanged(nameof(OutLabel));
        OnPropertyChanged(nameof(NetLabel));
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

/// <summary>One movement, with its kind, its money and the person who moved it.</summary>
public sealed class MovementRow(CashMovementDto movement, string kindLabel, Loc loc)
{
    public Guid Id { get; } = movement.Id;

    public string Kind { get; } = kindLabel;

    /// <summary>The ledger's own movement type, kept so a caller can tell a refund from a pay-out.</summary>
    public string MovementType { get; } = movement.MovementType;

    public decimal Amount { get; } = movement.Amount;

    public string AmountLabel { get; } = loc.FormatMoney(movement.Amount);

    public string? Reason { get; } = movement.Description;

    public string? CreatedByName { get; } = movement.CreatedByName;

    public string? ContainerName { get; } = movement.ContainerName;

    public DateTime CreatedAt { get; } = CairoTime.AsPharmacyTime(movement.CreatedAt);
}
