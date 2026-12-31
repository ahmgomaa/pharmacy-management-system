using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Expiry;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The expiry screen against a real database: the list is the shelf's working list and answers for anyone who
/// can open the screen, and the money beside each batch is inventory.view_cost's. The till holds inventory.view
/// and gets the list with no cost on it; the Inventory Manager holds the permission and gets both.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ExpiryCostVisibilityTests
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
    public async Task The_till_reads_the_expiry_list_without_the_cost_and_the_inventory_manager_reads_both()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var branchId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var medicineId = Guid.NewGuid();
        var taxRateId = Guid.NewGuid();
        var sku = "EXPCOST-" + tag;

        await using var db = NewContext();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO branches (id, code, name_en, name_ar)
            VALUES ({branchId}, {"BR-" + tag}, {"Branch " + tag}, {"فرع " + tag})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (id, tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxRateId}, {"TAX-" + tag}, 'No tax', 'بدون ضريبة', 0, DATE '2020-01-01')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, tax_rate_id, selling_price)
            VALUES ({medicineId}, {sku}, 'Expiry cost item', 'صنف تكلفة', {taxRateId}, 25)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision,
                                 effective_unit_cost, status)
            VALUES ({batchId}, {medicineId}, {"B-" + tag}, CURRENT_DATE + 10, 'DAY', 18, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand) VALUES ({branchId}, {batchId}, 40)
            """);

        try
        {
            var tillUser = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, username, password_hash, full_name)
                VALUES ({tillUser}, {"till-" + tag}, 'x', 'Till user')
                """);
            await PermissionGrants.GrantAsync(db, tillUser, "inventory.view");

            var managerUser = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, username, password_hash, full_name)
                VALUES ({managerUser}, {"shelf-" + tag}, 'x', 'Shelf manager')
                """);
            await PermissionGrants.GrantAsync(db, managerUser, "inventory.view", "inventory.view_cost");

            Func<IExpiryRepository> repository = () => new EfExpiryRepository(NewContext());

            var till = await new ExpiryGateway(repository,
                    new SessionContext { UserId = tillUser, BranchId = branchId }, null, NewContext)
                .GetAlertsAsync(90, CancellationToken.None);

            Assert.True(till.IsSuccess, till.Error?.Message);
            var tillRow = till.Value!.Single(row => row.BatchId == batchId);
            Assert.Null(tillRow.UnitCost);
            Assert.Equal(0m, tillRow.ValueAtRisk);

            var manager = await new ExpiryGateway(repository,
                    new SessionContext { UserId = managerUser, BranchId = branchId }, null, NewContext)
                .GetAlertsAsync(90, CancellationToken.None);

            Assert.True(manager.IsSuccess, manager.Error?.Message);
            var managerRow = manager.Value!.Single(row => row.BatchId == batchId);
            Assert.Equal(18m, managerRow.UnitCost);
            Assert.Equal(720m, managerRow.ValueAtRisk);

            // The screen asks the read, not the session's permission list, so the column and the rows cannot
            // disagree about which account is looking.
            var loc = new Loc();
            loc.SetLanguage(false);
            var tillScreen = new ExpiryViewModel(new DemoApiClient(), loc, null, null,
                new ExpiryGateway(repository, new SessionContext { UserId = tillUser, BranchId = branchId }, null,
                    NewContext));
            await tillScreen.LoadAsync();
            Assert.False(tillScreen.ShowsValueAtRisk);
            Assert.DoesNotContain("at risk", tillScreen.WindowSummary);

            var managerScreen = new ExpiryViewModel(new DemoApiClient(), loc, null, null,
                new ExpiryGateway(repository, new SessionContext { UserId = managerUser, BranchId = branchId }, null,
                    NewContext));
            await managerScreen.LoadAsync();
            Assert.True(managerScreen.ShowsValueAtRisk);
            Assert.Contains("at risk", managerScreen.WindowSummary);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM stock_balances WHERE batch_id = {batchId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM batches WHERE id = {batchId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM medicines WHERE id = {medicineId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tax_rates WHERE id = {taxRateId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM branches WHERE id = {branchId}");
        }
    }
}
