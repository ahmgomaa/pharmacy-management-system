using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>What the server knows about one item that has fallen under its minimum stock.</summary>
public sealed record ReorderItemDto(Guid ProductId, string Sku, string NameAr, string NameEn, decimal MinimumStock,
    decimal Available, decimal Units30, decimal Units90, decimal PerDay30, decimal PerDay90, int PackSize,
    decimal LastCost, Guid? LastSupplierId, string? LastSupplierName);

/// <summary>
/// The rule that turns a rate of sale into a quantity to buy: cover the next thirty days, never drop below the
/// minimum plus a safety margin, and buy whole packs. It is a proposal, so it never refuses and never rounds down.
/// </summary>
public static class ReorderCalculator
{
    public const int CoverDays = 30;

    /// <summary>Kept on top of the minimum so the shelf is not back under it the day the delivery lands.</summary>
    public const decimal SafetyMargin = 0.25m;

    public static decimal DailyRate(ReorderItemDto item) =>
        item.PerDay30 > 0 ? item.PerDay30 : item.PerDay90;

    /// <summary>What the suggestion covers: thirty days of sales at the recent rate, or the minimum plus margin.</summary>
    public static decimal TargetQuantity(ReorderItemDto item)
    {
        var rate = DailyRate(item);
        var thirtyDays = rate * CoverDays;
        var floor = Math.Ceiling(item.MinimumStock * (1 + SafetyMargin));
        return Math.Max(thirtyDays, floor);
    }

    public static decimal SuggestedQuantity(ReorderItemDto item)
    {
        var need = TargetQuantity(item) - item.Available;
        if (need <= 0)
        {
            return 0;
        }

        var pack = item.PackSize <= 0 ? 1 : item.PackSize;
        return Math.Ceiling(need / pack) * pack;
    }

    /// <summary>How long the shelf lasts at the recent rate, or null when nothing has sold.</summary>
    public static decimal? DaysOfStockLeft(ReorderItemDto item)
    {
        var rate = DailyRate(item);
        return rate <= 0 ? null : Math.Round(item.Available / rate, 1, MidpointRounding.AwayFromZero);
    }

    public static decimal? DaysCovered(ReorderItemDto item, decimal quantity)
    {
        var rate = DailyRate(item);
        return rate <= 0 ? null : Math.Round((item.Available + quantity) / rate, 1, MidpointRounding.AwayFromZero);
    }
}

/// <summary>One suggestion line: the item, why it is suggested, and the quantity the buyer can still change.</summary>
public sealed class ReorderSuggestion(ReorderItemDto item) : ObservableObject
{
    private decimal _quantity = ReorderCalculator.SuggestedQuantity(item);

    public ReorderItemDto Item { get; } = item;

    public Guid ProductId => Item.ProductId;

    public string Sku => Item.Sku;

    public string Name => string.IsNullOrWhiteSpace(Item.NameEn) ? Item.NameAr : Item.NameEn;

    public decimal Available => Item.Available;

    public decimal MinimumStock => Item.MinimumStock;

    public decimal PerDay30 => Item.PerDay30;

    public decimal PerDay90 => Item.PerDay90;

    public int PackSize => Item.PackSize;

    public decimal LastCost => Item.LastCost;

    public decimal DailyRate => Math.Round(ReorderCalculator.DailyRate(Item), 3, MidpointRounding.AwayFromZero);

    public decimal? DaysLeft => ReorderCalculator.DaysOfStockLeft(Item);

    public string DaysLeftLabel => DaysLeft is { } days
        ? days.ToString("0.#", CultureInfo.InvariantCulture)
        : "—";

    public decimal Quantity
    {
        get => _quantity;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _quantity, clamped))
            {
                OnPropertyChanged(nameof(LineTotal));
                OnPropertyChanged(nameof(CoversLabel));
            }
        }
    }

    public decimal LineTotal => Math.Round(Quantity * LastCost, 2, MidpointRounding.AwayFromZero);

    public string CoversLabel
    {
        get
        {
            var covered = ReorderCalculator.DaysCovered(Item, Quantity);
            return covered is { } days ? days.ToString("0.#", CultureInfo.InvariantCulture) + " d" : "—";
        }
    }

    /// <summary>The one-line reason shown beside the quantity.</summary>
    public string Reason
    {
        get
        {
            var rate = DailyRate.ToString("0.###", CultureInfo.InvariantCulture);
            var days = DaysLeftLabel;
            var covers = CoversLabel;
            return $"{rate}/day · {days} d left · covers {covers}";
        }
    }
}

/// <summary>The suggestions for one supplier, which become one purchase order in a single action.</summary>
public sealed class ReorderGroup(Guid? supplierId, string supplierName, IReadOnlyList<ReorderSuggestion> lines)
    : ObservableObject
{
    public Guid? SupplierId { get; } = supplierId;

    public string SupplierName { get; } = supplierName;

    public IReadOnlyList<ReorderSuggestion> Lines { get; } = lines;

    public int LineCount => Lines.Count;

    public decimal Units => Lines.Sum(line => line.Quantity);

    public decimal Value => Math.Round(Lines.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero);

    public string ValueLabel => "EGP " + Value.ToString("0.00", CultureInfo.InvariantCulture);

    public void RefreshTotals()
    {
        OnPropertyChanged(nameof(Units));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(ValueLabel));
    }
}
