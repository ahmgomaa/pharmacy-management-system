namespace Pharmacy.Domain.Rules;

public static class ExpiryPrecision
{
    public const string Month = "MONTH";
    public const string Day = "DAY";
}

/// <summary>
/// Implements INV-015 expiry date rules (Cairo local date comparison).
/// MONTH precision batches remain sellable through the last calendar day of the month.
/// </summary>
public static class ExpiryDatePolicy
{
    public static DateOnly GetEffectiveLastSellableDay(DateOnly expirationDate, string precision)
    {
        if (string.Equals(precision, ExpiryPrecision.Month, StringComparison.OrdinalIgnoreCase))
        {
            var lastDay = DateTime.DaysInMonth(expirationDate.Year, expirationDate.Month);
            return new DateOnly(expirationDate.Year, expirationDate.Month, lastDay);
        }

        if (string.Equals(precision, ExpiryPrecision.Day, StringComparison.OrdinalIgnoreCase))
        {
            return expirationDate;
        }

        throw new ArgumentException($"Unsupported expiry precision '{precision}'. Expected MONTH or DAY.", nameof(precision));
    }

    public static bool IsExpired(DateOnly expirationDate, string precision, DateOnly localToday) =>
        GetEffectiveLastSellableDay(expirationDate, precision) < localToday;
}
