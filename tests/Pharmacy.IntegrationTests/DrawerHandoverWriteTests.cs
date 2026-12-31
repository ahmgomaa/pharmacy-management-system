using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The shift handover the schema has always carried and nothing wrote. A handover is a signature on the drawer:
/// the expected cash is the shift's own arithmetic, the counted amount is what the person giving it up says is
/// there, and the variance is the difference the two of them signed. The tests check the row, the arithmetic and
/// the two refusals that make the row worth reading - a drawer handed to oneself, and one handed over after the
/// shift is closed.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class DrawerHandoverWriteTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task A_handover_carries_the_shifts_expected_cash_the_counted_amount_and_the_difference()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var incomingId = await NewUserAsync(db, "Handover receiver");

        try
        {
            // The drawer this shift inherited, so the expected figure is not a zero that any answer would match.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cash_sessions SET opening_amount = 500 WHERE id = {seed.ShiftId}
                """);

            var repository = new EfDrawerHandoverWriteRepository(db);
            var result = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, incomingId, 480m, "morning to evening"));

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(500m, result.ExpectedAmount);
            Assert.Equal(480m, result.CountedAmount);
            Assert.Equal(-20m, result.Variance);
            Assert.Equal("Handover receiver", result.IncomingName);

            var row = await db.Database.SqlQuery<HandoverRow>($"""
                SELECT cash_session_id AS "ShiftId", outgoing_user_id AS "OutgoingId",
                       incoming_user_id AS "IncomingId", expected_amount AS "Expected",
                       counted_amount AS "Counted", variance AS "Variance", notes AS "Notes"
                FROM drawer_handovers WHERE id = {result.HandoverId}
                """).SingleAsync();

            Assert.Equal(seed.ShiftId, row.ShiftId);
            Assert.Equal(seed.UserId, row.OutgoingId);
            Assert.Equal(incomingId, row.IncomingId);
            Assert.Equal(500m, row.Expected);
            Assert.Equal(480m, row.Counted);
            Assert.Equal(-20m, row.Variance);
            Assert.Equal("morning to evening", row.Notes);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM drawer_handovers WHERE cash_session_id = {0}", seed.ShiftId);
            await CleanUpAsync(incomingId);
        }
    }

    [Fact]
    public async Task The_same_person_cannot_hand_the_drawer_to_themselves_and_a_closed_shift_has_no_drawer()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var incomingId = await NewUserAsync(db, "Handover other");
        var repository = new EfDrawerHandoverWriteRepository(db);

        try
        {
            var toSelf = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, seed.UserId, 100m));
            Assert.False(toSelf.Success);
            Assert.Equal("INVALID_REQUEST", toSelf.ErrorCode);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cash_sessions SET status = 'CLOSED', closed_at = NOW() WHERE id = {seed.ShiftId}
                """);

            var closed = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, incomingId, 100m));
            Assert.False(closed.Success);
            Assert.Equal("SHIFT_CLOSED", closed.ErrorCode);

            // Neither refusal wrote a row.
            var rows = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM drawer_handovers WHERE cash_session_id = {seed.ShiftId}
                """).SingleAsync();
            Assert.Equal(0, rows);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cash_sessions SET status = 'OPEN', closed_at = NULL WHERE id = {seed.ShiftId}
                """);
            await CleanUpAsync(incomingId);
        }
    }

    private sealed record HandoverRow(Guid ShiftId, Guid OutgoingId, Guid IncomingId, decimal Expected,
        decimal Counted, decimal Variance, string? Notes);

    /// <summary>
    /// A user whose id sorts after every other one. SaleSeed grants the money permissions to the first user by
    /// id, so a test account that could sort first would take those grants and then be deleted along with them,
    /// leaving whichever test was handed that id holding nothing.
    /// </summary>
    private static Guid NewUserId() => new("ffffffff-ffff-ffff-ffff-" + Guid.NewGuid().ToString("N")[..12]);

    private static async Task<Guid> NewUserAsync(PmsDbContext db, string fullName)
    {
        var id = NewUserId();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"handover-" + Guid.NewGuid().ToString("N")[..8]}, 'x', {fullName}, TRUE)
            """);
        return id;
    }

    private static async Task CleanUpAsync(Guid userId)
    {
        await using var db = NewContext();
        await db.Database.ExecuteSqlRawAsync("DELETE FROM user_roles WHERE user_id = {0}", userId);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", userId);
    }
    /// <summary>
    /// Only the person holding the drawer can hand it on: the shift's opener until a handover names somebody
    /// else, then that person. Anybody else is signing for money they are not carrying.
    /// </summary>
    [Fact]
    public async Task Only_the_person_holding_the_drawer_hands_it_on()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var incomingId = await NewUserAsync(db, "Handover second holder");

        try
        {
            var repository = new EfDrawerHandoverWriteRepository(db);

            // The receiver is not holding the drawer, so they cannot hand it on.
            var stranger = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                incomingId, seed.UserId, 0m));
            Assert.False(stranger.Success);
            Assert.Equal("NOT_HOLDING_DRAWER", stranger.ErrorCode);

            var handed = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, incomingId, 0m));
            Assert.True(handed.Success, handed.ErrorMessage);

            // The drawer moved: the first holder cannot hand it on a second time, and the new holder can.
            var again = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, incomingId, 0m));
            Assert.False(again.Success);
            Assert.Equal("NOT_HOLDING_DRAWER", again.ErrorCode);

            var onward = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                incomingId, seed.UserId, 0m));
            Assert.True(onward.Success, onward.ErrorMessage);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM drawer_handovers WHERE cash_session_id = {0}", seed.ShiftId);
            await CleanUpAsync(incomingId);
        }
    }

    /// <summary>
    /// A handover that does not count to the shift's own figure is a difference two people are signing, so it
    /// needs a note to say why.
    /// </summary>
    [Fact]
    public async Task A_variance_needs_a_note()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var incomingId = await NewUserAsync(db, "Handover variance");

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cash_sessions SET opening_amount = 500 WHERE id = {seed.ShiftId}
                """);

            var repository = new EfDrawerHandoverWriteRepository(db);
            var unexplained = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, incomingId, 480m));
            Assert.False(unexplained.Success);
            Assert.Equal("VARIANCE_NEEDS_NOTE", unexplained.ErrorCode);

            var explained = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, incomingId, 480m, "20 short, refunded a customer in cash"));
            Assert.True(explained.Success, explained.ErrorMessage);
            Assert.Equal(-20m, explained.Variance);

            var rows = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM drawer_handovers WHERE cash_session_id = {seed.ShiftId}
                """).SingleAsync();
            Assert.Equal(1, rows);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM drawer_handovers WHERE cash_session_id = {0}", seed.ShiftId);
            await CleanUpAsync(incomingId);
        }
    }

    /// <summary>
    /// A handover sent twice - two presses, or a retry after a dropped connection - is one signature. The client
    /// sends a request id with it, and the retry answers with the row the first one wrote.
    /// </summary>
    [Fact]
    public async Task The_same_request_id_is_one_handover()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var incomingId = await NewUserAsync(db, "Handover twice");

        try
        {
            var repository = new EfDrawerHandoverWriteRepository(db);
            var requestId = Guid.NewGuid();
            var first = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, incomingId, 0m, null, requestId));
            Assert.True(first.Success, first.ErrorMessage);

            var retried = await repository.RecordAsync(new HandoverWriteRequest(seed.ShiftId, seed.BranchId,
                seed.UserId, incomingId, 0m, null, requestId));
            Assert.True(retried.Success, retried.ErrorMessage);
            Assert.Equal(first.HandoverId, retried.HandoverId);

            var rows = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM drawer_handovers WHERE cash_session_id = {seed.ShiftId}
                """).SingleAsync();
            Assert.Equal(1, rows);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM drawer_handovers WHERE cash_session_id = {0}", seed.ShiftId);
            await CleanUpAsync(incomingId);
        }
    }

}
