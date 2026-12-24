using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The expiry screen's two actions, run in process against a real database: a quarantine takes the batch off
/// the shelf and records why, and a release puts back exactly the units the quarantine took. The screen used
/// to ask a server for both; this is the same rule without one.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ExpiryRepositoryTests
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
    public async Task A_quarantine_takes_the_batch_off_the_shelf_and_the_release_puts_it_back()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var sku = "EXPR-" + tag;
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var refusedUserId = Guid.NewGuid();
        var username = "expiry-" + tag;
        var batchId = Guid.NewGuid();
        var medicineId = Guid.NewGuid();
        var taxRateId = Guid.NewGuid();
        var branchCode = "BR-" + tag;
        var branchNameEn = "Branch " + tag;
        var branchNameAr = "فرع " + tag;
        var taxCode = "TAX-" + tag;
        var medicineNameEn = "Expiry item " + tag;
        var medicineNameAr = "صنف صلاحية " + tag;
        var batchNumber = "B-" + tag;

        await using var db = NewContext();

        try
        {
            // The ledger records who moved the stock, so the mover has to exist.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, username, password_hash, full_name)
                VALUES ({userId}, {username}, 'x', 'Expiry test')
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO branches (id, code, name_en, name_ar) VALUES ({branchId}, {branchCode}, {branchNameEn}, {branchNameAr})
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tax_rates (id, tax_code, name_en, name_ar, rate, effective_from)
                VALUES ({taxRateId}, {taxCode}, 'No tax', 'بدون ضريبة', 0, DATE '2020-01-01')
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicines (id, sku, name_en, name_ar, tax_rate_id, selling_price)
                VALUES ({medicineId}, {sku}, {medicineNameEn}, {medicineNameAr}, {taxRateId}, 25)
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO batches (id, medicine_id, batch_number, expiration_date, effective_unit_cost, status)
                VALUES ({batchId}, {medicineId}, {batchNumber}, CURRENT_DATE + 10, 18, 'ACTIVE')
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand) VALUES ({branchId}, {batchId}, 40)
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 40, 'TEST', {batchId}, 'test opening', {userId})
                """);

            var repository = new EfExpiryRepository(db);

            // Taking a batch off the shelf is inventory.adjust, and an account without it is refused before the
            // shelf is touched: the units stay where they are and the batch stays sellable.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, username, password_hash, full_name)
                VALUES ({refusedUserId}, {"expiry-refused-" + tag}, 'x', 'No adjust')
                """);

            var refused = await repository.QuarantineAsync(batchId, refusedUserId, branchId, "not mine to block");
            Assert.False(refused.Success);
            Assert.Equal("FORBIDDEN", refused.ErrorCode);
            Assert.Equal(403, refused.StatusCode);
            Assert.Equal(40m, await ScalarAsync(db, "SELECT on_hand::numeric AS \"Value\" FROM stock_balances WHERE batch_id = {0}", batchId));
            Assert.Equal("ACTIVE", await ScalarAsync<string>(db, "SELECT status AS \"Value\" FROM batches WHERE id = {0}", batchId));

            await PermissionGrants.GrantAsync(db, userId, "inventory.adjust");

            // The batch is inside the window, so the screen lists it with what is on the shelf.
            var alerts = await repository.GetAlertsAsync(branchId, 90);
            var alert = Assert.Single(alerts, row => row.BatchId == batchId);
            Assert.Equal(40m, alert.OnHand);
            Assert.Equal(10, alert.DaysLeft);

            var quarantined = await repository.QuarantineAsync(batchId, userId, branchId, "expired on the shelf");

            Assert.True(quarantined.Success, quarantined.ErrorMessage);
            Assert.Equal(40m, quarantined.Quantity);
            Assert.Equal(0m, await ScalarAsync(db, "SELECT on_hand::numeric AS \"Value\" FROM stock_balances WHERE batch_id = {0}", batchId));
            Assert.Equal("QUARANTINED", await ScalarAsync<string>(db, "SELECT status AS \"Value\" FROM batches WHERE id = {0}", batchId));
            Assert.Equal(-40m, await ScalarAsync(db, """
                SELECT coalesce(sum(quantity_change), 0)::numeric AS "Value" FROM stock_movements
                WHERE batch_id = {0} AND movement_type = 'QUARANTINE_IN'
                """, batchId));

            // A second quarantine on the same batch is refused rather than counted twice.
            var again = await repository.QuarantineAsync(batchId, userId, branchId, "again");
            Assert.False(again.Success);
            Assert.Equal("BATCH_BLOCKED", again.ErrorCode);

            var released = await repository.ReleaseAsync(batchId, userId, branchId, "quarantined by mistake");

            Assert.True(released.Success, released.ErrorMessage);
            Assert.Equal(40m, await ScalarAsync(db, "SELECT on_hand::numeric AS \"Value\" FROM stock_balances WHERE batch_id = {0}", batchId));
            Assert.Equal("ACTIVE", await ScalarAsync<string>(db, "SELECT status AS \"Value\" FROM batches WHERE id = {0}", batchId));
            Assert.Equal(40m, await ScalarAsync(db, """
                SELECT coalesce(sum(quantity_change), 0)::numeric AS "Value" FROM stock_movements
                WHERE batch_id = {0} AND movement_type = 'QUARANTINE_OUT'
                """, batchId));
        }
        finally
        {
            foreach (var statement in new[]
                     {
                         "DELETE FROM stock_movements WHERE batch_id = {0}",
                         "DELETE FROM stock_balances WHERE batch_id = {0}",
                         "DELETE FROM batches WHERE id = {0}"
                     })
            {
                await db.Database.ExecuteSqlRawAsync(statement, batchId);
            }

            await db.Database.ExecuteSqlRawAsync("DELETE FROM medicines WHERE id = {0}", medicineId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM tax_rates WHERE id = {0}", taxRateId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM branches WHERE id = {0}", branchId);

            // The grants this test wrote live on roles it created; they go before the users they point at, or
            // the delete is refused by the foreign key.
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM role_permissions WHERE role_id IN (SELECT role_id FROM user_roles WHERE user_id = {0})",
                userId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM user_roles WHERE user_id = {0}", userId);
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM roles WHERE name LIKE 'test-role-%' AND id NOT IN (SELECT role_id FROM user_roles)");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", userId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", refusedUserId);
        }
    }

    private static Task<decimal> ScalarAsync(PmsDbContext db, string sql, params object[] values) =>
        db.Database.SqlQueryRaw<decimal>(sql, values).SingleAsync();

    private static Task<string> ScalarAsync<T>(PmsDbContext db, string sql, params object[] values) =>
        db.Database.SqlQueryRaw<string>(sql, values).SingleAsync();
}
