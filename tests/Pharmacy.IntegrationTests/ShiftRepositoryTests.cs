using Microsoft.EntityFrameworkCore;
using Npgsql;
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
    public async Task A_new_shift_opens_with_the_drawer_the_last_one_counted()
    {
        // The screen used to open at a remembered 200 whatever yesterday's drawer held. The float a shift
        // starts with is what the last close counted, and this is the read that carries it across.
        await using var db = NewContext();
        var repository = new EfShiftRepository(db);

        var branchId = await BranchAsync(db);
        var userId = await UserAsync(db);
        var registerId = await EnsureRegisterAsync(db, branchId);

        if (await repository.GetCurrentAsync(branchId, registerId) is { } already)
        {
            await repository.CloseAsync(already.Id, userId, already.OpeningAmount);
        }

        var opened = await repository.OpenAsync(branchId, userId, registerId, 400m);
        Assert.True(opened.Success, opened.ErrorMessage);
        Assert.True((await repository.CloseAsync(opened.Shift!.Id, userId, 375m)).Success);

        var lastClosed = await repository.GetLastClosedAsync(branchId, registerId);
        Assert.NotNull(lastClosed);
        Assert.Equal(375m, lastClosed!.ActualClosingAmount);
        Assert.Equal(opened.Shift.Id, lastClosed.Id);

        // And the screen takes its float from it.
        var session = new Pharmacy.Desktop.Core.Data.SessionContext
        {
            UserId = userId,
            BranchId = branchId,
            RegisterId = registerId
        };
        var gateway = new Pharmacy.Desktop.Core.Data.ShiftGateway(new Pharmacy.Desktop.Core.Infrastructure.DemoApiClient(),
            () => new EfShiftRepository(NewContext()), session);
        var loc = new Pharmacy.Desktop.Core.Localization.Loc();
        loc.SetLanguage(false);
        var viewModel = new Pharmacy.Desktop.Core.Modules.Shifts.ShiftViewModel(
            new Pharmacy.Desktop.Core.Infrastructure.DemoApiClient(), loc, gateway);

        await viewModel.LoadAsync();

        Assert.Equal(375m, viewModel.OpeningAmount);
    }

    [Fact]
    public async Task Opening_the_drawer_with_no_sale_is_recorded_and_moves_no_money()
    {
        // A cashier breaks a note or gives change out of the drawer with no sale. The drawer was opened, and the
        // shift's own movements have to show it - but the expected cash must not move by a piastre.
        await using var db = NewContext();
        var repository = new EfShiftRepository(db);

        var branchId = await BranchAsync(db);
        var userId = await UserAsync(db);
        var registerId = await EnsureRegisterAsync(db, branchId);

        if (await repository.GetCurrentAsync(branchId, registerId) is { } already)
        {
            await repository.CloseAsync(already.Id, userId, already.OpeningAmount);
        }

        var opened = await repository.OpenAsync(branchId, userId, registerId, 500m);
        Assert.True(opened.Success, opened.ErrorMessage);
        var shiftId = opened.Shift!.Id;
        var expectedBefore = (await repository.GetAsync(shiftId))!.ExpectedCash;

        var drawer = await repository.RecordDrawerOpenAsync(branchId, userId, shiftId, "change for a 200 note");
        Assert.True(drawer.Success, drawer.ErrorMessage);

        var after = (await repository.GetAsync(shiftId))!;
        Assert.Equal(expectedBefore, after.ExpectedCash);

        var stored = await db.Database.SqlQuery<DrawerRow>($"""
            SELECT m.movement_type AS "Type", m.amount AS "Amount", m.description AS "Reason"
            FROM cash_movements m
            WHERE m.cash_session_id = {shiftId} AND m.movement_type = 'DRAWER_OPEN'
            ORDER BY m.created_at DESC LIMIT 1
            """).SingleAsync();
        Assert.Equal("DRAWER_OPEN", stored.Type);
        Assert.Equal(0m, stored.Amount);
        Assert.Equal("change for a 200 note", stored.Reason);

        // And it is on the list the shift screen reads.
        var movements = await repository.ListMovementsAsync(branchId, shiftId);
        Assert.Contains(movements, line => line.MovementType == "DRAWER_OPEN");

        // A drawer open with no reason is refused: the record has to say why.
        var refused = await repository.RecordDrawerOpenAsync(branchId, userId, shiftId, " ");
        Assert.False(refused.Success);
        Assert.Equal(400, refused.StatusCode);
    }

    private sealed record DrawerRow(string Type, decimal Amount, string Reason);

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

    [Fact]
    public async Task A_reopened_shift_is_open_and_closes_once_with_its_variance_in_the_books()
    {
        await using var db = NewContext();
        var repository = new EfShiftRepository(db);

        var branchId = await BranchAsync(db);
        var userId = await UserAsync(db);

        // A register and a drawer of this test's own, so no other test's shift is touched.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var registerId = Guid.NewGuid();
        var containerId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO registers (id, branch_id, register_code, register_name)
            VALUES ({registerId}, {branchId}, {"REOP-" + tag}, {"Reopened register " + tag})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_containers (id, branch_id, register_id, container_type, name_en, name_ar)
            VALUES ({containerId}, {branchId}, {registerId}, 'DRAWER', 'Reopened drawer', 'درج')
            """);

        // A shift that was closed by mistake and reopened. It owns the drawer exactly like an OPEN one.
        var shiftId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_sessions (id, branch_id, register_id, cash_container_id, opened_by, opening_amount, status)
            VALUES ({shiftId}, {branchId}, {registerId}, {containerId}, {userId}, 0, 'REOPENED')
            """);

        var current = await repository.GetCurrentAsync(branchId, registerId);
        Assert.NotNull(current);
        Assert.Equal(shiftId, current!.Id);

        // Opening on top of it is refused by the repository...
        var second = await repository.OpenAsync(branchId, userId, registerId, 10m);
        Assert.False(second.Success);
        Assert.Equal("SHIFT_ALREADY_OPEN", second.ErrorCode);

        // ...and by the database even if the repository's read were stale.
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_sessions (id, branch_id, register_id, cash_container_id, opened_by, opening_amount, status)
            VALUES ({Guid.NewGuid()}, {branchId}, {registerId}, {containerId}, {userId}, 0, 'OPEN')
            """));

        // A pay-in on a reopened shift is drawer money like any other.
        await PermissionGrants.GrantAsync(db, userId, "finance.manage_payments");
        var movement = await repository.AddMovementAsync(branchId, userId, shiftId, "in", 100m, "float top-up");
        Assert.True(movement.Success, movement.ErrorMessage);

        // The drawer is counted thirty short: the close records the variance and posts it once.
        var closed = await repository.CloseAsync(shiftId, userId, 70m);
        Assert.True(closed.Success, closed.ErrorMessage);
        Assert.Equal("CLOSED", closed.Shift!.Status);
        Assert.Equal(100m, closed.Shift.ExpectedClosingAmount);
        Assert.Equal(-30m, closed.Shift.Variance);

        var journal = await db.Database.SqlQuery<JournalLineRow>($"""
            SELECT a.account_code AS "AccountCode", l.debit AS "Debit", l.credit AS "Credit"
            FROM journal_entries e
            JOIN journal_lines l ON l.journal_entry_id = e.id
            JOIN accounts a ON a.id = l.account_id
            WHERE e.source_type = 'SHIFT_CLOSE' AND e.source_id = {shiftId}
            ORDER BY a.account_code
            """).ToListAsync();
        Assert.Equal(2, journal.Count);
        Assert.Contains(journal, line => line.AccountCode == JournalWriter.CashOverShort && line.Debit == 30m);
        Assert.Contains(journal, line => line.AccountCode == JournalWriter.Cash && line.Credit == 30m);

        // Closing it again changes nothing and posts nothing.
        var again = await repository.CloseAsync(shiftId, userId, 0m);
        Assert.False(again.Success);
        Assert.Equal("SHIFT_ALREADY_CLOSED", again.ErrorCode);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM journal_entries
            WHERE source_type = 'SHIFT_CLOSE' AND source_id = {shiftId}
            """).SingleAsync());
    }

    private static async Task<Guid> BranchAsync(PmsDbContext db)
    {
        // A branch of this test's own: another test deleting its branch must not collide with a shift
        // or an audit row this test left on a shared one.
        var branchId = Guid.NewGuid();
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO branches (id, code, name_en, name_ar)
            VALUES ({branchId}, {"SH-" + tag}, {"Shift " + tag}, {"فرع اختبار " + tag})
            """);
        return branchId;
    }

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
            INSERT INTO registers (id, branch_id, register_code, register_name, is_active)
            VALUES ({registerId}, {branchId}, 'TEST-REG', 'Test register', TRUE)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_containers (id, branch_id, register_id, name_en, name_ar, container_type, is_active)
            VALUES ({Guid.NewGuid()}, {branchId}, {registerId}, 'Test drawer', 'درج اختبار', 'DRAWER', TRUE)
            """);
        return registerId;
    }

    private sealed record ShiftNumbers(decimal Expected, decimal Actual, decimal Variance);

    private sealed record JournalLineRow(string AccountCode, decimal Debit, decimal Credit);
}
