using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.StockCount;

/// <summary>
/// One batch on the count sheet: what the system says is on the shelf, what the counter found,
/// and the difference between them. The sheet is built from the batch rows the server returns,
/// so the system quantity is the batch balance, not a figure typed on the screen.
/// </summary>
public sealed class StockCountLine : ObservableObject
{
    private decimal _countedQuantity;
    private decimal? _serverDifference;
    private string _reason = string.Empty;

    public StockCountLine(MedicineDto product, BatchDto batch)
    {
        ProductId = product.Id;
        Sku = product.Sku;
        NameAr = product.NameAr;
        NameEn = product.NameEn;
        BatchId = batch.Id;
        BatchNumber = batch.BatchNumber;
        ExpiryDate = batch.ExpiryDate;
        SystemQuantity = batch.OnHand;
        _countedQuantity = batch.OnHand;
    }

    public Guid ProductId { get; }

    /// <summary>A copy of a line with a fresh counted quantity, used when a recount keeps only the variances.</summary>
    public StockCountLine(StockCountLine source, decimal countedQuantity)
    {
        ProductId = source.ProductId;
        Sku = source.Sku;
        NameAr = source.NameAr;
        NameEn = source.NameEn;
        BatchId = source.BatchId;
        BatchNumber = source.BatchNumber;
        ExpiryDate = source.ExpiryDate;
        SystemQuantity = source.SystemQuantity;
        _countedQuantity = countedQuantity;
    }

    public string Sku { get; }

    public string NameAr { get; }

    public string NameEn { get; }

    public Guid BatchId { get; }

    public string BatchNumber { get; }

    public DateOnly ExpiryDate { get; }

    public decimal SystemQuantity { get; private set; }

    public decimal CountedQuantity
    {
        get => _countedQuantity;
        set
        {
            var clamped = value < 0 ? 0 : Math.Round(value, 3, MidpointRounding.AwayFromZero);
            if (SetProperty(ref _countedQuantity, clamped))
            {
                _serverDifference = null;
                RaiseDifference();
            }
        }
    }

    public decimal Difference => _serverDifference ?? Math.Round(CountedQuantity - SystemQuantity, 3, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Why this line moved. Optional: a count is never blocked on it, and an older count that never asked
    /// has none.
    /// </summary>
    public string Reason
    {
        get => _reason;
        set
        {
            if (SetProperty(ref _reason, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ReasonLabel));
                OnPropertyChanged(nameof(ReasonDisplay));
                OnPropertyChanged(nameof(NeedsReason));
            }
        }
    }

    /// <summary>A line that moved without a word about why, so the sheet can ask for one without blocking.</summary>
    public bool NeedsReason => Difference != 0 && string.IsNullOrWhiteSpace(Reason);

    public string ReasonLabel => NeedsReason ? "No reason given" : Reason;

    /// <summary>What the reason cell shows: the reason, or the ask for one when a line moved without it.</summary>
    public string ReasonDisplay => ReasonLabel;

    public string DifferenceSign => Difference < 0 ? "short" : Difference > 0 ? "over" : "even";

    public string DifferenceLabel => (Difference > 0 ? "+" : string.Empty) +
        Difference.ToString("0.###", CultureInfo.InvariantCulture);

    public string CountedLabel => CountedQuantity.ToString("0.###", CultureInfo.InvariantCulture);

    public string SystemLabel => SystemQuantity.ToString("0.###", CultureInfo.InvariantCulture);

    public string ExpiryLabel => ExpiryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Takes the quantities the server recorded for this line. After a count is started or posted
    /// the server's snapshot and difference are what the sheet shows, so the screen cannot drift
    /// from what the stock movement will be.
    /// </summary>
    public void ApplyServerValues(decimal systemQuantity, decimal countedQuantity, decimal? difference, string? reason = null)
    {
        SystemQuantity = systemQuantity;
        _countedQuantity = countedQuantity;
        _serverDifference = difference;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            _reason = reason;
            OnPropertyChanged(nameof(Reason));
            OnPropertyChanged(nameof(ReasonLabel));
            OnPropertyChanged(nameof(ReasonDisplay));
        }
        OnPropertyChanged(nameof(SystemQuantity));
        OnPropertyChanged(nameof(SystemLabel));
        OnPropertyChanged(nameof(CountedQuantity));
        OnPropertyChanged(nameof(CountedLabel));
        RaiseDifference();
    }

    private void RaiseDifference()
    {
        OnPropertyChanged(nameof(Difference));
        OnPropertyChanged(nameof(DifferenceLabel));
        OnPropertyChanged(nameof(DifferenceSign));
        OnPropertyChanged(nameof(NeedsReason));
        OnPropertyChanged(nameof(ReasonLabel));
        OnPropertyChanged(nameof(ReasonDisplay));
    }
}
