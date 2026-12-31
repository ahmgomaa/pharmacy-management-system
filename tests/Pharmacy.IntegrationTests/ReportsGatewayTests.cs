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

    /// <summary>
    /// A user holding one of the roles the seeder creates, by name. The role's own grants are what the guards
    /// read, so a test that names the role proves what that person at the counter can see, not what a
    /// permission written for the test would let through.
    /// </summary>
    private static async Task<Guid> NewUserInRoleAsync(PmsDbContext db, string roleName)
    {
        var id = await NewUserAsync(db);
        var attached = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO user_roles (user_id, role_id)
            SELECT {id}, id FROM roles WHERE name = {roleName}
            """);
        Assert.True(attached == 1, $"the seeded role '{roleName}' is not in this database");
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
        var gateway = new ReportsGateway(() => new SqlReportsStore(NewContext, session));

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
        var gateway = new AdminGateway(() => new SqlAdminStore(NewContext, session), session, NewContext);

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
        var refused = new AdminGateway(() => new SqlAdminStore(NewContext,
                new SessionContext { UserId = refusedId, BranchId = branchId }),
            new SessionContext { UserId = refusedId, BranchId = branchId }, NewContext);
        Assert.Equal(403, (await refused.GetUsersAsync(null, 1, 25, CancellationToken.None)).StatusCode);
        Assert.Equal(403, (await refused.GetRolesAsync(CancellationToken.None)).StatusCode);
        Assert.Equal(403, (await refused.GetSettingsAsync(CancellationToken.None)).StatusCode);
    }

    /// <summary>
    /// The patient card is a person's prescription history, so both reads on it - the list and one person's
    /// card - are prescriptions.view's. One account, both halves: refused with the permission's own code and
    /// nothing returned, then let in the moment the grant is written. A guard that refuses everybody would
    /// pass the first half and fail the second, which is why they are in the same test.
    /// </summary>
    [Fact]
    public async Task The_patient_card_is_refused_without_prescriptions_view_and_let_in_once_it_has_the_grant()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var patient = await NewPrescriptionPatientAsync(db, branchId);

        // The card's key for somebody who never became a customer is the lowercased name the list shows.
        var cardKey = "name:" + patient.ToLowerInvariant();

        var userId = await NewUserAsync(db);
        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new PatientsGateway(() => new SqlPatientsStore(NewContext, session));

        var refusedList = await gateway.SearchAsync(patient, 100, CancellationToken.None);
        Assert.False(refusedList.IsSuccess);
        Assert.Equal(403, refusedList.StatusCode);
        Assert.Equal("NOT_ALLOWED", refusedList.Error?.Code);
        Assert.Contains("prescriptions.view", refusedList.Error!.Message);

        var refusedCard = await gateway.GetCardAsync(cardKey, CancellationToken.None);
        Assert.False(refusedCard.IsSuccess);
        Assert.Equal(403, refusedCard.StatusCode);
        Assert.Equal("NOT_ALLOWED", refusedCard.Error?.Code);

        await PermissionGrants.GrantAsync(db, userId, "prescriptions.view");

        var read = await gateway.SearchAsync(patient, 100, CancellationToken.None);
        Assert.True(read.IsSuccess, read.Error?.Message);

        // The person whose prescription was written is on the list - the card's other kind of person, one who
        // never became a customer - and their card opens.
        Assert.Contains(read.Value!, row => row.Name == patient);
        var card = await gateway.GetCardAsync(cardKey, CancellationToken.None);
        Assert.True(card.IsSuccess, card.Error?.Message);
    }

    /// <summary>A prescription for someone who is not a customer: the card's other kind of person.</summary>
    private static async Task<string> NewPrescriptionPatientAsync(PmsDbContext db, Guid branchId)
    {
        var patient = "Card Patient " + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescriptions (id, prescription_number, branch_id, patient_name, prescriber_name,
                                       issue_date, valid_until, refills_allowed, refills_used, status)
            VALUES ({Guid.NewGuid()}, {"RX-" + Guid.NewGuid().ToString("N")[..10]}, {branchId}, {patient},
                    'Dr Card', CURRENT_DATE, CURRENT_DATE + 30, 1, 0, 'PENDING')
            """);
        return patient;
    }

    [Fact]
    public async Task The_profit_report_is_read_from_the_terminal_and_asks_for_the_finance_permission()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, userId, "finance.view_profit");

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new ReportsGateway(() => new SqlReportsStore(NewContext, session));
        var today = Pharmacy.Domain.Rules.CairoTime.Today;

        var profit = await gateway.GetProfitAsync(today.AddDays(-30), today, CancellationToken.None);

        Assert.True(profit.IsSuccess, profit.Error?.Message);

        // Whatever the days hold, the screen's own sum has to hold together: profit is revenue less cost less
        // refunds, day by day.
        Assert.All(profit.Value!, row =>
            Assert.Equal(row.Revenue - row.Cost - row.Refunds, row.Profit));

        // A user with no permission is refused, and the refusal is the permission's, not the query's.
        var refusedId = await NewUserAsync(db);
        var refused = new ReportsGateway(() => new SqlReportsStore(NewContext,
            new SessionContext { UserId = refusedId, BranchId = branchId }));
        var denied = await refused.GetProfitAsync(today.AddDays(-30), today, CancellationToken.None);

        Assert.False(denied.IsSuccess);
        Assert.Equal(403, denied.StatusCode);
    }

    /// <summary>
    /// The profit report is the branch's margins: cost, refunds and the difference. It is finance.view_profit's
    /// and nobody else's, so the person at the till - the Cashier role, which holds sales.view and inventory.view
    /// and can open the Reports screen - is refused it, and the accountant, whose role holds the permission,
    /// reads it. Both halves in one test, because a guard that only ever refuses is a screen nobody can use.
    /// </summary>
    [Fact]
    public async Task A_cashier_is_refused_the_profit_report_and_the_accountant_reads_it()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var cashier = await NewUserInRoleAsync(db, "Cashier");
        var accountant = await NewUserInRoleAsync(db, "Accountant");
        var today = Pharmacy.Domain.Rules.CairoTime.Today;

        var refused = await new ReportsGateway(() => new SqlReportsStore(NewContext,
                new SessionContext { UserId = cashier, BranchId = branchId }))
            .GetProfitAsync(today.AddDays(-30), today, CancellationToken.None);

        Assert.False(refused.IsSuccess);
        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("NOT_ALLOWED", refused.Error?.Code);
        Assert.Contains("finance.view_profit", refused.Error!.Message);

        var allowed = await new ReportsGateway(() => new SqlReportsStore(NewContext,
                new SessionContext { UserId = accountant, BranchId = branchId }))
            .GetProfitAsync(today.AddDays(-30), today, CancellationToken.None);

        Assert.True(allowed.IsSuccess, allowed.Error?.Message);
    }

    /// <summary>
    /// The purchase cost on the expiry report is inventory.view_cost's, not the shelf list's. The till holds
    /// inventory.view and opens the report for the expiry dates, and the cost comes back empty for it; the
    /// Inventory Manager holds inventory.view_cost and reads the same batch's cost. One batch, made here, so
    /// the two answers are about the same row rather than about whatever the catalogue held.
    /// </summary>
    [Fact]
    public async Task The_expiry_report_holds_the_purchase_cost_back_from_the_till_and_gives_it_to_the_inventory_manager()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var sku = "COST-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var today = Pharmacy.Domain.Rules.CairoTime.Today;
        var batchId = Guid.NewGuid();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, is_active, tax_rate_id)
            VALUES ({sku}, 'Cost probe', 'تكلفة', TRUE, (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1))
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision,
                                 effective_unit_cost, status)
            SELECT {batchId}, id, 'COST-1', {today.AddDays(30)}, 'DAY', 12.34, 'ACTIVE'
            FROM medicines WHERE sku = {sku}
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand) VALUES ({branchId}, {batchId}, 5)
            """);

        try
        {
            var cashier = await NewUserInRoleAsync(db, "Cashier");
            var till = await new ReportsGateway(() => new SqlReportsStore(NewContext,
                    new SessionContext { UserId = cashier, BranchId = branchId }))
                .GetExpiryAlertsAsync(90, CancellationToken.None);

            Assert.True(till.IsSuccess, till.Error?.Message);
            Assert.Null(till.Value!.Single(row => row.BatchId == batchId).UnitCost);

            var manager = await NewUserInRoleAsync(db, "Inventory Manager");
            var shelf = await new ReportsGateway(() => new SqlReportsStore(NewContext,
                    new SessionContext { UserId = manager, BranchId = branchId }))
                .GetExpiryAlertsAsync(90, CancellationToken.None);

            Assert.True(shelf.IsSuccess, shelf.Error?.Message);
            Assert.Equal(12.34m, shelf.Value!.Single(row => row.BatchId == batchId).UnitCost);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM stock_balances WHERE batch_id = {batchId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM batches WHERE id = {batchId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM medicines WHERE sku = {sku}");
        }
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

        var gateway = new ReportsGateway(() => new SqlReportsStore(NewContext,
            new SessionContext { UserId = userId, BranchId = branchId }));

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
        var gateway = new ReportsGateway(() => new SqlReportsStore(NewContext, session));

        var stock = await gateway.GetStockOnHandAsync(CancellationToken.None);
        var expiry = await gateway.GetExpiryAlertsAsync(90, CancellationToken.None);

        Assert.False(stock.IsSuccess);
        Assert.Equal(403, stock.StatusCode);
        Assert.False(expiry.IsSuccess);
        Assert.Equal(403, expiry.StatusCode);
    }
}
