using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Booking an expense takes money out of the pharmacy, so it is a permission and not a form: the repository asks
/// the roles table for finance.manage_expenses before it writes the expense, its drawer movement and its audit
/// line. The screen hiding the button refuses nobody, so the refusal is tested where the write happens.
///
/// One identity, both sides: refused first with the expenses table still holding no such row, the grant written
/// on that same account, then the same request booking the expense.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ExpensePermissionTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task Booking_an_expense_needs_finance_manage_expenses_and_lands_once_the_grant_is_written()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var description = "Refused expense " + tag;

        await using var db = NewContext();
        var branchId = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1")
            .SingleAsync();
        var categoryId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO expense_categories (id, name_en, name_ar)
            VALUES ({categoryId}, {"Refused category " + tag}, {"فئة " + tag})
            """);

        var userId = await NewUserAsync(db);
        var repository = new EfExpenseWriteRepository(db);

        try
        {
            var refused = await repository.SaveAsync(Request(categoryId, description, branchId, userId));

            Assert.False(refused.Success);
            Assert.Equal(403, refused.StatusCode);
            Assert.Equal("FORBIDDEN", refused.ErrorCode);
            Assert.Contains("finance.manage_expenses", refused.ErrorMessage);

            // Nothing landed: counted in the table, not read off the refusal.
            Assert.Equal(0, await CountAsync(db, description));

            await PermissionGrants.GrantAsync(db, userId, "finance.manage_expenses");

            var booked = await repository.SaveAsync(Request(categoryId, description, branchId, userId));

            Assert.True(booked.Success, booked.ErrorMessage);
            Assert.NotNull(booked.Expense);
            Assert.Equal(1, await CountAsync(db, description));
        }
        finally
        {
            // A booked expense writes its journal entry and its audit line against the account that booked it,
            // and the schema's foreign keys will not let that account go while they exist: the lines first, then
            // the entry, then the audit line, then the expense itself.
            await db.Database.ExecuteSqlRawAsync("""
                DELETE FROM journal_lines WHERE journal_entry_id IN (
                    SELECT id FROM journal_entries WHERE posted_by = {0})
                """, userId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM journal_entries WHERE posted_by = {0}", userId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM audit_logs WHERE user_id = {0}", userId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM expenses WHERE description = {0}", description);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM expense_categories WHERE id = {0}", categoryId);
            await CleanUpAsync(userId);
        }
    }

    /// <summary>InstaPay, because a cash expense also needs the drawer and this test is about the permission.</summary>
    private static ExpenseSaveRequest Request(Guid categoryId, string description, Guid branchId, Guid userId) =>
        new(null, categoryId, description, 25m, null, "INSTAPAY", null, null, branchId, userId);

    private static Task<int> CountAsync(PmsDbContext db, string description) =>
        db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM expenses WHERE description = {description}")
            .SingleAsync();

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"expense-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Expense user', TRUE)
            """);
        return id;
    }

    private static async Task CleanUpAsync(Guid userId)
    {
        await using var db = NewContext();
        await db.Database.ExecuteSqlRawAsync("DELETE FROM user_roles WHERE user_id = {0}", userId);
        await db.Database.ExecuteSqlRawAsync("""
            DELETE FROM role_permissions WHERE role_id IN (
                SELECT id FROM roles WHERE name LIKE 'test-role-%'
                AND NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.role_id = roles.id))
            """);
        await db.Database.ExecuteSqlRawAsync("""
            DELETE FROM roles WHERE name LIKE 'test-role-%'
            AND NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.role_id = roles.id)
            """);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", userId);
    }
}
