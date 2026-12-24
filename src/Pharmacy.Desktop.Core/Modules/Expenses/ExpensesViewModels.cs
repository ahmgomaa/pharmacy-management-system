using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Returns;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Expenses;

/// <summary>A choice in a combo box: an id and the label the reader sees.</summary>
public sealed record MoneyOption(Guid Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Expenses over a date range, by category, with the drawer, safe or wallet each one came out of.
/// </summary>
public sealed class ExpensesViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Pharmacy.Desktop.Core.Data.ExpensesGateway? _expenses;

    /// <summary>
    /// The branch's cash containers - the drawer, the safe, the bank - read from the terminal's own table. The
    /// edit card used to ask a server which containers an expense could come out of, on the screen where money
    /// leaves the drawer.
    /// </summary>
    private readonly Pharmacy.Desktop.Core.Data.SupplierPaymentsGateway? _containers;
    private readonly Pharmacy.Desktop.Core.Data.ExpenseGateway? _expenseWriter;
    private readonly Loc _loc;
    private readonly Func<DateOnly> _today;
    private string _fromText;
    private string _toText;
    private MoneyOption? _selectedCategory;
    private ExpenseRow? _selected;
    private string? _statusMessage;
    private bool _isBusy;

    public ExpensesViewModel(IApiClient apiClient, Loc loc, Func<DateOnly>? today = null,
        Pharmacy.Desktop.Core.Data.ExpensesGateway? expenses = null,
        Pharmacy.Desktop.Core.Data.ExpenseGateway? expenseWriter = null,
        Pharmacy.Desktop.Core.Data.SupplierPaymentsGateway? containers = null)
    {
        _apiClient = apiClient;
        _expenses = expenses;
        _expenseWriter = expenseWriter;
        _containers = containers;
        _loc = loc;
        _today = today ?? (() => CairoTime.Today);

        var todayValue = _today();
        _fromText = FormatDate(todayValue.AddDays(-30));
        _toText = FormatDate(todayValue);

        Categories = new ObservableCollection<MoneyOption>();
        Expenses = new ObservableCollection<ExpenseRow>();
        RunCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        NewCommand = new RelayCommand(NewExpense, () => !IsBusy);
        EditCommand = new AsyncRelayCommand(EditSelectedAsync, () => !IsBusy && Selected is not null);
    }

    public IApiClient Api => _apiClient;

    /// <summary>The expense's write, handed to the dialog this screen opens.</summary>
    public Pharmacy.Desktop.Core.Data.ExpenseGateway? Writer => _expenseWriter;

    public ObservableCollection<MoneyOption> Categories { get; }

    public ObservableCollection<ExpenseRow> Expenses { get; }

    public AsyncRelayCommand RunCommand { get; }

    public RelayCommand NewCommand { get; }

    public AsyncRelayCommand EditCommand { get; }

    /// <summary>Raised with the expense to edit, or null for a new one, so the view can open the dialog.</summary>
    public event EventHandler<ExpenseRowDto?>? EditRequested;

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

    public MoneyOption? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value))
            {
                _ = LoadAsync();
            }
        }
    }

    public ExpenseRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                EditCommand.RaiseCanExecuteChanged();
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
                NewCommand.RaiseCanExecuteChanged();
                EditCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsEmpty => Expenses.Count == 0;

    public string EmptyMessage => _loc["expenses.empty"];

    public string CountLabel => Expenses.Count.ToString(CultureInfo.InvariantCulture);

    public string TotalLabel => _loc.FormatMoney(Expenses.Sum(row => row.Amount));

    public string CashLabel => _loc.FormatMoney(Expenses.Where(row => row.PaymentMethod == "CASH").Sum(row => row.Amount));

    public string Hint => _loc["expenses.hint"];

    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (Categories.Count == 0)
        {
            // The terminal's own categories first: this screen books and reads a branch's spending, and an
            // install with no server still has to show the categories it has been booking against.
            IReadOnlyList<ExpenseCategoryDto>? localCategories = null;
            if (_expenses is { } expenses
                && await expenses.GetCategoriesAsync(CancellationToken.None) is { } rows)
            {
                localCategories = rows.Select(row => new ExpenseCategoryDto(row.Id, row.NameEn, row.NameAr)).ToList();
            }

            var categories = localCategories is not null
                ? ApiResult<IReadOnlyList<ExpenseCategoryDto>>.Ok(localCategories, 200)
                : await _apiClient.GetExpenseCategoriesAsync(CancellationToken.None);
            if (categories.IsSuccess && categories.Value is not null)
            {
                Categories.Clear();
                Categories.Add(new MoneyOption(Guid.Empty, _loc["expenses.allCategories"]));
                foreach (var category in categories.Value)
                {
                    Categories.Add(new MoneyOption(category.Id, _loc.IsArabic ? category.NameAr : category.NameEn));
                }

                SelectedCategory = Categories[0];
            }
        }

        if (!TryReadRange(out var from, out var to))
        {
            // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
            // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
            StatusMessage = _loc["expenses.badDate"];
            return;
        }

        IsBusy = true;
        try
        {
            var categoryId = SelectedCategory is { Id: var id } && id != Guid.Empty ? id : (Guid?)null;

            IReadOnlyList<ExpenseRowDto>? localExpenses = null;
            if (_expenses is { } gateway && gateway.BranchId is { } branchId
                && await gateway.GetExpensesAsync(branchId, from, to, categoryId, 200, CancellationToken.None) is { } rows)
            {
                localExpenses = rows.Select(row => new ExpenseRowDto(row.Id, row.Number, row.ExpenseDate, row.CategoryId,
                    row.CategoryNameEn, row.CategoryNameAr, row.Description, row.Amount, row.PaymentMethod,
                    row.ContainerName, row.CreatedByName, row.Status, row.RowVersion, row.CashContainerId)).ToList();
            }

            var result = localExpenses is not null
                ? ApiResult<IReadOnlyList<ExpenseRowDto>>.Ok(localExpenses, 200)
                : await _apiClient.GetExpensesAsync(from, to, categoryId, CancellationToken.None);
            Expenses.Clear();
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, "expenses.failed");
                RaiseTotals();
                return;
            }

            foreach (var row in result.Value)
            {
                Expenses.Add(new ExpenseRow(row, CategoryLabel(row), SourceLabel(row), _loc));
            }

            Selected = Expenses.FirstOrDefault();
            StatusMessage = null;
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void NewExpense() => EditRequested?.Invoke(this, null);

    /// <summary>The categories and cash containers the edit card offers.</summary>
    public async Task<IReadOnlyList<ExpenseCategoryDto>> CategoriesAsync()
    {
        var result = await _apiClient.GetExpenseCategoriesAsync(CancellationToken.None);
        return result.IsSuccess && result.Value is not null ? result.Value : Array.Empty<ExpenseCategoryDto>();
    }

    public async Task<IReadOnlyList<CashContainerDto>> ContainersAsync()
    {
        // The terminal's own containers first: the same list the supplier payments screen already reads in
        // process. The server is asked only when this copy has no database behind it.
        if (_containers is { } local && await local.GetContainersAsync(CancellationToken.None) is { } containers)
        {
            return containers
                .Select(container => new CashContainerDto(container.Id, container.NameEn, container.NameAr,
                    container.ContainerType))
                .ToList();
        }

        var result = await _apiClient.GetCashContainersAsync(CancellationToken.None);
        return result.IsSuccess && result.Value is not null ? result.Value : Array.Empty<CashContainerDto>();
    }

    public async Task EditSelectedAsync()
    {
        // Pin the row before the fetch: the selection can move while it runs, and the card must open
        // on the expense the operator was looking at, not on whatever is selected when the answer lands.
        if (Selected is not { } selected)
        {
            return;
        }

        var found = await _apiClient.GetExpensesAsync(selected.ExpenseDate, selected.ExpenseDate, null, CancellationToken.None);
        var row = found.IsSuccess && found.Value is not null
            ? found.Value.FirstOrDefault(candidate => candidate.Id == selected.Id)
            : null;

        EditRequested?.Invoke(this, row ?? new ExpenseRowDto(selected.Id, selected.Number, selected.ExpenseDate,
            selected.CategoryId, selected.CategoryNameEn, selected.CategoryNameAr, selected.Description,
            selected.Amount, selected.PaymentMethod, selected.ContainerName, selected.CreatedByName,
            selected.Status, selected.RowVersion));
    }

    private string CategoryLabel(ExpenseRowDto row) => _loc.IsArabic ? row.CategoryNameAr : row.CategoryNameEn;

    /// <summary>The drawer or safe the cash left, or the wallet or InstaPay account that paid it.</summary>
    private string SourceLabel(ExpenseRowDto row) => row.PaymentMethod == "CASH"
        ? (string.IsNullOrWhiteSpace(row.ContainerName) ? _loc["tender.cash"] : row.ContainerName!)
        : TenderLabels.Label(_loc, row.PaymentMethod);

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(TotalLabel));
        OnPropertyChanged(nameof(CashLabel));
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

