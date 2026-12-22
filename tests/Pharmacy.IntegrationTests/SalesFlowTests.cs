using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class SalesFlowTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<(Guid ProductId, string Sku)> CreateProductAsync(HttpClient client)
    {
        var sku = "SALE-" + Guid.NewGuid().ToString("N")[..8];
        var response = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Sale product " + sku,
            nameAr = "صنف بيع " + sku,
            unitsPerPack = 10,
            sellingPrice = 50m
        });
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (payload.RootElement.GetProperty("id").GetGuid(), sku);
    }

    [Fact]
    public async Task Goods_receipt_posts_stock_and_a_sale_takes_it_away()
    {
        using var client = await SignedInClientAsync();
        var (productId, _) = await CreateProductAsync(client);

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2028-06-01", quantity = 40m, unitCost = 30m }
            }
        });
        Assert.Equal(HttpStatusCode.OK, receipt.StatusCode);

        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        var batch = receiptPayload.RootElement.GetProperty("batches")[0];
        var batchId = batch.GetProperty("id").GetGuid();
        Assert.Equal(40m, batch.GetProperty("onHand").GetDecimal());

        var openShift = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 200m });
        if (openShift.StatusCode == HttpStatusCode.Conflict)
        {
            var current = await client.GetAsync("/shifts/current");
            using var currentPayload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            var openId = currentPayload.RootElement.GetProperty("id").GetString();
            await client.PostAsJsonAsync($"/shifts/{openId}/close", new { actualClosingAmount = 200m });
            openShift = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 200m });
        }

        Assert.Equal(HttpStatusCode.OK, openShift.StatusCode);
        using var shiftPayload = JsonDocument.Parse(await openShift.Content.ReadAsStringAsync());
        var shiftId = shiftPayload.RootElement.GetProperty("id").GetGuid();

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 6m } },
            payments = new[] { new { method = "cash", amount = 30m } }
        });

        Assert.Equal(HttpStatusCode.Created, sale.StatusCode);
        using var salePayload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        Assert.StartsWith("INV-", salePayload.RootElement.GetProperty("invoiceNumber").GetString());
        Assert.Equal(30m, salePayload.RootElement.GetProperty("totalAmount").GetDecimal());
        Assert.Single(salePayload.RootElement.GetProperty("lines").EnumerateArray());

        var batches = await client.GetAsync($"/batches?productId={productId}");
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        Assert.Equal(34m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task Sale_beyond_stock_is_refused()
    {
        using var client = await SignedInClientAsync();
        var (productId, _) = await CreateProductAsync(client);

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2028-06-01", quantity = 2m, unitCost = 30m }
            }
        });
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        var batchId = receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();

        var current = await client.GetAsync("/shifts/current");
        var shiftId = Guid.Empty;
        if (current.StatusCode == HttpStatusCode.OK)
        {
            using var payload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            shiftId = payload.RootElement.GetProperty("id").GetGuid();
        }
        else
        {
            var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 0m });
            using var payload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
            shiftId = payload.RootElement.GetProperty("id").GetGuid();
        }

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 5m } },
            payments = new[] { new { method = "cash", amount = 100m } }
        });

        Assert.Equal(HttpStatusCode.Conflict, sale.StatusCode);
        using var salePayload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        Assert.Equal("OUT_OF_STOCK", salePayload.RootElement.GetProperty("code").GetString());
    }
}
