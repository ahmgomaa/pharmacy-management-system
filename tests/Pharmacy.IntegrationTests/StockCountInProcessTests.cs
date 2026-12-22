using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The stock count screen with no server: build a count from the catalogue search, count a batch short, post
/// it for a second pair of eyes, have that approver sign it off, and find it in the history. The rule the
/// schema enforces is the rule this runs: a count with a difference waits for a named approver who is not the
/// counter, and only that call moves the stock.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class StockCountInProcessTests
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
    public async Task A_count_runs_from_the_catalogue_search_to_the_history_without_a_server()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var branchId = Guid.NewGuid();
        var counterId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var medicineId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var taxRateId = Guid.NewGuid();
        var sku = "SCIP-" + tag;
        var counterName = "Counter " + tag;
        var approverName = "Approver " + tag;
        var counterUsername = "counter-" + tag;
        var approverUsername = "approver-" + tag;
        var branchCode = "BR-" + tag;
        var branchNameEn = "Branch " + tag;
        var branchNameAr = "فرع " + tag;
        var taxCode = "TAX-" + tag;
        var medicineNameEn = "Count item " + tag;
        var medicineNameAr = "صنف جرد " + tag;
        var batchNumber = "B-" + tag;

        await using var db = NewContext();

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, username, password_hash, full_name) VALUES
                    ({counterId}, {counterUsername}, 'x', {counterName}),
                    ({approverId}, {approverUsername}, 'x', {approverName})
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
                VALUES ({medicineId}, {sku}, {medicineNameEn}, {medicineNameAr}, {taxRateId}, 20)
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO batches (id, medicine_id, batch_number, expiration_date, effective_unit_cost, status)
                VALUES ({batchId}, {medicineId}, {batchNumber}, CURRENT_DATE + 200, 10, 'ACTIVE')
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand) VALUES ({branchId}, {batchId}, 25)
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 25, 'TEST', {batchId}, 'test opening', {counterId})
                """);

            await PermissionGrants.GrantAsync(db, counterId, "inventory.adjust", "inventory.view");
            await PermissionGrants.GrantAsync(db, approverId, "inventory.adjust", "inventory.approve_adjustment",
                "inventory.view");

            var repository = new EfStockCountWriteRepository(db);

            // The search the counter types into finds the item by its code.
            var search = await repository.SearchItemsAsync(sku, 1, 20);
            Assert.Contains(search.Items, item => item.Id == medicineId);

            // Twenty-five on the shelf, twenty-three counted: a variance of two.
            var created = await repository.CreateAsync(new StockCountWriteRequest(branchId, counterId,
                [new StockCountWriteLine(batchId, 23m, "two broken")], "shelf A"));
            Assert.True(created.Success, created.ErrorMessage);
            var countId = created.Count!.Id;
            Assert.Equal(25m, Assert.Single(created.Count.Lines).SnapshotQuantity);

            // Posted for approval, not applied: the difference waits for the second pair of eyes.
            var posted = await repository.PostAsync(countId, approverId, counterId, branchId);
            Assert.True(posted.Success, posted.ErrorMessage);
            Assert.Equal("PENDING_APPROVAL", posted.Count!.Status);
            Assert.Equal(25m, await ScalarAsync(db, "SELECT on_hand::numeric AS \"Value\" FROM stock_balances WHERE batch_id = {0}", batchId));

            // The approver's own call is what moves the stock.
            var approved = await repository.ApproveAsync(countId, approverId, branchId);
            Assert.True(approved.Success, approved.ErrorMessage);
            Assert.Equal("APPROVED", approved.Count!.Status);
            Assert.Equal(23m, await ScalarAsync(db, "SELECT on_hand::numeric AS \"Value\" FROM stock_balances WHERE batch_id = {0}", batchId));

            // And it is in the history the screen lists, with its variance.
            var history = await repository.SearchAsync(branchId, null, null, null, null, 1, 50);
            var row = Assert.Single(history.Items, item => item.Id == countId);
            Assert.Equal("APPROVED", row.Status);
            Assert.Equal(1, row.VarianceCount);
            Assert.Equal(-2m, row.NetDifference);
            Assert.Equal(1, row.LineCount);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stock_count_items WHERE stock_count_id IN (SELECT id FROM stock_counts WHERE branch_id = {0})", branchId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stock_movements WHERE branch_id = {0}", branchId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM audit_logs WHERE branch_id = {0}", branchId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stock_counts WHERE branch_id = {0}", branchId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stock_balances WHERE batch_id = {0}", batchId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM batches WHERE id = {0}", batchId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM medicines WHERE id = {0}", medicineId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM tax_rates WHERE id = {0}", taxRateId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM branches WHERE id = {0}", branchId);
            // The roles the grant helper made belong to these users, so they go with them: the membership
            // first, then the permissions and the role itself.
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM user_roles WHERE user_id IN ({0}, {1})", counterId, approverId);
            // Only roles nobody holds any more, so a parallel test's grants are never pulled out from under it.
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM role_permissions WHERE role_id IN (SELECT id FROM roles WHERE name LIKE 'test-role-%' AND id NOT IN (SELECT role_id FROM user_roles))");
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM roles WHERE name LIKE 'test-role-%' AND id NOT IN (SELECT role_id FROM user_roles)");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id IN ({0}, {1})", counterId, approverId);
        }
    }

    private static Task<decimal> ScalarAsync(PmsDbContext db, string sql, params object[] values) =>
        db.Database.SqlQueryRaw<decimal>(sql, values).SingleAsync();
}
