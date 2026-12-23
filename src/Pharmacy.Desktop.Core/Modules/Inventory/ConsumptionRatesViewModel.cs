using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Inventory;

/// <summary>
/// How fast each item leaves the shelf. The figure is computed from the sale lines every time it is read, so a
/// rate here is the rate the reorder suggestion uses: units sold in the window, less the units returned against
/// those sales, over the days in it.
/// </summary>
public sealed class ConsumptionRatesViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly CatalogueGateway? _catalogue;
    private readonly Loc _loc;
    private string _search = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;

    public ConsumptionRatesViewModel(IApiClient apiClient, Loc loc, CatalogueGateway? catalogue = null)
    {
        _apiClient = apiClient;
        _catalogue = catalogue;
        _loc = loc;
        Rows = new ObservableCollection<ConsumptionRateRow>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
    }

    public ObservableCollection<ConsumptionRateRow> Rows { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public string Title => _loc["shortage.rates.title"];

    public string Hint => _loc["shortage.rates.hint"];

    public string Search
    {
        get => _search;
        set => SetProperty(ref _search, value);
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
        private set => SetProperty(ref _isBusy, value);
    }

    public bool IsEmpty => Rows.Count == 0;

    public string EmptyText => _loc["shortage.rates.empty"];

    public int ItemCount => Rows.Count;

    public string ItemCountLabel => ItemCount.ToString(CultureInfo.InvariantCulture);

    public string UnitsLabel => Rows.Sum(row => row.Units30).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Items that sold nothing in thirty days: they take shelf space and never appear in a suggestion.</summary>
    public int IdleCount => Rows.Count(row => row.Units30 <= 0);

    public string IdleLabel => IdleCount.ToString(CultureInfo.InvariantCulture);

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            Rows.Clear();

            var term = string.IsNullOrWhiteSpace(Search) ? null : Search.Trim();

            // The terminal's own database first, the same way the products list and the customer directory read
            // it. A pharmacy's rate is computed from its own sale lines, and a screen that only answers when a
            // server is running is a screen that shows nothing on the install that needs it.
            IReadOnlyList<ConsumptionDto>? local = null;
            if (_catalogue is { } catalogue && catalogue.BranchId is { } branchId
                && await catalogue.GetConsumptionAsync(branchId, term, 200, CancellationToken.None) is { } rows)
            {
                local = rows.Select(row => new ConsumptionDto(row.ProductId, row.Sku, row.NameAr, row.NameEn,
                    row.Units30, row.Units90, row.PerDay30, row.PerDay90, row.LastSaleDate, row.OnHand,
                    row.Sold30, row.Returned30)).ToList();
            }

            var result = local is not null
                ? ApiResult<IReadOnlyList<ConsumptionDto>>.Ok(local, 200)
                : await _apiClient.GetConsumptionAsync(term, true, CancellationToken.None);

            if (!result.IsSuccess || result.Value is null)
            {
                // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
                // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
                StatusMessage = _loc["shortage.rates.failed"] +
                    (result.Error?.Message is { Length: > 0 } message ? " " + message : string.Empty);
            }
            else
            {
                foreach (var item in result.Value)
                {
                    Rows.Add(new ConsumptionRateRow(item));
                }

                StatusMessage = null;
            }

            RaiseTotals();
        }
        catch (Exception exception)
        {
            // A read that throws leaves the screen usable and says why: an empty grid with no reason is worse.
            Rows.Clear();
            StatusMessage = _loc["shortage.rates.failed"] + " " + exception.GetBaseException().Message;
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(ItemCountLabel));
        OnPropertyChanged(nameof(UnitsLabel));
        OnPropertyChanged(nameof(IdleCount));
        OnPropertyChanged(nameof(IdleLabel));
    }
}

/// <summary>One item's rate, the shelf behind it, and how long that shelf lasts at that rate.</summary>
public sealed class ConsumptionRateRow(ConsumptionDto item)
{
    public Guid ProductId { get; } = item.ProductId;

    public string Sku { get; } = item.Sku;

    public string Name { get; } = string.IsNullOrWhiteSpace(item.NameEn) ? item.NameAr : item.NameEn;

    public decimal OnHand { get; } = item.OnHand;

    public decimal Units30 { get; } = item.Units30;

    public decimal Units90 { get; } = item.Units90;

    public decimal PerDay { get; } = item.PerDay30;

    public string PerDayLabel => PerDay.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>How long the shelf lasts at the thirty day rate, or a dash when nothing has sold.</summary>
    public string DaysLeftLabel => PerDay <= 0
        ? "—"
        : Math.Round(OnHand / PerDay, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture);

    public decimal Sold30 { get; } = item.Sold30;

    public decimal Returned30 { get; } = item.Returned30;

    /// <summary>The units sold in the window before returns: beside the net figure it says what happened.</summary>
    public string SoldLabel => Sold30.ToString("0.###", CultureInfo.InvariantCulture);

    public string ReturnedLabel => Returned30 > 0
        ? Returned30.ToString("0.###", CultureInfo.InvariantCulture)
        : "—";

    /// <summary>
    /// A sale date beside a zero rate means the units came back, so the row says so: a pharmacist who reads
    /// "sold yesterday" next to "0 a day" stops trusting every other figure on the screen.
    /// </summary>
    public string LastSaleLabel => item.LastSaleDate is { } sold
        ? sold.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) +
          (Returned30 > 0 && Units30 <= 0 ? " (returned)"
              : Units30 <= 0 ? " (no demand)" : string.Empty)
        : "—";
}
