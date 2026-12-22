using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// SCAFFOLDING, and it goes when the API does. The sale write was ported from the controller line by line,
/// and the only reliable specification for those four hundred lines is what they currently do. So the same
/// sale runs twice - once through the controller, once through the repository - on two identical items, and
/// the resulting rows are compared field by field. A difference here is a defect in the port.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SalePortDifferentialTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static async Task<(Guid BatchId, Guid ProductId)> IdenticalItemAsync(PmsDbContext db, Guid branchId,
        string label)
    {
        var batchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var sku = "D" + Guid.NewGuid().ToString("N")[..10];

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            SELECT {productId}, {sku}, {label}, 'صنف مقارنة', 10, 100,
                   (SELECT id FROM tax_rates ORDER BY effective_from DESC LIMIT 1)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {productId}, {sku}, DATE '2030-01-01', 'DAY', 50, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved) VALUES ({branchId}, {batchId}, 20, 0)
            """);
        // The opening balance needs its movement too, or the reconciliation check sees drift that the
        // fixture created rather than the code under test.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                         reference_type, reference_id, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 20, 50, 'TEST', {batchId},
                    (SELECT id FROM users WHERE username = 'admin' LIMIT 1))
            """);
        return (batchId, productId);
    }

    private sealed record SaleFacts(decimal Subtotal, decimal Discount, decimal Tax, decimal Total, string Status,
        string PaymentMethod, decimal PaymentAmount, decimal StockLeft, decimal LineTotal);

    private static async Task<SaleFacts> FactsAsync(PmsDbContext db, Guid branchId, Guid saleId, Guid batchId)
    {
        var sale = await db.Database.SqlQuery<SaleRowFacts>($"""
            SELECT subtotal AS "Subtotal", discount_amount AS "Discount", tax_amount AS "Tax",
                   total_amount AS "Total", payment_status AS "Status"
            FROM sales WHERE id = {saleId}
            """).SingleAsync();
        var payment = await db.Database.SqlQuery<PaymentFacts>($"""
            SELECT payment_method AS "Method", amount AS "Amount" FROM sale_payments WHERE sale_id = {saleId} LIMIT 1
            """).SingleAsync();
        var stock = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
            FROM stock_balances WHERE batch_id = {batchId} AND branch_id = {branchId}
            """).SingleAsync();
        var lineTotal = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(line_total), 0)::numeric AS "Value" FROM sale_items WHERE sale_id = {saleId}
            """).SingleAsync();

        return new SaleFacts(sale.Subtotal, sale.Discount, sale.Tax, sale.Total, sale.Status, payment.Method,
            payment.Amount, stock, lineTotal);
    }

    [Fact]
    public async Task The_same_sale_through_the_controller_and_through_the_repository_leaves_the_same_rows()
    {
        await using var db = NewContext();
        var branchId = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1")
            .FirstAsync();
        var userId = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1").FirstAsync();
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, userId, 0m, null);

        var viaServer = await IdenticalItemAsync(db, branchId, "Differential through the controller");
        var viaRepository = await IdenticalItemAsync(db, branchId, "Differential through the repository");

        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        login.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        client.DefaultRequestHeaders.Add("X-Branch-Id", branchId.ToString());

        var response = await client.PostAsJsonAsync("/sales", new
        {
            shiftId = shift.Id,
            lines = new[] { new { batchId = viaServer.BatchId, units = 3m } },
            payments = new[] { new { method = "CASH", amount = 1000m } }
        });
        response.EnsureSuccessStatusCode();
        using var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var serverSaleId = created.RootElement.GetProperty("id").GetGuid();

        var repository = new EfSaleWriteRepository(db);
        var posted = await repository.CreateAsync(new SaleWriteRequest(shift.Id, branchId, userId,
            [new SaleWriteLine(viaRepository.BatchId, 3m)],
            [new SaleWritePayment("CASH", 1000m)]));
        Assert.True(posted.Success, posted.ErrorMessage);

        var serverFacts = await FactsAsync(db, branchId, serverSaleId, viaServer.BatchId);
        var repositoryFacts = await FactsAsync(db, branchId, posted.SaleId, viaRepository.BatchId);

        Assert.Equal(serverFacts.Subtotal, repositoryFacts.Subtotal);
        Assert.Equal(serverFacts.Discount, repositoryFacts.Discount);
        Assert.Equal(serverFacts.Tax, repositoryFacts.Tax);
        Assert.Equal(serverFacts.Total, repositoryFacts.Total);
        Assert.Equal(serverFacts.Status, repositoryFacts.Status);
        Assert.Equal(serverFacts.PaymentMethod, repositoryFacts.PaymentMethod);
        Assert.Equal(serverFacts.PaymentAmount, repositoryFacts.PaymentAmount);
        Assert.Equal(serverFacts.StockLeft, repositoryFacts.StockLeft);
        Assert.Equal(serverFacts.LineTotal, repositoryFacts.LineTotal);
    }

    private sealed record SaleRowFacts(decimal Subtotal, decimal Discount, decimal Tax, decimal Total, string Status);

    private sealed record PaymentFacts(string Method, decimal Amount);
}
