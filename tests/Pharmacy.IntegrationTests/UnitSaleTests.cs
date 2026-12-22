using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class UnitSaleTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<(Guid ProductId, Guid BatchId, string Sku)> StockedProductAsync(HttpClient client, int unitsPerPack, decimal sellingPrice, decimal quantity)
    {
        var sku = "UNIT-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Unit product " + sku,
            nameAr = "صنف وحدة " + sku,
            unitsPerPack,
            sellingPrice
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "U-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2027-12-01", quantity, unitCost = 1m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return (productId, receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid(), sku);
    }

    private static async Task<JsonElement> UnitsAsync(HttpClient client, Guid productId)
    {
        var response = await client.GetAsync($"/products/{productId}/units");
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("items").Clone();
    }


    private static async Task<decimal> OnHandAsync(HttpClient client, string sku)
    {
        var report = await client.GetAsync("/reports/stock-on-hand");
        report.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await report.Content.ReadAsStringAsync());
        var root = payload.RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("rows");
        return items.EnumerateArray().Single(row => row.GetProperty("sku").GetString() == sku).GetProperty("onHand").GetDecimal();
    }

    [Fact]
    public async Task A_pack_has_a_box_a_strip_and_a_piece()
    {
        using var client = await SignedInClientAsync();
        var (productId, _, _) = await StockedProductAsync(client, 240, 240m, 240m);

        var units = await UnitsAsync(client, productId);
        Assert.Equal(3, units.GetArrayLength());
        var names = units.EnumerateArray().Select(u => u.GetProperty("nameEn").GetString()).ToList();
        Assert.Contains("Piece", names);
        Assert.Contains("Strip", names);
        Assert.Contains("Box", names);

        var box = units.EnumerateArray().Single(u => u.GetProperty("nameEn").GetString() == "Box");
        Assert.Equal(240m, box.GetProperty("conversion").GetDecimal());
        var strip = units.EnumerateArray().Single(u => u.GetProperty("nameEn").GetString() == "Strip");
        Assert.Equal(10m, strip.GetProperty("conversion").GetDecimal());
    }

    [Fact]
    public async Task A_box_sale_prices_the_box_and_takes_a_box_off_the_shelf()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var (productId, batchId, sku) = await StockedProductAsync(client, 240, 240m, 480m);

        var units = await UnitsAsync(client, productId);
        var boxId = units.EnumerateArray().Single(u => u.GetProperty("nameEn").GetString() == "Box").GetProperty("id").GetGuid();

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 1m, unitId = boxId } },
            payments = new[] { new { method = "CASH", amount = 1000m } }
        });
        var body = await sale.Content.ReadAsStringAsync();
        Assert.True(sale.IsSuccessStatusCode, body);

        Assert.Equal(240m, await OnHandAsync(client, sku));
    }

    [Fact]
    public async Task Four_pieces_out_of_a_box_leave_the_rest_on_the_shelf()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var (productId, batchId, sku) = await StockedProductAsync(client, 24, 24m, 24m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 4m } },
            payments = new[] { new { method = "CASH", amount = 100m } }
        });
        var body = await sale.Content.ReadAsStringAsync();
        Assert.True(sale.IsSuccessStatusCode, body);

        Assert.Equal(20m, await OnHandAsync(client, sku));
    }
}
