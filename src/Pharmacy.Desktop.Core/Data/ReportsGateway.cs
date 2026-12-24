using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The reports screens' one path: this terminal's own database, through <see cref="IReportsStore"/>. The
/// dashboard is the first screen a pharmacist opens, and it used to fall back to a server an installed machine
/// does not have. A failure is said out loud instead.
/// </summary>
public sealed class ReportsGateway(Func<IReportsStore>? storeFactory)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>What the screen says when this terminal cannot reach its own database.</summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public Task<ApiResult<IReadOnlyList<SalesSummaryRowDto>>> GetSalesSummaryAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken) =>
        Call(store => store.GetSalesSummaryAsync(from, to, cancellationToken));

    public Task<ApiResult<IReadOnlyList<StockOnHandRowDto>>> GetStockOnHandAsync(CancellationToken cancellationToken) =>
        Call(store => store.GetStockOnHandAsync(cancellationToken));

    public Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetExpiryAlertsAsync(int days,
        CancellationToken cancellationToken) =>
        Call(store => store.GetExpiryAlertsAsync(days, cancellationToken));

    public Task<ApiResult<IReadOnlyList<ProfitRowDto>>> GetProfitAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken) =>
        Call(store => store.GetProfitAsync(from, to, cancellationToken));

    /// <summary>
    /// One call through the store. A store that is not configured is a terminal with no database, and a throw is
    /// the database not answering: both end in the same sentence, never in a server.
    /// </summary>
    private async Task<ApiResult<T>> Call<T>(Func<IReportsStore, Task<ApiResult<T>>> call)
    {
        if (storeFactory is null)
        {
            UnavailableReason ??= "no database connection is configured on this terminal";
            return Unreachable<T>();
        }

        try
        {
            var result = await call(storeFactory());
            UnavailableReason = result.IsSuccess ? null : result.Error?.Message;
            return result;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<T>();
        }
    }
}
