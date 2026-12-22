using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The state a money test needs: an open shift at a register with a drawer, a product with a shelf, and a user
/// the write can name. Shared so each test seeds its own rows rather than inheriting another test's.
/// </summary>
internal static class SaleSeed
{
    public static async Task<Seed> CreateAsync(PmsDbContext db, decimal sellingPrice = 57m)
    {
        // Each seed gets its own branch. Reusing the active branch put the test's register, shift and
        // cash movements in the same branch the API tests drive, so one test's refund could end up in
        // another test's expected cash.
        var branchId = Guid.NewGuid();
        var branchTag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO branches (id, code, name_en, name_ar)
            VALUES ({branchId}, {"BR-" + branchTag}, {"Sale seed " + branchTag}, {"فرع اختبار " + branchTag})
            """);
        var userId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();

        var registerId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM registers WHERE branch_id = {branchId} AND is_active ORDER BY register_code LIMIT 1
            """).FirstOrDefaultAsync();
        if (registerId == Guid.Empty)
        {
            registerId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO registers (id, branch_id, register_code, register_name, is_active)
                VALUES ({registerId}, {branchId}, {"JE-" + Guid.NewGuid().ToString("N")[..5]}, 'Journal register', TRUE)
                """);
        }

        var containerId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM cash_containers WHERE branch_id = {branchId} ORDER BY name_en LIMIT 1
            """).FirstOrDefaultAsync();
        if (containerId == Guid.Empty)
        {
            containerId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_containers (id, branch_id, register_id, name_en, name_ar, container_type, is_active)
                VALUES ({containerId}, {branchId}, {registerId}, 'Journal drawer', 'درج', 'DRAWER', TRUE)
                """);
        }

        var shiftId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM cash_sessions WHERE register_id = {registerId} AND status = 'OPEN'
            """).FirstOrDefaultAsync();
        if (shiftId == Guid.Empty)
        {
            shiftId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_sessions (id, branch_id, register_id, cash_container_id, opened_by, opening_amount, status)
                VALUES ({shiftId}, {branchId}, {registerId}, {containerId}, {userId}, 0, 'OPEN')
                """);
        }

        var taxCode = "JE" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Journal tax', 'ضريبة', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();

        var sku = "JE-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Journal item', 'صنف', 1, {sellingPrice}, {taxRateId})
            """);
        var productId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);
        var unitId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicine_units WHERE medicine_id = {productId}").SingleAsync();

        var batchId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {productId}, {"B-JE-" + Guid.NewGuid().ToString("N")[..5]}, DATE '2030-01-01', 'DAY', 30, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand) VALUES ({branchId}, {batchId}, 10)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                         reference_id, reason, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 10, 'TEST', {batchId}, 'test opening', {userId})
            """);

        // A customer with credit, for the sales that put part of the invoice on account.
        var customerId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customers (id, customer_code, full_name, credit_limit)
            VALUES ({customerId}, {"SC-" + Guid.NewGuid().ToString("N")[..6]}, 'Sale seed customer', 500)
            """);

        // The permissions the money screens ask for at the write: a sale needs sales.create, a return
        // sales.refund, and a test that leaves them out is testing a user who holds nothing.
        await PermissionGrants.GrantAsync(db, userId, "sales.create", "sales.view", "sales.refund");

        return new Seed(branchId, userId, shiftId, batchId, unitId, customerId);
    }

    public sealed record Seed(Guid BranchId, Guid UserId, Guid ShiftId, Guid BatchId, Guid UnitId,
        Guid CustomerId);
}

/// <summary>A product with no shelf yet, and a supplier, for the receiving tests.</summary>
internal static class ReceivingSeed
{
    public static async Task<Seed> CreateAsync(PmsDbContext db)
    {
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();
        var userId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();
        var supplierId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM suppliers ORDER BY name LIMIT 1").SingleAsync();

        var taxCode = "RV" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Receiving tax', 'ضريبة', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();

        var sku = "RV-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Receiving item', 'صنف', 1, 30, {taxRateId})
            """);
        var productId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);

        await PermissionGrants.GrantAsync(db, userId, "purchases.receive");

        return new Seed(branchId, userId, supplierId, productId);
    }

    public sealed record Seed(Guid BranchId, Guid UserId, Guid SupplierId, Guid ProductId);
}
