using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Correcting a posted sale. The invoice is not rewritten: what it took goes back on the shelf as a REVERSAL
/// movement, the entry it posted is reversed and marked, and the corrected lines are posted as their own
/// movements and their own entry, with the invoice number and the shift unchanged. The tests read all of that
/// back out of the tables rather than trusting the answer the write returned.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SaleEditWriteTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task A_corrected_sale_keeps_its_number_reverses_its_stock_and_posts_the_corrected_lines()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 100m);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create", "sales.edit");

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CASH", 200m, 200m)]));
        Assert.True(posted.Success, posted.ErrorMessage);

        var stockAfterSale = await OnHandAsync(db, seed);
        Assert.Equal(8m, stockAfterSale);

        var opened = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(opened);
        var corrected = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 5m, seed.UnitId)],
            [new SaleWritePayment("CASH", 500m, 500m)], opened.RowVersion));

        Assert.True(corrected.Success, corrected.ErrorMessage);
        Assert.Equal(posted.InvoiceNumber, corrected.InvoiceNumber);
        Assert.Equal(500m, corrected.TotalAmount);

        // The shelf says what the corrected invoice took, not what the first one did.
        Assert.Equal(5m, await OnHandAsync(db, seed));

        // One invoice, one row, and its own total.
        var invoices = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sales WHERE invoice_number = {posted.InvoiceNumber}
            """).SingleAsync();
        Assert.Equal(1, invoices);
        var stored = await db.Database.SqlQuery<decimal>($"""
            SELECT total_amount AS "Value" FROM sales WHERE id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(500m, stored);

        // The ledger carries the reversal and the corrected movement, not a deleted row.
        var reversals = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(quantity_change), 0)::numeric AS "Value" FROM stock_movements
            WHERE reference_type = 'SALE' AND reference_id = {posted.SaleId} AND movement_type = 'REVERSAL'
            """).SingleAsync();
        Assert.Equal(2m, reversals);

        // The entry the sale posted is reversed by an entry of its own, and the corrected one is a fresh entry.
        // The original stays POSTED: the grants revoke UPDATE on the journal for the application role, so an
        // entry is never edited - the reversal is what takes it back.
        var entries = await db.Database.SqlQuery<EntryRow>($"""
            SELECT status AS "Status", source_type AS "SourceType" FROM journal_entries
            WHERE source_id = {posted.SaleId} ORDER BY posted_at
            """).ToListAsync();
        Assert.Equal(3, entries.Count);
        Assert.Equal(2, entries.Count(entry => entry.Status == "POSTED" && entry.SourceType == "SALE"));
        Assert.Single(entries, entry => entry.SourceType == "SALE_CORRECTION");

        // Every entry still balances.
        var unbalanced = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM (
                SELECT l.journal_entry_id FROM journal_lines l
                GROUP BY l.journal_entry_id
                HAVING round(sum(l.debit), 2) <> round(sum(l.credit), 2)
            ) x
            """).SingleAsync();
        Assert.Equal(0, unbalanced);
    }

    [Fact]
    public async Task A_correction_needs_sales_edit_and_a_sale_a_return_or_a_closed_shift_cannot_be_corrected()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 50m);

        // An account of this test's own: the shared one may already hold sales.edit from another test, and an
        // account that holds the permission cannot prove the refusal.
        var userId = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, userId, "sales.create");

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, userId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CASH", 50m, 50m)]));
        Assert.True(posted.Success, posted.ErrorMessage);

        var request = new SaleEditRequest(posted.SaleId, seed.BranchId, userId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CASH", 100m, 100m)], await RowVersionAsync(db, posted.SaleId));

        // No sales.edit: refused, and the invoice is untouched.
        var refused = await writer.UpdateAsync(request);
        Assert.False(refused.Success);
        Assert.Equal("FORBIDDEN", refused.ErrorCode);

        await PermissionGrants.GrantAsync(db, userId, "sales.edit");

        // A return against the invoice.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE sale_items SET returned_quantity = 1 WHERE sale_id = {posted.SaleId}
            """);
        var withReturn = await writer.UpdateAsync(request);
        Assert.False(withReturn.Success);
        Assert.Equal("SALE_HAS_RETURN", withReturn.ErrorCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE sale_items SET returned_quantity = 0 WHERE sale_id = {posted.SaleId}
            """);

        // A dispensed prescription on the invoice.
        var prescriptionId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescriptions (id, prescription_number, branch_id, patient_name, prescriber_name,
                                       issue_date, valid_until, status)
            VALUES ({prescriptionId}, {"RX-" + Guid.NewGuid().ToString("N")[..8]}, {seed.BranchId},
                    'Test patient', 'Test prescriber', CURRENT_DATE, CURRENT_DATE + 30, 'VALIDATED')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sale_prescriptions (sale_id, prescription_id) VALUES ({posted.SaleId}, {prescriptionId})
            """);
        var withPrescription = await writer.UpdateAsync(request);
        Assert.False(withPrescription.Success);
        Assert.Equal("SALE_HAS_PRESCRIPTION", withPrescription.ErrorCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM sale_prescriptions WHERE sale_id = {posted.SaleId}
            """);

        // A closed shift.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cash_sessions SET status = 'CLOSED', closed_at = NOW() WHERE id = {seed.ShiftId}
            """);
        var closedShift = await writer.UpdateAsync(request);
        Assert.False(closedShift.Success);
        Assert.Equal("SHIFT_CLOSED", closedShift.ErrorCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cash_sessions SET status = 'OPEN', closed_at = NULL WHERE id = {seed.ShiftId}
            """);

        // Nothing above moved the invoice.
        var stored = await db.Database.SqlQuery<decimal>($"""
            SELECT total_amount AS "Value" FROM sales WHERE id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(posted.TotalAmount, stored);
    }

    /// <summary>An account whose id sorts after every other one, so SaleSeed's first-user grant never lands on it.</summary>
    private static Guid NewUserId() => new("ffffffff-ffff-ffff-ffff-" + Guid.NewGuid().ToString("N")[..12]);

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = NewUserId();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"editor-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Sale editor', TRUE)
            """);
        return id;
    }

    private static Task<decimal> OnHandAsync(PmsDbContext db, SaleSeed.Seed seed) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {seed.BatchId} AND branch_id = {seed.BranchId}
            """).SingleAsync();

    private sealed record EntryRow(string Status, string SourceType);
    /// <summary>
    /// Two people correcting one invoice. The first correction commits; the second was opened on the invoice as
    /// it read before that, so it is refused rather than allowed to reverse the sale a second time - which put
    /// the stock back twice, credited the customer twice and posted a second reversal entry. What proves it is
    /// the shelf and the books after the stale attempt: nothing moved.
    /// </summary>
    [Fact]
    public async Task A_correction_opened_before_another_one_is_refused_and_moves_nothing()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 100m);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create", "sales.edit");

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CASH", 200m, 200m)]));
        Assert.True(posted.Success, posted.ErrorMessage);

        var opened = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(opened);

        var first = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 5m, seed.UnitId)],
            [new SaleWritePayment("CASH", 500m, 500m)], opened.RowVersion));
        Assert.True(first.Success, first.ErrorMessage);
        Assert.Equal(5m, await OnHandAsync(db, seed));

        // The second correction was opened before the first one was written, so it still carries the version
        // the invoice had at 2 units.
        var stale = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 9m, seed.UnitId)],
            [new SaleWritePayment("CASH", 900m, 900m)], opened.RowVersion));
        Assert.False(stale.Success);
        Assert.Equal("SALE_CHANGED", stale.ErrorCode);

        // Nothing of the refused attempt is on the shelf, in the invoice or in the books.
        Assert.Equal(5m, await OnHandAsync(db, seed));
        var stored = await db.Database.SqlQuery<decimal>($"""
            SELECT total_amount AS "Value" FROM sales WHERE id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(500m, stored);
        var lines = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sale_items WHERE sale_id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(1, lines);
        var entries = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM journal_entries WHERE source_id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(3, entries);
        var reversals = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(quantity_change), 0)::numeric AS "Value" FROM stock_movements
            WHERE reference_type = 'SALE' AND reference_id = {posted.SaleId} AND movement_type = 'REVERSAL'
            """).SingleAsync();
        Assert.Equal(2m, reversals);

        // Opened again, the invoice carries the version the first correction left, and it corrects.
        var reopened = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(reopened);
        Assert.Equal(opened.RowVersion + 1, reopened.RowVersion);
        var second = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 6m, seed.UnitId)],
            [new SaleWritePayment("CASH", 600m, 600m)], reopened.RowVersion));
        Assert.True(second.Success, second.ErrorMessage);
        Assert.Equal(4m, await OnHandAsync(db, seed));
    }


    /// <summary>
    /// The customer on a correction. What the invoice charged the original customer comes off that customer's
    /// account, and the corrected charge goes on the one the correction names - so an invoice moved from one
    /// account to another leaves neither of them holding the other's money.
    /// </summary>
    [Fact]
    public async Task A_correction_takes_the_charge_off_the_original_customer_and_puts_it_on_the_new_one()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 100m);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create", "sales.edit");
        var otherCustomer = await NewCustomerAsync(db);

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 200m)],
            CustomerId: seed.CustomerId));
        Assert.True(posted.Success, posted.ErrorMessage);
        Assert.Equal(200m, await BalanceAsync(db, seed.CustomerId));

        var opened = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(opened);
        var corrected = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 200m)], opened.RowVersion, CustomerId: otherCustomer));
        Assert.True(corrected.Success, corrected.ErrorMessage);

        Assert.Equal(0m, await BalanceAsync(db, seed.CustomerId));
        Assert.Equal(200m, await BalanceAsync(db, otherCustomer));

        var stored = await db.Database.SqlQuery<Guid?>($"""
            SELECT customer_id AS "Value" FROM sales WHERE id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(otherCustomer, stored);
    }


    private static async Task<Guid> NewCustomerAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customers (id, customer_code, full_name, credit_limit)
            VALUES ({id}, {"CE-" + Guid.NewGuid().ToString("N")[..6]}, 'Corrected-to customer', 500)
            """);
        return id;
    }


    private static Task<decimal> BalanceAsync(PmsDbContext db, Guid customerId) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value" FROM customer_ledger
            WHERE customer_id = {customerId}
            """).SingleAsync();


    private static Task<int> RowVersionAsync(PmsDbContext db, Guid saleId) =>
        db.Database.SqlQuery<int>($"""
            SELECT row_version AS "Value" FROM sales WHERE id = {saleId}
            """).SingleAsync();

    /// <summary>
    /// A credit sale corrected twice. Every correction leaves its own rows against the invoice, so a reversal
    /// that sums only the SALE rows counts the original charge and the corrected one together: the second
    /// correction gives back more than the customer owes, and the credit-limit check then reads a balance the
    /// customer does not have.
    /// </summary>
    [Fact]
    public async Task A_credit_sale_corrected_twice_takes_back_what_the_invoice_still_charges()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 100m);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create", "sales.edit");

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 200m)],
            CustomerId: seed.CustomerId));
        Assert.True(posted.Success, posted.ErrorMessage);
        Assert.Equal(200m, await BalanceAsync(db, seed.CustomerId));

        var first = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(first);
        var once = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 3m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 300m)], first.RowVersion, CustomerId: seed.CustomerId));
        Assert.True(once.Success, once.ErrorMessage);
        Assert.Equal(300m, await BalanceAsync(db, seed.CustomerId));

        var second = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(second);
        var twice = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 100m)], second.RowVersion, CustomerId: seed.CustomerId));
        Assert.True(twice.Success, twice.ErrorMessage);

        // The customer owes what the invoice charges now: 100, not minus 100.
        Assert.Equal(100m, await BalanceAsync(db, seed.CustomerId));

        // And what came back came back once per correction, at the charge each one left behind.
        var credited = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(credit), 0)::numeric AS "Value" FROM customer_ledger
            WHERE document_type = 'SALE_CORRECTION' AND document_id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(500m, credited);
    }

    /// <summary>
    /// Two people correcting one invoice. The first correction commits; the second was opened on the invoice as
    /// it read before that, so it is refused rather than allowed to reverse the sale a second time - which put
    /// the stock back twice, credited the customer twice and posted a second reversal entry. What proves it is
    /// the shelf and the books after the stale attempt: nothing moved.
    /// </summary>
    [Fact]
    public async Task A_correction_opened_before_another_one_is_refused_and_moves_nothing()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 100m);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create", "sales.edit");

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CASH", 200m, 200m)]));
        Assert.True(posted.Success, posted.ErrorMessage);

        var opened = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(opened);

        var first = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 5m, seed.UnitId)],
            [new SaleWritePayment("CASH", 500m, 500m)], opened.RowVersion));
        Assert.True(first.Success, first.ErrorMessage);
        Assert.Equal(5m, await OnHandAsync(db, seed));

        // The second correction was opened before the first one was written, so it still carries the version
        // the invoice had at 2 units.
        var stale = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 9m, seed.UnitId)],
            [new SaleWritePayment("CASH", 900m, 900m)], opened.RowVersion));
        Assert.False(stale.Success);
        Assert.Equal("SALE_CHANGED", stale.ErrorCode);

        // Nothing of the refused attempt is on the shelf, in the invoice or in the books.
        Assert.Equal(5m, await OnHandAsync(db, seed));
        var stored = await db.Database.SqlQuery<decimal>($"""
            SELECT total_amount AS "Value" FROM sales WHERE id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(500m, stored);
        var lines = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sale_items WHERE sale_id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(1, lines);
        var entries = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM journal_entries WHERE source_id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(3, entries);
        var reversals = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(quantity_change), 0)::numeric AS "Value" FROM stock_movements
            WHERE reference_type = 'SALE' AND reference_id = {posted.SaleId} AND movement_type = 'REVERSAL'
            """).SingleAsync();
        Assert.Equal(2m, reversals);

        // Opened again, the invoice carries the version the first correction left, and it corrects.
        var reopened = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(reopened);
        Assert.Equal(opened.RowVersion + 1, reopened.RowVersion);
        var second = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 6m, seed.UnitId)],
            [new SaleWritePayment("CASH", 600m, 600m)], reopened.RowVersion));
        Assert.True(second.Success, second.ErrorMessage);
        Assert.Equal(4m, await OnHandAsync(db, seed));
    }


    /// <summary>
    /// The customer on a correction. What the invoice charged the original customer comes off that customer's
    /// account, and the corrected charge goes on the one the correction names - so an invoice moved from one
    /// account to another leaves neither of them holding the other's money.
    /// </summary>
    [Fact]
    public async Task A_correction_takes_the_charge_off_the_original_customer_and_puts_it_on_the_new_one()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 100m);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create", "sales.edit");
        var otherCustomer = await NewCustomerAsync(db);

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 200m)],
            CustomerId: seed.CustomerId));
        Assert.True(posted.Success, posted.ErrorMessage);
        Assert.Equal(200m, await BalanceAsync(db, seed.CustomerId));

        var opened = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(opened);
        var corrected = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 200m)], opened.RowVersion, CustomerId: otherCustomer));
        Assert.True(corrected.Success, corrected.ErrorMessage);

        Assert.Equal(0m, await BalanceAsync(db, seed.CustomerId));
        Assert.Equal(200m, await BalanceAsync(db, otherCustomer));

        var stored = await db.Database.SqlQuery<Guid?>($"""
            SELECT customer_id AS "Value" FROM sales WHERE id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(otherCustomer, stored);
    }


    private static async Task<Guid> NewCustomerAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customers (id, customer_code, full_name, credit_limit)
            VALUES ({id}, {"CE-" + Guid.NewGuid().ToString("N")[..6]}, 'Corrected-to customer', 500)
            """);
        return id;
    }


    private static Task<decimal> BalanceAsync(PmsDbContext db, Guid customerId) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value" FROM customer_ledger
            WHERE customer_id = {customerId}
            """).SingleAsync();


    private static Task<int> RowVersionAsync(PmsDbContext db, Guid saleId) =>
        db.Database.SqlQuery<int>($"""
            SELECT row_version AS "Value" FROM sales WHERE id = {saleId}
            """).SingleAsync();

    /// <summary>
    /// A credit sale corrected twice. Every correction leaves its own rows against the invoice, so a reversal
    /// that sums only the SALE rows counts the original charge and the corrected one together: the second
    /// correction gives back more than the customer owes, and the credit-limit check then reads a balance the
    /// customer does not have.
    /// </summary>
    [Fact]
    public async Task A_credit_sale_corrected_twice_takes_back_what_the_invoice_still_charges()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 100m);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create", "sales.edit");

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 200m)],
            CustomerId: seed.CustomerId));
        Assert.True(posted.Success, posted.ErrorMessage);
        Assert.Equal(200m, await BalanceAsync(db, seed.CustomerId));

        var first = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(first);
        var once = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 3m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 300m)], first.RowVersion, CustomerId: seed.CustomerId));
        Assert.True(once.Success, once.ErrorMessage);
        Assert.Equal(300m, await BalanceAsync(db, seed.CustomerId));

        var second = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(second);
        var twice = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", 100m)], second.RowVersion, CustomerId: seed.CustomerId));
        Assert.True(twice.Success, twice.ErrorMessage);

        // The customer owes what the invoice charges now: 100, not minus 100.
        Assert.Equal(100m, await BalanceAsync(db, seed.CustomerId));

        // And what came back came back once per correction, at the charge each one left behind.
        var credited = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(credit), 0)::numeric AS "Value" FROM customer_ledger
            WHERE document_type = 'SALE_CORRECTION' AND document_id = {posted.SaleId}
            """).SingleAsync();
        Assert.Equal(500m, credited);
    }

    /// <summary>
    /// The price a correction uses. The invoice is a document: a shelf price that moved after the sale does not
    /// reprice it, so correcting yesterday's invoice for the same goods charges yesterday's money. A line the
    /// invoice never carried is new goods and prices from the shelf as it stands.
    /// </summary>
    [Fact]
    public async Task A_correction_keeps_the_invoices_own_price_and_prices_a_new_line_from_the_shelf()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 100m);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create", "sales.edit");

        var writer = new EfSaleWriteRepository(db);
        var posted = await writer.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CASH", 200m)]));
        Assert.True(posted.Success, posted.ErrorMessage);

        // The catalogue is repriced the next morning.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE medicines SET selling_price = 250
            WHERE id = (SELECT medicine_id FROM batches WHERE id = {seed.BatchId})
            """);

        var opened = await writer.FindForEditAsync(seed.BranchId, posted.InvoiceNumber);
        Assert.NotNull(opened);
        var corrected = await writer.UpdateAsync(new SaleEditRequest(posted.SaleId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 2m, seed.UnitId),
             new SaleWriteLine(seed.BatchId, 2m, seed.UnitId)],
            [new SaleWritePayment("CASH", 700m)], opened.RowVersion));
        Assert.True(corrected.Success, corrected.ErrorMessage);

        // 200 for the line the invoice carried, 500 for the line the correction added at today's price.
        Assert.Equal(700m, corrected.TotalAmount);
        var totals = await db.Database.SqlQuery<decimal>($"""
            SELECT line_total AS "Value" FROM sale_items WHERE sale_id = {posted.SaleId} ORDER BY line_total
            """).ToListAsync();
        Assert.Equal([200m, 500m], totals);
    }

}
