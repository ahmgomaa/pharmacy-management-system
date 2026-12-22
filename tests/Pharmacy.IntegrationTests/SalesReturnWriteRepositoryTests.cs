using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The sales return, proved against the database: the refund is on the return row, the returned quantity is
/// on the sale line, and the stock that goes back on the shelf has a movement behind it. A return that puts
/// the refund on the screen but not the stock back on the shelf is a shortage nobody can explain later.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SalesReturnWriteRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const decimal OpeningOnHand = 5m;

    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task A_return_typed_the_next_day_is_recorded_on_the_day_the_goods_came_back()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);
        var sale = await SeedSaleAsync(db);

        // A return entered on the 12th for goods that came back on the 9th belongs to the 9th, so the day's
        // takings and the refund sit in the same period.
        var backOn = new DateOnly(2026, 12, 9);
        var result = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "typed three days late", "CASH",
            [new SalesReturnWriteLine(sale.SaleItemId, 1m, true)], backOn));

        Assert.True(result.Success, result.ErrorMessage);

        var posted = await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT posted_at AS "Value" FROM sales_returns WHERE id = {result.ReturnId}
            """).SingleAsync();

        // The day is the pharmacy's day, so it is read back in Cairo rather than in the session's zone: the
        // server runs on UTC and the first hour of a Cairo day belongs to the previous UTC day.
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        Assert.Equal(backOn, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(posted, cairo).DateTime));
    }

    public async Task A_restocked_return_puts_the_money_back_and_the_stock_back()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);
        var sale = await SeedSaleAsync(db);

        var result = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "customer brought it back", "CASH",
            [new SalesReturnWriteLine(sale.SaleItemId, 1m, true)]));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(50m, result.TotalRefund);
        Assert.StartsWith("RET-", result.ReturnNumber);

        var stored = await db.Database.SqlQuery<ReturnNumbers>($"""
            SELECT total_refund AS "TotalRefund", status AS "Status" FROM sales_returns WHERE id = {result.ReturnId}
            """).SingleAsync();
        Assert.Equal(50m, stored.TotalRefund);
        Assert.Equal("POSTED", stored.Status);

        var returned = await db.Database.SqlQuery<decimal>($"""
            SELECT returned_quantity AS "Value" FROM sale_items WHERE id = {sale.SaleItemId}
            """).SingleAsync();
        Assert.Equal(1m, returned);

        // The piece came back to the batch it left from, with a movement that says which return put it there.
        var movement = await db.Database.SqlQuery<MovementRow>($"""
            SELECT movement_type AS "MovementType", quantity_change AS "Quantity", reference_id AS "ReferenceId"
            FROM stock_movements
            WHERE reference_id = {result.ReturnId} AND movement_type = 'SALES_RETURN_RESTOCK'
            """).SingleAsync();
        Assert.Equal(1m, movement.Quantity);
        Assert.Equal(result.ReturnId, movement.ReferenceId);

        // The shelf got its units back. Without this the movement above is a ledger that says the piece is on
        // the shelf while the shelf still says it is not - the audit's C-02.
        var balance = await db.Database.SqlQuery<BalanceRow>($"""
            SELECT on_hand AS "OnHand" FROM stock_balances
            WHERE batch_id = {sale.BatchId} AND branch_id = {sale.BranchId}
            """).SingleAsync();
        Assert.Equal(OpeningOnHand + 1m, balance.OnHand);

        // And the batch reconciles: the shelf equals everything the ledger ever moved for it.
        var drift = await db.Database.SqlQuery<Guid>($"""
            SELECT sb.batch_id AS "Value" FROM stock_balances sb
            LEFT JOIN (SELECT branch_id, batch_id, SUM(quantity_change) AS s FROM stock_movements
                       GROUP BY branch_id, batch_id) m
              ON m.branch_id = sb.branch_id AND m.batch_id = sb.batch_id
            WHERE sb.batch_id = {sale.BatchId} AND sb.on_hand <> COALESCE(m.s, 0)
            """).ToListAsync();
        Assert.Empty(drift);

        // And the drawer carries the refund out as a signed movement.
        var cash = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value" FROM cash_movements
            WHERE reference_id = {result.ReturnId} AND movement_type = 'CASH_REFUND'
            """).SingleAsync();
        Assert.Equal(-50m, cash);
    }

    [Fact]
    public async Task A_return_of_more_than_was_sold_is_refused_and_writes_nothing()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);
        var sale = await SeedSaleAsync(db);

        var before = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM sales_returns").SingleAsync();

        var result = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "too many", "CASH", [new SalesReturnWriteLine(sale.SaleItemId, 5m, true)]));

        Assert.False(result.Success);
        Assert.Equal("RETURN_EXCEEDS_SOLD", result.ErrorCode);
        Assert.Equal(before, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM sales_returns").SingleAsync());
    }

    [Fact]
    public async Task A_return_is_paid_out_of_the_shift_that_is_open_now()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);
        var sale = await SeedSaleAsync(db);

        // The sale's own shift is closed - the customer came back the next morning - and a new one is open.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cash_sessions SET status = 'CLOSED', closed_at = NOW() WHERE id = {sale.ShiftId}
            """);
        var todayShiftId = Guid.NewGuid();
        var containerId = await db.Database.SqlQuery<Guid>($"""
            SELECT cash_container_id AS "Value" FROM cash_sessions WHERE id = {sale.ShiftId}
            """).SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_sessions (id, branch_id, register_id, cash_container_id, opened_by, opening_amount, status)
            SELECT {todayShiftId}, branch_id, register_id, cash_container_id, opened_by, 0, 'OPEN'
            FROM cash_sessions WHERE id = {sale.ShiftId}
            """);

        var result = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "brought back the next day", "CASH", [new SalesReturnWriteLine(sale.SaleItemId, 1m, true)]));

        Assert.True(result.Success, result.ErrorMessage);

        // The money is booked to today's drawer, not the one the sale was rung up in.
        var movementShift = await db.Database.SqlQuery<Guid>($"""
            SELECT cash_session_id AS "Value" FROM cash_movements WHERE reference_id = {result.ReturnId}
            """).SingleAsync();
        Assert.Equal(todayShiftId, movementShift);

        var returnShift = await db.Database.SqlQuery<Guid>($"""
            SELECT cash_session_id AS "Value" FROM sales_returns WHERE id = {result.ReturnId}
            """).SingleAsync();
        Assert.Equal(todayShiftId, returnShift);

        // And this return put nothing on the closed shift.
        var onClosed = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cash_movements
            WHERE cash_session_id = {sale.ShiftId} AND reference_id = {result.ReturnId}
            """).SingleAsync();
        Assert.Equal(0, onClosed);

        Assert.NotEqual(Guid.Empty, containerId);
    }

    [Fact]
    public async Task A_return_with_no_open_shift_is_refused_and_writes_nothing()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);
        var sale = await SeedSaleAsync(db);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cash_sessions SET status = 'CLOSED', closed_at = NOW()
            WHERE branch_id = {sale.BranchId} AND status = 'OPEN'
            """);

        var returnsBefore = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM sales_returns").SingleAsync();

        var result = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "no drawer open", "CASH", [new SalesReturnWriteLine(sale.SaleItemId, 1m, true)]));

        Assert.False(result.Success);
        Assert.Equal("NO_OPEN_SHIFT", result.ErrorCode);
        Assert.Equal(returnsBefore, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM sales_returns").SingleAsync());

        // And the shelf was not touched either.
        var balance = await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {sale.BatchId} AND branch_id = {sale.BranchId}
            """).SingleAsync();
        Assert.Equal(5m, balance);

        // Leave a shift open for the tests that follow.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cash_sessions SET status = 'OPEN', closed_at = NULL
            WHERE branch_id = {sale.BranchId} AND id = {sale.ShiftId}
            """);
    }

    [Fact]
    public async Task A_refund_that_is_not_cash_does_not_move_the_drawer()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);
        var sale = await SeedSaleAsync(db);

        // InstaPay is a refund the till has no ledger for. Booking it as cash is how the drawer ends up short
        // at close by an amount the cashier never took out.
        var instapay = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "paid by InstaPay", "INSTAPAY", [new SalesReturnWriteLine(sale.SaleItemId, 1m, true)]));
        Assert.False(instapay.Success);
        Assert.Equal("INVALID_TENDER", instapay.ErrorCode);

        var wallet = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "paid by wallet", "WALLET", [new SalesReturnWriteLine(sale.SaleItemId, 1m, true)]));
        Assert.False(wallet.Success);
        Assert.Equal("INVALID_TENDER", wallet.ErrorCode);

        // Nothing was written by either refusal.
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sales_returns WHERE original_sale_id = {sale.SaleId}
            """).SingleAsync());
        Assert.Equal(5m, await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {sale.BatchId} AND branch_id = {sale.BranchId}
            """).SingleAsync());
    }

    [Fact]
    public async Task A_credit_refund_reduces_what_the_customer_owes_and_leaves_the_drawer_alone()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);
        var sale = await SeedSaleAsync(db, withCustomer: true);

        var result = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "refunded to his account", "CREDIT", [new SalesReturnWriteLine(sale.SaleItemId, 1m, true)]));

        Assert.True(result.Success, result.ErrorMessage);

        // The customer's account is credited the whole refund...
        var credited = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(credit), 0)::numeric AS "Value" FROM customer_ledger
            WHERE document_id = {result.ReturnId}
            """).SingleAsync();
        Assert.Equal(50m, credited);

        // ...and no cash left the till for it.
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cash_movements WHERE reference_id = {result.ReturnId}
            """).SingleAsync());
    }

    [Fact]
    public async Task A_discounted_invoice_refunds_what_was_paid_not_the_line_total()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);

        // A hundred of goods with a ten pound invoice discount: the customer handed over ninety.
        var sale = await SeedSaleAsync(db, invoiceDiscount: 10m);

        var result = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, sale.UserId, sale.SaleId,
            "whole order returned", "CASH",
            [new SalesReturnWriteLine(sale.SaleItemId, 2m, true)]));

        Assert.True(result.Success, result.ErrorMessage);

        // The refund is the ninety, not the hundred on the line: the discount comes back with the goods.
        Assert.Equal(90m, result.TotalRefund);

        var line = await db.Database.SqlQuery<ReturnLineAmounts>($"""
            SELECT refund_amount AS "Refund", discount_reversed AS "DiscountReversed"
            FROM sales_return_items WHERE sales_return_id = {result.ReturnId}
            """).SingleAsync();
        Assert.Equal(90m, line.Refund);
        Assert.Equal(10m, line.DiscountReversed);

        // And the drawer carries out exactly what was paid in.
        var cash = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value" FROM cash_movements
            WHERE reference_id = {result.ReturnId} AND movement_type = 'CASH_REFUND'
            """).SingleAsync();
        Assert.Equal(-90m, cash);
    }

    [Fact]
    public async Task A_user_without_sales_refund_cannot_take_a_return()
    {
        await using var db = NewContext();
        var repository = new EfSalesReturnWriteRepository(db);
        var sale = await SeedSaleAsync(db);

        // A cashier: they made the sale, they cannot take it back.
        var cashierId = Guid.NewGuid();
        var username = "cashier-" + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({cashierId}, {username}, 'x', 'Cashier', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, cashierId, "sales.create", "sales.view");

        var balanceBefore = await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {sale.BatchId} AND branch_id = {sale.BranchId}
            """).SingleAsync();

        var result = await repository.CreateAsync(new SalesReturnWriteRequest(sale.BranchId, cashierId, sale.SaleId,
            "customer brought it back", "CASH",
            [new SalesReturnWriteLine(sale.SaleItemId, 1m, true)]));

        Assert.False(result.Success);
        Assert.Equal("FORBIDDEN", result.ErrorCode);
        Assert.Equal(403, result.StatusCode);

        // No refund, no stock back, and the sale line still says none came back.
        Assert.Equal(balanceBefore, await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {sale.BatchId} AND branch_id = {sale.BranchId}
            """).SingleAsync());
        var returned = await db.Database.SqlQuery<decimal>($"""
            SELECT returned_quantity AS "Value" FROM sale_items WHERE id = {sale.SaleItemId}
            """).SingleAsync();
        Assert.Equal(0m, returned);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sales_returns WHERE created_by = {cashierId}
            """).SingleAsync());
    }

    /// <summary>
    /// A completed sale of one line: two pieces at 50, taken from a batch the test creates, so the arithmetic
    /// and the stock are the test's own rather than whatever other tests left behind.
    /// </summary>
    private static async Task<SeededSale> SeedSaleAsync(PmsDbContext db, decimal invoiceDiscount = 0m,
        bool withCustomer = false)
    {
        // A branch of this test's own, so its drawer movements cannot alter the shared API branch's
        // expected cash or close its shift.
        var branchId = Guid.NewGuid();
        var branchTag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO branches (id, code, name_en, name_ar)
            VALUES ({branchId}, {"RB-" + branchTag}, {"Return test " + branchTag}, {"فرع مرتجع " + branchTag})
            """);
        var userId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();
        // A return needs sales.refund at the write; the test grants it the way the program does.
        await PermissionGrants.GrantAsync(db, userId, "sales.refund", "sales.view", "sales.create");

        var registerId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM registers WHERE branch_id = {branchId} ORDER BY register_code LIMIT 1").FirstOrDefaultAsync();
        if (registerId == Guid.Empty)
        {
            registerId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO registers (id, branch_id, register_code, register_name, is_active)
                VALUES ({registerId}, {branchId}, 'RET-REG', 'Return register', TRUE)
                """);
        }

        var containerId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cash_containers WHERE branch_id = {branchId} ORDER BY name_en LIMIT 1").FirstOrDefaultAsync();
        if (containerId == Guid.Empty)
        {
            containerId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_containers (id, branch_id, register_id, name_en, name_ar, container_type, is_active)
                VALUES ({containerId}, {branchId}, {registerId}, 'Return drawer', 'درج مرتجع', 'DRAWER', TRUE)
                """);
        }

        var shiftId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cash_sessions WHERE register_id = {registerId} AND status = 'OPEN'").FirstOrDefaultAsync();
        if (shiftId == Guid.Empty)
        {
            shiftId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_sessions (id, branch_id, register_id, cash_container_id, opened_by, opening_amount, status)
                VALUES ({shiftId}, {branchId}, {registerId}, {containerId}, {userId}, 0, 'OPEN')
                """);
        }

        var taxCode = "R" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Test rate', 'ضريبة اختبار', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();

        var sku = "RET-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Return test item', 'صنف اختبار المرتجع', 1, 50, {taxRateId})
            """);
        var productId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);
        var unitId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM medicine_units WHERE medicine_id = {productId}").SingleAsync();

        var batchId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {productId}, 'RET-BATCH', DATE '2030-01-01', 'DAY', 30, 'ACTIVE')
            """);

        // The shelf the piece comes back to, and the movement that put it there: a batch with a balance but
        // no opening movement is already drift, and the reconciliation would blame this test's own setup.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand)
            VALUES ({branchId}, {batchId}, {OpeningOnHand})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                         reference_id, reason, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', {OpeningOnHand}, 'TEST', {batchId}, 'test opening', {userId})
            """);

        Guid? customerId = null;
        if (withCustomer)
        {
            customerId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customers (id, customer_code, full_name, credit_limit)
                VALUES ({customerId.Value}, {"RC-" + Guid.NewGuid().ToString("N")[..6]}, 'Return test customer', 500)
                """);
        }

        var saleId = Guid.NewGuid();
        var saleTotal = 100m - invoiceDiscount;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales (id, invoice_number, branch_id, register_id, cash_session_id, cashier_id, customer_id,
                               subtotal, discount_amount, total_amount, amount_due, payment_status, status)
            VALUES ({saleId}, {"TEST-RET-" + Guid.NewGuid().ToString("N")[..8]}, {branchId}, {registerId}, {shiftId},
                    {userId}, {customerId}, 100, {invoiceDiscount}, {saleTotal}, 0, 'PAID', 'COMPLETED')
            """);

        var saleItemId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sale_items (id, sale_id, medicine_id, unit_id, quantity, unit_price, tax_rate_id, tax_rate,
                                    tax_amount, line_total)
            VALUES ({saleItemId}, {saleId}, {productId}, {unitId}, 2, 50, {taxRateId}, 0.14, 0, 100)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sale_item_batches (sale_item_id, batch_id, quantity, unit_cost)
            VALUES ({saleItemId}, {batchId}, 2, 30)
            """);

        return new SeededSale(branchId, userId, saleId, saleItemId, batchId, shiftId);
    }

    private sealed record SeededSale(Guid BranchId, Guid UserId, Guid SaleId, Guid SaleItemId, Guid BatchId,
        Guid ShiftId);

    private sealed record ReturnNumbers(decimal TotalRefund, string Status);

    private sealed record MovementRow(string MovementType, decimal Quantity, Guid ReferenceId);

    private sealed record BalanceRow(decimal OnHand);

    private sealed record ReturnLineAmounts(decimal Refund, decimal DiscountReversed);
}
