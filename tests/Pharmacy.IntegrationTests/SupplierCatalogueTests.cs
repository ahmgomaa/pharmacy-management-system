using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

public sealed class SupplierCatalogueTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> ProductAsync(HttpClient client)
    {
        var sku = "CAT-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Catalogue product " + sku,
            nameAr = "صنف كتالوج " + sku,
            unitsPerPack = 12,
            sellingPrice = 45m
        });
        product.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SupplierAsync(HttpClient client)
    {
        var suppliers = await client.GetAsync("/suppliers?page=1&pageSize=1");
        suppliers.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await suppliers.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_supplier_item_carries_the_supplier_code_and_last_price()
    {
        using var client = await SignedInClientAsync();
        var productId = await ProductAsync(client);
        var supplierId = await SupplierAsync(client);

        var added = await client.PostAsJsonAsync($"/suppliers/{supplierId}/items", new
        {
            productId,
            supplierCode = "SUP-" + Guid.NewGuid().ToString("N")[..6],
            lastPrice = 31.75m,
            lastOrderDate = "2026-12-01"
        });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        using var addedPayload = JsonDocument.Parse(await added.Content.ReadAsStringAsync());
        var itemId = addedPayload.RootElement.GetProperty("id").GetGuid();

        var list = await client.GetAsync($"/suppliers/{supplierId}/items?q=Catalogue");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listPayload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var rows = listPayload.RootElement.GetProperty("items");
        var row = Enumerable.Range(0, rows.GetArrayLength())
            .Select(index => rows[index])
            .First(candidate => candidate.GetProperty("productId").GetGuid() == productId);

        Assert.StartsWith("SUP-", row.GetProperty("supplierCode").GetString());
        Assert.Equal(31.75m, row.GetProperty("lastPrice").GetDecimal());
        Assert.Equal("2026-12-01", row.GetProperty("lastOrderDate").GetString());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("sku").GetString()));

        var edited = await client.PutAsJsonAsync($"/supplier-items/{itemId}", new
        {
            supplierCode = "SUP-EDITED",
            lastPrice = 33.20m,
            lastOrderDate = "2026-12-15"
        });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        var reread = await client.GetAsync($"/suppliers/{supplierId}/items?q=SUP-EDITED");
        using (var rereadPayload = JsonDocument.Parse(await reread.Content.ReadAsStringAsync()))
        {
            var rereadRow = rereadPayload.RootElement.GetProperty("items")[0];
            Assert.Equal(33.20m, rereadRow.GetProperty("lastPrice").GetDecimal());
            Assert.Equal("2026-12-15", rereadRow.GetProperty("lastOrderDate").GetString());
        }
    }

    [Fact]
    public async Task A_product_lists_the_suppliers_that_carry_it()
    {
        using var client = await SignedInClientAsync();
        var productId = await ProductAsync(client);
        var supplierId = await SupplierAsync(client);

        var added = await client.PostAsJsonAsync($"/suppliers/{supplierId}/items", new
        {
            productId,
            supplierCode = "CARRIES-1",
            lastPrice = 12.50m,
            lastOrderDate = "2026-11-30"
        });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);

        var carriers = await client.GetAsync($"/products/{productId}/suppliers");
        Assert.Equal(HttpStatusCode.OK, carriers.StatusCode);
        using var payload = JsonDocument.Parse(await carriers.Content.ReadAsStringAsync());
        var items = payload.RootElement.GetProperty("items");

        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal(supplierId, items[0].GetProperty("supplierId").GetGuid());
        Assert.Equal("CARRIES-1", items[0].GetProperty("supplierCode").GetString());
        Assert.Equal(12.50m, items[0].GetProperty("lastPrice").GetDecimal());
    }

    [Fact]
    public async Task Removing_a_supplier_item_takes_it_out_of_the_catalogue()
    {
        using var client = await SignedInClientAsync();
        var productId = await ProductAsync(client);
        var supplierId = await SupplierAsync(client);

        var added = await client.PostAsJsonAsync($"/suppliers/{supplierId}/items", new
        {
            productId,
            supplierCode = "GONE-1",
            lastPrice = 9.00m
        });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        using var addedPayload = JsonDocument.Parse(await added.Content.ReadAsStringAsync());
        var itemId = addedPayload.RootElement.GetProperty("id").GetGuid();

        var removed = await client.DeleteAsync($"/supplier-items/{itemId}");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);

        var carriers = await client.GetAsync($"/products/{productId}/suppliers");
        using var payload = JsonDocument.Parse(await carriers.Content.ReadAsStringAsync());
        Assert.Equal(0, payload.RootElement.GetProperty("count").GetInt32());

        var again = await client.DeleteAsync($"/supplier-items/{itemId}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }
}
