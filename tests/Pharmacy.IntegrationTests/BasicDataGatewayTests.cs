using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Modules.BasicData;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The categories screen, proved against the database: it reads and writes the terminal's own table, and it
/// refuses an account that does not hold the basic data permission. The screen used to reach a server whose
/// controller carried the permission as an attribute; in process nothing carries it, so the write asks the
/// roles table itself, and this is the test that proves it asks.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class BasicDataGatewayTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task Categories_are_read_and_written_in_process_and_an_account_without_the_permission_is_refused()
    {
        await using var db = NewContext();
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();

        // A cashier holds the till's permissions and none of the basic data ones. The screen is in front of
        // them - the menu is not the permission - so the gateway itself has to say no.
        var cashierId = await NewUserAsync(db, "Cashier");
        await PermissionGrants.GrantAsync(db, cashierId, "sales.create", "sales.view");

        var managerId = await NewUserAsync(db, "Manager");
        await PermissionGrants.GrantAsync(db, managerId, "basicdata.view", "basicdata.manage");

        var session = new SessionContext { UserId = cashierId, BranchId = branchId };
        var gateway = new InProcessBasicDataGateway(NewContext, session);

        var refusedRead = await gateway.GetCategoriesAsync(null, CancellationToken.None);
        Assert.False(refusedRead.IsSuccess);
        Assert.Equal(403, refusedRead.StatusCode);
        Assert.Equal("NOT_ALLOWED", refusedRead.Error!.Code);

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var name = "Refused " + suffix;
        var refusedWrite = await gateway.SaveCategoryAsync(
            new CategoryWrite(null, name, null, null, true, null), CancellationToken.None);
        Assert.False(refusedWrite.IsSuccess);
        Assert.Equal(403, refusedWrite.StatusCode);

        // And nothing landed: a refused write is a write that did not happen, not one that happened quietly.
        var written = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM categories WHERE name_en = {name}
            """).SingleAsync();
        Assert.Equal(0, written);

        // The manager holds the permission, so the same screen works.
        session.UserId = managerId;

        var arabic = "أدوية " + suffix;
        var created = await gateway.SaveCategoryAsync(new CategoryWrite(null, name, arabic, null, true, null),
            CancellationToken.None);
        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal(201, created.StatusCode);
        Assert.Equal(name, created.Value!.NameEn);
        Assert.Equal(arabic, created.Value.NameAr);

        // An empty search box is a null term, and it has to be a read like any other: the parameter needs its
        // type spelled out or the database refuses the statement and the screen shows a database error.
        var unfiltered = await gateway.GetCategoriesAsync(null, CancellationToken.None);
        Assert.True(unfiltered.IsSuccess, unfiltered.Error?.Message);
        Assert.Contains(unfiltered.Value!, row => row.Id == created.Value.Id);

        // Found by its Arabic name, which is how the pharmacist searches it.
        var found = await gateway.GetCategoriesAsync("أدوية", CancellationToken.None);
        Assert.True(found.IsSuccess, found.Error?.Message);
        Assert.Contains(found.Value!, row => row.Id == created.Value.Id);

        // The same name under the same parent is the duplicate the server refused.
        var duplicate = await gateway.SaveCategoryAsync(new CategoryWrite(null, name, null, null, true, null),
            CancellationToken.None);
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(409, duplicate.StatusCode);
        Assert.Equal("DUPLICATE_NAME", duplicate.Error!.Code);

        // A child under it comes back with its parent's name, and counts nothing yet.
        var child = await gateway.SaveCategoryAsync(
            new CategoryWrite(null, name + " child", null, created.Value.Id, true, null), CancellationToken.None);
        Assert.True(child.IsSuccess, child.Error?.Message);
        Assert.Equal(name, child.Value!.ParentName);
        Assert.Equal(0, child.Value.ProductCount);

        // A category cannot be its own parent.
        var ownParent = await gateway.SaveCategoryAsync(
            new CategoryWrite(child.Value.Id, child.Value.NameEn, null, child.Value.Id, true, child.Value.RowVersion),
            CancellationToken.None);
        Assert.False(ownParent.IsSuccess);
        Assert.Equal(400, ownParent.StatusCode);

        // Deactivating it moves the row version by one.
        var off = await gateway.SaveCategoryAsync(
            new CategoryWrite(child.Value.Id, child.Value.NameEn, null, created.Value.Id, false, child.Value.RowVersion),
            CancellationToken.None);
        Assert.True(off.IsSuccess, off.Error?.Message);
        Assert.False(off.Value!.IsActive);
        Assert.Equal(child.Value.RowVersion + 1, off.Value.RowVersion);

        // The version the editor opened with is now stale, and a stale edit is refused rather than silently
        // overwriting whatever the other person saved.
        var stale = await gateway.SaveCategoryAsync(
            new CategoryWrite(child.Value.Id, "renamed " + suffix, null, null, true, child.Value.RowVersion),
            CancellationToken.None);
        Assert.False(stale.IsSuccess);
        Assert.Equal(409, stale.StatusCode);
        Assert.Equal("ROW_VERSION_CONFLICT", stale.Error!.Code);
    }

    [Fact]
    public async Task The_six_basic_data_screens_read_their_lists_from_the_terminal()
    {
        // The five lists that were still reaching the API with an empty q= - companies, shelves, doctors,
        // couriers and the pharmacy's accounts - are drawn by screens that hold the terminal's own gateway.
        // This is the test that keeps them there: each screen loads with a gateway and no server in sight, and
        // the rows it draws are the rows in the table.
        await using var db = NewContext();
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();

        var managerId = await NewUserAsync(db, "Manager");
        await PermissionGrants.GrantAsync(db, managerId, "basicdata.view", "basicdata.manage");
        var session = new SessionContext { UserId = managerId, BranchId = branchId };
        var gateway = new InProcessBasicDataGateway(NewContext, session);
        var loc = new Pharmacy.Desktop.Core.Localization.Loc();
        loc.SetLanguage(false);

        var companies = new CompaniesViewModel(gateway, loc);
        var shelves = new StorageLocationsViewModel(gateway, loc);
        var doctors = new DoctorsViewModel(gateway, loc);
        var couriers = new CouriersViewModel(gateway, loc);
        var accounts = new PaymentAccountsViewModel(gateway, loc);

        var manufacturersBefore = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM manufacturers").SingleAsync();
        await companies.LoadAsync();
        await shelves.LoadAsync();
        await doctors.LoadAsync();
        await couriers.LoadAsync();
        await accounts.LoadAsync();

        var locations = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM storage_locations WHERE branch_id = {branchId}
            """).SingleAsync();

        // Every row the screen lists is a manufacturer in the table, and every manufacturer the table held when
        // the screen read is on the screen. The count is a range rather than an equality because another test
        // class can add one between the two reads, which is how a count comparison goes red on a clean tree.
        var listed = companies.Rows.Select(row => row.Name).ToList();
        var inTable = await db.Database.SqlQuery<string>(
            $"SELECT name_en AS \"Value\" FROM manufacturers").ToListAsync();
        Assert.All(listed, name => Assert.Contains(name, inTable));
        Assert.InRange(companies.Rows.Count, manufacturersBefore, inTable.Count);
        Assert.Equal(locations, shelves.Rows.Count);
        Assert.True(doctors.Rows.Count > 0);
        Assert.True(couriers.Rows.Count > 0);
        Assert.True(accounts.Rows.Count > 0);
    }

    private static async Task<Guid> NewUserAsync(PmsDbContext db, string fullName)
    {
        var id = Guid.NewGuid();
        var username = fullName.ToLowerInvariant() + "-" + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {username}, 'x', {fullName}, TRUE)
            """);
        return id;
    }
}
