using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The stock count, proved against the database: a count that found a difference is parked for a named
/// approver, the counter cannot approve their own sheet, and approving it moves the balance and writes the
/// adjustment movement. The stock a pharmacy believes it has is this number, so it is the one to prove.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class StockCountWriteRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task A_variance_is_parked_for_its_approver_and_applies_the_stock_once_approved()
    {
        await using var db = NewContext();
        var repository = new EfStockCountWriteRepository(db);
        var seed = await SeedShelfAsync(db);

        // Counted three short of what the shelf says.
        var created = await repository.CreateAsync(new StockCountWriteRequest(seed.BranchId, seed.CounterId,
            [new StockCountWriteLine(seed.BatchId, 7m, "broken pack")], "Aisle 1"));
        Assert.True(created.Success, created.ErrorMessage);
        Assert.Equal("COUNTING", created.Count!.Status);
        Assert.Equal(10m, created.Count.Lines.Single().SnapshotQuantity);
        Assert.Equal(-3m, created.Count.Lines.Single().Difference);

        // Posted with nobody named, a variance has nowhere to go, so it is refused rather than parked on the
        // counter who could never approve it.
        var unnamed = await repository.PostAsync(created.Count.Id, null, seed.CounterId, seed.BranchId);
        Assert.False(unnamed.Success);
        Assert.Equal("APPROVER_REQUIRED", unnamed.ErrorCode);

        // Naming the counter as their own approver is refused too.
        var selfNamed = await repository.PostAsync(created.Count.Id, seed.CounterId, seed.CounterId, seed.BranchId);
        Assert.False(selfNamed.Success);
        Assert.Equal("SELF_APPROVAL", selfNamed.ErrorCode);

        var posted = await repository.PostAsync(created.Count.Id, seed.ApproverId, seed.CounterId, seed.BranchId);
        Assert.True(posted.Success, posted.ErrorMessage);
        Assert.Equal("PENDING_APPROVAL", posted.Count!.Status);

        // Parked means nothing has moved yet.
        Assert.Equal(10m, await OnHandAsync(db, seed.BranchId, seed.BatchId));

        var approved = await repository.ApproveAsync(created.Count.Id, seed.ApproverId, seed.BranchId);
        Assert.True(approved.Success, approved.ErrorMessage);
        Assert.Equal("APPROVED", approved.Count!.Status);

        Assert.Equal(7m, await OnHandAsync(db, seed.BranchId, seed.BatchId));

        var movement = await db.Database.SqlQuery<MovementRow>($"""
            SELECT movement_type AS "MovementType", quantity_change AS "Quantity", reference_id AS "ReferenceId"
            FROM stock_movements WHERE reference_type = 'STOCK_COUNT' AND reference_id = {created.Count.Id}
            """).SingleAsync();
        Assert.Equal("ADJUSTMENT_LOSS", movement.MovementType);
        Assert.Equal(-3m, movement.Quantity);
    }

    [Fact]
    public async Task A_sheet_with_no_difference_applies_at_once_and_names_no_approver()
    {
        await using var db = NewContext();
        var repository = new EfStockCountWriteRepository(db);
        var seed = await SeedShelfAsync(db);

        var created = await repository.CreateAsync(new StockCountWriteRequest(seed.BranchId, seed.CounterId,
            [new StockCountWriteLine(seed.BatchId, 10m)], "Aisle 1"));
        Assert.True(created.Success, created.ErrorMessage);

        var posted = await repository.PostAsync(created.Count!.Id, null, seed.CounterId, seed.BranchId);
        Assert.True(posted.Success, posted.ErrorMessage);
        Assert.Equal("APPROVED", posted.Count!.Status);

        var approvedBy = await db.Database.SqlQuery<Guid?>($"""
            SELECT approved_by AS "Value" FROM stock_counts WHERE id = {created.Count.Id}
            """).SingleAsync();
        Assert.Null(approvedBy);
        Assert.Equal(10m, await OnHandAsync(db, seed.BranchId, seed.BatchId));
    }

    private static Task<decimal> OnHandAsync(PmsDbContext db, Guid branchId, Guid batchId) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(on_hand), 0)::numeric AS "Value" FROM stock_balances
            WHERE branch_id = {branchId} AND batch_id = {batchId}
            """).SingleAsync();

    [Fact]
    public async Task A_user_without_the_stock_permissions_cannot_post_or_approve_a_count()
    {
        await using var db = NewContext();
        var repository = new EfStockCountWriteRepository(db);
        var seed = await SeedShelfAsync(db);

        // A cashier: the screen is open in front of them and the picker lists names, and they hold neither
        // stock permission. The screen's picker is not the permission - the write has to refuse them.
        var cashierId = Guid.NewGuid();
        var cashierName = "cashier-" + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({cashierId}, {cashierName}, 'x', 'Cashier', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, cashierId, "sales.create", "sales.view");
        Assert.False(await PermissionGrants.HasAsync(db, cashierId, InProcessPermissions.InventoryAdjust));
        Assert.False(await PermissionGrants.HasAsync(db, cashierId, InProcessPermissions.InventoryApproveAdjustment));

        var created = await repository.CreateAsync(new StockCountWriteRequest(seed.BranchId, seed.CounterId,
            [new StockCountWriteLine(seed.BatchId, 7m, "broken pack")], "Aisle 1"));
        Assert.True(created.Success, created.ErrorMessage);

        var posted = await repository.PostAsync(created.Count!.Id, seed.ApproverId, cashierId, seed.BranchId);
        Assert.False(posted.Success);
        Assert.Equal("FORBIDDEN", posted.ErrorCode);
        Assert.Equal(403, posted.StatusCode);

        // And nothing moved: the count is still being counted and the shelf still says ten.
        var status = await db.Database.SqlQuery<string>($"""
            SELECT status AS "Value" FROM stock_counts WHERE id = {created.Count.Id}
            """).SingleAsync();
        Assert.Equal("COUNTING", status);
        Assert.Equal(10m, await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {seed.BatchId} AND branch_id = {seed.BranchId}
            """).SingleAsync());

        // The counter posts it properly, and then the cashier tries to be the second pair of eyes.
        var proper = await repository.PostAsync(created.Count.Id, seed.ApproverId, seed.CounterId, seed.BranchId);
        Assert.True(proper.Success, proper.ErrorMessage);

        var approved = await repository.ApproveAsync(created.Count.Id, cashierId, seed.BranchId);
        Assert.False(approved.Success);
        Assert.Equal("FORBIDDEN", approved.ErrorCode);
        Assert.Equal(10m, await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {seed.BatchId} AND branch_id = {seed.BranchId}
            """).SingleAsync());
    }

    /// <summary>A batch with ten on the shelf, a counter and a different approver, all the test's own.</summary>
    private static async Task<SeededShelf> SeedShelfAsync(PmsDbContext db)
    {
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();

        var counterId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();

        var approverId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users WHERE id <> {counterId} ORDER BY id LIMIT 1").FirstOrDefaultAsync();
        if (approverId == Guid.Empty)
        {
            approverId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, username, password_hash, full_name, is_active)
                VALUES ({approverId}, {"approver-" + Guid.NewGuid().ToString("N")[..6]}, 'x', 'Approver', TRUE)
                """);
        }

        // The counter may count and post; the approver may approve. A test that leaves these out is testing
        // a user who holds nothing, and the guard refuses them - which is the point of the guard.
        await PermissionGrants.GrantAsync(db, counterId, "inventory.adjust", "inventory.view");
        await PermissionGrants.GrantAsync(db, approverId, "inventory.adjust", "inventory.approve_adjustment",
            "inventory.view");

        var taxCode = "C" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Test rate', 'ضريبة اختبار', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();

        var sku = "CNT-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Count test item', 'صنف اختبار الجرد', 1, 10, {taxRateId})
            """);
        var productId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        var batchId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {productId}, 'CNT-BATCH', DATE '2030-01-01', 'DAY', 4, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
            VALUES ({branchId}, {batchId}, 10, 0)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                         reference_id, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 10, 'TEST', {batchId}, {counterId})
            """);

        return new SeededShelf(branchId, counterId, approverId, batchId);
    }

    private sealed record SeededShelf(Guid BranchId, Guid CounterId, Guid ApproverId, Guid BatchId);

    private sealed record MovementRow(string MovementType, decimal Quantity, Guid ReferenceId);
}
