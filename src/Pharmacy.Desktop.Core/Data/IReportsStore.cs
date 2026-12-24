using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The figures the reports screens draw, from the terminal's own tables. An interface so the screens can be
/// driven in a test without a server and without a database, and so the arithmetic lives in one place.
/// </summary>
public interface IReportsStore
{
    Task<ApiResult<IReadOnlyList<SalesSummaryRowDto>>> GetSalesSummaryAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<StockOnHandRowDto>>> GetStockOnHandAsync(CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetExpiryAlertsAsync(int days, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ProfitRowDto>>> GetProfitAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);
}
