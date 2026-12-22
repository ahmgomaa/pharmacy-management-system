using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Shifts;

public sealed class ShiftViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private ShiftDetailDto? _shift;
    private decimal _openingAmount = 200m;
    private decimal _movementAmount;
    private string _movementKind = "in";
    private string _movementReason = string.Empty;
    private decimal _closingAmount;
    private string? _statusMessage;
    private bool _isBusy;

    public ShiftViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Movements = new ObservableCollection<CashMovementDto>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        OpenCommand = new AsyncRelayCommand(OpenAsync, () => !IsBusy);
        MovementCommand = new AsyncRelayCommand(AddMovementAsync, () => !IsBusy && IsOpen);
        CloseCommand = new AsyncRelayCommand(CloseAsync, () => !IsBusy && IsOpen);
    }

    public ObservableCollection<CashMovementDto> Movements { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand OpenCommand { get; }
    public AsyncRelayCommand MovementCommand { get; }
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

    public bool IsOpen => _shift is { Status: "OPEN" };

    public string Status => _shift?.Status ?? _loc["shift.none"];

    public string OpenedLabel => _shift is null
        ? _loc["shift.none"]
        : _loc["shift.openedAt"] + " " + _shift.OpenedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string OpeningLabel => _shift is null ? _loc.FormatMoney(0) : _loc.FormatMoney(_shift.OpeningAmount);

    public decimal MovementsTotal => Math.Round(Movements.Sum(movement => movement.Amount), 2, MidpointRounding.AwayFromZero);

    public string MovementsTotalLabel => _loc.FormatMoney(MovementsTotal);

    public string ExpectedLabel => _shift?.ExpectedClosingAmount is { } expected
        ? _loc.FormatMoney(expected)
        : _loc["shift.notClosed"];

    public string ActualLabel => _shift?.ActualClosingAmount is { } actual ? _loc.FormatMoney(actual) : _loc["shift.notClosed"];

    public string VarianceLabel => _shift?.Variance is { } variance ? _loc.FormatMoney(variance) : _loc["shift.notClosed"];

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
        set => SetProperty(ref _closingAmount, value);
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
            }
        }
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var current = await _apiClient.GetCurrentShiftDetailAsync(CancellationToken.None);
            Shift = current.IsSuccess ? current.Value : null;

            var movements = await _apiClient.GetCashMovementsAsync(CancellationToken.None);
            Movements.Clear();
            if (movements.IsSuccess && movements.Value is not null)
            {
                foreach (var movement in movements.Value)
                {
                    Movements.Add(movement);
                }
            }

            if (!current.IsSuccess && current.Error?.Code is not "NO_OPEN_SHIFT")
            {
                StatusMessage = DescribeError(current.Error, "shift.failed");
            }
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
            var opened = await _apiClient.OpenShiftDetailAsync(OpeningAmount, CancellationToken.None);
            if (!opened.IsSuccess || opened.Value is null)
            {
                StatusMessage = DescribeError(opened.Error, "shift.failed");
                return false;
            }

            Shift = opened.Value;
            // The session carries the shift and the register so the till's own reads know where they are.
            SessionBinder.ApplyShift(SessionContext.Current, opened.Value.Id, opened.Value.RegisterId);
            ClosingAmount = 0;
            StatusMessage = _loc["shift.opened"];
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

        IsBusy = true;
        try
        {
            var reason = string.IsNullOrWhiteSpace(MovementReason) ? null : MovementReason.Trim();
            var movement = await _apiClient.AddCashMovementAsync(MovementKind, MovementAmount, reason, _shift?.Id, CancellationToken.None);
            if (!movement.IsSuccess || movement.Value is null)
            {
                StatusMessage = DescribeError(movement.Error, "shift.failed");
                return false;
            }

            Movements.Insert(0, movement.Value);
            MovementAmount = 0;
            MovementReason = string.Empty;
            StatusMessage = _loc["shift.movementSaved"];
            RaiseTotals();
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
            var closed = await _apiClient.CloseShiftAsync(_shift.Id, ClosingAmount, CancellationToken.None);
            if (!closed.IsSuccess || closed.Value is null)
            {
                StatusMessage = DescribeError(closed.Error, "shift.failed");
                return false;
            }

            Shift = closed.Value;
            StatusMessage = _loc["shift.closed"];
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RaiseShiftChanged()
    {
        OnPropertyChanged(nameof(HasShift));
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(OpenedLabel));
        OnPropertyChanged(nameof(OpeningLabel));
        OnPropertyChanged(nameof(ExpectedLabel));
        OnPropertyChanged(nameof(ActualLabel));
        OnPropertyChanged(nameof(VarianceLabel));
        OnPropertyChanged(nameof(HasClosedAmounts));
        MovementCommand.RaiseCanExecuteChanged();
        CloseCommand.RaiseCanExecuteChanged();
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(MovementsTotal));
        OnPropertyChanged(nameof(MovementsTotalLabel));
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
