using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pharmacy.IntegrationTests;

[Collection("Shift")]
public sealed class SaleEditTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
        var shift = await client.PostAsJsonAsync("/shifts/open", new { openingFloat = 500m });
        if (shift.StatusCode == HttpStatusCode.Conflict)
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

    private static async Task<(Guid ProductId, Guid BatchId)> StockedProductAsync(HttpClient client, decimal quantity)
    {
        var sku = "EDIT-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Edit product " + sku,
            nameAr = "صنف تعديل " + sku,
            unitsPerPack = 1,
            sellingPrice = 100m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "E-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2027-11-01", quantity, unitCost = 60m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return (productId, receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid());
    }

    private static async Task<decimal> OnHandAsync(HttpClient client, Guid productId)
    {
        var batches = await client.GetAsync($"/batches?productId={productId}");
        batches.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal();
    }

    [Fact]
    public async Task Editing_a_sale_re_prices_it_and_moves_the_stock_both_ways()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var (productId, batchId) = await StockedProductAsync(client, 20m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 5m } },
            payments = new[] { new { method = "CASH", amount = 5000m } }
        });
        var saleBody = await sale.Content.ReadAsStringAsync();
        Assert.True(sale.IsSuccessStatusCode, saleBody);
        using var salePayload = JsonDocument.Parse(saleBody);
        var saleId = salePayload.RootElement.GetProperty("id").GetGuid();
        var originalTotal = salePayload.RootElement.GetProperty("totalAmount").GetDecimal();
        Assert.Equal(15m, await OnHandAsync(client, productId));

        var edit = await client.PutAsJsonAsync($"/sales/{saleId}", new
        {
            lines = new[] { new { batchId, units = 10m } },
            payments = new[] { new { method = "CASH", amount = 10000m } }
        });
        var editBody = await edit.Content.ReadAsStringAsync();
        Assert.True(edit.IsSuccessStatusCode, editBody);

        using var editPayload = JsonDocument.Parse(editBody);
        Assert.Equal(saleId, editPayload.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(originalTotal * 2m, editPayload.RootElement.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(10m, editPayload.RootElement.GetProperty("lines")[0].GetProperty("units").GetDecimal());

        // The invoice released what it held before it took the new lines, so the shelf shows the new count.
        Assert.Equal(10m, await OnHandAsync(client, productId));
    }

    [Fact]
    public async Task An_edit_beyond_the_shelf_is_refused()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var (productId, batchId) = await StockedProductAsync(client, 20m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 5m } },
            payments = new[] { new { method = "CASH", amount = 5000m } }
        });
        sale.EnsureSuccessStatusCode();
        using var salePayload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        var saleId = salePayload.RootElement.GetProperty("id").GetGuid();

        // 15 on the shelf plus the 5 this invoice holds is 20, so 40 cannot be sold.
        var edit = await client.PutAsJsonAsync($"/sales/{saleId}", new
        {
            lines = new[] { new { batchId, units = 40m } },
            payments = new[] { new { method = "CASH", amount = 40000m } }
        });

        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Contains("OUT_OF_STOCK", await edit.Content.ReadAsStringAsync());
        Assert.Equal(15m, await OnHandAsync(client, productId));
    }

    [Fact]
    public async Task Editing_an_invoice_that_does_not_exist_is_not_found()
    {
        using var client = await SignedInClientAsync();

        var edit = await client.PutAsJsonAsync($"/sales/{Guid.NewGuid()}", new
        {
            lines = new[] { new { batchId = Guid.NewGuid(), units = 1m } },
            payments = new[] { new { method = "CASH", amount = 100m } }
        });

        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
    }
}
