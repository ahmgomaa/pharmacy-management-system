using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Pay twice, get one sale. The window guard stops the second press from entering the method at all, but a
/// dropped connection, a retry, or a second terminal sending the same attempt can still reach the write - so
/// the write itself has to be safe to repeat, and that is what this proves.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SaleWriteIdempotencyTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task The_same_attempt_twice_posts_one_invoice_and_takes_the_stock_once()
    {
        await using var db = NewContext();
        var repository = new EfSaleWriteRepository(db);
        var seed = await SeedAsync(db);

        var attempt = Guid.NewGuid();
        var request = new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CASH", 50m)], SaleId: attempt);

        var first = await repository.CreateAsync(request);
        Assert.True(first.Success, first.ErrorMessage);

        // The second press: the same attempt id, the same lines, the same tender.
        var second = await repository.CreateAsync(request);
        Assert.True(second.Success, second.ErrorMessage);

        // One invoice, with the same number, and the shelf only moved once.
        Assert.Equal(first.SaleId, second.SaleId);
        Assert.Equal(first.InvoiceNumber, second.InvoiceNumber);

        var sales = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sales WHERE id = {attempt}
            """).SingleAsync();
        Assert.Equal(1, sales);

        var onHand = await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {seed.BatchId} AND branch_id = {seed.BranchId}
            """).SingleAsync();
        Assert.Equal(9m, onHand);
    }

    /// <summary>A shelf of ten, a sale unit, and a shift open at the branch the seeder made.</summary>
    private static async Task<Seed> SeedAsync(PmsDbContext db)
    {
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();
        var userId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();

        // Posting a sale asks the roles table for sales.create, so the test's till account holds it the way the
        // program gives it: through a role.
        await PermissionGrants.GrantAsync(db, userId, "sales.create");

        var registerId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM registers WHERE branch_id = {branchId} AND is_active ORDER BY register_code LIMIT 1
            """).FirstOrDefaultAsync();
        if (registerId == Guid.Empty)
        {
            registerId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO registers (id, branch_id, register_code, register_name, is_active)
                VALUES ({registerId}, {branchId}, {"IDEM-" + Guid.NewGuid().ToString("N")[..5]}, 'Idempotency register', TRUE)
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
                VALUES ({containerId}, {branchId}, {registerId}, 'Idempotency drawer', 'درج', 'DRAWER', TRUE)
                """);
        }

        // One open shift per register, so the test takes the one that is there before making another.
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

        var taxCode = "I" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Idempotency tax', 'ضريبة', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();

        var sku = "IDEM-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Idempotency item', 'صنف', 1, 50, {taxRateId})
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
            VALUES ({batchId}, {productId}, {"B-IDEM-" + Guid.NewGuid().ToString("N")[..5]}, DATE '2030-01-01', 'DAY', 30, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand) VALUES ({branchId}, {batchId}, 10)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                         reference_id, reason, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 10, 'TEST', {batchId}, 'test opening', {userId})
            """);

        return new Seed(branchId, userId, shiftId, batchId, unitId);
    }

    private sealed record Seed(Guid BranchId, Guid UserId, Guid ShiftId, Guid BatchId, Guid UnitId);
}
