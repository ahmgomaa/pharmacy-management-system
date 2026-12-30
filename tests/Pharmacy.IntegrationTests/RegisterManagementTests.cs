using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The registers tab's writes, against the real tables: a register and the drawer it owns arrive together, a
/// second register with the same code is refused, and a register with an open shift cannot be turned off.
/// The first of those is the defect the tab was added for - the drawer and shift screens open a till against
/// a register, and a register added without a drawer is a till that lists and then refuses to open.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class RegisterManagementTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static async Task<(Guid BranchId, Guid UserId)> SeedBranchAsync(PmsDbContext db, string tag)
    {
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name) VALUES ({userId}, {"reg-" + tag}, 'x', 'Register test')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO branches (id, code, name_en, name_ar) VALUES ({branchId}, {"BR-" + tag}, {"Branch " + tag}, {"فرع " + tag})
            """);

        return (branchId, userId);
    }

    [Fact]
    public async Task Adding_a_register_adds_the_drawer_its_shift_opens_against()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using var db = NewContext();
        var (branchId, _) = await SeedBranchAsync(db, tag);

        var repository = new EfRegisterRepository(db);
        var created = await repository.CreateAsync(branchId, "POS-" + tag, "Counter " + tag);

        Assert.True(created.Success, created.ErrorMessage);
        Assert.NotNull(created.Register);
        Assert.Equal("POS-" + tag, created.Register!.RegisterCode);
        Assert.False(string.IsNullOrWhiteSpace(created.Register.DrawerName));

        var drawers = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cash_containers
            WHERE register_id = {created.Register.Id} AND container_type = 'DRAWER' AND is_active
            """).SingleAsync();

        Assert.Equal(1, drawers);

        // The list the screen reads carries the same drawer, so the row and the database agree.
        var listed = await repository.ListAsync(branchId);
        Assert.Contains(listed, row => row.Id == created.Register.Id && row.DrawerName is not null);
    }

    [Fact]
    public async Task A_second_register_with_the_same_code_is_refused()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using var db = NewContext();
        var (branchId, _) = await SeedBranchAsync(db, tag);

        var repository = new EfRegisterRepository(db);
        var first = await repository.CreateAsync(branchId, "POS-" + tag, "Counter " + tag);
        var second = await repository.CreateAsync(branchId, "pos-" + tag, "Another counter " + tag);

        Assert.True(first.Success, first.ErrorMessage);
        Assert.False(second.Success);
        Assert.Equal("DUPLICATE_REGISTER", second.ErrorCode);
    }

    [Fact]
    public async Task A_register_with_an_open_shift_cannot_be_turned_off()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using var db = NewContext();
        var (branchId, userId) = await SeedBranchAsync(db, tag);

        var repository = new EfRegisterRepository(db);
        var created = await repository.CreateAsync(branchId, "POS-" + tag, "Counter " + tag);
        Assert.True(created.Success, created.ErrorMessage);
        var register = created.Register!;

        // A shift opened on the register through the same path the shift screen uses.
        var shifts = new EfShiftRepository(db);
        var opened = await shifts.OpenAsync(branchId, userId, register.Id, 0m);
        Assert.True(opened.Success, opened.ErrorMessage);

        var refused = await repository.UpdateAsync(branchId, register.Id, register.RegisterName, false,
            register.RowVersion);

        Assert.False(refused.Success);
        Assert.Equal("REGISTER_IN_SHIFT", refused.ErrorCode);

        // Renaming it is still allowed, and turning it off once the shift is closed works.
        var renamed = await repository.UpdateAsync(branchId, register.Id, "Counter renamed " + tag, true,
            register.RowVersion);
        Assert.True(renamed.Success, renamed.ErrorMessage);
        Assert.Equal("Counter renamed " + tag, renamed.Register!.RegisterName);

        await shifts.CloseAsync(opened.Shift!.Id, userId, 0m);
        var closed = await repository.GetAsync(branchId, register.Id);
        var off = await repository.UpdateAsync(branchId, register.Id, "Counter renamed " + tag, false,
            closed!.RowVersion);

        Assert.True(off.Success, off.ErrorMessage);
        Assert.False(off.Register!.IsActive);
    }
}
