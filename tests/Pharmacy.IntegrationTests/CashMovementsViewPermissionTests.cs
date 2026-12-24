using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The drawer's history needs finance.view, asked of the roles table: a user without it is refused with the
/// reason, not sent to a server for the same rows. The shift a cashier is standing in is deliberately not behind
/// this guard - the till needs it to sell - and the second test holds that line, because a permission guard that
/// stops a cashier taking money is worse than the gap it closes.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class CashMovementsViewPermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task The_drawer_history_is_refused_without_finance_view_and_read_with_it()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);

        var cashier = await NewUserAsync(db);
        var refused = await Gateway(seed, cashier).GetCashMovementsAsync(seed.ShiftId, CancellationToken.None);
        Assert.False(refused.IsSuccess);
        Assert.Equal(403, refused.StatusCode);
        Assert.Contains("finance.view", refused.Error!.Message);

        var accountant = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, accountant, "finance.view");
        var read = await Gateway(seed, accountant).GetCashMovementsAsync(seed.ShiftId, CancellationToken.None);
        Assert.True(read.IsSuccess, read.Error?.Message);
    }

    [Fact]
    public async Task The_shift_a_cashier_stands_in_is_not_behind_finance_view()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var cashier = await NewUserAsync(db);

        // No finance.view, and the till still reads its own shift: the guard above must not reach this.
        var shift = await Gateway(seed, cashier).GetCurrentShiftDetailAsync(CancellationToken.None);

        Assert.True(shift.IsSuccess, shift.Error?.Message);
    }

    private static ShiftGateway Gateway(SaleSeed.Seed seed, Guid userId) => new(new DemoApiClient(),
        () => new EfShiftRepository(NewContext()),
        new SessionContext { UserId = userId, BranchId = seed.BranchId },
        NewContext);

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"cash-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Cash user', TRUE)
            """);
        return id;
    }
}
