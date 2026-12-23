using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The reports the terminal draws without a server: the day's takings, what is on the shelf, and what is about
/// to expire. The dashboard is the first screen a pharmacist opens and the expiry list is what the shelf work
/// is planned from, so neither can be a request to a server an installed machine does not have.
///
/// The arithmetic is the server's own, copied from its report endpoint so a terminal and a server cannot answer
/// a different figure for the same day. The permission the controller carried as an attribute is asked of the
/// roles table here, because in process nothing else carries it.
/// </summary>
public sealed class ReportsGateway(IApiClient apiClient, Func<PmsDbContext>? contextFactory, SessionContext session)
{
    public string? UnavailableReason { get; private set; }

    public async Task<ApiResult<IReadOnlyList<SalesSummaryRowDto>>> GetSalesSummaryAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = NoDatabase();
            return await apiClient.GetSalesSummaryAsync(from, to, cancellationToken);
        }

        if (to < from)
        {
            return ApiResult<IReadOnlyList<SalesSummaryRowDto>>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "The report's end date cannot be before its start date.", null), 400);
        }

        try
        {
            await using var database = contextFactory();
            if (await Denied(database, "sales.view", cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<SalesSummaryRowDto>>.Fail(denial, 403);
            }

            // A Cairo business day starts at 00:00 Cairo time, which is not midnight UTC: comparing the rows
            // against UTC midnight shifted every report by two or three hours.
            var startUtc = Pharmacy.Domain.Rules.CairoTime.StartOfDayUtc(from);
            var endExclusiveUtc = Pharmacy.Domain.Rules.CairoTime.StartOfDayUtc(to.AddDays(1));

            var rows = await database.Database.SqlQuery<SalesDayRow>($"""
                SELECT (s.sale_date AT TIME ZONE 'Africa/Cairo')::date AS "Day",
                       count(*)::int AS "Receipts",
                       sum(s.total_amount) AS "Total"
                FROM sales s
                WHERE s.branch_id = {branchId}
                  AND s.status = 'COMPLETED'
                  AND s.sale_date >= {startUtc} AND s.sale_date < {endExclusiveUtc}
                GROUP BY 1
                ORDER BY 1
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<SalesSummaryRowDto>>.Ok(
                rows.Select(row => new SalesSummaryRowDto(row.Day, row.Receipts, row.Total)).ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return await apiClient.GetSalesSummaryAsync(from, to, cancellationToken);
        }
    }

    public async Task<ApiResult<IReadOnlyList<StockOnHandRowDto>>> GetStockOnHandAsync(CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = NoDatabase();
            return await apiClient.GetStockOnHandAsync(cancellationToken);
        }

        try
        {
            await using var database = contextFactory();
            if (await Denied(database, "inventory.view", cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<StockOnHandRowDto>>.Fail(denial, 403);
            }

            var today = Pharmacy.Domain.Rules.CairoTime.Today;
            var rows = await database.Database.SqlQuery<StockRow>($"""
                SELECT m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                       coalesce(sum(sb.on_hand), 0)::numeric AS "OnHand",
                       coalesce(sum(CASE WHEN b.status = 'ACTIVE'
                                          AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision) >= {today}
                                         THEN sb.on_hand - sb.reserved ELSE 0 END), 0)::numeric AS "Available",
                       coalesce(sum(CASE WHEN b.status IN ('QUARANTINED', 'RECALLED')
                                         THEN sb.on_hand ELSE 0 END), 0)::numeric AS "Quarantined",
                       coalesce(sum(CASE WHEN pms_effective_expiry_date(b.expiration_date, b.expiry_precision) < {today}
                                         THEN sb.on_hand ELSE 0 END), 0)::numeric AS "Expired",
                       m.minimum_stock AS "MinimumStock"
                FROM medicines m
                LEFT JOIN batches b ON b.medicine_id = m.id
                LEFT JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                WHERE m.is_active
                GROUP BY m.id, m.sku, m.name_ar, m.name_en, m.minimum_stock
                ORDER BY m.name_ar
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<StockOnHandRowDto>>.Ok(rows
                .Select(row => new StockOnHandRowDto(row.Sku, row.NameAr, row.NameEn, row.OnHand, row.Available,
                    row.Quarantined, row.Expired, row.MinimumStock))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return await apiClient.GetStockOnHandAsync(cancellationToken);
        }
    }

    public async Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetExpiryAlertsAsync(int days,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = NoDatabase();
            return await apiClient.GetExpiryAlertsAsync(days, cancellationToken);
        }

        try
        {
            await using var database = contextFactory();
            if (await Denied(database, "inventory.view", cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Fail(denial, 403);
            }

            var today = Pharmacy.Domain.Rules.CairoTime.Today;
            var window = Math.Clamp(days, 1, 365);
            var rows = await database.Database.SqlQuery<ExpiryRow>($"""
                SELECT m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                       m.id AS "ProductId", b.id AS "BatchId", b.batch_number AS "BatchNumber",
                       b.expiration_date AS "ExpiryDate",
                       pms_effective_expiry_date(b.expiration_date, b.expiry_precision) AS "EffectiveExpiryDate",
                       b.effective_unit_cost AS "UnitCost", b.status AS "Status", b.source_document AS "SourceDocument",
                       (b.expiration_date - {today}) AS "DaysLeft",
                       sum(sb.on_hand)::numeric AS "OnHand"
                FROM batches b
                JOIN medicines m ON m.id = b.medicine_id
                JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                WHERE b.status = 'ACTIVE'
                  AND m.is_active
                  AND sb.on_hand > 0
                  AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision)
                      <= {today} + ({window}::int * INTERVAL '1 day')
                GROUP BY m.sku, m.name_ar, m.name_en, m.id, b.id, b.batch_number, b.expiration_date,
                         b.expiry_precision, b.effective_unit_cost, b.status, b.source_document
                ORDER BY b.expiration_date, m.name_ar
                LIMIT 500
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Ok(rows
                .Select(row => new ExpiryAlertDto(row.Sku, row.NameAr, row.NameEn, row.BatchNumber, row.ExpiryDate,
                    row.OnHand, row.BatchId, row.UnitCost, row.Status, row.DaysLeft, row.ProductId,
                    !(row.SourceDocument ?? string.Empty).Contains("expiry not stated",
                        StringComparison.OrdinalIgnoreCase)))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return await apiClient.GetExpiryAlertsAsync(days, cancellationToken);
        }
    }

    private async Task<ApiErrorBody?> Denied(PmsDbContext database, string permission, CancellationToken cancellationToken)
    {
        if (session.UserId is not { } userId)
        {
            return new ApiErrorBody("NOT_ALLOWED", "A signed-in user is required.", null);
        }

        return await InProcessPermissions.HasAsync(database, userId, permission, cancellationToken)
            ? null
            : new ApiErrorBody("NOT_ALLOWED", $"This needs the {permission} permission.", null);
    }

    private string NoDatabase() => contextFactory is null
        ? "No database connection on this terminal."
        : "No branch on this session.";

    private sealed record SalesDayRow(DateOnly Day, int Receipts, decimal Total);

    private sealed record StockRow(string Sku, string NameAr, string NameEn, decimal OnHand, decimal Available,
        decimal Quarantined, decimal Expired, decimal MinimumStock);

    private sealed record ExpiryRow(string Sku, string NameAr, string NameEn, Guid ProductId, Guid BatchId,
        string BatchNumber, DateOnly ExpiryDate, DateOnly EffectiveExpiryDate, decimal UnitCost, string Status,
        string? SourceDocument, int DaysLeft, decimal OnHand);
}
