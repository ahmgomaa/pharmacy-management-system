using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

public sealed class BatchQuarantineTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> CreateProductAsync(HttpClient client)
    {
        var sku = "QRN-" + Guid.NewGuid().ToString("N")[..8];
        var created = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Quarantine product " + sku,
            nameAr = "صنف حجر " + sku,
            unitsPerPack = 1,
            sellingPrice = 25m
        });
        created.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> ReceiveStockAsync(HttpClient client, Guid productId, decimal quantity)
    {
        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new
                {
                    productId,
                    batchNumber = "QRNB-" + Guid.NewGuid().ToString("N")[..6],
                    expiryDate = "2028-09-01",
                    quantity,
                    unitCost = 18m
                }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();
    }

    private async Task<string> AddSerialAsync(Guid batchId)
    {
        var serial = "SN-" + Guid.NewGuid().ToString("N")[..12];
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO package_serials (id, batch_id, serial_number) VALUES ({Guid.NewGuid()}, {batchId}, {serial})
            """);
        return serial;
    }

    private async Task<string> SerialStatusAsync(string serial)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        return await db.Database
            .SqlQuery<string>($"SELECT status AS \"Value\" FROM package_serials WHERE serial_number = {serial}")
            .SingleAsync();
    }

    [Fact]
    public async Task A_quarantined_batch_blocks_its_serials_and_leaves_the_shelf()
    {
        using var client = await SignedInClientAsync();
        var productId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, productId, 6m);
        var serial = await AddSerialAsync(batchId);

        var quarantine = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/quarantine",
            new { reason = "Damaged carton" });

        Assert.Equal(HttpStatusCode.OK, quarantine.StatusCode);
        using (var payload = JsonDocument.Parse(await quarantine.Content.ReadAsStringAsync()))
        {
            Assert.Equal("QUARANTINED", payload.RootElement.GetProperty("status").GetString());
            Assert.Equal(6m, payload.RootElement.GetProperty("quarantined").GetDecimal());
            Assert.Equal("Damaged carton", payload.RootElement.GetProperty("reason").GetString());
        }

        Assert.Equal("QUARANTINED", await SerialStatusAsync(serial));

        var batches = await client.GetAsync($"/batches?productId={productId}&includeEmpty=true");
        batches.EnsureSuccessStatusCode();
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        var batch = Assert.Single(batchesPayload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("QUARANTINED", batch.GetProperty("status").GetString());
        Assert.Equal(0m, batch.GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task A_quarantined_batch_is_not_quarantined_twice()
    {
        using var client = await SignedInClientAsync();
        var productId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, productId, 2m);

        var first = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/quarantine", new { reason = "Damaged" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/quarantine", new { reason = "Again" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        using var payload = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Equal("BATCH_BLOCKED", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_unknown_batch_cannot_be_quarantined()
    {
        using var client = await SignedInClientAsync();

        var quarantine = await client.PostAsJsonAsync($"/traceability/batches/{Guid.NewGuid()}/quarantine",
            new { reason = "test" });

        Assert.Equal(HttpStatusCode.NotFound, quarantine.StatusCode);
    }
}
