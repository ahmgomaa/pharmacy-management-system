using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The shift write and its money, moved off the API controllers. The expected cash at close and the
/// variance are computed in the same statement that reads a shift back, so the screen shows what the
/// database holds rather than a sum the screen made up.
/// </summary>
public sealed class EfShiftRepository(PmsDbContext db) : IShiftRepository
{
    public async Task<bool> CanReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\"").SingleAsync(cancellationToken) == 1;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ShiftWriteResult> OpenAsync(Guid branchId, Guid userId, Guid? registerId,
        decimal openingAmount, CancellationToken cancellationToken = default)
    {
        if (openingAmount < 0)
        {
            return ShiftWriteResult.Fail("INVALID_REQUEST", "The opening amount cannot be negative.", 400);
        }

        var register = registerId ?? await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM registers WHERE branch_id = {branchId} AND is_active ORDER BY register_code LIMIT 1")
            .FirstOrDefaultAsync(cancellationToken);

        if (register == Guid.Empty)
        {
            return ShiftWriteResult.Fail("NO_REGISTER", "No active register exists for this branch.", 409);
        }

        // A REOPENED session is an open shift: the unique index covers both states, and a read that only
        // looked for OPEN would try to open a second one and fail on the index instead of explaining.
        var open = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cash_sessions WHERE register_id = {register} AND status IN ('OPEN', 'REOPENED')")
            .FirstOrDefaultAsync(cancellationToken);
        if (open != Guid.Empty)
        {
            return ShiftWriteResult.Fail("SHIFT_ALREADY_OPEN", "This register already has an open shift.", 409);
        }

        var container = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cash_containers WHERE branch_id = {branchId} AND register_id = {register} AND container_type = 'DRAWER' AND is_active ORDER BY name_en LIMIT 1")
            .FirstOrDefaultAsync(cancellationToken);
        if (container == Guid.Empty)
        {
            return ShiftWriteResult.Fail("NO_CASH_CONTAINER", "No cash drawer is configured for this register.", 409);
        }

        var shiftId = Guid.NewGuid();
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_sessions (id, branch_id, register_id, cash_container_id, opened_by, opening_amount, status)
                VALUES ({shiftId}, {branchId}, {register}, {container}, {userId}, {openingAmount}, 'OPEN')
                """, cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == "23505")
        {
            // Another till opened this register between the read and the insert. The index is the rule
            // working, not an error: hand back the shift that is now open.
            var existing = await GetCurrentAsync(branchId, register, cancellationToken);
            if (existing is not null)
            {
                return new ShiftWriteResult(true, existing);
            }

            throw;
        }

        return new ShiftWriteResult(true, await GetAsync(shiftId, cancellationToken));
    }

    public async Task<ShiftWriteResult> CloseAsync(Guid shiftId, Guid userId, decimal actualClosingAmount,
        CancellationToken cancellationToken = default)
    {
        if (actualClosingAmount < 0)
        {
            return ShiftWriteResult.Fail("INVALID_REQUEST", "The closing amount cannot be negative.", 400);
        }

        // The close reads the shift, adds up its money and writes the variance. Two closes at once used to
        // both see OPEN and both write: one drawer, two variances, and a journal with two entries for the
        // same difference. The row lock and the guarded UPDATE make the second one lose cleanly.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var locked = await db.Database.SqlQuery<ShiftLock>($"""
            SELECT id AS "Id", status AS "Status"
            FROM cash_sessions
            WHERE id = {shiftId}
            FOR UPDATE
            """).FirstOrDefaultAsync(cancellationToken);

        if (locked is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ShiftWriteResult.Fail("NOT_FOUND", "No shift exists with this identifier.", 404);
        }

        if (locked.Status is not ("OPEN" or "REOPENED"))
        {
            await transaction.RollbackAsync(cancellationToken);
            return ShiftWriteResult.Fail("SHIFT_ALREADY_CLOSED", "This shift is already closed.", 409);
        }

        var shift = await GetAsync(shiftId, cancellationToken);
        if (shift is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ShiftWriteResult.Fail("NOT_FOUND", "No shift exists with this identifier.", 404);
        }

        var cashSales = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value"
            FROM sale_payments
            WHERE cash_session_id = {shiftId} AND payment_method = 'CASH'
            """).SingleAsync(cancellationToken);

        // Pay-ins add and pay-outs, expenses and refunds subtract, because a movement is stored signed.
        var cashMovements = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value"
            FROM cash_movements
            WHERE cash_session_id = {shiftId}
            """).SingleAsync(cancellationToken);

        var expected = shift.OpeningAmount + cashSales + cashMovements;
        var variance = actualClosingAmount - expected;

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cash_sessions
            SET status = 'CLOSED',
                closed_by = {userId},
                closed_at = NOW(),
                expected_closing_amount = {expected},
                actual_closing_amount = {actualClosingAmount},
                variance = {variance},
                row_version = row_version + 1
            WHERE id = {shiftId} AND status IN ('OPEN', 'REOPENED')
            """, cancellationToken);

        if (updated == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ShiftWriteResult.Fail("SHIFT_ALREADY_CLOSED", "This shift is already closed.", 409);
        }

        // A counted drawer that differs from the till is money that appeared or went missing. It belongs in
        // the books as a cash over/short, not only in the variance column of one row.
        if (variance != 0m)
        {
            var journal = new JournalWriter(db);
            var amount = Math.Abs(variance);
            var lines = variance < 0m
                ? new List<JournalLine>
                {
                    new(JournalWriter.CashOverShort, amount, 0m, "Drawer short at close"),
                    new(JournalWriter.Cash, 0m, amount, "Drawer short at close")
                }
                : new List<JournalLine>
                {
                    new(JournalWriter.Cash, amount, 0m, "Drawer over at close"),
                    new(JournalWriter.CashOverShort, 0m, amount, "Drawer over at close")
                };
            await journal.PostAsync(shift.BranchId, userId, "SHIFT_CLOSE", shiftId,
                $"Shift close variance {variance:0.00}", lines, cancellationToken);
        }

        await AuditSql.WriteAsync(db, shift.BranchId, userId, "SHIFT_CLOSED", "cash_sessions", shiftId,
            new { expected, actual = actualClosingAmount, variance }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new ShiftWriteResult(true, await GetAsync(shiftId, cancellationToken));
    }

    public async Task<ShiftDetail?> GetCurrentAsync(Guid branchId, Guid? registerId,
        CancellationToken cancellationToken = default)
    {
        // The shift's own SQL is concatenated rather than interpolated: a hole in the interpolated string
        // becomes a parameter, and a parameter at the head of a statement is a syntax error.
        var sql = ShiftSelect + """

            WHERE s.branch_id = {0}
              AND s.status IN ('OPEN', 'REOPENED')
              AND (CAST({1} AS uuid) IS NULL OR s.register_id = CAST({1} AS uuid))
            ORDER BY s.opened_at DESC
            LIMIT 1
            """;

        var rows = await db.Database.SqlQueryRaw<ShiftDetail>(sql, branchId, registerId)
            .ToListAsync(cancellationToken);
        return rows.FirstOrDefault();
    }

    public async Task<ShiftDetail?> GetLastClosedAsync(Guid branchId, Guid? registerId,
        CancellationToken cancellationToken = default)
    {
        var sql = ShiftSelect + """

            WHERE s.branch_id = {0}
              AND s.status = 'CLOSED'
              AND (CAST({1} AS uuid) IS NULL OR s.register_id = CAST({1} AS uuid))
            ORDER BY s.closed_at DESC NULLS LAST
            LIMIT 1
            """;

        var rows = await db.Database.SqlQueryRaw<ShiftDetail>(sql, branchId, registerId).ToListAsync(cancellationToken);
        return rows.FirstOrDefault();
    }

    public async Task<ShiftDetail?> GetAsync(Guid shiftId, CancellationToken cancellationToken = default)
    {
        var sql = ShiftSelect + """

            WHERE s.id = {0}
            """;

        var rows = await db.Database.SqlQueryRaw<ShiftDetail>(sql, shiftId).ToListAsync(cancellationToken);
        return rows.FirstOrDefault();
    }

    public async Task<CashMovementWriteResult> AddMovementAsync(Guid branchId, Guid userId, Guid? shiftId,
        string kind, decimal amount, string reason, CancellationToken cancellationToken = default)
    {
        // Cash out of the drawer, or in: [RequirePermission("finance.manage_payments")] on the server, and
        // the till is the one place a permission gap turns straight into missing money.
        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.FinanceManagePayments,
                cancellationToken))
        {
            return CashMovementWriteResult.Fail("FORBIDDEN",
                "Moving cash in or out of the drawer needs the finance.manage_payments permission.", 403);
        }

        if (amount <= 0)
        {
            return CashMovementWriteResult.Fail("INVALID_REQUEST", "The amount must be greater than zero.", 400);
        }

        var normalized = (kind ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not ("in" or "out" or "expense"))
        {
            return CashMovementWriteResult.Fail("INVALID_REQUEST", "The kind must be in, out or expense.", 400);
        }

        // A drawer movement is a claim about money that left or joined the till, so it always says why.
        if (string.IsNullOrWhiteSpace(reason))
        {
            return CashMovementWriteResult.Fail("INVALID_REQUEST", "A cash movement needs a reason.", 400);
        }

        var shift = await db.Database.SqlQuery<ShiftCashState>($"""
            SELECT s.id AS "Id", s.cash_container_id AS "ContainerId", s.status AS "Status"
            FROM cash_sessions s
            WHERE s.branch_id = {branchId}
              AND (CAST({shiftId} AS uuid) IS NULL OR s.id = CAST({shiftId} AS uuid))
              AND s.status IN ('OPEN', 'REOPENED')
            ORDER BY s.opened_at DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (shift is null)
        {
            return CashMovementWriteResult.Fail("NO_OPEN_SHIFT", "No shift is open for this branch.", 409);
        }

        var movementType = normalized == "expense" ? "EXPENSE" : "ADJUSTMENT";
        var signedAmount = normalized == "in" ? amount : -amount;

        var movementId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_movements (id, branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                        reference_type, reference_id, description, created_by)
            VALUES ({movementId}, {branchId}, {shift.ContainerId}, {shift.Id}, {movementType}, {signedAmount},
                    'CASH_MOVEMENT', {movementId}, {reason}, {userId})
            """, cancellationToken);

        var createdByName = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(full_name, username) AS "Value" FROM users WHERE id = {userId}
            """).FirstOrDefaultAsync(cancellationToken);

        return new CashMovementWriteResult(true, movementId, shift.Id, normalized, signedAmount, movementType,
            createdByName);
    }

    public async Task<CashMovementWriteResult> RecordDrawerOpenAsync(Guid branchId, Guid userId, Guid? shiftId,
        string reason, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return CashMovementWriteResult.Fail("INVALID_REQUEST", "Opening the drawer needs a reason.", 400);
        }

        var shift = shiftId is { } id
            ? await db.Database.SqlQuery<ShiftCashState>($"""
                SELECT s.id AS "Id", s.cash_container_id AS "ContainerId", s.status AS "Status"
                FROM cash_sessions s WHERE s.id = {id} AND s.branch_id = {branchId}
                """).FirstOrDefaultAsync(cancellationToken)
            : await db.Database.SqlQuery<ShiftCashState>($"""
                SELECT s.id AS "Id", s.cash_container_id AS "ContainerId", s.status AS "Status"
                FROM cash_sessions s
                WHERE s.branch_id = {branchId} AND s.status = 'OPEN'
                ORDER BY s.opened_at DESC LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

        if (shift is null)
        {
            return CashMovementWriteResult.Fail("NO_OPEN_SHIFT",
                "A drawer is opened against an open shift. Open the shift first.", 409);
        }

        var movementId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_movements (id, branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                        reference_type, reference_id, description, created_by)
            VALUES ({movementId}, {branchId}, {shift.ContainerId}, {shift.Id}, 'DRAWER_OPEN', 0,
                    'DRAWER_OPEN', {movementId}, {reason.Trim()}, {userId})
            """, cancellationToken);

        var createdByName = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(full_name, username) AS "Value" FROM users WHERE id = {userId}
            """).FirstOrDefaultAsync(cancellationToken);

        return new CashMovementWriteResult(true, movementId, shift.Id, "drawer-open", 0m, "DRAWER_OPEN",
            createdByName);
    }

    public async Task<IReadOnlyList<CashMovementLine>> ListMovementsAsync(Guid branchId, Guid? shiftId,
        CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<CashMovementLine>($"""
            SELECT m.id AS "Id", m.cash_session_id AS "ShiftId", m.movement_type AS "MovementType",
                   m.amount AS "Amount", m.description AS "Description", m.created_at AS "CreatedAt",
                   coalesce(u.full_name, u.username) AS "CreatedByName"
            FROM cash_movements m
            LEFT JOIN users u ON u.id = m.created_by
            WHERE m.branch_id = {branchId}
              AND (CAST({shiftId} AS uuid) IS NULL OR m.cash_session_id = CAST({shiftId} AS uuid))
            ORDER BY m.created_at DESC
            LIMIT 200
            """).ToListAsync(cancellationToken);

    /// <summary>
    /// One statement for a shift and its money: the payments by method, the drawer movements by kind, and
    /// the expected cash those two add up to against the opening float.
    /// </summary>
    private const string ShiftSelect = """
        SELECT s.id AS "Id", s.register_id AS "RegisterId", s.branch_id AS "BranchId",
               s.opening_amount AS "OpeningAmount", s.expected_closing_amount AS "ExpectedClosingAmount",
               s.actual_closing_amount AS "ActualClosingAmount", s.variance AS "Variance",
               s.opened_at AS "OpenedAt", s.closed_at AS "ClosedAt", s.status AS "Status",
               s.row_version AS "RowVersion",
               coalesce(t.cash_total, 0)::numeric AS "CashTotal",
               coalesce(t.instapay_total, 0)::numeric AS "InstapayTotal",
               coalesce(t.wallet_total, 0)::numeric AS "WalletTotal",
               coalesce(t.credit_total, 0)::numeric AS "CreditTotal",
               coalesce(m.expenses_total, 0)::numeric AS "ExpensesTotal",
               coalesce(m.cash_in_total, 0)::numeric AS "CashInTotal",
               coalesce(m.cash_out_total, 0)::numeric AS "CashOutTotal",
               coalesce(m.refund_total, 0)::numeric AS "RefundTotal",
               coalesce(m.movements_total, 0)::numeric AS "MovementsTotal",
               (s.opening_amount + coalesce(t.cash_total, 0) + coalesce(m.movements_total, 0))::numeric AS "ExpectedCash",
               coalesce(ob.full_name, ob.username) AS "OpenedByName",
               coalesce(cb.full_name, cb.username) AS "ClosedByName"
        FROM cash_sessions s
        LEFT JOIN (
            SELECT cash_session_id,
                   sum(amount) FILTER (WHERE payment_method = 'CASH') AS cash_total,
                   sum(amount) FILTER (WHERE payment_method = 'INSTAPAY') AS instapay_total,
                   sum(amount) FILTER (WHERE payment_method = 'WALLET') AS wallet_total,
                   sum(amount) FILTER (WHERE payment_method = 'CREDIT') AS credit_total
            FROM sale_payments
            GROUP BY cash_session_id
        ) t ON t.cash_session_id = s.id
        LEFT JOIN (
            SELECT cash_session_id,
                   sum(amount) FILTER (WHERE movement_type = 'EXPENSE' AND amount < 0) * -1 AS expenses_total,
                   sum(amount) FILTER (WHERE movement_type = 'ADJUSTMENT' AND amount > 0) AS cash_in_total,
                   sum(amount) FILTER (WHERE movement_type = 'ADJUSTMENT' AND amount < 0) AS cash_out_total,
                   sum(amount) FILTER (WHERE movement_type = 'CASH_REFUND') * -1 AS refund_total,
                   sum(amount) AS movements_total
            FROM cash_movements
            GROUP BY cash_session_id
        ) m ON m.cash_session_id = s.id
        LEFT JOIN users ob ON ob.id = s.opened_by
        LEFT JOIN users cb ON cb.id = s.closed_by
        """;

    private sealed record ShiftCashState(Guid Id, Guid ContainerId, string Status);

    private sealed record ShiftLock(Guid Id, string Status);
}
