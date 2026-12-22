using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Two tills, one credit limit. The limit is checked before the transaction, which is only a fast refusal -
/// what decides is the check under the row lock, because both tills pass the first one and the second commits
/// against a balance the first has already spent.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class CreditLimitConcurrencyTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task A_credit_sale_that_loses_the_race_is_refused_after_the_lock()
    {
        var seed = await SeedAsync();

        // A sale at the other till has locked this customer and is about to commit sixty of credit. Nothing
        // else can see that sixty yet, so the fast check above the transaction passes for our sale - which is
        // exactly the race, and the reason the limit has to be checked again once the lock is ours.
        await using var other = NewContext();
        await using var otherTransaction = await other.Database.BeginTransactionAsync();
        await other.Database.ExecuteSqlRawAsync(
            "SELECT id FROM customers WHERE id = {0} FOR UPDATE", seed.CustomerId);
        await other.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
            VALUES ({seed.CustomerId}, {seed.BranchId}, 'SALE', {Guid.NewGuid()}, 60, 0, 60)
            """);

        // Our sale starts while the lock is held: its pre-check reads a balance of zero and passes.
        var ours = PostAsync(seed, 60m);
        await Task.Delay(500);

        await otherTransaction.CommitAsync();
        var result = await ours;

        Assert.False(result.Success);
        Assert.Equal("CREDIT_LIMIT_EXCEEDED", result.ErrorCode);

        await using var db = NewContext();

        // The other till's sixty is the only credit on the account, and our sale wrote nothing.
        var owed = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value"
            FROM customer_ledger WHERE customer_id = {seed.CustomerId}
            """).SingleAsync();
        Assert.Equal(60m, owed);

        var sales = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sales WHERE customer_id = {seed.CustomerId}
            """).SingleAsync();
        Assert.Equal(0, sales);

        // And the shelf is untouched by the refused sale.
        var onHand = await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {seed.BatchId} AND branch_id = {seed.BranchId}
            """).SingleAsync();
        Assert.Equal(10m, onHand);
    }

    private static async Task<SaleWriteResult> PostAsync(Seed seed, decimal creditAmount)
    {
        await using var db = NewContext();
        var repository = new EfSaleWriteRepository(db);
        return await repository.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CREDIT", creditAmount)], CustomerId: seed.CustomerId));
    }

    private static async Task<Seed> SeedAsync()
    {
        await using var db = NewContext();

        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1").SingleAsync();
        var userId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();

        var registerId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM registers WHERE branch_id = {branchId} AND is_active ORDER BY register_code LIMIT 1
            """).FirstOrDefaultAsync();
        if (registerId == Guid.Empty)
        {
            registerId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO registers (id, branch_id, register_code, name_en, name_ar, is_active)
                VALUES ({registerId}, {branchId}, {"CRED-" + Guid.NewGuid().ToString("N")[..5]}, 'Credit register', 'كاشير', TRUE)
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
                VALUES ({containerId}, {branchId}, {registerId}, 'Credit drawer', 'درج', 'DRAWER', TRUE)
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

        var customerId = Guid.NewGuid();
        var customerCode = "C-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customers (id, customer_code, full_name, credit_limit, is_blacklisted)
            VALUES ({customerId}, {customerCode}, 'Credit test customer', 100, FALSE)
            """);

        var taxCode = "K" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Credit tax', 'ضريبة', 0, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();

        var sku = "CRED-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Credit item', 'صنف', 1, 60, {taxRateId})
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
            VALUES ({batchId}, {productId}, {"B-CR-" + Guid.NewGuid().ToString("N")[..5]}, DATE '2030-01-01', 'DAY', 30, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand) VALUES ({branchId}, {batchId}, 10)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                         reference_id, reason, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 10, 'TEST', {batchId}, 'test opening', {userId})
            """);

        return new Seed(branchId, userId, shiftId, batchId, unitId, customerId);
    }

    private sealed record Seed(Guid BranchId, Guid UserId, Guid ShiftId, Guid BatchId, Guid UnitId, Guid CustomerId);
}
