namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>One day of the sales summary report: receipts posted and the money they took.</summary>
public sealed record SalesSummaryRowDto(DateOnly Day, int Receipts, decimal Total);

/// <summary>One catalogue row of the stock-on-hand report, with the item's reorder minimum.</summary>
public sealed record StockOnHandRowDto(string Sku, string NameAr, string NameEn, decimal OnHand, decimal Available,
    decimal Quarantined, decimal Expired, decimal MinimumStock)
{
    /// <summary>Short of the reorder minimum on what can actually be sold, not on what is on the shelf.</summary>
    public bool IsBelowMinimum => MinimumStock > 0 && Available <= MinimumStock;

    public decimal Shortfall => Math.Max(0m, MinimumStock - Available);
}

/// <summary>One day of the profit report: revenue, cost of the units sold, refunds and the difference.</summary>
public sealed record ProfitRowDto(DateOnly Day, int Receipts, decimal Revenue, decimal Cost, decimal Refunds, decimal Profit);

/// <summary>One batch that runs out inside the expiry window, with the stock left in it.</summary>
public sealed record ExpiryAlertDto(string Sku, string NameAr, string NameEn, string BatchNumber, DateOnly ExpiryDate, decimal OnHand);

/// <summary>One row of the integration queue: what was sent where, how it went and why it failed.</summary>
public sealed record IntegrationMessageDto(Guid Id, string TargetSystem, string EventType, string Status, int RetryCount,
    string? LastError, DateTimeOffset CreatedAt);
