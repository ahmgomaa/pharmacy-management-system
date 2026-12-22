using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class SaleDiscountTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> OpenShiftAsync(HttpClient client)
    {
        var shift = await client.PostAsJsonAsync("/shifts/open", new { openingFloat = 100m });
        if (shift.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            var current = await client.GetAsync("/shifts/current");
            current.EnsureSuccessStatusCode();
            using var currentPayload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            return currentPayload.RootElement.GetProperty("id").GetGuid();
        }

        shift.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await shift.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> StockedBatchAsync(HttpClient client, decimal quantity)
    {
        var sku = "DISC-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Discount product " + sku,
            nameAr = "صنف خصم " + sku,
            unitsPerPack = 1,
            sellingPrice = 200m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "D-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2027-09-01", quantity, unitCost = 120m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Invoice_discount_is_stored_and_the_total_is_recomputed_server_side()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var batchId = await StockedBatchAsync(client, 5m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            discountPercent = 10m,
            lines = new[] { new { batchId, units = 1m } },
            payments = new[] { new { method = "CASH", amount = 180m } }
        });

        var body = await sale.Content.ReadAsStringAsync();
        Assert.True(sale.IsSuccessStatusCode, body);

        using var salePayload = JsonDocument.Parse(body);
        var saleId = salePayload.RootElement.GetProperty("id").GetGuid();

        var detail = await client.GetAsync($"/sales/{saleId}");
        detail.EnsureSuccessStatusCode();
        using var detailPayload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var root = detailPayload.RootElement;

        var subtotal = root.GetProperty("subtotal").GetDecimal();
        var discountPercent = root.GetProperty("discountPercent").GetDecimal();
        var discountAmount = root.GetProperty("discountAmount").GetDecimal();
        var total = root.GetProperty("totalAmount").GetDecimal();

        Assert.Equal(200m, subtotal);
        Assert.Equal(10m, discountPercent);
        Assert.Equal(20m, discountAmount);
        Assert.Equal(180m, total);
        Assert.Equal(subtotal - discountAmount, total);
    }

    [Fact]
    public async Task A_discount_above_one_hundred_percent_is_refused()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var batchId = await StockedBatchAsync(client, 5m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            discountPercent = 140m,
            lines = new[] { new { batchId, units = 1m } },
            payments = new[] { new { method = "CASH", amount = 0m } }
        });

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, sale.StatusCode);
    }
}
