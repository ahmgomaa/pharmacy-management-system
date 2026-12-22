using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Dashboard;

/// <summary>A batch from the expiry report with the days it has left counted from today.</summary>
public sealed class ExpiryAlertRow(ExpiryAlertDto alert, DateOnly today)
{
    public string Sku { get; } = alert.Sku;

    public string NameEn { get; } = alert.NameEn;

    public string NameAr { get; } = alert.NameAr;

    public string BatchNumber { get; } = alert.BatchNumber;

    public DateOnly ExpiryDate { get; } = alert.ExpiryDate;

    public decimal OnHand { get; } = alert.OnHand;

    public int DaysLeft { get; } = alert.ExpiryDate.DayNumber - today.DayNumber;

    public bool IsExpired => DaysLeft < 0;
}
