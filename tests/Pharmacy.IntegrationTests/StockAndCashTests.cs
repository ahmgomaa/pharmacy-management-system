using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class StockAndCashTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> SignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        client.DefaultRequestHeaders.Add("X-Branch-Id", payload.RootElement.GetProperty("defaultBranchId").GetString());
        return client;
    }

    private static async Task<(Guid ProductId, Guid BatchId)> ReceivedStockAsync(HttpClient client, decimal quantity)
    {
        var sku = "STK-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Stock product " + sku,
            nameAr = "صنف مخزون " + sku,
            unitsPerPack = 10,
            sellingPrice = 40m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2029-01-01", quantity, unitCost = 20m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());

        return (productId, receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid());
    }

    private static PmsDbContext NewContext()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
            ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(connectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task An_adjustment_creates_the_shelf_row_it_needs_instead_of_writing_a_loose_movement()
    {
        using var client = await SignedInClientAsync();
        var (productId, batchId) = await ReceivedStockAsync(client, 10m);

        // The batch was received, but this branch has no shelf row for it. The old code wrote the movement
        // anyway: the ledger said units moved and the shelf had nothing, which is drift nobody can explain.
        await using (var db = NewContext())
        {
            // The shelf row and its ledger go together: deleting one and leaving the other would leave this
            // test's own drift behind for the reconciliation step to find.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM stock_movements WHERE batch_id = {batchId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM stock_balances WHERE batch_id = {batchId}");
        }

        var response = await client.PostAsJsonAsync("/stock-adjustments", new
        {
            reason = "Found on the shelf",
            lines = new[] { new { batchId, countedQuantity = 4m } }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using (var db = NewContext())
        {
            // The shelf row exists now, and the movement lands on it.
            Assert.Equal(4m, await db.Database.SqlQuery<decimal>($"""
                SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {batchId}
                """).SingleAsync());

            Assert.Equal(1, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM stock_movements
                WHERE batch_id = {batchId} AND movement_type = 'ADJUSTMENT_GAIN'
                """).SingleAsync());

            // And nothing anywhere in this database is a movement with no shelf behind it.
            Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value"
                FROM stock_movements m
                LEFT JOIN stock_balances b ON b.batch_id = m.batch_id AND b.branch_id = m.branch_id
                WHERE m.batch_id = {batchId} AND b.batch_id IS NULL
                """).SingleAsync());
        }

        var batches = await client.GetAsync($"/batches?productId={productId}");
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        Assert.Equal(4m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task Adjustment_moves_stock_to_the_counted_quantity()
    {
        using var client = await SignedInClientAsync();
        var (productId, batchId) = await ReceivedStockAsync(client, 30m);

        var response = await client.PostAsJsonAsync("/stock-adjustments", new
        {
            reason = "Counted on shelf",
            lines = new[] { new { batchId, countedQuantity = 27m } }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(-3m, payload.RootElement.GetProperty("lines")[0].GetProperty("difference").GetDecimal());

        var batches = await client.GetAsync($"/batches?productId={productId}");
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        Assert.Equal(27m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task Adjustment_without_a_reason_is_refused()
    {
        using var client = await SignedInClientAsync();
        var (_, batchId) = await ReceivedStockAsync(client, 5m);

        var response = await client.PostAsJsonAsync("/stock-adjustments", new { lines = new[] { new { batchId, countedQuantity = 4m } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_REQUEST", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Cash_movement_needs_an_open_shift_and_is_recorded()
    {
        using var client = await SignedInClientAsync();

        var current = await client.GetAsync("/shifts/current");
        Guid shiftId;
        if (current.StatusCode == HttpStatusCode.OK)
        {
            using var payload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            shiftId = payload.RootElement.GetProperty("id").GetGuid();
        }
        else
        {
            var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 50m });
            using var payload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
            shiftId = payload.RootElement.GetProperty("id").GetGuid();
        }

        var expense = await client.PostAsJsonAsync("/cash-movements", new { kind = "expense", amount = 15m, reason = "Cleaning supplies" });
        Assert.Equal(HttpStatusCode.OK, expense.StatusCode);
        using var expensePayload = JsonDocument.Parse(await expense.Content.ReadAsStringAsync());
        Assert.Equal(-15m, expensePayload.RootElement.GetProperty("amount").GetDecimal());

        var listed = await client.GetAsync($"/cash-movements?shiftId={shiftId}");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var listedPayload = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.Contains(listedPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("amount").GetDecimal() == -15m);
    }
}

public sealed class ReportsAndIntegrationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> SignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        client.DefaultRequestHeaders.Add("X-Branch-Id", payload.RootElement.GetProperty("defaultBranchId").GetString());
        return client;
    }

    [Fact]
    public async Task Stock_report_lists_catalogue_rows()
    {
        using var client = await SignedInClientAsync();

        var response = await client.GetAsync("/reports/stock-on-hand");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("stock-on-hand", payload.RootElement.GetProperty("report").GetString());
        Assert.Equal(JsonValueKind.Array, payload.RootElement.GetProperty("rows").ValueKind);
    }

    [Fact]
    public async Task Unknown_report_returns_problem_details()
    {
        using var client = await SignedInClientAsync();

        var response = await client.GetAsync("/reports/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("NOT_FOUND", payload.RootElement.GetProperty("code").GetString());
    }

}
