using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Booking a delivery straight into the database with no server in the path. It asserts the shelf, not a
/// response body: the balance went up by what arrived, the movement says where it came from, and the cost
/// per unit is spread over the free units a distributor sends.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ReceivingWriteRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task The_invoice_keeps_the_cash_the_company_discount_the_real_price_the_due_date_and_the_notes()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY name_en LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, userId, "purchases.receive", "inventory.view");

        var batchNumber = "TEST-DET-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var invoiceNumber = "INV-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var due = new DateOnly(2030, 3, 15);

        var result = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, batchNumber, new DateOnly(2030, 1, 1), 10m, 5m, "DAY",
                DiscountAmount: 5m)],
            SupplierInvoiceNumber: invoiceNumber,
            SupplierInvoiceDate: new DateOnly(2030, 1, 2),
            DueDate: due,
            CashPaid: 20m,
            CompanyDiscount: 3m,
            RealPurchasePrice: 4.5m,
            Notes: "short-dated pack swapped"));

        Assert.True(result.Success, result.ErrorMessage);

        var invoice = await db.Database.SqlQuery<InvoiceRow>($"""
            SELECT cash_paid AS "CashPaid", company_discount_amount AS "CompanyDiscount",
                   real_purchase_price AS "RealPrice", due_date AS "DueDate", notes AS "Notes",
                   total_amount AS "Total"
            FROM supplier_invoices WHERE supplier_id = (
                SELECT supplier_id FROM supplier_invoices WHERE invoice_number = {invoiceNumber})
            AND invoice_number = {invoiceNumber}
            """).SingleAsync();

        Assert.Equal(20m, invoice.CashPaid);
        Assert.Equal(3m, invoice.CompanyDiscount);
        Assert.Equal(4.5m, invoice.RealPrice);
        Assert.Equal(due, invoice.DueDate);
        Assert.Equal("short-dated pack swapped", invoice.Notes);
        Assert.Equal(45m, invoice.Total);

        // Cash beyond what the invoice leaves to pay is refused rather than recorded as an overpayment nobody
        // meant to make.
        var refused = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, batchNumber + "-B", new DateOnly(2030, 1, 1), 1m, 5m, "DAY")],
            SupplierInvoiceNumber: invoiceNumber + "-B",
            CashPaid: 500m));
        Assert.False(refused.Success);
        Assert.Equal("CASH_EXCEEDS_PAYABLE", refused.ErrorCode);
    }

    [Fact]
    public async Task A_line_discount_reduces_the_payable_and_a_discount_that_leaves_nothing_to_pay_is_refused()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY name_en LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, userId, "purchases.receive", "inventory.view");

        // Ten units at five, with five taken off the line: the pharmacy owes forty-five, not fifty.
        var discounted = "TEST-DISC-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var discountedResult = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, discounted, new DateOnly(2030, 1, 1), 10m, 5m, "DAY",
                DiscountAmount: 5m, TaxPercent: 14m)]));

        Assert.True(discountedResult.Success, discountedResult.ErrorMessage);
        Assert.Equal(10m, await OnHandAsync(db, branchId, productId, discounted));

        var owed = await db.Database.SqlQuery<decimal>($"""
            SELECT credit AS "Value" FROM supplier_ledger
            WHERE document_id = {discountedResult.ReceiptId}
            """).SingleAsync();
        Assert.Equal(45m, owed);

        // The line records the discount it was given, and the invoice carries it.
        var lineDiscount = await db.Database.SqlQuery<decimal>($"""
            SELECT discount_amount AS "Value" FROM goods_receipt_items
            WHERE goods_receipt_id = {discountedResult.ReceiptId}
            """).SingleAsync();
        Assert.Equal(5m, lineDiscount);

        // A discount that takes the whole line leaves nothing to pay, and a purchase that costs nothing is a
        // typing mistake: it is refused, and nothing reaches the shelf.
        var free = "TEST-FREE-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var refused = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, free, new DateOnly(2030, 1, 1), 10m, 5m, "DAY",
                DiscountAmount: 50m)]));

        Assert.False(refused.Success);
        Assert.Equal("ZERO_PAYABLE", refused.ErrorCode);
        Assert.Equal(400, refused.StatusCode);
        Assert.Equal(0m, await OnHandAsync(db, branchId, productId, free));
    }

    [Fact]
    public async Task A_delivery_booked_in_process_lands_on_the_shelf_with_its_movement()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();

        // Receiving needs purchases.receive at the write, so the test grants it the way the program does.
        await PermissionGrants.GrantAsync(db, userId, "purchases.receive", "inventory.view");

        var batchNumber = "TEST-GRN-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Assert.Equal(0m, await OnHandAsync(db, branchId, productId, batchNumber));

        // Twelve paid for and three free, the way a distributor's 3 + 1 arrives.
        var result = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, batchNumber, new DateOnly(2030, 1, 1), 12m, 5m, "DAY", 3m)]));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.StartsWith("GRN-", result.ReceiptNumber);
        Assert.Equal("POSTED", result.Status);
        Assert.Equal(1, result.LineCount);

        Assert.Equal(15m, await OnHandAsync(db, branchId, productId, batchNumber));

        var movement = await db.Database.SqlQuery<MovementRow>($"""
            SELECT sm.movement_type AS "MovementType", sm.quantity_change AS "Quantity",
                   sm.reference_type AS "ReferenceType", sm.reference_id AS "ReferenceId"
            FROM stock_movements sm
            JOIN batches b ON b.id = sm.batch_id
            WHERE b.medicine_id = {productId} AND b.batch_number = {batchNumber}
            """).SingleAsync();

        Assert.Equal("PURCHASE_RECEIPT", movement.MovementType);
        Assert.Equal(15m, movement.Quantity);
        Assert.Equal("GOODS_RECEIPT", movement.ReferenceType);
        Assert.Equal(result.ReceiptId, movement.ReferenceId);

        // The whole delivery's cost is spread over everything that arrived, so the free units are stock too
        // and the margin on the batch is right for as long as it lives.
        var unitCost = await db.Database.SqlQuery<decimal>($"""
            SELECT effective_unit_cost AS "Value" FROM batches
            WHERE medicine_id = {productId} AND batch_number = {batchNumber}
            """).SingleAsync();
        Assert.Equal(4m, unitCost);
    }

    [Fact]
    public async Task A_line_with_no_batch_number_is_refused_and_nothing_is_written()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();

        // The permission comes first, so the test grants it and then tests the validation behind it.
        await PermissionGrants.GrantAsync(db, userId, "purchases.receive");

        // Counted for this test's own product, not the table: another class posting a receipt at the same time
        // moves the table's count without this write having written anything.
        var receiptsBefore = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM goods_receipt_items i
            JOIN goods_receipts r ON r.id = i.goods_receipt_id
            WHERE i.medicine_id = {productId}
            """).SingleAsync();

        var result = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, "  ", new DateOnly(2030, 1, 1), 4m, 5m)]));

        Assert.False(result.Success);
        Assert.Equal("INVALID_REQUEST", result.ErrorCode);
        Assert.Equal(receiptsBefore, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM goods_receipt_items i
            JOIN goods_receipts r ON r.id = i.goods_receipt_id
            WHERE i.medicine_id = {productId}
            """).SingleAsync());
    }

    /// <summary>
    /// A product of the test's own with a base unit, so the receipt does not depend on what the seeder
    /// happened to leave behind. A seeded catalogue may carry no units at all, and a missing unit is a
    /// different failure from the one this test is about.
    /// </summary>
    [Fact]
    public async Task A_delivery_puts_the_debt_in_the_supplier_ledger()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, userId, "purchases.receive");

        var supplierId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM suppliers ORDER BY name LIMIT 1
            """).FirstOrDefaultAsync();
        Assert.NotEqual(Guid.Empty, supplierId);

        var before = await db.Database.SqlQuery<decimal>($"""
            SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
            FROM suppliers s LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
            WHERE s.id = {supplierId}
            GROUP BY s.opening_balance
            """).SingleAsync();

        // Ten paid for at five, no invoice number given: the goods are still owed for.
        var batchNumber = "TEST-DEBT-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var result = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, supplierId,
            [new GoodsReceiptWriteLine(productId, batchNumber, new DateOnly(2030, 1, 1), 10m, 5m, "DAY")]));

        Assert.True(result.Success, result.ErrorMessage);

        var after = await db.Database.SqlQuery<decimal>($"""
            SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
            FROM suppliers s LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
            WHERE s.id = {supplierId}
            GROUP BY s.opening_balance
            """).SingleAsync();
        Assert.Equal(before + 50m, after);

        var entry = await db.Database.SqlQuery<SupplierLedgerRow>($"""
            SELECT document_type AS "DocumentType", credit AS "Credit", balance_after AS "BalanceAfter"
            FROM supplier_ledger WHERE document_id = {result.ReceiptId}
            """).SingleAsync();
        Assert.Equal("GOODS_RECEIPT", entry.DocumentType);
        Assert.Equal(50m, entry.Credit);
        Assert.Equal(before + 50m, entry.BalanceAfter);
    }

    [Fact]
    public async Task A_user_without_purchases_receive_cannot_book_a_delivery()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1
            """).FirstAsync();

        // A pharmacist: they can look at the catalogue and they cannot receive goods.
        var userId = Guid.NewGuid();
        var username = "pharmacist-" + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({userId}, {username}, 'x', 'Pharmacist', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, userId, "medicines.view", "inventory.view");

        var batchNumber = "TEST-DENY-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var result = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, batchNumber, new DateOnly(2030, 1, 1), 10m, 5m, "DAY")]));

        Assert.False(result.Success);
        Assert.Equal("FORBIDDEN", result.ErrorCode);
        Assert.Equal(403, result.StatusCode);

        // Nothing arrived: no shelf, no receipt, no movement.
        Assert.Equal(0m, await OnHandAsync(db, branchId, productId, batchNumber));
        var receipts = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM goods_receipts WHERE received_by = {userId}
            """).SingleAsync();
        Assert.Equal(0, receipts);
    }

    [Fact]
    public async Task An_expired_batch_is_refused_and_nothing_lands_on_the_shelf()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, userId, "purchases.receive");

        var batchNumber = "TEST-EXP-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var result = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, batchNumber, BusinessDate.Today.AddDays(-1), 10m, 5m, "DAY")]));

        Assert.False(result.Success);
        Assert.Equal("BATCH_EXPIRED", result.ErrorCode);
        Assert.Equal(400, result.StatusCode);
        Assert.Equal(0m, await OnHandAsync(db, branchId, productId, batchNumber));
    }

    [Fact]
    public async Task A_recalled_batch_cannot_receive_more_stock()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, userId, "purchases.receive");

        var batchNumber = "TEST-RECALL-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var first = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, batchNumber, new DateOnly(2030, 1, 1), 5m, 5m, "DAY")]));
        Assert.True(first.Success, first.ErrorMessage);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE batches SET status = 'RECALLED' WHERE medicine_id = {productId} AND batch_number = {batchNumber}
            """);

        var second = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, null,
            [new GoodsReceiptWriteLine(productId, batchNumber, new DateOnly(2030, 1, 1), 5m, 5m, "DAY")]));

        Assert.False(second.Success);
        Assert.Equal("BATCH_NOT_RECEIVABLE", second.ErrorCode);
        Assert.Equal(409, second.StatusCode);
        // The recalled shelf was not fed.
        Assert.Equal(5m, await OnHandAsync(db, branchId, productId, batchNumber));
    }

    [Fact]
    public async Task Duplicate_lines_for_one_order_line_cannot_deliver_more_than_outstanding()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);

        var productId = await CreateProductAsync(db);
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, userId, "purchases.receive");

        var supplierId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM suppliers ORDER BY name LIMIT 1
            """).FirstAsync();
        var unitId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM medicine_units WHERE medicine_id = {productId} AND is_base_unit LIMIT 1
            """).FirstAsync();

        // An order for ten, then two receipt lines of six for the same product. Each line alone fits.
        var orderId = Guid.NewGuid();
        var orderNumber = "TEST-PO-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_orders (id, order_number, supplier_id, branch_id, status, created_by)
            VALUES ({orderId}, {orderNumber}, {supplierId}, {branchId}, 'APPROVED', {userId})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_order_items (purchase_order_id, medicine_id, unit_id, quantity, unit_cost)
            VALUES ({orderId}, {productId}, {unitId}, 10, 5)
            """);

        var result = await repository.PostAsync(new GoodsReceiptWriteRequest(branchId, userId, supplierId,
            [
                new GoodsReceiptWriteLine(productId, "OVER-A-" + Guid.NewGuid().ToString("N")[..6], new DateOnly(2030, 1, 1), 6m, 5m, "DAY"),
                new GoodsReceiptWriteLine(productId, "OVER-B-" + Guid.NewGuid().ToString("N")[..6], new DateOnly(2030, 1, 1), 6m, 5m, "DAY")
            ],
            PurchaseOrderNumber: orderNumber));

        Assert.False(result.Success);
        Assert.Equal("OVER_RECEIPT", result.ErrorCode);
        Assert.Equal(409, result.StatusCode);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM goods_receipts WHERE purchase_order_id = {orderId}
            """).SingleAsync());
    }

    private static async Task<Guid> CreateProductAsync(PmsDbContext db)
    {
        var sku = "TEST-GRN-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var taxCode = "TEST" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Test rate', 'ضريبة اختبار', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM tax_rates WHERE tax_code = {taxCode}
            """).SingleAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Receipt test item', 'صنف اختبار الاستلام', 20, 50, {taxRateId})
            """);
        var productId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);

        return productId;
    }

    private static Task<decimal> OnHandAsync(PmsDbContext db, Guid branchId, Guid productId, string batchNumber) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(sb.on_hand), 0)::numeric AS "Value"
            FROM stock_balances sb
            JOIN batches b ON b.id = sb.batch_id
            WHERE sb.branch_id = {branchId} AND b.medicine_id = {productId} AND b.batch_number = {batchNumber}
            """).SingleAsync();

    private sealed record InvoiceRow(decimal CashPaid, decimal CompanyDiscount, decimal? RealPrice, DateOnly? DueDate,
        string? Notes, decimal Total);

    private sealed record MovementRow(string MovementType, decimal Quantity, string ReferenceType, Guid ReferenceId);

    private sealed record SupplierLedgerRow(string DocumentType, decimal Credit, decimal BalanceAfter);

    /// <summary>
    /// A delivery the database itself refuses - a batch number longer than the column holds - is a delivery that
    /// was not booked. The write used to answer "it may already be booked" for anything thrown, which sends the
    /// person holding the delivery note to check a shelf that never changed.
    /// </summary>
    [Fact]
    public async Task A_write_the_database_refuses_says_it_was_not_saved()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);
        var seed = await ReceivingSeed.CreateAsync(db);

        var result = await repository.PostAsync(new GoodsReceiptWriteRequest(seed.BranchId, seed.UserId, null,
            [new GoodsReceiptWriteLine(seed.ProductId, new string('B', 200), new DateOnly(2030, 1, 1), 1m, 5m)],
            SupplierInvoiceNumber: "INV-LONG-" + Guid.NewGuid().ToString("N")[..6]));

        Assert.False(result.Success);
        Assert.Equal("NOT_SAVED", result.ErrorCode);
        Assert.Contains("was not booked", result.ErrorMessage);
    }
}
