using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The demo client behind the dashboard and the reports screen, served the way the real store serves them: the
/// screens read a store, so the tests give them one over the same demo figures. A call this fake cannot answer
/// throws rather than answering empty - an empty figure would look like a quiet day and hide a missing read.
/// </summary>
internal sealed class DemoReportsStore(DemoApiClient client) : IReportsStore
{
    public Task<ApiResult<IReadOnlyList<SalesSummaryRowDto>>> GetSalesSummaryAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken) => client.GetSalesSummaryAsync(from, to, cancellationToken);

    public Task<ApiResult<IReadOnlyList<StockOnHandRowDto>>> GetStockOnHandAsync(CancellationToken cancellationToken) =>
        client.GetStockOnHandAsync(cancellationToken);

    public Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetExpiryAlertsAsync(int days,
        CancellationToken cancellationToken) => client.GetExpiryAlertsAsync(days, cancellationToken);

    public Task<ApiResult<IReadOnlyList<ProfitRowDto>>> GetProfitAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken) => client.GetProfitAsync(from, to, cancellationToken);
}
