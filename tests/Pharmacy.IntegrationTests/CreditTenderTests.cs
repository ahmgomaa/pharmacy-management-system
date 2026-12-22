using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class CreditTenderTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> CustomerAsync(HttpClient client, decimal creditLimit)
    {
        var response = await client.PostAsJsonAsync("/customers", new
        {
            fullName = "Credit customer " + Guid.NewGuid().ToString("N")[..6],
            phone = "01000000000",
            creditLimit
        });
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> StockedBatchAsync(HttpClient client, decimal price, decimal quantity = 5m)
    {
        var sku = "CRD-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Credit product " + sku,
            nameAr = "صنف آجل " + sku,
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
                new { productId, batchNumber = "C-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2027-09-01", quantity, unitCost = price / 2 }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_credit_sale_writes_a_receivable_and_the_return_takes_it_back_down()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var customerId = await CustomerAsync(client, 500m);
        var batchId = await StockedBatchAsync(client, 300m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            customerId,
            lines = new[] { new { batchId, units = 1m } },
            payments = new[] { new { method = "CREDIT", amount = 300m } }
        });
        var body = await sale.Content.ReadAsStringAsync();
        Assert.True(sale.IsSuccessStatusCode, body);
        using var salePayload = JsonDocument.Parse(body);
        var saleId = salePayload.RootElement.GetProperty("id").GetGuid();

        var statement = await client.GetAsync($"/customers/{customerId}/statement");
        statement.EnsureSuccessStatusCode();
        using var statementPayload = JsonDocument.Parse(await statement.Content.ReadAsStringAsync());
        var root = statementPayload.RootElement;
        Assert.Equal(300m, root.GetProperty("closingBalance").GetDecimal());

        var entry = root.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("documentType").GetString() == "SALE");
        Assert.Equal(300m, entry.GetProperty("debit").GetDecimal());
        Assert.Equal(0m, entry.GetProperty("credit").GetDecimal());
        Assert.Equal(300m, entry.GetProperty("balanceAfter").GetDecimal());
        Assert.Equal(saleId, entry.GetProperty("documentId").GetGuid());

        // The return needs the sale line id, so read it from the sale first.
        var detail = await client.GetAsync($"/sales/{saleId}");
        detail.EnsureSuccessStatusCode();
        using var detailPayload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var saleLineId = detailPayload.RootElement.GetProperty("lines")[0].GetProperty("id").GetGuid();

        var realReturn = await client.PostAsJsonAsync($"/sales/{saleId}/returns", new
        {
            reason = "Customer changed their mind",
            lines = new[] { new { saleLineId, quantity = 1m, restockable = true } }
        });
        var returnBody = await realReturn.Content.ReadAsStringAsync();
        Assert.True(realReturn.IsSuccessStatusCode, returnBody);

        var afterReturn = await client.GetAsync($"/customers/{customerId}/statement");
        afterReturn.EnsureSuccessStatusCode();
        using var afterPayload = JsonDocument.Parse(await afterReturn.Content.ReadAsStringAsync());
        var afterRoot = afterPayload.RootElement;
        Assert.Equal(0m, afterRoot.GetProperty("closingBalance").GetDecimal());
        Assert.Contains(afterRoot.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("documentType").GetString() == "SALE_RETURN" && x.GetProperty("credit").GetDecimal() == 300m);
    }

    [Fact]
    public async Task Credit_without_a_customer_is_refused()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var batchId = await StockedBatchAsync(client, 120m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 1m } },
            payments = new[] { new { method = "CREDIT", amount = 120m } }
        });

        Assert.Equal(HttpStatusCode.BadRequest, sale.StatusCode);
        Assert.Contains("CUSTOMER_REQUIRED", await sale.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Credit_above_the_limit_is_refused()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client);
        var customerId = await CustomerAsync(client, 50m);
        var batchId = await StockedBatchAsync(client, 400m);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            customerId,
            lines = new[] { new { batchId, units = 1m } },
            payments = new[] { new { method = "CREDIT", amount = 400m } }
        });

        Assert.Equal(HttpStatusCode.Conflict, sale.StatusCode);
        Assert.Contains("CREDIT_LIMIT_EXCEEDED", await sale.Content.ReadAsStringAsync());
    }
}
