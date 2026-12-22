using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

public sealed class PurchasingTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<(Guid ProductId, Guid BatchId)> StockAsync(HttpClient client, decimal quantity)
    {
        var sku = "BUY-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Buy product " + sku,
            nameAr = "صنف شراء " + sku,
            unitsPerPack = 10,
            sellingPrice = 70m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2027-01-01", quantity, unitCost = 50m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return (productId, receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Purchase_order_is_created_with_its_lines()
    {
        using var client = await SignedInClientAsync();
        var (productId, _) = await StockAsync(client, 1m);

        var order = await client.PostAsJsonAsync("/purchase-orders", new
        {
            expectedDate = "2027-02-01",
            notes = "Monthly restock",
            lines = new[] { new { productId, quantity = 12m, unitCost = 45m } }
        });

        Assert.Equal(HttpStatusCode.OK, order.StatusCode);
        using var payload = JsonDocument.Parse(await order.Content.ReadAsStringAsync());
        Assert.StartsWith("PO-", payload.RootElement.GetProperty("orderNumber").GetString());
        Assert.Equal(540m, payload.RootElement.GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Purchase_order_without_lines_is_refused()
    {
        using var client = await SignedInClientAsync();

        var order = await client.PostAsJsonAsync("/purchase-orders", new { lines = Array.Empty<object>() });

        Assert.Equal(HttpStatusCode.BadRequest, order.StatusCode);
    }

    [Fact]
    public async Task Expiry_return_takes_stock_out_and_credits_the_supplier()
    {
        using var client = await SignedInClientAsync();
        var (productId, batchId) = await StockAsync(client, 6m);

        var supplierReturn = await client.PostAsJsonAsync("/supplier-returns", new
        {
            returnType = "EXPIRY",
            reason = "Short expiry",
            lines = new[] { new { batchId, quantity = 4m } }
        });

        Assert.Equal(HttpStatusCode.OK, supplierReturn.StatusCode);
        using var payload = JsonDocument.Parse(await supplierReturn.Content.ReadAsStringAsync());
        Assert.Equal(200m, payload.RootElement.GetProperty("totalCredit").GetDecimal());

        var batches = await client.GetAsync($"/batches?productId={productId}");
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        Assert.Equal(2m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());

        var tooMany = await client.PostAsJsonAsync("/supplier-returns", new
        {
            reason = "Too many",
            lines = new[] { new { batchId, quantity = 99m } }
        });
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);
        using var tooManyPayload = JsonDocument.Parse(await tooMany.Content.ReadAsStringAsync());
        Assert.Equal("OUT_OF_STOCK", tooManyPayload.RootElement.GetProperty("code").GetString());
    }
}