/// <summary>One expense in the list, with its category and source already in the reader's language.</summary>
public sealed class ExpenseRow(ExpenseRowDto row, string categoryLabel, string sourceLabel, Loc loc)
{
    public Guid Id { get; } = row.Id;

    public string Number { get; } = row.Number;

    public Guid CategoryId { get; } = row.CategoryId;

    public string CategoryNameEn { get; } = row.CategoryNameEn;

    public string CategoryNameAr { get; } = row.CategoryNameAr;

    public string Category { get; } = categoryLabel;

    public string Description { get; } = row.Description;

    public decimal Amount { get; } = row.Amount;

    public string AmountLabel { get; } = loc.FormatMoney(row.Amount);

    public string PaymentMethod { get; } = row.PaymentMethod;

    public string Source { get; } = sourceLabel;

    public string? ContainerName { get; } = row.ContainerName;

    public string? CreatedByName { get; } = row.CreatedByName;

    public string Status { get; } = row.Status;

    public int RowVersion { get; } = row.RowVersion;

    public DateOnly ExpenseDate { get; } = row.ExpenseDate;

    public DateTime ExpenseDateLabel { get; } = row.ExpenseDate.ToDateTime(TimeOnly.MinValue);
}

/// <summary>
/// The add and edit card. A cash expense names the drawer or safe it leaves; an InstaPay or wallet
/// expense names the account. A card or Visa is not offered and the server refuses it too.
/// </summary>
public sealed class ExpenseEditViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    // The expense is written in process; a terminal with no database refuses it rather than posting it.
    private readonly Pharmacy.Desktop.Core.Data.ExpenseGateway _gateway;
    private readonly Loc _loc;
    private readonly Guid? _expenseId;
    private readonly int? _rowVersion;

    /// <summary>
    /// One id for this dialog, minted when it opens and sent with every press. A press whose answer was lost is
    /// pressed again with the same id, and the expense already written comes back instead of a second one.
    /// </summary>
    private readonly Guid _requestId = Guid.NewGuid();
    private MoneyOption? _category;
    private string _description = string.Empty;
    private decimal _amount;
    private string _dateText;
    private string _method = "CASH";
    private MoneyOption? _container;
    private string? _statusMessage;
    private bool _isBusy;

    public ExpenseEditViewModel(IApiClient apiClient, Loc loc, IReadOnlyList<ExpenseCategoryDto> categories,
        IReadOnlyList<CashContainerDto> containers, ExpenseRowDto? existing = null,
        Pharmacy.Desktop.Core.Data.ExpenseGateway? gateway = null)
    {
        _apiClient = apiClient;
        // No gateway means no database behind it: the default refuses rather than posting to a server.
        _gateway = gateway ?? new Pharmacy.Desktop.Core.Data.ExpenseGateway(apiClient, null,
            Pharmacy.Desktop.Core.Data.SessionContext.Current);
        _loc = loc;
        _expenseId = existing?.Id;
        _rowVersion = existing?.RowVersion;

        Categories = new ObservableCollection<MoneyOption>(categories.Select(category =>
            new MoneyOption(category.Id, loc.IsArabic ? category.NameAr : category.NameEn)));
        Containers = new ObservableCollection<MoneyOption>(containers.Select(container =>
            new MoneyOption(container.Id, loc.IsArabic ? container.NameAr : container.NameEn)));
        _category = existing is null
            ? Categories.FirstOrDefault()
            : Categories.FirstOrDefault(c => c.Id == existing.CategoryId);
        _description = existing?.Description ?? string.Empty;
        _amount = existing?.Amount ?? 0m;
        _dateText = (existing?.ExpenseDate ?? CairoTime.Today)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _method = existing?.PaymentMethod ?? "CASH";
        _container = Containers.FirstOrDefault(option => option.Id == (existing?.CashContainerId ?? Guid.Empty))
                     ?? Containers.FirstOrDefault();

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
    }

    public IApiClient Api => _apiClient;

    public ObservableCollection<MoneyOption> Categories { get; }

    public ObservableCollection<MoneyOption> Containers { get; }

    public AsyncRelayCommand SaveCommand { get; }

    /// <summary>Raised when the server accepted the expense, with the saved row.</summary>
    public event EventHandler<ExpenseRowDto>? Saved;

    public bool IsNew => _expenseId is null;

    public string Title => _loc[IsNew ? "expense.title.new" : "expense.title.edit"];

    public string CategoryLabel => _loc["expense.category"];

    public MoneyOption? Category
    {
        get => _category;
        set => SetProperty(ref _category, value);
    }

    public string Description
    {
        get => _description;
        set => SetProperty(ref _description, value);
    }

    public decimal Amount
    {
        get => _amount;
        set => SetProperty(ref _amount, value);
    }

    public string DateText
    {
        get => _dateText;
        set => SetProperty(ref _dateText, value);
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

    public MoneyOption? Container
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
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task<bool> SaveAsync()
    {
        if (Category is null)
        {
            StatusMessage = _loc["expense.categoryRequired"];
            return false;
        }

        if (string.IsNullOrWhiteSpace(Description))
        {
            StatusMessage = _loc["expense.descriptionRequired"];
            return false;
        }

        if (Amount <= 0)
        {
            StatusMessage = _loc["expense.amountPositive"];
            return false;
        }

        // A correction may leave the date out, and then the date the expense already has stays. A new expense
        // needs one: an expense with no date cannot be counted in a month.
        DateOnly? date = null;
        if (!string.IsNullOrWhiteSpace(DateText))
        {
            if (!DateOnly.TryParseExact(DateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed))
            {
                StatusMessage = _loc["expense.badDate"];
                return false;
            }

            date = parsed;
        }
        else if (IsNew)
        {
            StatusMessage = _loc["expense.badDate"];
            return false;
        }

        if (Method is not ("CASH" or "INSTAPAY" or "WALLET"))
        {
            StatusMessage = _loc["expense.badMethod"];
            return false;
        }

        IsBusy = true;
        try
        {
            var write = new ExpenseWriteInput(Category.Id, Description.Trim(), Amount, date, Method,
                Method == "CASH" ? Container?.Id : null, _rowVersion, _requestId);

            var result = await _gateway.SaveAsync(_expenseId, write, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, "expense.failed");
                return false;
            }

            StatusMessage = null;
            Saved?.Invoke(this, result.Value);
            return true;
        }
        finally
        {
            IsBusy = false;
        }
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
