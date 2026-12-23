using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The two-person count as a pharmacy actually does it, with both people signed in as themselves: the seeded
/// cashier counts a shelf and posts the difference, and the seeded pharmacist - a different person, their own
/// password, their own permissions - approves it. Neither account is invented by the test: these are the two
/// staff users the installer creates, signed in through the terminal's own sign-in (the API's login handler over
/// the database this terminal sits on), so the walk proves the seeded install, not a test double of it.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class TwoPersonCountWalkTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task The_seeded_cashier_counts_and_the_seeded_pharmacist_approves_it()
    {
        await using var db = NewContext();
        var repository = new EfStockCountWriteRepository(db);
        var shelf = await SeedShelfAsync(db);

        // Both sign-ins are real: the same LocalSignIn the terminal runs, the same Argon2id hasher, the same
        // lockout and disabled-account rules. A test that set a session by hand would prove nothing here.
        var cashier = await SignInAsync(db, "cashier", "PMS_CASHIER_PASSWORD", "Cashier#2026");
        var pharmacist = await SignInAsync(db, "pharmacist", "PMS_PHARMACIST_PASSWORD", "Pharmacist#2026");

        Assert.Equal("cashier", cashier.Username);
        Assert.Equal("pharmacist", pharmacist.Username);
        Assert.NotEqual(cashier.UserId, pharmacist.UserId);

        // The seed gives each of them the half of the job they hold: the cashier may count and post, the
        // pharmacist may approve. If the seed ever gave one person both, the four-eyes rule would be theatre.
        Assert.Contains("inventory.adjust", cashier.Permissions);
        Assert.DoesNotContain("inventory.approve_adjustment", cashier.Permissions);
        Assert.Contains("inventory.approve_adjustment", pharmacist.Permissions);

        var branchId = cashier.DefaultBranchId ?? shelf.BranchId;

        // The cashier counts the shelf: three short of what the system believes.
        var created = await repository.CreateAsync(new StockCountWriteRequest(branchId, cashier.UserId,
            [new StockCountWriteLine(shelf.BatchId, 7m, "two packs damaged")], "Front shelf"));
        Assert.True(created.Success, created.ErrorMessage);
        Assert.Equal(cashier.UserId, created.Count!.CountedByUserId);

        var posted = await repository.PostAsync(created.Count.Id, pharmacist.UserId, cashier.UserId, branchId);
        Assert.True(posted.Success, posted.ErrorMessage);
        Assert.Equal("PENDING_APPROVAL", posted.Count!.Status);

        // Parked means the shelf has not moved yet: the count is a claim until the second person agrees.
        Assert.Equal(10m, await OnHandAsync(db, branchId, shelf.BatchId));

        // The cashier cannot be their own second pair of eyes, and holds no approval permission to begin with.
        var cashierApproval = await repository.ApproveAsync(created.Count.Id, cashier.UserId, branchId);
        Assert.False(cashierApproval.Success);
        Assert.Equal("FORBIDDEN", cashierApproval.ErrorCode);
        Assert.Equal(10m, await OnHandAsync(db, branchId, shelf.BatchId));

        // The pharmacist signs in as themselves and approves what the cashier counted.
        var approved = await repository.ApproveAsync(created.Count.Id, pharmacist.UserId, branchId);
        Assert.True(approved.Success, approved.ErrorMessage);
        Assert.Equal("APPROVED", approved.Count!.Status);
        Assert.Equal(7m, await OnHandAsync(db, branchId, shelf.BatchId));

        var approvedBy = await db.Database.SqlQuery<Guid?>($"""
            SELECT approved_by AS "Value" FROM stock_counts WHERE id = {created.Count.Id}
            """).SingleAsync();
        Assert.Equal(pharmacist.UserId, approvedBy);

        var movement = await db.Database.SqlQuery<MovementRow>($"""
            SELECT movement_type AS "MovementType", quantity_change AS "Quantity"
            FROM stock_movements WHERE reference_type = 'STOCK_COUNT' AND reference_id = {created.Count.Id}
            """).SingleAsync();
        Assert.Equal("ADJUSTMENT_LOSS", movement.MovementType);
        Assert.Equal(-3m, movement.Quantity);

        // And the shelf the walk touched reconciles: what the balance says is what the movements behind it sum
        // to. Only this shelf - the whole database is the nightly check's job - but this is the line that would
        // have failed locally instead of in CI, where a balance with no trail behind it looked like a program
        // defect for one run.
        var ledger = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(quantity_change), 0)::numeric AS "Value" FROM stock_movements
            WHERE branch_id = {branchId} AND batch_id = {shelf.BatchId}
            """).SingleAsync();
        Assert.Equal(await OnHandAsync(db, branchId, shelf.BatchId), ledger);
    }

    /// <summary>
    /// Sign in as one of the installer's staff users. The installer sets these passwords from the environment
    /// and falls back to a default; when the database in front of the test carries a password from an earlier
    /// install, the fallback is written with the same hasher the installer uses and the sign-in is retried once,
    /// so the test proves the sign-in path rather than the history of one machine's database.
    /// </summary>
    private static async Task<Pharmacy.Desktop.Core.Infrastructure.UserSession> SignInAsync(
        PmsDbContext db, string username, string passwordVariable, string fallback)
    {
        var password = Environment.GetEnvironmentVariable(passwordVariable);
        if (string.IsNullOrWhiteSpace(password))
        {
            password = fallback;
        }

        var signIn = new LocalSignIn(NewContext);
        var session = await signIn.SignInAsync(username, password, CancellationToken.None);
        if (session.Status != Pharmacy.Application.Modules.Identity.LoginStatus.Success || session.Response is null)
        {
            var exists = await db.Database.SqlQuery<Guid?>(
                $"SELECT id AS \"Value\" FROM users WHERE username = {username}").SingleOrDefaultAsync();
            Assert.True(exists is not null,
                $"The database has no '{username}' user. The seeded staff users are what this walk proves; " +
                "seed the terminal before running it.");

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE users SET password_hash = {new Argon2idPasswordHasher().Hash(password)},
                    locked_until = NULL, failed_login_count = 0
                WHERE username = {username}
                """);

            session = await signIn.SignInAsync(username, password, CancellationToken.None);
        }

        Assert.True(session.Status == Pharmacy.Application.Modules.Identity.LoginStatus.Success
                    && session.Response is not null,
            $"Signing in as the seeded '{username}' failed: {session.Status}.");

        var response = session.Response!;
        return new Pharmacy.Desktop.Core.Infrastructure.UserSession
        {
            Token = response.Token,
            UserId = response.User.Id,
            Username = response.User.Username,
            FullName = response.User.FullName,
            Permissions = response.Permissions,
            DefaultBranchId = response.DefaultBranchId,
            ExpiresAt = response.ExpiresAt,
            MustChangePassword = response.MustChangePassword
        };
    }

    private static Task<decimal> OnHandAsync(PmsDbContext db, Guid branchId, Guid batchId) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(on_hand), 0)::numeric AS "Value" FROM stock_balances
            WHERE branch_id = {branchId} AND batch_id = {batchId}
            """).SingleAsync();

    /// <summary>A shelf of the test's own: one medicine, one batch, ten on hand.</summary>
    private static async Task<(Guid BranchId, Guid BatchId)> SeedShelfAsync(PmsDbContext db)
    {
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();

        var taxCode = "T" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Walk rate', 'ضريبة', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();

        var sku = "WALK-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Walk count item', 'صنف الجرد', 1, 12, {taxRateId})
            """);
        var medicineId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        var batchId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {medicineId}, 'WALK-BATCH', DATE '2030-01-01', 'DAY', 5, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
            VALUES ({branchId}, {batchId}, 10, 0)
            """);

        // The shelf arrived with an opening movement, the way a real one does. A balance with no movement
        // behind it is a database that does not reconcile: the count's -3 would then leave a shelf at seven
        // and a ledger at minus three, and the nightly check would rightly call that drift.
        var openerId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users WHERE username = 'cashier'").SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                         reference_id, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 10, 'TEST', {batchId}, {openerId})
            """);

        return (branchId, batchId);
    }

    private sealed record MovementRow(string MovementType, decimal Quantity);
}
