using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class ReceivingAndQuarantineTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> SignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new { username = "admin", password = "Admin#2026" });
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        client.DefaultRequestHeaders.Add("X-Branch-Id", payload.RootElement.GetProperty("defaultBranchId").GetString());
        return client;
    }

    private static async Task<Guid> ProductAsync(HttpClient client)
    {
        var sku = "RCV-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Receiving product " + sku,
            nameAr = "صنف استلام " + sku,
            unitsPerPack = 1,
            sellingPrice = 50m
        });
        product.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_receipt_against_an_order_moves_the_order_status()
    {
        using var client = await SignedInClientAsync();
        var productId = await ProductAsync(client);

        var order = await client.PostAsJsonAsync("/purchase-orders", new
        {
            expectedDate = "2027-04-01",
            lines = new[] { new { productId, quantity = 10m, unitCost = 20m } }
        });
        order.EnsureSuccessStatusCode();
        using var orderPayload = JsonDocument.Parse(await order.Content.ReadAsStringAsync());
        var orderNumber = orderPayload.RootElement.GetProperty("orderNumber").GetString();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            purchaseOrderNumber = orderNumber,
            lines = new[]
            {
                new { productId, batchNumber = "R-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2027-12-01", quantity = 4m, unitCost = 20m }
            }
        });
        var body = await receipt.Content.ReadAsStringAsync();
        Assert.True(receipt.IsSuccessStatusCode, body);

        using var receiptPayload = JsonDocument.Parse(body);
        var root = receiptPayload.RootElement;
        Assert.NotEqual(JsonValueKind.Null, root.GetProperty("purchaseOrderId").ValueKind);
        Assert.Equal("PARTIALLY_RECEIVED", root.GetProperty("purchaseOrderStatus").GetString());

        var list = await client.GetAsync("/purchase-orders?status=PARTIALLY_RECEIVED&pageSize=200");
        list.EnsureSuccessStatusCode();
        using var listPayload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Contains(listPayload.RootElement.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("number").GetString() == orderNumber);
    }

    [Fact]
    public async Task A_quarantined_batch_can_be_released_and_gets_its_stock_back()
    {
        using var client = await SignedInClientAsync();
        var productId = await ProductAsync(client);

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "Q-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2027-12-01", quantity = 7m, unitCost = 10m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        var batchId = receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();

        var quarantine = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/quarantine", new { reason = "Damaged carton" });
        quarantine.EnsureSuccessStatusCode();

        var release = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/release", new { reason = "Carton was fine" });
        var body = await release.Content.ReadAsStringAsync();
        Assert.True(release.IsSuccessStatusCode, body);
        using var releasePayload = JsonDocument.Parse(body);
        Assert.Equal("ACTIVE", releasePayload.RootElement.GetProperty("status").GetString());
        Assert.Equal(7m, releasePayload.RootElement.GetProperty("restored").GetDecimal());

        var again = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/release", new { reason = "again" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("NOT_QUARANTINED", await again.Content.ReadAsStringAsync());
    }
}
