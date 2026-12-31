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

/// <summary>One batch that runs out inside the expiry window, with the stock left in it and what that stock cost.</summary>
public sealed record ExpiryAlertDto(string Sku, string NameAr, string NameEn, string BatchNumber, DateOnly ExpiryDate, decimal OnHand,
    Guid BatchId = default, decimal? UnitCost = null, string Status = "ACTIVE", int DaysLeft = 0, Guid ProductId = default,
    bool ExpiryStated = true)
{
    /// <summary>
    /// A tick when the batch's expiry is the pharmacy's own, an exclamation when the import guessed it because
    /// the file did not state one. The mark is what makes the guess visible where the pharmacist works.
    /// </summary>
    public string ExpiryStatedMark => ExpiryStated ? "\u2713" : "!";

    /// <summary>The name the shelf label uses, falling back to the Arabic name when there is no English one.</summary>
    public string ItemName => string.IsNullOrWhiteSpace(NameEn) ? NameAr : NameEn;

    /// <summary>
    /// What the stock left in this batch cost, which is what is lost if it expires on the shelf. Empty when the
    /// read did not carry a cost - the reports ask inventory.view_cost for it - so nothing is invented in its
    /// place; the expiry screen, which reads its own rows, always has one.
    /// </summary>
    public decimal ValueAtRisk => UnitCost is { } cost
        ? Math.Round(cost * OnHand, 2, MidpointRounding.AwayFromZero)
        : 0m;

    public bool IsQuarantined => string.Equals(Status, "QUARANTINED", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A supplier return as the server has it: a draft has moved nothing yet, a posted one has.</summary>
public sealed record SupplierReturnDraftDto(Guid Id, string ReturnNumber, string Status, decimal TotalCredit)
{
    public bool IsDraft => string.Equals(Status, "DRAFT", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One row of the integration queue: what was sent where, how it went and why it failed.</summary>
public sealed record IntegrationMessageDto(Guid Id, string TargetSystem, string EventType, string Status, int RetryCount,
    string? LastError, DateTimeOffset CreatedAt);
