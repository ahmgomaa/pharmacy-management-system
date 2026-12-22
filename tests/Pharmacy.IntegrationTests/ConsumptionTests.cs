using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class ConsumptionTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<(Guid ProductId, Guid BatchId, string Sku)> StockAsync(HttpClient client, decimal quantity, decimal price)
    {
        var sku = "CON-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Consumption product " + sku,
            nameAr = "صنف استهلاك " + sku,
            unitsPerPack = 1,
            sellingPrice = price
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "C-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2029-01-01", quantity, unitCost = 10m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return (productId, receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid(), sku);
    }

    private static async Task<Guid> OpenShiftAsync(HttpClient client)
    {
        var current = await client.GetAsync("/shifts/current");
        if (current.StatusCode == HttpStatusCode.OK)
        {
            using var currentPayload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            var openId = currentPayload.RootElement.GetProperty("id").GetGuid();
            await client.PostAsJsonAsync($"/shifts/{openId}/close", new { actualClosingAmount = 0m });
        }

        var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 0m });
        opened.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> ConsumptionForAsync(HttpClient client, string sku)
    {
        var response = await client.GetAsync("/products/consumption?q=" + Uri.EscapeDataString(sku));
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        foreach (var item in payload.RootElement.GetProperty("items").EnumerateArray())
        {
            if (string.Equals(item.GetProperty("sku").GetString(), sku, StringComparison.Ordinal))
            {
                return item.Clone();
            }
        }

        throw new InvalidOperationException("The product was not in the consumption list.");
    }

    [Fact]
    public async Task Consumption_counts_sold_units_per_day()
    {
        using var client = await SignedInClientAsync();
        var (_, batchId, sku) = await StockAsync(client, 100m, 40m);
        var shiftId = await OpenShiftAsync(client);
        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 30m } },
            payments = new[] { new { method = "CASH", amount = 1200m } }
        });
        sale.EnsureSuccessStatusCode();

        var row = await ConsumptionForAsync(client, sku);
        Assert.Equal(30m, row.GetProperty("units30").GetDecimal());
        Assert.Equal(1m, row.GetProperty("perDay30").GetDecimal());
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("lastSaleDate").ValueKind);
    }

    [Fact]
    public async Task A_return_reduces_consumption()
    {
        using var client = await SignedInClientAsync();
        var (_, batchId, sku) = await StockAsync(client, 100m, 40m);
        var shiftId = await OpenShiftAsync(client);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 20m } },
            payments = new[] { new { method = "CASH", amount = 800m } }
        });
        sale.EnsureSuccessStatusCode();
        using var salePayload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        var saleId = salePayload.RootElement.GetProperty("id").GetGuid();
        var saleLineId = salePayload.RootElement.GetProperty("lines")[0].GetProperty("id").GetGuid();

        var returned = await client.PostAsJsonAsync($"/sales/{saleId}/returns", new
        {
            reason = "Damaged pack",
            lines = new[] { new { saleLineId, quantity = 5m, restockable = false } }
        });
        returned.EnsureSuccessStatusCode();

        var row = await ConsumptionForAsync(client, sku);
        Assert.Equal(15m, row.GetProperty("units30").GetDecimal());
    }

    [Fact]
    public async Task The_list_explains_how_the_number_is_defined()
    {
        using var client = await SignedInClientAsync();

        var response = await client.GetAsync("/products/consumption?pageSize=5");
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var definition = payload.RootElement.GetProperty("definition").GetString();
        Assert.False(string.IsNullOrWhiteSpace(definition));
        Assert.Contains("returned", definition);
    }
}
