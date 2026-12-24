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

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        var username = "expiry-" + Guid.NewGuid().ToString("N")[..8];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {username}, 'x', {"Expiry draft test"}, TRUE)
            """);
        return id;
    }

    private static async Task DeleteUserAsync(PmsDbContext db, Guid userId)
    {
        // The return this test wrote names the user as its author, so the document goes before the account does:
        // items, then the header, then the grants, then the user.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM purchase_return_items
            WHERE purchase_return_id IN (SELECT id FROM purchase_returns WHERE created_by = {userId});
            DELETE FROM purchase_returns WHERE created_by = {userId};
            DELETE FROM role_permissions WHERE role_id IN (SELECT role_id FROM user_roles WHERE user_id = {userId});
            DELETE FROM user_roles WHERE user_id = {userId};
            DELETE FROM roles WHERE name LIKE 'test-role-%' AND id NOT IN (SELECT role_id FROM user_roles);
            DELETE FROM users WHERE id = {userId};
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
        var user = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, user, "purchases.create");
        try
        {
            var gateway = new ExpiryGateway(new DemoApiClient(), null,
                new SessionContext { UserId = user, BranchId = seed.BranchId },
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
            await DeleteUserAsync(db, user);
        }
    }

    [Fact]
    public async Task An_account_without_purchases_create_is_refused_and_no_document_is_written()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var user = await NewUserAsync(db);
        try
        {
            var gateway = new ExpiryGateway(new DemoApiClient(), null,
                new SessionContext { UserId = user, BranchId = seed.BranchId },
                () => new EfSupplierReturnWriteRepository(NewContext()));

            var result = await gateway.CreateDraftReturnAsync(seed.BatchId, 2m, "expiring", CancellationToken.None);

            Assert.False(result.IsSuccess);
            Assert.Equal("FORBIDDEN", result.Error?.Code);

            var written = await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM purchase_returns WHERE created_by = {user}").SingleAsync();
            Assert.Equal(0, written);
        }
        finally
        {
            await DeleteUserAsync(db, user);
        }
    }
}
