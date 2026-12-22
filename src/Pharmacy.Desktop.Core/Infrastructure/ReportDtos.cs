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

/// <summary>One item's sales over a range: units sold, what they were worth, and its share of the range.</summary>
public sealed record ItemSalesRowDto(Guid MedicineId, string Sku, string NameEn, string NameAr, decimal Quantity, decimal Value,
    string Category, string Supplier);

/// <summary>One line of an item's own sales: which day, which receipt, how many and how much.</summary>
public sealed record ItemSaleLineDto(DateOnly Day, string InvoiceNumber, decimal Quantity, decimal Value);

/// <summary>A sales invoice over the range: who bought, how it was paid, what it came to and what is still owed.</summary>
public sealed record SalesInvoiceRowDto(Guid Id, string InvoiceNumber, DateTimeOffset SoldAt, string Customer, string PaymentMethod,
    decimal Total, decimal Paid, decimal Remaining, string Status);

/// <summary>A supplier invoice over the range: who supplied, what it came to, what is paid and what remains.</summary>
public sealed record PurchaseInvoiceRowDto(string Supplier, string InvoiceNumber, DateOnly InvoiceDate, decimal Total,
    decimal Paid, decimal Remaining, string Status);

/// <summary>One movement of stock: when, what moved, the document behind it, in or out, and the balance after it.</summary>
public sealed record StockMovementRowDto(DateOnly Day, DateTimeOffset At, string Sku, string NameEn, string DocumentType,
    string DocumentNumber, decimal In, decimal Out, decimal Balance);

/// <summary>One receipt of a chosen day: its number, when it was rung up, what it took and how it was paid.</summary>
public sealed record DayReceiptDto(string InvoiceNumber, DateTimeOffset SoldAt, decimal Total, string PaymentStatus);

/// <summary>One row of the integration queue: what was sent where, how it went and why it failed.</summary>
public sealed record IntegrationMessageDto(Guid Id, string TargetSystem, string EventType, string Status, int RetryCount,
    string? LastError, DateTimeOffset CreatedAt);
