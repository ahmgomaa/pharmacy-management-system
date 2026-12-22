using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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

    [Fact]
    public async Task Integration_queue_is_readable()
    {
        using var client = await SignedInClientAsync();

        var response = await client.GetAsync("/integration/messages");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, payload.RootElement.GetProperty("items").ValueKind);
    }
}
