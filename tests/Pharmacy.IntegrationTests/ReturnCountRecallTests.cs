using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class ReturnCountRecallTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> OpenShiftAsync(HttpClient client)
    {
        var current = await client.GetAsync("/shifts/current");
        if (current.StatusCode == HttpStatusCode.OK)
        {
            using var payload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            return payload.RootElement.GetProperty("id").GetGuid();
        }

        var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 0m });
        opened.EnsureSuccessStatusCode();
        using var openedPayload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
        return openedPayload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<(Guid ProductId, Guid BatchId)> StockAsync(HttpClient client, decimal quantity)
    {
        var sku = "RET-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Return product " + sku,
            nameAr = "صنف مرتجع " + sku,
            unitsPerPack = 10,
            sellingPrice = 100m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2029-03-01", quantity, unitCost = 40m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return (productId, receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Sold_units_can_be_returned_once_and_come_back_to_stock()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var (productId, batchId) = await StockAsync(client, 20m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 4m } },
            payments = new[] { new { method = "cash", amount = 40m } }
        });
        sale.EnsureSuccessStatusCode();
        using var salePayload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        var saleId = salePayload.RootElement.GetProperty("id").GetGuid();
        var lineId = salePayload.RootElement.GetProperty("lines")[0].GetProperty("id").GetGuid();

        var returned = await client.PostAsJsonAsync($"/sales/{saleId}/returns", new
        {
            reason = "Customer changed their mind",
            lines = new[] { new { saleLineId = lineId, quantity = 2m, restockable = true } }
        });

        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);
        using var returnedPayload = JsonDocument.Parse(await returned.Content.ReadAsStringAsync());
        Assert.Equal(20m, returnedPayload.RootElement.GetProperty("totalRefund").GetDecimal());

        var batches = await client.GetAsync($"/batches?productId={productId}");
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        Assert.Equal(18m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());

        var again = await client.PostAsJsonAsync($"/sales/{saleId}/returns", new
        {
            reason = "Second attempt",
            lines = new[] { new { saleLineId = lineId, quantity = 3m, restockable = true } }
        });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using var againPayload = JsonDocument.Parse(await again.Content.ReadAsStringAsync());
        Assert.Equal("RETURN_EXCEEDS_SOLD", againPayload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Stock_count_posts_its_differences()
    {
        using var client = await SignedInClientAsync();
        var (productId, batchId) = await StockAsync(client, 12m);

        var count = await client.PostAsJsonAsync("/stock-counts", new
        {
            scope = "Shelf A",
            lines = new[] { new { batchId, countedQuantity = 10m } }
        });
        Assert.True(count.StatusCode == HttpStatusCode.OK, await count.Content.ReadAsStringAsync());
        using var countPayload = JsonDocument.Parse(await count.Content.ReadAsStringAsync());
        var countId = countPayload.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("COUNTING", countPayload.RootElement.GetProperty("status").GetString());
        Assert.Equal(-2m, countPayload.RootElement.GetProperty("lines")[0].GetProperty("difference").GetDecimal());

        var posted = await client.PostAsync($"/stock-counts/{countId}/post", null);
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        using var postedPayload = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        Assert.Equal("APPROVED", postedPayload.RootElement.GetProperty("status").GetString());

        var batches = await client.GetAsync($"/batches?productId={productId}");
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        Assert.Equal(10m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());

        var secondPost = await client.PostAsync($"/stock-counts/{countId}/post", null);
        Assert.Equal(HttpStatusCode.Conflict, secondPost.StatusCode);
    }

    [Fact]
    public async Task Recall_quarantines_the_batch_and_blocks_sales()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var (productId, batchId) = await StockAsync(client, 8m);

        var recall = await client.PostAsJsonAsync($"/batches/{batchId}/recall", new { reason = "Manufacturer recall" });
        Assert.Equal(HttpStatusCode.OK, recall.StatusCode);
        using var recallPayload = JsonDocument.Parse(await recall.Content.ReadAsStringAsync());
        Assert.Equal("RECALLED", recallPayload.RootElement.GetProperty("status").GetString());
        Assert.Equal(8m, recallPayload.RootElement.GetProperty("quarantined").GetDecimal());

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 1m } },
            payments = new[] { new { method = "cash", amount = 100m } }
        });
        Assert.Equal(HttpStatusCode.Conflict, sale.StatusCode);

        var again = await client.PostAsJsonAsync($"/batches/{batchId}/recall", new { reason = "again" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var batches = await client.GetAsync($"/batches?productId={productId}&includeEmpty=true");
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        Assert.Equal(0m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task Alternatives_returns_same_generic_products()
    {
        using var client = await SignedInClientAsync();
        var generic = "Generic-" + Guid.NewGuid().ToString("N")[..6];
        var skus = new[] { "ALT-A-" + Guid.NewGuid().ToString("N")[..6], "ALT-B-" + Guid.NewGuid().ToString("N")[..6] };
        var ids = new List<Guid>();

        foreach (var sku in skus)
        {
            var response = await client.PostAsJsonAsync("/products", new
            {
                sku,
                nameEn = "Alt product " + sku,
                nameAr = "بديل " + sku,
                genericName = generic,
                unitsPerPack = 10,
                sellingPrice = 20m
            });
            response.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            ids.Add(payload.RootElement.GetProperty("id").GetGuid());
        }

        var alternatives = await client.GetAsync($"/products/{ids[0]}/alternatives");

        Assert.Equal(HttpStatusCode.OK, alternatives.StatusCode);
        using var alternativesPayload = JsonDocument.Parse(await alternatives.Content.ReadAsStringAsync());
        var items = alternativesPayload.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, item => item.GetProperty("id").GetGuid() == ids[1]);
    }
}
