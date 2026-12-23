using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A sale posted in process, with no server: the stock leaves the shelf, the sale and its payment are
/// written, and the invoice number comes from the branch's own sequence.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SaleWriteRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1")
            .FirstAsync();

    private static async Task<Guid> AdminIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1")
            .FirstAsync();

    /// <summary>An item on the shelf with stock at this branch, created for the test and left behind.</summary>
    private static async Task<(Guid BatchId, Guid ProductId)> StockedBatchAsync(PmsDbContext db, Guid branchId)
    {
        var batchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var sku = "T" + Guid.NewGuid().ToString("N")[..10];

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            SELECT {productId}, {sku}, 'Write test item', 'صنف اختبار', 10, 100,
                   (SELECT id FROM tax_rates ORDER BY effective_from DESC LIMIT 1)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {productId}, {sku}, DATE '2030-01-01', 'DAY', 50, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved) VALUES ({branchId}, {batchId}, 20, 0)
            """);
        // The opening balance needs its movement too, or the reconciliation check sees drift that the
        // fixture created rather than the code under test.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                         reference_type, reference_id, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 20, 50, 'TEST', {batchId},
                    (SELECT id FROM users WHERE username = 'admin' LIMIT 1))
            """);

        return (batchId, productId);
    }

    [Fact]
    public async Task A_line_of_twenty_is_covered_by_two_batches_of_ten_and_the_earliest_expiry_goes_first()
    {
        // A shelf with ten in one batch and ten in another holds twenty, so a line of twenty is a sale the
        // pharmacy can make. Refusing it here turned a customer away over a number that is not the shelf's.
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, userId, 0m, null);

        var productId = Guid.NewGuid();
        var sku = "F" + Guid.NewGuid().ToString("N")[..10];
        var later = Guid.NewGuid();
        var earliest = Guid.NewGuid();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            SELECT {productId}, {sku}, 'Split batch item', 'صنف اختبار', 10, 100,
                   (SELECT id FROM tax_rates ORDER BY effective_from DESC LIMIT 1)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);

        // The batch the cashier scanned expires later; the one that expires first is the other one, so a
        // first-expiry-first-out sale has to draw from it even though nobody scanned it.
        foreach (var (batchId, expiry) in new[] { (later, "2030-06-01"), (earliest, "2029-01-01") })
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
                VALUES ({batchId}, {productId}, {sku + batchId.ToString("N")[..4]}, {DateOnly.Parse(expiry)}, 'DAY', 50, 'ACTIVE')
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved) VALUES ({branchId}, {batchId}, 10, 0)
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, created_by)
                VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 10, 50, 'TEST', {batchId}, {userId})
                """);
        }

        var repository = new EfSaleWriteRepository(db);
        var result = await repository.CreateAsync(new SaleWriteRequest(shift.Id, branchId, userId,
            [new SaleWriteLine(later, 20)],
            // InstaPay, not cash: this test is about which batches give the units, and a cash sale would move
            // the drawer the supplier-payment tests read while they run beside it.
            [new SaleWritePayment("INSTAPAY", 200m)]));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(0m, await OnHandAsync(db, branchId, earliest));
        Assert.Equal(0m, await OnHandAsync(db, branchId, later));

        // The line is one line on the invoice and two batches underneath it, each holding the units it gave.
        var slices = await db.Database.SqlQuery<SliceRow>($"""
            SELECT sib.batch_id AS "BatchId", sib.quantity AS "Quantity"
            FROM sale_item_batches sib
            JOIN sale_items si ON si.id = sib.sale_item_id
            WHERE si.sale_id = {result.SaleId}
            ORDER BY sib.batch_id
            """).ToListAsync();
        Assert.Equal(2, slices.Count);
        Assert.Equal(10m, slices.Single(slice => slice.BatchId == earliest).Quantity);
        Assert.Equal(10m, slices.Single(slice => slice.BatchId == later).Quantity);

        // Each batch has its own movement, so the ledger says where the units came from.
        var movements = await db.Database.SqlQuery<SliceRow>($"""
            SELECT batch_id AS "BatchId", quantity_change AS "Quantity"
            FROM stock_movements
            WHERE reference_type = 'SALE' AND reference_id = {result.SaleId}
            ORDER BY batch_id
            """).ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.All(movements, movement => Assert.Equal(-10m, movement.Quantity));
    }

    private sealed record SliceRow(Guid BatchId, decimal Quantity);

    private static Task<decimal> OnHandAsync(PmsDbContext db, Guid branchId, Guid batchId) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
            FROM stock_balances WHERE batch_id = {batchId} AND branch_id = {branchId}
            """).SingleAsync();

    [Fact]
    public async Task A_cash_sale_takes_the_stock_writes_the_payment_and_numbers_the_invoice()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, userId, 0m, null);
        var (batchId, _) = await StockedBatchAsync(db, branchId);
        var before = await OnHandAsync(db, branchId, batchId);

        var repository = new EfSaleWriteRepository(db);
        var result = await repository.CreateAsync(new SaleWriteRequest(shift.Id, branchId, userId,
            [new SaleWriteLine(batchId, 2)],
            [new SaleWritePayment("CASH", 1000m)]));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.StartsWith("INV-", result.InvoiceNumber);
        Assert.True(result.TotalAmount > 0);

        var after = await OnHandAsync(db, branchId, batchId);
        // Two pieces, and a piece is the base unit here, so two base units leave the shelf.
        Assert.Equal(before - 2m, after);

        var payments = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sale_payments WHERE sale_id = {result.SaleId}
            """).SingleAsync();
        Assert.Equal(1, payments);
    }

    [Fact]
    public async Task A_sale_that_does_not_cover_its_total_is_refused_and_leaves_the_stock_alone()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, userId, 0m, null);
        var (batchId, _) = await StockedBatchAsync(db, branchId);
        var before = await OnHandAsync(db, branchId, batchId);

        var repository = new EfSaleWriteRepository(db);
        var result = await repository.CreateAsync(new SaleWriteRequest(shift.Id, branchId, userId,
            [new SaleWriteLine(batchId, 1)],
            [new SaleWritePayment("CASH", 1m)]));

        Assert.False(result.Success);
        Assert.Equal("INVALID_REQUEST", result.ErrorCode);
        Assert.Equal(before, await OnHandAsync(db, branchId, batchId));
    }

    [Fact]
    public async Task An_account_without_sales_create_cannot_post_an_invoice_and_the_stock_stays_where_it_is()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var adminId = await AdminIdAsync(db);
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, adminId, 0m, null);
        var (batchId, _) = await StockedBatchAsync(db, branchId);
        var before = await OnHandAsync(db, branchId, batchId);

        // A stock keeper: they can look at the shelf and they cannot sell from it. On the server this method
        // carried [RequirePermission("sales.create")]; in process the write has to ask the roles table itself.
        var keeperId = Guid.NewGuid();
        var username = "keeper-" + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({keeperId}, {username}, 'x', 'Stock Keeper', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, keeperId, "inventory.view", "medicines.view");

        var repository = new EfSaleWriteRepository(db);
        var refused = await repository.CreateAsync(new SaleWriteRequest(shift.Id, branchId, keeperId,
            [new SaleWriteLine(batchId, 1)],
            [new SaleWritePayment("CASH", 1000m)]));

        Assert.False(refused.Success);
        Assert.Equal("FORBIDDEN", refused.ErrorCode);
        Assert.Equal(403, refused.FailureStatusCode);

        // Nothing was written and nothing left the shelf: a refusal is not a sale that half happened.
        var sales = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sales WHERE cashier_id = {keeperId}
            """).SingleAsync();
        Assert.Equal(0, sales);
        Assert.Equal(before, await OnHandAsync(db, branchId, batchId));

        // The same invoice from an account that holds the permission goes through, so the refusal is the
        // permission and not something else about the request.
        var allowed = await repository.CreateAsync(new SaleWriteRequest(shift.Id, branchId, adminId,
            [new SaleWriteLine(batchId, 1)],
            [new SaleWritePayment("CASH", 1000m)]));
        Assert.True(allowed.Success, allowed.ErrorMessage);
        Assert.Equal(before - 1m, await OnHandAsync(db, branchId, batchId));
    }

    [Fact]
    public async Task A_cashier_without_sales_discount_cannot_give_one()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var adminId = await AdminIdAsync(db);
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, adminId, 0m, null);
        var (batchId, _) = await StockedBatchAsync(db, branchId);

        // A cashier: they can sell, and they cannot decide what the owner gives away.
        var cashierId = Guid.NewGuid();
        var username = "cashier-" + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({cashierId}, {username}, 'x', 'Cashier', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, cashierId, "sales.create", "sales.view");

        var repository = new EfSaleWriteRepository(db);
        var refused = await repository.CreateAsync(new SaleWriteRequest(shift.Id, branchId, cashierId,
            [new SaleWriteLine(batchId, 1)],
            [new SaleWritePayment("CASH", 1000m)], DiscountPercent: 10m));

        Assert.False(refused.Success);
        Assert.Equal("FORBIDDEN", refused.ErrorCode);

        // With the permission the same discount is accepted.
        await PermissionGrants.GrantAsync(db, cashierId, "sales.discount");
        var allowed = await repository.CreateAsync(new SaleWriteRequest(shift.Id, branchId, cashierId,
            [new SaleWriteLine(batchId, 1)],
            [new SaleWritePayment("CASH", 1000m)], DiscountPercent: 10m));

        Assert.True(allowed.Success, allowed.ErrorMessage);
        Assert.True(allowed.DiscountAmount > 0m);
    }
}
