using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pharmacy.IntegrationTests;

public sealed class PurchasingReadTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<(Guid ProductId, Guid OrderId, Guid LineId, string Number)> RaisedOrderAsync(
        HttpClient client, decimal quantity, decimal unitCost)
    {
        var sku = "PO-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Order product " + sku,
            nameAr = "صنف طلب " + sku,
            unitsPerPack = 10,
            sellingPrice = 90m
        });
        product.EnsureSuccessStatusCode();

        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var order = await client.PostAsJsonAsync("/purchase-orders", new
        {
            expectedDate = "2027-03-01",
            notes = "Read-route coverage",
            lines = new[] { new { productId, quantity, unitCost } }
        });
        order.EnsureSuccessStatusCode();

        using var orderPayload = JsonDocument.Parse(await order.Content.ReadAsStringAsync());
        var root = orderPayload.RootElement;
        var orderId = root.GetProperty("id").GetGuid();
        var number = root.GetProperty("orderNumber").GetString()!;

        var detail = await client.GetAsync($"/purchase-orders/{orderId}");
        detail.EnsureSuccessStatusCode();
        using var detailPayload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var lineId = detailPayload.RootElement.GetProperty("lines")[0].GetProperty("lineId").GetGuid();
        return (productId, orderId, lineId, number);
    }

    [Fact]
    public async Task Purchase_orders_list_is_paged_and_filterable()
    {
        using var client = await SignedInClientAsync();
        var (_, orderId, _, number) = await RaisedOrderAsync(client, 5m, 40m);

        var list = await client.GetAsync($"/purchase-orders?status=APPROVED&page=1&pageSize=200");
        list.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var root = payload.RootElement;

        Assert.Equal(1, root.GetProperty("page").GetInt32());
        Assert.Equal(200, root.GetProperty("pageSize").GetInt32());
        Assert.True(root.GetProperty("totalCount").GetInt32() >= 1);
        Assert.True(root.GetProperty("totalPages").GetInt32() >= 1);

        var row = root.GetProperty("items").EnumerateArray()
            .First(item => item.GetProperty("id").GetGuid() == orderId);
        Assert.Equal(number, row.GetProperty("number").GetString());
        Assert.Equal("APPROVED", row.GetProperty("status").GetString());
        Assert.Equal(200m, row.GetProperty("total").GetDecimal());
        Assert.Equal(0m, row.GetProperty("receivedTotal").GetDecimal());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("supplierName").GetString()));
        Assert.NotEqual(Guid.Empty, row.GetProperty("supplierId").GetGuid());
    }

    [Fact]
    public async Task Purchase_order_detail_returns_its_lines()
    {
        using var client = await SignedInClientAsync();
        var (productId, orderId, lineId, number) = await RaisedOrderAsync(client, 4m, 25m);

        var detail = await client.GetAsync($"/purchase-orders/{orderId}");
        detail.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var root = payload.RootElement;
        var order = root.GetProperty("order");

        Assert.Equal(number, order.GetProperty("number").GetString());
        Assert.Equal("APPROVED", order.GetProperty("status").GetString());
        Assert.Equal(100m, order.GetProperty("total").GetDecimal());

        var line = root.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(lineId, line.GetProperty("lineId").GetGuid());
        Assert.Equal(productId, line.GetProperty("productId").GetGuid());
        Assert.Equal(4m, line.GetProperty("quantity").GetDecimal());
        Assert.Equal(25m, line.GetProperty("unitCost").GetDecimal());
        Assert.Equal(0m, line.GetProperty("receivedQuantity").GetDecimal());
        Assert.Equal(4m, line.GetProperty("remainingQuantity").GetDecimal());
    }

    [Fact]
    public async Task Receiving_an_order_through_goods_receipts_moves_its_status_and_refuses_over_receipt()
    {
        using var client = await SignedInClientAsync();
        var (productId, orderId, _, number) = await RaisedOrderAsync(client, 6m, 30m);
        var batchNumber = "PO-B-" + Guid.NewGuid().ToString("N")[..6];

        var partial = await client.PostAsJsonAsync("/goods-receipts", new
        {
            purchaseOrderNumber = number,
            lines = new[] { new { productId, batchNumber, expiryDate = "2027-06-01", quantity = 4m, unitCost = 30m } }
        });
        var partialBody = await partial.Content.ReadAsStringAsync();
        Assert.True(partial.IsSuccessStatusCode, partialBody);
        using var partialPayload = JsonDocument.Parse(partialBody);
        Assert.Equal("PARTIALLY_RECEIVED", partialPayload.RootElement.GetProperty("purchaseOrderStatus").GetString());

        var over = await client.PostAsJsonAsync("/goods-receipts", new
        {
            purchaseOrderNumber = number,
            lines = new[] { new { productId, batchNumber = batchNumber + "-2", expiryDate = "2027-06-01", quantity = 3m, unitCost = 30m } }
        });
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);
        Assert.Contains("OVER_RECEIPT", await over.Content.ReadAsStringAsync());

        var rest = await client.PostAsJsonAsync("/goods-receipts", new
        {
            purchaseOrderNumber = number,
            lines = new[] { new { productId, batchNumber = batchNumber + "-3", expiryDate = "2027-06-01", quantity = 2m, unitCost = 30m } }
        });
        var restBody = await rest.Content.ReadAsStringAsync();
        Assert.True(rest.IsSuccessStatusCode, restBody);
        using var restPayload = JsonDocument.Parse(restBody);
        Assert.Equal("RECEIVED", restPayload.RootElement.GetProperty("purchaseOrderStatus").GetString());

        var detail = await client.GetAsync($"/purchase-orders/{orderId}");
        detail.EnsureSuccessStatusCode();
        using var detailPayload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var line = detailPayload.RootElement.GetProperty("lines")[0];
        Assert.Equal(6m, line.GetProperty("receivedQuantity").GetDecimal());
        Assert.Equal(0m, line.GetProperty("remainingQuantity").GetDecimal());

        var list = await client.GetAsync("/purchase-orders?status=RECEIVED&pageSize=200");
        list.EnsureSuccessStatusCode();
        using var listPayload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var row = listPayload.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == orderId);
        Assert.Equal(180m, row.GetProperty("receivedTotal").GetDecimal());
    }

    [Fact]
    public async Task Supplier_returns_are_listed_and_suppliers_carry_a_balance()
    {
        using var client = await SignedInClientAsync();

        var returns = await client.GetAsync("/supplier-returns?page=1&pageSize=10");
        returns.EnsureSuccessStatusCode();
        using var returnsPayload = JsonDocument.Parse(await returns.Content.ReadAsStringAsync());
        var returnsRoot = returnsPayload.RootElement;
        Assert.Equal(1, returnsRoot.GetProperty("page").GetInt32());
        Assert.True(returnsRoot.TryGetProperty("items", out var items));
        Assert.Equal(JsonValueKind.Array, items.ValueKind);

        var suppliers = await client.GetAsync("/suppliers?q=&page=1&pageSize=10");
        suppliers.EnsureSuccessStatusCode();
        using var suppliersPayload = JsonDocument.Parse(await suppliers.Content.ReadAsStringAsync());
        var suppliersRoot = suppliersPayload.RootElement;
        Assert.True(suppliersRoot.GetProperty("totalCount").GetInt32() >= 1);
        var supplier = suppliersRoot.GetProperty("items")[0];
        Assert.NotEqual(Guid.Empty, supplier.GetProperty("id").GetGuid());
        Assert.False(string.IsNullOrWhiteSpace(supplier.GetProperty("name").GetString()));
        Assert.True(supplier.TryGetProperty("balance", out _));
        Assert.True(supplier.TryGetProperty("taxRegNo", out _));
    }
}
