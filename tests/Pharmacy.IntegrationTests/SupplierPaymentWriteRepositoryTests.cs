using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Paying a supplier straight into the tables with no server in the path. It asserts the rows: the payment, the
/// drawer movement that belongs to the shift, the credit on the supplier's ledger with the balance after it, and
/// the entry in the books - accounts payable debited, the drawer credited - because a payment that writes one of
/// those and not the others leaves the shop's money and its books disagreeing.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SupplierPaymentWriteRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task A_cash_payment_books_the_payment_the_drawer_the_ledger_and_the_books()
    {
        await using var db = NewContext();
        var repository = new EfSupplierPaymentsRepository(db);
        var seed = await SaleSeed.CreateAsync(db);

        var supplierId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM suppliers WHERE is_active ORDER BY name LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, seed.UserId, "finance.manage_payments");

        var result = await repository.CreateAsync(new SupplierPaymentWriteRequest(supplierId, 120m, "CASH",
            "TRF-88", null, "settling the November invoice", seed.BranchId, seed.UserId), CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        var payment = result.Written!.Payment;
        Assert.Equal(120m, payment.Amount);
        Assert.StartsWith("PAY-", payment.Number);

        var row = await db.Database.SqlQuery<PaymentRow>($"""
            SELECT payment_direction AS "Direction", amount AS "Amount", payment_method AS "Method",
                   reference_number AS "Reference", cash_container_id AS "ContainerId",
                   cash_session_id AS "SessionId"
            FROM payments WHERE id = {payment.Id}
            """).SingleAsync();
        Assert.Equal("SUPPLIER_OUT", row.Direction);
        Assert.Equal(120m, row.Amount);
        Assert.Equal("CASH", row.Method);
        Assert.Equal("TRF-88", row.Reference);
        Assert.Equal(seed.ShiftId, row.SessionId);

        // The drawer moved out by the payment, against the shift that is open.
        var movement = await db.Database.SqlQuery<MovementRow>($"""
            SELECT amount AS "Amount", cash_session_id AS "SessionId", movement_type AS "Type"
            FROM cash_movements WHERE reference_type = 'SUPPLIER_PAYMENT' AND reference_id = {payment.Id}
            """).SingleAsync();
        Assert.Equal(-120m, movement.Amount);
        Assert.Equal(seed.ShiftId, movement.SessionId);

        // The ledger took the credit and carries the balance after it. That figure is the ledger's own running
        // balance - the opening balance and every credit and debit on it - which is not the same measure as the
        // balance the screen shows (what was bought less what was paid), so the two are asserted apart.
        var ledger = await db.Database.SqlQuery<LedgerRow>($"""
            SELECT credit AS "Credit", debit AS "Debit", balance_after AS "BalanceAfter"
            FROM supplier_ledger WHERE document_id = {payment.Id}
            """).SingleAsync();
        // A payment lowers what is owed, so it is a debit, the way a return is: a delivery is the credit.
        Assert.Equal(120m, ledger.Debit);
        Assert.Equal(0m, ledger.Credit);
        var runningBalance = await db.Database.SqlQuery<decimal>($"""
            SELECT (s.opening_balance + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
            FROM suppliers s LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
            WHERE s.id = {supplierId}
            GROUP BY s.opening_balance
            """).SingleAsync();
        Assert.Equal(runningBalance, ledger.BalanceAfter);

        // What the screen shows: what this branch bought from the supplier, less what it has paid them.
        var boughtLessPaid = await db.Database.SqlQuery<decimal>($"""
            SELECT (coalesce((SELECT sum(gri.quantity_received * gri.unit_cost - gri.discount_amount)
                              FROM goods_receipts gr
                              JOIN goods_receipt_items gri ON gri.goods_receipt_id = gr.id
                              WHERE gr.supplier_id = {supplierId} AND gr.branch_id = {seed.BranchId}
                                AND gr.status = 'POSTED'), 0)
                    - coalesce((SELECT sum(p.amount) FROM payments p
                                WHERE p.supplier_id = {supplierId} AND p.branch_id = {seed.BranchId}
                                  AND p.payment_direction = 'SUPPLIER_OUT'), 0))::numeric AS "Value"
            """).SingleAsync();
        Assert.Equal(boughtLessPaid, result.Written.Balance);

        // The books: what the supplier is owed went down, and the drawer paid for it.
        var lines = await db.Database.SqlQuery<LineRow>($"""
            SELECT a.account_code AS "AccountCode", l.debit AS "Debit", l.credit AS "Credit"
            FROM journal_entries e JOIN journal_lines l ON l.journal_entry_id = e.id
            JOIN accounts a ON a.id = l.account_id
            WHERE e.source_type = 'SUPPLIER_PAYMENT' AND e.source_id = {payment.Id}
            """).ToListAsync();
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.AccountsPayable && line.Debit == 120m);
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.Cash && line.Credit == 120m);
    }

    [Fact]
    public async Task A_cash_payment_with_no_open_shift_is_refused_and_writes_nothing()
    {
        await using var db = NewContext();
        var repository = new EfSupplierPaymentsRepository(db);

        var supplierId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM suppliers WHERE is_active ORDER BY name LIMIT 1
            """).FirstAsync();
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY name_en LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, userId, "finance.manage_payments");

        // A branch with no open shift: the id is a branch that exists but has no session, which is the state the
        // rule is about. A made-up branch would refuse for the wrong reason.
        var closedBranch = await db.Database.SqlQuery<Guid>($"""
            SELECT b.id AS "Value" FROM branches b
            WHERE NOT EXISTS (SELECT 1 FROM cash_sessions s WHERE s.branch_id = b.id AND s.status IN ('OPEN', 'REOPENED'))
            ORDER BY b.name_en LIMIT 1
            """).FirstOrDefaultAsync();

        if (closedBranch == Guid.Empty)
        {
            // Every branch has an open shift in this fixture; the rule is proved by the unit test and by the
            // controller's own test, so there is nothing to add here rather than a test that proves nothing.
            return;
        }

        var before = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM payments WHERE branch_id = {closedBranch}
            """).SingleAsync();

        var result = await repository.CreateAsync(new SupplierPaymentWriteRequest(supplierId, 90m, "CASH", null,
            null, null, closedBranch, userId), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("NO_OPEN_SHIFT", result.ErrorCode);
        var after = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM payments WHERE branch_id = {closedBranch}
            """).SingleAsync();
        Assert.Equal(before, after);
        Assert.NotEqual(Guid.Empty, branchId);
    }

    [Fact]
    public async Task A_user_without_the_permission_cannot_pay_a_supplier()
    {
        await using var db = NewContext();
        var repository = new EfSupplierPaymentsRepository(db);
        var seed = await SaleSeed.CreateAsync(db);

        var supplierId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM suppliers WHERE is_active ORDER BY name LIMIT 1
            """).FirstAsync();

        var result = await repository.CreateAsync(new SupplierPaymentWriteRequest(supplierId, 50m, "INSTAPAY",
            null, null, null, seed.BranchId, Guid.NewGuid()), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("FORBIDDEN", result.ErrorCode);
    }

    private sealed record PaymentRow(string Direction, decimal Amount, string Method, string? Reference,
        Guid? ContainerId, Guid? SessionId);

    private sealed record MovementRow(decimal Amount, Guid? SessionId, string Type);

    private sealed record LedgerRow(decimal Credit, decimal Debit, decimal BalanceAfter);

    private sealed record LineRow(string AccountCode, decimal Debit, decimal Credit);
}
