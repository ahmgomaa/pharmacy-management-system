using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class ReportsEndpointTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<(Guid ProductId, Guid BatchId, string BatchNumber)> ReceiveStockAsync(HttpClient client,
        DateOnly expiry, decimal quantity, decimal unitCost)
    {
        var sku = "RPT-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Report product " + sku,
            nameAr = "صنف تقرير " + sku,
            unitsPerPack = 10,
            sellingPrice = 50m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6];
        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new
                {
                    productId,
                    batchNumber,
                    expiryDate = expiry.ToString("yyyy-MM-dd"),
                    quantity,
                    unitCost
                }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        var batchId = receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();
        return (productId, batchId, batchNumber);
    }

    [Fact]
    public async Task Expiry_report_lists_only_the_batches_inside_the_window()
    {
        using var client = await SignedInClientAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (_, _, soonBatchNumber) = await ReceiveStockAsync(client, today.AddDays(20), 12m, 10m);
        var (_, _, farBatchNumber) = await ReceiveStockAsync(client, today.AddDays(300), 12m, 10m);

        var response = await client.GetAsync("/reports/expiry?days=90");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("expiry", payload.RootElement.GetProperty("report").GetString());
        Assert.Equal(90, payload.RootElement.GetProperty("days").GetInt32());

        var rows = payload.RootElement.GetProperty("rows").EnumerateArray().ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.True(row.GetProperty("onHand").GetDecimal() > 0m));
        Assert.All(rows, row => Assert.True(
            DateOnly.Parse(row.GetProperty("expiryDate").GetString()!) <= today.AddDays(90)));

        var numbers = rows.Select(row => row.GetProperty("batchNumber").GetString()).ToList();
        Assert.Contains(soonBatchNumber, numbers);
        Assert.DoesNotContain(farBatchNumber, numbers);
    }

    [Fact]
    public async Task Expiry_rows_carry_the_batch_identity_cost_and_days_left_the_expiry_screen_acts_on()
    {
        using var client = await SignedInClientAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (productId, batchId, batchNumber) = await ReceiveStockAsync(client, today.AddDays(20), 12m, 10m);

        var response = await client.GetAsync("/reports/expiry?days=90");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = payload.RootElement.GetProperty("rows").EnumerateArray()
            .Single(item => item.GetProperty("batchNumber").GetString() == batchNumber);

        Assert.Equal(batchId, row.GetProperty("batchId").GetGuid());
        Assert.Equal(productId, row.GetProperty("productId").GetGuid());
        Assert.Equal(10m, row.GetProperty("unitCost").GetDecimal());
        Assert.Equal("ACTIVE", row.GetProperty("status").GetString());
        Assert.Equal(20, row.GetProperty("daysLeft").GetInt32());
        Assert.Equal(12m, row.GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task A_quarantined_batch_leaves_the_expiry_report_because_its_stock_left_the_shelf()
    {
        using var client = await SignedInClientAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (_, batchId, batchNumber) = await ReceiveStockAsync(client, today.AddDays(15), 8m, 12m);

        var quarantine = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/quarantine",
            new { reason = "Short expiry" });
        Assert.Equal(HttpStatusCode.OK, quarantine.StatusCode);

        var response = await client.GetAsync("/reports/expiry?days=90");
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var numbers = payload.RootElement.GetProperty("rows").EnumerateArray()
            .Select(item => item.GetProperty("batchNumber").GetString())
            .ToList();

        Assert.DoesNotContain(batchNumber, numbers);
    }

    [Fact]
    public async Task Profit_report_reconciles_revenue_cost_and_refunds()
    {
        using var client = await SignedInClientAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (_, batchId, _) = await ReceiveStockAsync(client, today.AddDays(400), 40m, 30m);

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
            payments = new[] { new { method = "cash", amount = 300m } }
        });
        Assert.Equal(HttpStatusCode.Created, sale.StatusCode);

        var from = today.AddDays(-1).ToString("yyyy-MM-dd");
        var to = today.AddDays(1).ToString("yyyy-MM-dd");
        var response = await client.GetAsync($"/reports/profit?from={from}&to={to}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("profit", payload.RootElement.GetProperty("report").GetString());
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("definition").GetString()));

        var rows = payload.RootElement.GetProperty("rows").EnumerateArray().ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Equal(
            row.GetProperty("revenue").GetDecimal() - row.GetProperty("cost").GetDecimal() - row.GetProperty("refunds").GetDecimal(),
            row.GetProperty("profit").GetDecimal()));

        var revenue = rows.Sum(row => row.GetProperty("revenue").GetDecimal());
        var cost = rows.Sum(row => row.GetProperty("cost").GetDecimal());
        Assert.True(revenue >= 300m);
        Assert.True(cost >= 180m);
    }

    [Fact]
    public async Task The_report_range_is_echoed_back()
    {
        using var client = await SignedInClientAsync();

        var response = await client.GetAsync("/reports/sales-summary?from=2026-01-01&to=2026-01-31");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("2026-01-01", payload.RootElement.GetProperty("from").GetString());
        Assert.Equal("2026-01-31", payload.RootElement.GetProperty("to").GetString());
    }
}
