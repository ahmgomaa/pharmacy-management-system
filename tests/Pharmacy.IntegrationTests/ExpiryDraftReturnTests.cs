using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The expiry screen's claim on the supplier, written by the terminal itself. A draft return moves nothing -
/// the stock leaves when it is posted - so the two things to prove are that the document lands as an EXPIRY
/// draft with a number the screen can show, and that an account without purchases.create is refused rather
/// than handed a document it may not write.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ExpiryDraftReturnTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    /// <summary>
    /// The grant is written on the seeded account and taken away again afterwards. The account is not deleted
    /// and no account is created: a supplier return writes an audit line, the audit log is append-only, and an
    /// account that has written one cannot be deleted - a leftover account with no permissions would also
    /// become "the first user" for every later test that picks one.
    /// </summary>
    private static async Task GrantAsync(PmsDbContext db, Guid userId, string permission)
    {
        var roleName = "test-role-" + Guid.NewGuid().ToString("N")[..8];
        var roleId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO roles (id, name, description, is_read_only) VALUES ({roleId}, {roleName}, 'test role', TRUE)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO user_roles (user_id, role_id) VALUES ({userId}, {roleId})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO role_permissions (role_id, permission_id)
            SELECT {roleId}, id FROM permissions WHERE code = {permission}
            """);
    }

    private static async Task RevokeAsync(PmsDbContext db, Guid userId)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM role_permissions WHERE role_id IN (SELECT role_id FROM user_roles WHERE user_id = {userId});
            DELETE FROM user_roles WHERE user_id = {userId};
            DELETE FROM roles WHERE name LIKE 'test-role-%' AND id NOT IN (SELECT role_id FROM user_roles);
            """);
    }

    private sealed record DraftRow(string Status, string ReturnType, decimal Credit, Guid Id);

    private static async Task<DraftRow> ReadAsync(PmsDbContext db, string number) =>
        await db.Database.SqlQuery<DraftRow>($"""
            SELECT status AS "Status", return_type AS "ReturnType", total_credit_amount AS "Credit", id AS "Id"
            FROM purchase_returns WHERE return_number = {number}
            """).SingleAsync();

    [Fact]
    public async Task The_expiry_screen_writes_its_draft_return_from_the_terminal()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        await GrantAsync(db, seed.UserId, "purchases.create");
        try
        {
            var gateway = new ExpiryGateway(new DemoApiClient(), null,
                new SessionContext { UserId = seed.UserId, BranchId = seed.BranchId },
                () => new EfSupplierReturnWriteRepository(NewContext()));

            var result = await gateway.CreateDraftReturnAsync(seed.BatchId, 2m, "expiring with the supplier",
                CancellationToken.None);

            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.StartsWith("PRET-", result.Value);

            var written = await ReadAsync(db, result.Value!);
            Assert.Equal("DRAFT", written.Status);
            Assert.Equal("EXPIRY", written.ReturnType);
            Assert.Equal(60m, written.Credit); // two units at the batch's own cost of 30, not a figure the screen sent

            // A draft moves nothing: the shelf is where it was.
            var movements = await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM stock_movements WHERE reference_type = 'SUPPLIER_RETURN' AND reference_id = {written.Id}")
                .SingleAsync();
            Assert.Equal(0, movements);
        }
        finally
        {
            await RevokeAsync(db, seed.UserId);
        }
    }

    [Fact]
    public async Task An_account_without_purchases_create_is_refused_and_no_document_is_written()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        // An account the install already has that does not hold purchases.create - the pharmacist or the
        // cashier. A fresh account of the test's own would be wrong twice over: the audit line it wrote could
        // not be deleted, and a leftover permissionless account becomes "the first user" for later tests.
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT u.id AS "Value" FROM users u
            WHERE u.deleted_at IS NULL AND u.is_active
              AND NOT EXISTS (SELECT 1 FROM user_roles ur
                              JOIN role_permissions rp ON rp.role_id = ur.role_id
                              JOIN permissions p ON p.id = rp.permission_id
                              WHERE ur.user_id = u.id AND p.code = 'purchases.create')
            ORDER BY u.id LIMIT 1
            """).SingleAsync();
        {
            var gateway = new ExpiryGateway(new DemoApiClient(), null,
                new SessionContext { UserId = userId, BranchId = seed.BranchId },
                () => new EfSupplierReturnWriteRepository(NewContext()));

            var result = await gateway.CreateDraftReturnAsync(seed.BatchId, 2m, "expiring", CancellationToken.None);

            Assert.False(result.IsSuccess);
            Assert.Equal("FORBIDDEN", result.Error?.Code);

            var written = await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM purchase_returns WHERE created_by = {userId}")
                .SingleAsync();
            Assert.Equal(0, written);
        }
    }
}
