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

    [Fact]
    public async Task Draft_supplier_return_moves_nothing_until_it_is_posted()
    {
        using var client = await SignedInClientAsync();
        var (productId, batchId) = await StockAsync(client, 6m);

        var draft = await client.PostAsJsonAsync("/supplier-returns", new
        {
            returnType = "EXPIRY",
            reason = "Expiring in 20 days",
            draft = true,
            lines = new[] { new { batchId, quantity = 4m } }
        });

        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        using var draftPayload = JsonDocument.Parse(await draft.Content.ReadAsStringAsync());
        Assert.Equal("DRAFT", draftPayload.RootElement.GetProperty("status").GetString());
        var returnId = draftPayload.RootElement.GetProperty("id").GetGuid();
        var returnNumber = draftPayload.RootElement.GetProperty("returnNumber").GetString();

        var afterDraft = await client.GetAsync($"/batches?productId={productId}");
        using (var draftBatches = JsonDocument.Parse(await afterDraft.Content.ReadAsStringAsync()))
        {
            Assert.Equal(6m, draftBatches.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());
        }

        var posted = await client.PostAsync($"/supplier-returns/{returnId}/post", null);
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        using (var postedPayload = JsonDocument.Parse(await posted.Content.ReadAsStringAsync()))
        {
            Assert.Equal("POSTED", postedPayload.RootElement.GetProperty("status").GetString());
            Assert.Equal(returnNumber, postedPayload.RootElement.GetProperty("returnNumber").GetString());
        }

        var afterPost = await client.GetAsync($"/batches?productId={productId}");
        using (var postedBatches = JsonDocument.Parse(await afterPost.Content.ReadAsStringAsync()))
        {
            Assert.Equal(2m, postedBatches.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());
        }

        var again = await client.PostAsync($"/supplier-returns/{returnId}/post", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using var againPayload = JsonDocument.Parse(await again.Content.ReadAsStringAsync());
        Assert.Equal("NOT_A_DRAFT", againPayload.RootElement.GetProperty("code").GetString());

        var deletePosted = await client.DeleteAsync($"/supplier-returns/{returnId}");
        Assert.Equal(HttpStatusCode.Conflict, deletePosted.StatusCode);
    }

    [Fact]
    public async Task Two_posts_of_one_draft_supplier_return_move_the_stock_once()
    {
        using var client = await SignedInClientAsync();
        var (productId, batchId) = await StockAsync(client, 6m);

        var draft = await client.PostAsJsonAsync("/supplier-returns", new
        {
            returnType = "EXPIRY",
            reason = "Two people posted it at once",
            draft = true,
            lines = new[] { new { batchId, quantity = 4m } }
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        using var draftPayload = JsonDocument.Parse(await draft.Content.ReadAsStringAsync());
        var returnId = draftPayload.RootElement.GetProperty("id").GetGuid();

        // Both tills post the same draft. The status in the claim's WHERE clause decides which one wins.
        var first = client.PostAsync($"/supplier-returns/{returnId}/post", null);
        var second = client.PostAsync($"/supplier-returns/{returnId}/post", null);
        var responses = await Task.WhenAll(first, second);

        var accepted = responses.Count(response => response.StatusCode == HttpStatusCode.OK);
        var refused = responses.Count(response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1, accepted);
        Assert.Equal(1, refused);

        // Four units left the shelf once, not twice.
        var afterPost = await client.GetAsync($"/batches?productId={productId}");
        using var batches = JsonDocument.Parse(await afterPost.Content.ReadAsStringAsync());
        Assert.Equal(2m, batches.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task A_draft_supplier_return_reads_back_with_its_lines_and_can_be_edited()
    {
        using var client = await SignedInClientAsync();
        var (productId, batchId) = await StockAsync(client, 6m);

        var draft = await client.PostAsJsonAsync("/supplier-returns", new
        {
            returnType = "EXPIRY",
            reason = "Short dated",
            draft = true,
            lines = new[] { new { batchId, quantity = 2m } }
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        using var draftPayload = JsonDocument.Parse(await draft.Content.ReadAsStringAsync());
        var returnId = draftPayload.RootElement.GetProperty("id").GetGuid();

        var read = await client.GetAsync($"/supplier-returns/{returnId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using (var payload = JsonDocument.Parse(await read.Content.ReadAsStringAsync()))
        {
            var header = payload.RootElement.GetProperty("header");
            Assert.Equal("DRAFT", header.GetProperty("status").GetString());
            Assert.Equal("Short dated", header.GetProperty("reason").GetString());
            Assert.Equal("EXPIRY", header.GetProperty("returnType").GetString());

            var line = payload.RootElement.GetProperty("lines")[0];
            Assert.Equal(batchId, line.GetProperty("batchId").GetGuid());
            Assert.Equal(2m, line.GetProperty("quantity").GetDecimal());
            Assert.False(string.IsNullOrWhiteSpace(line.GetProperty("productName").GetString()));
        }

        var edited = await client.PutAsJsonAsync($"/supplier-returns/{returnId}", new
        {
            reason = "Damaged carton",
            lines = new[] { new { batchId, quantity = 3m } }
        });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        var reread = await client.GetAsync($"/supplier-returns/{returnId}");
        using (var payload = JsonDocument.Parse(await reread.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Damaged carton", payload.RootElement.GetProperty("header").GetProperty("reason").GetString());
            Assert.Equal(3m, payload.RootElement.GetProperty("lines")[0].GetProperty("quantity").GetDecimal());
        }

        var batches = await client.GetAsync($"/batches?productId={productId}");
        using (var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync()))
        {
            Assert.Equal(6m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());
        }
    }

    [Fact]
    public async Task An_unknown_supplier_return_reads_as_not_found()
    {
        using var client = await SignedInClientAsync();

        var read = await client.GetAsync($"/supplier-returns/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
    }

    [Fact]
    public async Task A_draft_supplier_return_can_be_deleted_without_touching_stock()
    {
        using var client = await SignedInClientAsync();
        var (productId, batchId) = await StockAsync(client, 5m);

        var draft = await client.PostAsJsonAsync("/supplier-returns", new
        {
            returnType = "EXPIRY",
            reason = "Supplier agreed to take it back",
            draft = true,
            lines = new[] { new { batchId, quantity = 5m } }
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        using var draftPayload = JsonDocument.Parse(await draft.Content.ReadAsStringAsync());
        var returnId = draftPayload.RootElement.GetProperty("id").GetGuid();

        var deleted = await client.DeleteAsync($"/supplier-returns/{returnId}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);

        var batches = await client.GetAsync($"/batches?productId={productId}");
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        Assert.Equal(5m, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal());

        var post = await client.PostAsync($"/supplier-returns/{returnId}/post", null);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }
}
