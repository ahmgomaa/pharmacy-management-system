using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The shift close, proved against the database rather than a response body. The expected cash is the
/// opening float plus the cash sales plus the signed drawer movements, and the variance is what the
/// pharmacist counted against that. If this number is wrong, every close of the day is wrong.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ShiftRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task The_expected_cash_is_the_float_plus_cash_sales_plus_signed_movements()
    {
        await using var db = NewContext();
        var repository = new EfShiftRepository(db);

        var branchId = await BranchAsync(db);
        var userId = await UserAsync(db);
        var registerId = await EnsureRegisterAsync(db, branchId);

        // A register already open from another test would refuse this one, so the test closes what it
        // finds first rather than assuming a clean database.
        if (await repository.GetCurrentAsync(branchId, registerId) is { } already)
        {
            await repository.CloseAsync(already.Id, userId, already.OpeningAmount);
        }

        // Cash movements need finance.manage_payments at the write, so the test grants it first.
        await PermissionGrants.GrantAsync(db, userId, "finance.manage_payments", "finance.view");

        var opened = await repository.OpenAsync(branchId, userId, registerId, 500m);
        Assert.True(opened.Success, opened.ErrorMessage);
        var shiftId = opened.Shift!.Id;

        Assert.True((await repository.AddMovementAsync(branchId, userId, shiftId, "in", 100m, "float top-up")).Success);
        Assert.True((await repository.AddMovementAsync(branchId, userId, shiftId, "out", 40m, "change for the safe")).Success);
        Assert.True((await repository.AddMovementAsync(branchId, userId, shiftId, "expense", 60m, "cleaning")).Success);

        // A cash sale against this shift, written the way the till writes one. The sale is the test's own,
        // so the arithmetic does not depend on what other tests left in the database.
        var saleId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales (id, invoice_number, branch_id, register_id, cash_session_id, cashier_id,
                               subtotal, total_amount, amount_due, payment_status, status)
            VALUES ({saleId}, {"TEST-SHIFT-" + Guid.NewGuid().ToString("N")[..8]}, {branchId}, {registerId},
                    {shiftId}, {userId}, 200, 200, 0, 'PAID', 'COMPLETED')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sale_payments (id, sale_id, cash_session_id, payment_method, amount, payment_date, received_by)
            VALUES ({Guid.NewGuid()}, {saleId}, {shiftId}, 'CASH', 200, NOW(), {userId})
            """);

        var open = await repository.GetAsync(shiftId);
        Assert.NotNull(open);
        Assert.Equal(200m, open!.CashTotal);
        Assert.Equal(500m + 200m + 100m - 40m - 60m, open.ExpectedCash);

        // The drawer is fifty short of what the till says should be there.
        var closed = await repository.CloseAsync(shiftId, userId, 650m);
        Assert.True(closed.Success, closed.ErrorMessage);
        Assert.Equal("CLOSED", closed.Shift!.Status);
        Assert.Equal(700m, closed.Shift.ExpectedClosingAmount);
        Assert.Equal(650m, closed.Shift.ActualClosingAmount);
        Assert.Equal(-50m, closed.Shift.Variance);

        // And it is on the row, not only in the object the write returned.
        var stored = await db.Database.SqlQuery<ShiftNumbers>($"""
            SELECT expected_closing_amount AS "Expected", actual_closing_amount AS "Actual", variance AS "Variance"
            FROM cash_sessions WHERE id = {shiftId}
            """).SingleAsync();
        Assert.Equal(700m, stored.Expected);
        Assert.Equal(650m, stored.Actual);
        Assert.Equal(-50m, stored.Variance);
    }

    [Fact]
    public async Task A_shift_without_a_reason_on_a_movement_is_refused()
    {
        await using var db = NewContext();
        var repository = new EfShiftRepository(db);

        var branchId = await BranchAsync(db);
        var userId = await UserAsync(db);

        await PermissionGrants.GrantAsync(db, userId, "finance.manage_payments");

        var result = await repository.AddMovementAsync(branchId, userId, null, "out", 25m, "  ");
        Assert.False(result.Success);
        Assert.Equal("INVALID_REQUEST", result.ErrorCode);
    }

    private static Task<Guid> BranchAsync(PmsDbContext db) =>
        db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1")
            .SingleAsync();

    private static Task<Guid> UserAsync(PmsDbContext db) =>
        db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();

    [Fact]
    public async Task A_user_without_finance_manage_payments_cannot_take_cash_out_of_the_drawer()
    {
        await using var db = NewContext();
        var repository = new EfShiftRepository(db);

        var branchId = await BranchAsync(db);
        var registerId = await EnsureRegisterAsync(db, branchId);

        // A cashier who can sell all day and cannot open the drawer by hand.
        var cashierId = Guid.NewGuid();
        var username = "cashier-" + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({cashierId}, {username}, 'x', 'Cashier', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, cashierId, "sales.create", "sales.view");

        // A register already open from another test would refuse this one, so close what is there first.
        if (await repository.GetCurrentAsync(branchId, registerId) is { } already)
        {
            await repository.CloseAsync(already.Id, cashierId, already.OpeningAmount);
        }

        var opened = await repository.OpenAsync(branchId, cashierId, registerId, 200m);
        Assert.True(opened.Success, opened.ErrorMessage);

        var before = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cash_movements WHERE created_by = {cashierId}
            """).SingleAsync();

        var out_ = await repository.AddMovementAsync(branchId, cashierId, opened.Shift!.Id, "out", 50m, "no sale");
        Assert.False(out_.Success);
        Assert.Equal("FORBIDDEN", out_.ErrorCode);
        Assert.Equal(403, out_.StatusCode);

        var after = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cash_movements WHERE created_by = {cashierId}
            """).SingleAsync();
        Assert.Equal(before, after);
    }

    /// <summary>A register of the test's own when the seeder left none, because a shift needs one.</summary>
    private static async Task<Guid> EnsureRegisterAsync(PmsDbContext db, Guid branchId)
    {
        var existing = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM registers WHERE branch_id = {branchId} AND is_active ORDER BY register_code LIMIT 1
            """).FirstOrDefaultAsync();
        if (existing != Guid.Empty)
        {
            return existing;
        }

        var registerId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO registers (id, branch_id, register_code, name_en, name_ar, is_active)
            VALUES ({registerId}, {branchId}, 'TEST-REG', 'Test register', 'كاشير اختبار', TRUE)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_containers (id, branch_id, register_id, name_en, name_ar, container_type, is_active)
            VALUES ({Guid.NewGuid()}, {branchId}, {registerId}, 'Test drawer', 'درج اختبار', 'DRAWER', TRUE)
            """);
        return registerId;
    }

    private sealed record ShiftNumbers(decimal Expected, decimal Actual, decimal Variance);
}
