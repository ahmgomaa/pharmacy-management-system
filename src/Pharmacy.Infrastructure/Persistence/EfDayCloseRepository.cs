using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The day-close report's figures, read from the same tables and with the same arithmetic the shift close uses:
/// the payments by tender, the drawer's movements by kind, the opening float of the shifts that ran that day,
/// and what was counted. One day, one row, so the report cannot disagree with the shift it summarises.
/// </summary>
public sealed class EfDayCloseRepository(PmsDbContext db) : IDayCloseRepository
{
    public async Task<DayCloseReport> GetAsync(Guid branchId, DateOnly businessDate,
        CancellationToken cancellationToken = default)
    {
        var startUtc = CairoTime.StartOfDayUtc(businessDate);
        var endUtc = CairoTime.StartOfDayUtc(businessDate.AddDays(1));

        var row = await db.Database.SqlQuery<DayCloseRow>($"""
            WITH day_sessions AS (
                SELECT s.id, s.opening_amount, s.actual_closing_amount, s.status
                FROM cash_sessions s
                WHERE s.branch_id = {branchId}
                  AND s.opened_at >= {startUtc} AND s.opened_at < {endUtc}
            ),
            tenders AS (
                SELECT coalesce(sum(p.amount) FILTER (WHERE p.payment_method = 'CASH'), 0) AS cash,
                       coalesce(sum(p.amount) FILTER (WHERE p.payment_method = 'INSTAPAY'), 0) AS instapay,
                       coalesce(sum(p.amount) FILTER (WHERE p.payment_method = 'WALLET'), 0) AS wallet,
                       coalesce(sum(p.amount) FILTER (WHERE p.payment_method = 'CREDIT'), 0) AS credit
                FROM sale_payments p
                WHERE p.cash_session_id IN (SELECT id FROM day_sessions)
            ),
            sales_day AS (
                SELECT count(*)::int AS receipts, coalesce(sum(s.total_amount), 0) AS total
                FROM sales s
                WHERE s.branch_id = {branchId}
                  AND s.status = 'COMPLETED'
                  AND s.sale_date >= {startUtc} AND s.sale_date < {endUtc}
            ),
            refunds_day AS (
                SELECT coalesce(sum(r.total_refund), 0) AS refunds
                FROM sales_returns r
                WHERE r.branch_id = {branchId}
                  AND r.status = 'POSTED'
                  AND r.posted_at >= {startUtc} AND r.posted_at < {endUtc}
            ),
            expenses_day AS (
                SELECT coalesce(sum(e.amount), 0) AS expenses
                FROM expenses e
                WHERE e.branch_id = {branchId}
                  AND e.status = 'POSTED'
                  AND e.expense_date = {businessDate}
            ),
            movements AS (
                SELECT coalesce(sum(m.amount) FILTER (WHERE m.movement_type = 'ADJUSTMENT' AND m.amount > 0), 0) AS cash_in,
                       coalesce(-sum(m.amount) FILTER (WHERE m.movement_type = 'ADJUSTMENT' AND m.amount < 0), 0) AS cash_out,
                       -- Every movement, whatever its kind, the way the shift close adds them up: a pay-in is
                       -- added, a pay-out, an expense and a cash refund are already negative.
                       coalesce(sum(m.amount), 0) AS movements_total
                FROM cash_movements m
                WHERE m.cash_session_id IN (SELECT id FROM day_sessions)
            )
            SELECT (SELECT receipts FROM sales_day) AS "Receipts",
                   (SELECT total FROM sales_day) AS "SalesTotal",
                   (SELECT cash FROM tenders) AS "CashSales",
                   (SELECT instapay FROM tenders) AS "InstapaySales",
                   (SELECT wallet FROM tenders) AS "WalletSales",
                   (SELECT credit FROM tenders) AS "CreditSales",
                   (SELECT refunds FROM refunds_day) AS "Refunds",
                   (SELECT expenses FROM expenses_day) AS "Expenses",
                   (SELECT cash_in FROM movements) AS "CashIn",
                   (SELECT cash_out FROM movements) AS "CashOut",
                   (SELECT movements_total FROM movements) AS "MovementsTotal",
                   (SELECT coalesce(sum(opening_amount), 0) FROM day_sessions) AS "OpeningFloat",
                   (SELECT coalesce(sum(actual_closing_amount), 0) FROM day_sessions WHERE status = 'CLOSED')
                       AS "CountedDrawer",
                   (SELECT count(*)::int FROM day_sessions) AS "ShiftsOpened",
                   (SELECT count(*)::int FROM day_sessions WHERE status = 'CLOSED') AS "ShiftsClosed"
            """).SingleAsync(cancellationToken);

        // The drawer's expectation is the shift's own arithmetic, movement for movement: the day's floats, plus
        // the cash the till took, plus every movement on the day's shifts. An expense and a cash refund left the
        // same drawer and are already negative movements, so they are inside that sum - leaving them out made a
        // drawer counted exactly right read as short by the expense plus the refund, against a shift screen that
        // counted them.
        var expected = row.OpeningFloat + row.CashSales + row.MovementsTotal;

        var branchName = await db.Database.SqlQuery<string>($"""
            SELECT b.name_en AS "Value" FROM branches b WHERE b.id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

        // The drawer's movements as rows: a cash-in and a cash-out are things a pharmacist checks one by one,
        // not a sum to be taken on trust.
        var movements = await db.Database.SqlQuery<MovementRow>($"""
            SELECT m.movement_type AS "Kind", m.amount AS "Amount", m.description AS "Reason",
                   m.created_at AS "At"
            FROM cash_movements m
            WHERE m.cash_session_id IN (
                SELECT s.id FROM cash_sessions s
                WHERE s.branch_id = {branchId}
                  AND s.opened_at >= {startUtc} AND s.opened_at < {endUtc})
            ORDER BY m.created_at
            """).ToListAsync(cancellationToken);

        return new DayCloseReport(businessDate, branchName, row.Receipts, row.SalesTotal, row.CashSales,
            row.InstapaySales, row.WalletSales, row.CreditSales, row.Refunds, row.Expenses, row.CashIn, row.CashOut,
            row.OpeningFloat, expected, row.CountedDrawer, row.ShiftsOpened, row.ShiftsClosed,
            movements.Select(m => new DayCloseMovement(m.Kind, m.Amount, m.Reason, m.At)).ToList());
    }

    private sealed record MovementRow(string Kind, decimal Amount, string? Reason, DateTimeOffset At);

    private sealed record DayCloseRow(int Receipts, decimal SalesTotal, decimal CashSales, decimal InstapaySales,
        decimal WalletSales, decimal CreditSales, decimal Refunds, decimal Expenses, decimal CashIn, decimal CashOut,
        decimal MovementsTotal, decimal OpeningFloat, decimal CountedDrawer, int ShiftsOpened, int ShiftsClosed);
}
