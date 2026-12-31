using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Cash;
using Pharmacy.Desktop.Core.Modules.Returns;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Desktop.Core.Modules.Shifts;

/// <summary>
/// The shift screen: the float it opened with, what the till took by tender, the expenses and cash
/// movements booked against it, the expected cash, the counted cash and the variance.
/// </summary>
public sealed class ShiftViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly ShiftGateway _gateway;
    private readonly Loc _loc;
    private ShiftDetailDto? _shift;
    private decimal _openingAmount = 200m;
    private decimal _movementAmount;
    private string _movementKind = "in";
    private string _movementReason = string.Empty;
    private decimal _closingAmount;

    // Handing the drawer to the next person: who is taking it, what the person giving it up counted, and why.
    private readonly DrawerHandoverGateway? _handovers;
    private HandoverUser? _handoverIncoming;
    private Guid? _handoverAttemptId;
    private decimal _handoverAmount;
    private string _handoverNotes = string.Empty;

    /// <summary>True once a closing amount has been typed, so a zero is a real count, not a blank.</summary>
    private bool _hasClosingAmount;
    private string? _statusMessage;
    private bool _isBusy;

    public ShiftViewModel(IApiClient apiClient, Loc loc, ShiftGateway? gateway = null,
        DrawerHandoverGateway? handovers = null)
    {
        _apiClient = apiClient;
        _gateway = gateway ?? new ShiftGateway(null, new SessionContext());
        _handovers = handovers;
        _loc = loc;

        Movements = new ObservableCollection<MovementRow>();
        Tenders = new ObservableCollection<TenderTotalRow>();
        HandoverUsers = new ObservableCollection<HandoverUser>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        OpenCommand = new AsyncRelayCommand(OpenAsync, () => !IsBusy && !HasShift);
        DrawerCommand = new AsyncRelayCommand(OpenDrawerAsync, () => !IsBusy && IsOpen);
        MovementCommand = new AsyncRelayCommand(AddMovementAsync, () => !IsBusy && IsOpen);
        DrawerCommand = new AsyncRelayCommand(OpenDrawerAsync, () => !IsBusy && IsOpen);
        CloseCommand = new AsyncRelayCommand(CloseAsync, () => !IsBusy && IsOpen);
        HandoverCommand = new AsyncRelayCommand(HandOverAsync, () => !IsBusy && IsOpen);
    }

    /// <summary>The people this drawer can be handed to, and the handover being typed.</summary>
    public ObservableCollection<HandoverUser> HandoverUsers { get; }

    public AsyncRelayCommand HandoverCommand { get; }

    public HandoverUser? HandoverIncoming
    {
        get => _handoverIncoming;
        set => SetProperty(ref _handoverIncoming, value);
    }

    public decimal HandoverAmount
    {
        get => _handoverAmount;
        set
        {
            if (SetProperty(ref _handoverAmount, value))
            {
                OnPropertyChanged(nameof(HandoverExpectedLabel));
            }
        }
    }

    public string HandoverNotes
    {
        get => _handoverNotes;
        set => SetProperty(ref _handoverNotes, value);
    }

    /// <summary>
    /// What the drawer should hold, beside the box the person handing it over counts into: a handover signed
    /// without the expected figure next to it is a signature on nothing.
    /// </summary>
    public string HandoverExpectedLabel => _loc["shift.handoverExpected"] + " " + ExpectedLabel;

    public ObservableCollection<MovementRow> Movements { get; }

    public ObservableCollection<TenderTotalRow> Tenders { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand OpenCommand { get; }
    public AsyncRelayCommand MovementCommand { get; }

    /// <summary>Opens the drawer with no sale, and records it against the open shift.</summary>
    public AsyncRelayCommand DrawerCommand { get; }
    public AsyncRelayCommand CloseCommand { get; }

    public ShiftDetailDto? Shift
    {
        get => _shift;
        private set
        {
            if (SetProperty(ref _shift, value))
            {
                RaiseShiftChanged();
            }
        }
    }

    public bool HasShift => _shift is not null;

    /// <summary>The heading says which period these figures are for, because the day close shows another.</summary>
    public string HeadingLabel => _loc["shift.current"] + " — " + _loc["shift.scope"];

    /// <summary>
    /// The shift this screen closed. A fresh read finds no open shift afterwards and used to blank the screen
    /// to "No shift" with every figure at zero - which is the one moment the expected, the counted and the
    /// variance are the only proof that the close happened.
    /// </summary>
    private ShiftDetailDto? _justClosed;

    public bool IsOpen => _shift is { Status: "OPEN" or "REOPENED" };

    /// <summary>Whether the shift has been closed, which is the only time there is a closer to name.</summary>
    public bool IsClosed => _shift is { Status: "CLOSED" };

    public string Status => _shift?.Status ?? _loc["shift.none"];

    public string OpenedLabel => _shift is null
        ? _loc["shift.none"]
        : _loc["shift.openedAt"] + " " + _shift.OpenedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public string OpenedByLabel => string.IsNullOrWhiteSpace(_shift?.OpenedByName) ? string.Empty : _shift!.OpenedByName!;

    public string ClosedByLabel => string.IsNullOrWhiteSpace(_shift?.ClosedByName) ? string.Empty : _shift!.ClosedByName!;

    public string OpeningLabel => _shift is null ? _loc.FormatMoney(0) : _loc.FormatMoney(_shift.OpeningAmount);

    public decimal MovementsTotal => Math.Round(Movements.Sum(movement => movement.Amount), 2, MidpointRounding.AwayFromZero);

    public string MovementsTotalLabel => _loc.FormatMoney(MovementsTotal);

    public string SalesLabel => _loc.FormatMoney(Tenders.Sum(tender => tender.Amount));

    public string ExpensesLabel => _loc.FormatMoney(_shift?.ExpensesTotal ?? 0m);

    public string CashInLabel => _loc.FormatMoney(_shift?.CashInTotal ?? 0m);

    public string CashOutLabel => _loc.FormatMoney(_shift?.CashOutTotal ?? 0m);

    public string RefundLabel => _loc.FormatMoney(_shift?.RefundTotal ?? 0m);

    /// <summary>The figure the drawer should hold now: float, plus cash takings, plus the movements.</summary>
    public string ExpectedLabel => _shift is null
        ? _loc["shift.notClosed"]
        : _loc.FormatMoney(_shift.ExpectedClosingAmount ?? _shift.ExpectedCash);

    /// <summary>
    /// The counted side: what was banked once the shift is closed, otherwise what the person has
    /// typed into the closing box so the variance can be seen before they commit to it.
    /// </summary>
    public string ActualLabel => _shift?.ActualClosingAmount is { } actual
        ? _loc.FormatMoney(actual)
        : _hasClosingAmount ? _loc.FormatMoney(_closingAmount) : _loc["shift.notClosed"];

    /// <summary>The difference, stored once closed and previewed from the box before that.</summary>
    public string VarianceLabel => _shift?.Variance is { } variance
        ? _loc.FormatMoney(variance)
        : _hasClosingAmount && _shift is not null
            ? _loc.FormatMoney(_closingAmount - (_shift.ExpectedClosingAmount ?? _shift.ExpectedCash))
            : _loc["shift.notClosed"];

    public bool HasClosedAmounts => _shift?.Variance is not null;

    public decimal OpeningAmount
    {
        get => _openingAmount;
        set => SetProperty(ref _openingAmount, value);
    }

    public decimal MovementAmount
    {
        get => _movementAmount;
        set => SetProperty(ref _movementAmount, value);
    }

    public string MovementKind
    {
        get => _movementKind;
        set => SetProperty(ref _movementKind, value);
    }

    public string MovementReason
    {
        get => _movementReason;
        set => SetProperty(ref _movementReason, value);
    }

    public decimal ClosingAmount
    {
        get => _closingAmount;
        set
        {
            if (SetProperty(ref _closingAmount, value))
            {
                _hasClosingAmount = true;
                OnPropertyChanged(nameof(ActualLabel));
                OnPropertyChanged(nameof(VarianceLabel));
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
                RefreshCommand.RaiseCanExecuteChanged();
                OpenCommand.RaiseCanExecuteChanged();
                MovementCommand.RaiseCanExecuteChanged();
                CloseCommand.RaiseCanExecuteChanged();
                HandoverCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Hint => _loc["shift.hint"];

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var current = await _gateway.GetCurrentShiftDetailAsync(CancellationToken.None);
            if (current.IsSuccess && current.Value is not null)
            {
                Shift = current.Value;
                _justClosed = null;
            }
            else if (_justClosed is { } justClosed && current.Error?.Code is "NO_OPEN_SHIFT" or null)
            {
                Shift = justClosed;
            }
            else
            {
                Shift = null;
            }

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
                StatusMessage = DescribeError(current.Error, "shift.failed");
            }

            // Who the drawer can be handed to. A list that cannot be read leaves the panel with nobody in it
            // rather than a free-text box that would accept any name typed into it.
            if (_handovers is not null && IsOpen)
            {
                var people = await _handovers.GetUsersAsync(CancellationToken.None);
                HandoverUsers.Clear();
                if (people.IsSuccess && people.Value is not null)
                {
                    foreach (var person in people.Value)
                    {
                        HandoverUsers.Add(person);
                    }
                }
            }

            // Nothing open: the float this shift starts with is the drawer the last one left. A box that opens
            // at a remembered 200 is the cashier being asked to recall yesterday's count from memory.
            if (Shift is null or { Status: "CLOSED" })
            {
                var lastClosed = await _gateway.GetLastClosedAsync(CancellationToken.None);
                if (lastClosed?.ActualClosingAmount is { } counted && counted > 0)
                {
                    OpeningAmount = counted;
                }
            }

            // A fresh read starts from the drawer's own figures: an amount typed against the last shift
            // must not turn into a variance preview against this one.
            _hasClosingAmount = false;
            RaiseTotals();
        }
        catch (Exception exception)
        {
            // A read that throws must leave the screen usable and say why: a blank shift screen on the first
            // minute of the day is worse than a message the cashier can read and retry.
            Shift = null;
            StatusMessage = _loc["shift.failed"] + " " + exception.GetBaseException().Message;
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> OpenAsync()
    {
        if (OpeningAmount < 0)
        {
            StatusMessage = _loc["shift.negative"];
            return false;
        }

        IsBusy = true;
        try
        {
            var opened = await _gateway.OpenShiftDetailAsync(OpeningAmount, CancellationToken.None);
            if (!opened.IsSuccess || opened.Value is null)
            {
                StatusMessage = DescribeError(opened.Error, "shift.failed");
                return false;
            }

            Shift = opened.Value;
            // The session carries the shift and the register so the till's own reads know where they are.
            SessionBinder.ApplyShift(SessionContext.Current, opened.Value.Id, opened.Value.RegisterId);
            ClosingAmount = 0;
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["shift.opened"];
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Opening the drawer with no sale: change for a note, or a customer asking to break one. No money moves,
    /// so the expected cash is untouched - but the drawer was opened, by whom and why, and that is recorded.
    /// </summary>
    public async Task<bool> OpenDrawerAsync()
    {
        if (Shift is not { Status: "OPEN" } open)
        {
            StatusMessage = _loc["shift.openFirst"];
            return false;
        }

        var reason = string.IsNullOrWhiteSpace(MovementReason) ? _loc["drawer.noSale"] : MovementReason.Trim();

        IsBusy = true;
        try
        {
            var result = await _gateway.RecordDrawerOpenAsync(reason, open.Id, CancellationToken.None);
            if (!result.IsSuccess)
            {
                StatusMessage = DescribeError(result.Error, "shift.failed");
                return false;
            }

            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["drawer.opened"];
            MovementReason = string.Empty;
            await LoadAsync();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> AddMovementAsync()
    {
        if (MovementAmount <= 0)
        {
            StatusMessage = _loc["shift.amountPositive"];
            return false;
        }

        if (string.IsNullOrWhiteSpace(MovementReason))
        {
            StatusMessage = _loc["cash.reasonRequired"];
            return false;
        }

        IsBusy = true;
        try
        {
            var movement = await _gateway.AddCashMovementAsync(MovementKind, MovementAmount, MovementReason.Trim(),
                _shift?.Id, CancellationToken.None);

            if (!movement.IsSuccess || movement.Value is null)
            {
                StatusMessage = DescribeError(movement.Error, "shift.failed");
                return false;
            }

            Movements.Insert(0, new MovementRow(movement.Value, KindLabel(movement.Value), _loc));
            MovementAmount = 0;
            MovementReason = string.Empty;
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["shift.movementSaved"];
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Hands the drawer to the next person. The expected cash is the shift's own figure; the counted box is what
    /// the person giving it up says is in the drawer, and the difference is what both of them are signing.
    /// </summary>
    public async Task<bool> HandOverAsync()
    {
        if (Shift is not { Status: "OPEN" or "REOPENED" } open)
        {
            StatusMessage = _loc["shift.openFirst"];
            return false;
        }

        if (_handovers is null)
        {
            StatusMessage = _loc["shift.handoverNoDatabase"];
            return false;
        }

        if (HandoverIncoming is not { } incoming)
        {
            StatusMessage = _loc["shift.handoverPick"];
            return false;
        }

        if (HandoverAmount < 0)
        {
            StatusMessage = _loc["shift.negative"];
            return false;
        }

        IsBusy = true;
        try
        {
            // The same attempt id goes with every press of this handover, and a new one only once it is written,
            // so a second press cannot sign the same drawer twice.
            _handoverAttemptId ??= Guid.NewGuid();
            var result = await _handovers.RecordAsync(open.Id, incoming.Id, HandoverAmount,
                string.IsNullOrWhiteSpace(HandoverNotes) ? null : HandoverNotes.Trim(), CancellationToken.None,
                _handoverAttemptId);

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, "shift.failed");
                StatusTone = StatusToneOf.Refused;
                return false;
            }

            var handover = result.Value;
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["shift.handoverSaved"] + " " + handover.IncomingName
                            + " — " + _loc["shift.handoverExpected"] + " " + _loc.FormatMoney(handover.ExpectedAmount)
                            + " · " + _loc["shift.variance"] + " " + _loc.FormatMoney(handover.Variance);
            HandoverAmount = 0;
            HandoverNotes = string.Empty;
            _handoverAttemptId = null;
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> CloseAsync()
    {
        if (_shift is null)
        {
            StatusMessage = _loc["shift.none"];
            return false;
        }

        if (ClosingAmount < 0)
        {
            StatusMessage = _loc["shift.negative"];
            return false;
        }

        IsBusy = true;
        try
        {
            var closed = await _gateway.CloseShiftAsync(_shift.Id, ClosingAmount, CancellationToken.None);
            if (!closed.IsSuccess || closed.Value is null)
            {
                StatusMessage = DescribeError(closed.Error, "shift.failed");
                return false;
            }

            Shift = closed.Value;
            _justClosed = closed.Value;
            _hasClosingAmount = false;
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["shift.closed"];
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

    private void RaiseShiftChanged()
    {
        OnPropertyChanged(nameof(HasShift));
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(IsClosed));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(OpenedLabel));
        OnPropertyChanged(nameof(OpenedByLabel));
        OnPropertyChanged(nameof(ClosedByLabel));
        OnPropertyChanged(nameof(OpeningLabel));
        OnPropertyChanged(nameof(ExpectedLabel));
        OnPropertyChanged(nameof(ActualLabel));
        OnPropertyChanged(nameof(VarianceLabel));
        OnPropertyChanged(nameof(HasClosedAmounts));
        OnPropertyChanged(nameof(SalesLabel));
        OnPropertyChanged(nameof(ExpensesLabel));
        OnPropertyChanged(nameof(CashInLabel));
        OnPropertyChanged(nameof(CashOutLabel));
        OnPropertyChanged(nameof(RefundLabel));
        RaiseTenders();
        OpenCommand.RaiseCanExecuteChanged();
        MovementCommand.RaiseCanExecuteChanged();
        CloseCommand.RaiseCanExecuteChanged();
        HandoverCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(HandoverExpectedLabel));
    }

    private void RaiseTenders()
    {
        Tenders.Clear();
        if (_shift is not null)
        {
            Tenders.Add(new TenderTotalRow(_loc["tender.cash"], _shift.CashTotal, _loc));
            Tenders.Add(new TenderTotalRow(_loc["tender.instapay"], _shift.InstapayTotal, _loc));
            Tenders.Add(new TenderTotalRow(_loc["tender.wallet"], _shift.WalletTotal, _loc));
            Tenders.Add(new TenderTotalRow(_loc["tender.credit"], _shift.CreditTotal, _loc));
        }
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(MovementsTotal));
        OnPropertyChanged(nameof(MovementsTotalLabel));
        OnPropertyChanged(nameof(SalesLabel));
        OnPropertyChanged(nameof(ExpensesLabel));
        OnPropertyChanged(nameof(CashInLabel));
        OnPropertyChanged(nameof(CashOutLabel));
        OnPropertyChanged(nameof(RefundLabel));
        OnPropertyChanged(nameof(ExpectedLabel));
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

/// <summary>One tender and what the shift took in it.</summary>
public sealed class TenderTotalRow(string label, decimal amount, Loc loc)
{
    public string Label { get; } = label;

    public decimal Amount { get; } = amount;

    public string AmountLabel { get; } = loc.FormatMoney(amount);
}
