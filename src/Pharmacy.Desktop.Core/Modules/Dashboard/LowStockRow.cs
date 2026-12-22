using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Dashboard;

/// <summary>A catalogue row whose on-hand is at or under its minimum stock, with the shortfall.</summary>
public sealed class LowStockRow(StockOnHandRowDto row)
{
    public string Sku { get; } = row.Sku;

    public string NameEn { get; } = row.NameEn;

    public string NameAr { get; } = row.NameAr;

    /// <summary>What can actually be sold, so a quarantined or expired batch never hides a real shortage.</summary>
    public decimal Available { get; } = row.Available;

    public decimal OnHand { get; } = row.OnHand;

    public decimal MinimumStock { get; } = row.MinimumStock;

    public decimal Shortfall { get; } = row.Shortfall;
}
