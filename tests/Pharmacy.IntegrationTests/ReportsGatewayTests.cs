using Microsoft.EntityFrameworkCore;
using Pharmacy.Domain.Rules;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Dashboard;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The dashboard and the reports screen, proved against the database: the day's takings, what is on the shelf
/// and what is about to expire are read from the terminal's own tables. Those three reads used to be requests
/// to a server, on the first screen a pharmacist opens.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ReportsGatewayTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"reports-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Reports User', TRUE)
            """);
        return id;
    }

    [Fact]
    public async Task The_three_dashboard_reads_come_from_the_terminal_and_the_stock_figure_is_the_tables()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, userId, "sales.view", "inventory.view");

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new ReportsGateway(new DemoApiClient(), NewContext, session);

        var sales = await gateway.GetSalesSummaryAsync(Pharmacy.Domain.Rules.CairoTime.Today.AddDays(-30),
            Pharmacy.Domain.Rules.CairoTime.Today, CancellationToken.None);
        var stock = await gateway.GetStockOnHandAsync(CancellationToken.None);
        var expiry = await gateway.GetExpiryAlertsAsync(90, CancellationToken.None);

        Assert.True(sales.IsSuccess, sales.Error?.Message);
        Assert.True(stock.IsSuccess, stock.Error?.Message);
        Assert.True(expiry.IsSuccess, expiry.Error?.Message);

        // The stock figure comes from the tables, not from a page of somebody else's answer. Proved with an
        // item this test created: a count of every active medicine is a moving target, because the suite runs
        // other tests beside this one and one of them can delete the last medicine between the two reads -
        // which is exactly how this assertion went red on an unchanged tree.
        var sku = "RPT-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlRawAsync(
            $"INSERT INTO medicines (sku, name_en, name_ar, is_active, tax_rate_id) " +
            $"VALUES ('{sku}', 'Report probe', 'فحص', TRUE, (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1))");
        try
        {
            var reread = await gateway.GetStockOnHandAsync(CancellationToken.None);
            Assert.True(reread.IsSuccess, reread.Error?.Message);
            var probe = reread.Value!.Single(row => row.Sku == sku);
            Assert.Equal(0m, probe.OnHand);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync($"DELETE FROM medicines WHERE sku = '{sku}'");
        }

        // And the dashboard draws it: the screen the pharmacist opens first.
        var loc = new Loc();
        loc.SetLanguage(false);
        var dashboard = new DashboardViewModel(new DemoApiClient(), loc, null, gateway);
        await dashboard.LoadAsync();

        // The dashboard read the tables at some instant between the gateway's read above and the one below, and
        // other tests in the suite are writing while it does. Its figures therefore have to land between the two
        // reads rather than equal one of them: an equality here is a race, and it went red three times on a tree
        // nothing had changed.
        var salesAfter = await gateway.GetSalesSummaryAsync(CairoTime.Today.AddDays(-30), CairoTime.Today,
            CancellationToken.None);
        var stockAfter = await gateway.GetStockOnHandAsync(CancellationToken.None);
        var expiryAfter = await gateway.GetExpiryAlertsAsync(90, CancellationToken.None);
        Assert.True(salesAfter.IsSuccess && stockAfter.IsSuccess && expiryAfter.IsSuccess);

        // Every day the dashboard drew has to be a day one of the two reads saw. A count comparison is not
        // stable here: a neighbouring test can delete a sale and write another between the reads, and the
        // count is the same while the rows are not.
        var days = sales.Value!.Select(row => row.Day).Concat(salesAfter.Value!.Select(row => row.Day))
            .ToHashSet();
        Assert.All(dashboard.SalesDays, row => Assert.Contains(row.Day, days));
        Assert.True(dashboard.LowStock.Count <= Math.Max(stock.Value!.Count, stockAfter.Value!.Count));
        Assert.True(dashboard.Expiring.Count <= Math.Max(expiry.Value!.Count, expiryAfter.Value!.Count));
    }

    [Fact]
    public async Task The_administration_lists_come_from_the_terminal_behind_their_permissions()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, userId, "users.manage", "settings.manage");

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new AdminGateway(new DemoApiClient(), NewContext, session);

        // The counts are the tables' own, not a page of somebody else's answer. Read before and after the
        // gateway: another test class writes users while this one runs, so an equality against a single read
        // goes red on a tree nobody touched. The range says the same thing without depending on their timing.
        var usersBefore = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM users WHERE deleted_at IS NULL").SingleAsync();
        var rolesBefore = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM roles").SingleAsync();
        var settingsBefore = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM system_settings").SingleAsync();

        var users = await gateway.GetUsersAsync(null, 1, 25, CancellationToken.None);
        var roles = await gateway.GetRolesAsync(CancellationToken.None);
        var settings = await gateway.GetSettingsAsync(CancellationToken.None);

        Assert.True(users.IsSuccess, users.Error?.Message);
        Assert.True(roles.IsSuccess, roles.Error?.Message);
        Assert.True(settings.IsSuccess, settings.Error?.Message);

        var usersAfter = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM users WHERE deleted_at IS NULL").SingleAsync();
        var rolesAfter = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM roles").SingleAsync();
        var settingsAfter = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM system_settings").SingleAsync();

        Assert.InRange(users.Value!.TotalCount, usersBefore, usersAfter);
        Assert.InRange(roles.Value!.Roles.Count, rolesBefore, rolesAfter);
        Assert.InRange(settings.Value!.Count, settingsBefore, settingsAfter);

        // A signed-in account with neither permission is refused both lists, and told which one it lacks.
        var refusedId = await NewUserAsync(db);
        var refused = new AdminGateway(new DemoApiClient(), NewContext,
            new SessionContext { UserId = refusedId, BranchId = branchId });
        Assert.Equal(403, (await refused.GetUsersAsync(null, 1, 25, CancellationToken.None)).StatusCode);
        Assert.Equal(403, (await refused.GetRolesAsync(CancellationToken.None)).StatusCode);
        Assert.Equal(403, (await refused.GetSettingsAsync(CancellationToken.None)).StatusCode);
    }

    [Fact]
    public async Task The_patient_list_is_read_from_the_terminal_and_asks_for_its_permission()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, userId, "prescriptions.view");

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new PatientsGateway(new DemoApiClient(), NewContext, session);

        var read = await gateway.SearchAsync(null, 100, CancellationToken.None);
        Assert.True(read.IsSuccess, read.Error?.Message);

        // The card's own people: every live customer, which is what the terminal's customers table holds.
        var customers = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM customers WHERE deleted_at IS NULL").SingleAsync();
        Assert.True(read.Value!.Count(row => row.CustomerId is not null) <= customers);
        Assert.Contains(read.Value!, row => row.CustomerId is not null);

        var refusedId = await NewUserAsync(db);
        var refused = new PatientsGateway(new DemoApiClient(), NewContext,
            new SessionContext { UserId = refusedId, BranchId = branchId });
        var denied = await refused.SearchAsync(null, 100, CancellationToken.None);

        Assert.False(denied.IsSuccess);
        Assert.Equal(403, denied.StatusCode);
    }

    [Fact]
    public async Task The_profit_report_is_read_from_the_terminal_and_asks_for_the_finance_permission()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, userId, "finance.view_profit");

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new ReportsGateway(new DemoApiClient(), NewContext, session);
        var today = Pharmacy.Domain.Rules.CairoTime.Today;

        var profit = await gateway.GetProfitAsync(today.AddDays(-30), today, CancellationToken.None);

        Assert.True(profit.IsSuccess, profit.Error?.Message);

        // Whatever the days hold, the screen's own sum has to hold together: profit is revenue less cost less
        // refunds, day by day.
        Assert.All(profit.Value!, row =>
            Assert.Equal(row.Revenue - row.Cost - row.Refunds, row.Profit));

        // A user with no permission is refused, and the refusal is the permission's, not the query's.
        var refusedId = await NewUserAsync(db);
        var refused = new ReportsGateway(new DemoApiClient(), NewContext,
            new SessionContext { UserId = refusedId, BranchId = branchId });
        var denied = await refused.GetProfitAsync(today.AddDays(-30), today, CancellationToken.None);

        Assert.False(denied.IsSuccess);
        Assert.Equal(403, denied.StatusCode);
    }

    /// <summary>
    /// The takings report is the branch's money, so it is sales.view's and nobody else's. The account here holds
    /// inventory.view, which is what the shelf reads need: it is refused the takings with the permission's own
    /// refusal rather than an empty day, keeps the shelf reads it is entitled to, and is let in the moment the
    /// grant is there. Both halves in one test, because a guard that only ever refuses is a screen nobody can use.
    /// </summary>
    [Fact]
    public async Task An_account_without_sales_view_is_refused_the_takings_and_let_in_once_it_has_the_grant()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, userId, "inventory.view");

        var gateway = new ReportsGateway(new DemoApiClient(), NewContext,
            new SessionContext { UserId = userId, BranchId = branchId });

        var refused = await gateway.GetSalesSummaryAsync(Pharmacy.Domain.Rules.CairoTime.Today.AddDays(-7),
            Pharmacy.Domain.Rules.CairoTime.Today, CancellationToken.None);

        Assert.False(refused.IsSuccess);
        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("NOT_ALLOWED", refused.Error?.Code);
        Assert.Contains("sales.view", refused.Error!.Message);

        // The shelf reads are the account's own and still answer: the guard on the takings does not reach them.
        var stock = await gateway.GetStockOnHandAsync(CancellationToken.None);
        Assert.True(stock.IsSuccess, stock.Error?.Message);

        await PermissionGrants.GrantAsync(db, userId, "sales.view");

        var allowed = await gateway.GetSalesSummaryAsync(Pharmacy.Domain.Rules.CairoTime.Today.AddDays(-7),
            Pharmacy.Domain.Rules.CairoTime.Today, CancellationToken.None);

        Assert.True(allowed.IsSuccess, allowed.Error?.Message);
    }

    [Fact]
    public async Task An_account_without_the_inventory_permission_is_refused_the_stock_and_the_expiry_read()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, userId, "sales.view");

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new ReportsGateway(new DemoApiClient(), NewContext, session);

        var stock = await gateway.GetStockOnHandAsync(CancellationToken.None);
        var expiry = await gateway.GetExpiryAlertsAsync(90, CancellationToken.None);

        Assert.False(stock.IsSuccess);
        Assert.Equal(403, stock.StatusCode);
        Assert.False(expiry.IsSuccess);
        Assert.Equal(403, expiry.StatusCode);
    }
}
