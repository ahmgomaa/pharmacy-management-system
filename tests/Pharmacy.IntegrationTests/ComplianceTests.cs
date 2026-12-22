using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class ComplianceTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<(HttpClient Client, Guid BranchId)> SignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        var branchId = payload.RootElement.GetProperty("defaultBranchId").GetGuid();
        client.DefaultRequestHeaders.Add("X-Branch-Id", branchId.ToString());
        return (client, branchId);
    }

    private async Task<Guid> CreateProductAsync(HttpClient client)
    {
        var sku = "CMP-" + Guid.NewGuid().ToString("N")[..8];
        var created = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Compliance product " + sku,
            nameAr = "صنف امتثال " + sku,
            unitsPerPack = 1,
            sellingPrice = 30m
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
                    batchNumber = "CMPB-" + Guid.NewGuid().ToString("N")[..6],
                    expiryDate = "2028-09-01",
                    quantity,
                    unitCost = 20m
                }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();
    }

    private static async Task<Guid> OpenShiftAsync(HttpClient client)
    {
        var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 100m });
        if (opened.StatusCode == HttpStatusCode.Conflict)
        {
            var current = await client.GetAsync("/shifts/current");
            using var currentPayload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            var openId = currentPayload.RootElement.GetProperty("id").GetGuid();
            await client.PostAsJsonAsync($"/shifts/{openId}/close", new { actualClosingAmount = 100m });
            opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 100m });
        }

        opened.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private async Task<(Guid SaleId, string Invoice)> SellAsync(HttpClient client, Guid batchId)
    {
        var shiftId = await OpenShiftAsync(client);
        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 1m } },
            payments = new[] { new { method = "cash", amount = 30m } }
        });
        sale.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        return (payload.RootElement.GetProperty("id").GetGuid(), payload.RootElement.GetProperty("invoiceNumber").GetString()!);
    }

    private async Task<Guid> InsertTaxDocumentAsync(Guid branchId, Guid saleId, string status, string? error)
    {
        var id = Guid.NewGuid();
        var externalUuid = "ETA-" + Guid.NewGuid().ToString("N")[..10];
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_document_submissions (id, branch_id, document_type, internal_reference_id, external_uuid,
                                                  submission_payload, status, error_message, submitted_at)
            VALUES ({id}, {branchId}, 'RECEIPT', {saleId}, {externalUuid},
                    jsonb_build_object('total', 30), {status}, {error},
                    {(status == "PENDING" ? (DateTime?)null : DateTime.UtcNow)})
            """);
        return id;
    }

    private async Task<(Guid BatchId, string Serial)> InsertTraceabilityEventAsync(Guid batchId, string status)
    {
        var serial = "SN-" + Guid.NewGuid().ToString("N")[..12];
        var serialId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO package_serials (id, batch_id, serial_number) VALUES ({serialId}, {batchId}, {serial})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO traceability_events (id, package_serial_id, batch_id, event_type, location_reference, submitted_status)
            VALUES ({eventId}, {serialId}, {batchId}, 'DISPENSE', 'POS-1', {status})
            """);
        return (eventId, serial);
    }

    [Fact]
    public async Task A_tax_document_is_listed_with_its_invoice_and_state()
    {
        var (client, branchId) = await SignedInClientAsync();
        var productId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, productId, 5m);
        var (saleId, invoice) = await SellAsync(client, batchId);
        var documentId = await InsertTaxDocumentAsync(branchId, saleId, "PENDING", null);

        var list = await client.GetAsync("/tax-documents?q=" + Uri.EscapeDataString(invoice));
        list.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var row = Assert.Single(payload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(documentId, row.GetProperty("id").GetGuid());
        Assert.Equal("RECEIPT", row.GetProperty("documentType").GetString());
        Assert.Equal("PENDING", row.GetProperty("status").GetString());
        Assert.Equal(invoice, row.GetProperty("invoiceNumber").GetString());
        Assert.Equal(30m, row.GetProperty("totalAmount").GetDecimal());
    }

    [Fact]
    public async Task Retrying_a_rejected_document_puts_it_back_in_the_queue()
    {
        var (client, branchId) = await SignedInClientAsync();
        var productId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, productId, 5m);
        var (saleId, invoice) = await SellAsync(client, batchId);
        var documentId = await InsertTaxDocumentAsync(branchId, saleId, "REJECTED", "Invalid issuer RIN");

        var retry = await client.PostAsync($"/tax-documents/{documentId}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);

        var list = await client.GetAsync("/tax-documents?q=" + Uri.EscapeDataString(invoice));
        using var payload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var row = Assert.Single(payload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("PENDING", row.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("errorMessage").ValueKind);

        var messages = await client.GetAsync("/integration/messages?status=PENDING");
        messages.EnsureSuccessStatusCode();
        using var messagesPayload = JsonDocument.Parse(await messages.Content.ReadAsStringAsync());
        Assert.Contains(messagesPayload.RootElement.GetProperty("items").EnumerateArray(),
            message => message.GetProperty("targetSystem").GetString() == "ETA");
    }

    [Fact]
    public async Task An_accepted_document_is_not_sent_again()
    {
        var (client, branchId) = await SignedInClientAsync();
        var productId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, productId, 5m);
        var (saleId, _) = await SellAsync(client, batchId);
        var documentId = await InsertTaxDocumentAsync(branchId, saleId, "VALID", null);

        var retry = await client.PostAsync($"/tax-documents/{documentId}/retry", null);

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        using var payload = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
        Assert.Equal("ALREADY_ACCEPTED", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_tax_settings_start_empty_and_save_both_values()
    {
        var (client, _) = await SignedInClientAsync();

        var cleared = await client.PutAsJsonAsync("/tax-settings", new
        {
            taxpayerRegistration = string.Empty,
            environment = "TEST"
        });
        cleared.EnsureSuccessStatusCode();

        var initial = await client.GetAsync("/tax-settings");
        initial.EnsureSuccessStatusCode();
        using (var payload = JsonDocument.Parse(await initial.Content.ReadAsStringAsync()))
        {
            Assert.Equal("TEST", payload.RootElement.GetProperty("environment").GetString());
            Assert.False(payload.RootElement.GetProperty("ready").GetBoolean());
        }

        var saved = await client.PutAsJsonAsync("/tax-settings", new
        {
            taxpayerRegistration = "RIN-556-778-991",
            environment = "PRODUCTION"
        });
        saved.EnsureSuccessStatusCode();

        var reloaded = await client.GetAsync("/tax-settings");
        using var reloadedPayload = JsonDocument.Parse(await reloaded.Content.ReadAsStringAsync());
        Assert.Equal("RIN-556-778-991", reloadedPayload.RootElement.GetProperty("taxpayerRegistration").GetString());
        Assert.Equal("PRODUCTION", reloadedPayload.RootElement.GetProperty("environment").GetString());
        Assert.True(reloadedPayload.RootElement.GetProperty("ready").GetBoolean());

        var refused = await client.PutAsJsonAsync("/tax-settings", new
        {
            taxpayerRegistration = "RIN-556-778-991",
            environment = "STAGING"
        });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task A_traceability_event_is_listed_with_its_batch_and_serial()
    {
        var (client, _) = await SignedInClientAsync();
        var productId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, productId, 4m);
        var (eventId, serial) = await InsertTraceabilityEventAsync(batchId, "REJECTED");

        var list = await client.GetAsync("/traceability/events?q=" + Uri.EscapeDataString(serial));
        list.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var row = Assert.Single(payload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(eventId, row.GetProperty("id").GetGuid());
        Assert.Equal("DISPENSE", row.GetProperty("eventType").GetString());
        Assert.Equal("REJECTED", row.GetProperty("submittedStatus").GetString());
        Assert.Equal(serial, row.GetProperty("serialNumber").GetString());
        Assert.Equal(batchId, row.GetProperty("batchId").GetGuid());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("batchNumber").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("medicineNameEn").GetString()));
    }

    [Fact]
    public async Task Retrying_a_traceability_event_queues_it_for_the_authority()
    {
        var (client, _) = await SignedInClientAsync();
        var productId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, productId, 4m);
        var (eventId, serial) = await InsertTraceabilityEventAsync(batchId, "REJECTED");

        var retry = await client.PostAsync($"/traceability/events/{eventId}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);

        var list = await client.GetAsync("/traceability/events?q=" + Uri.EscapeDataString(serial));
        using var payload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var row = Assert.Single(payload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("PENDING", row.GetProperty("submittedStatus").GetString());

        var messages = await client.GetAsync("/integration/messages?status=PENDING");
        using var messagesPayload = JsonDocument.Parse(await messages.Content.ReadAsStringAsync());
        Assert.Contains(messagesPayload.RootElement.GetProperty("items").EnumerateArray(),
            message => message.GetProperty("targetSystem").GetString() == "EDA_DTTS");
    }

    [Fact]
    public async Task A_batch_that_cannot_be_reported_is_quarantined_with_its_serials()
    {
        var (client, _) = await SignedInClientAsync();
        var productId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, productId, 6m);
        var (_, serial) = await InsertTraceabilityEventAsync(batchId, "REJECTED");

        var quarantine = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/quarantine",
            new { reason = "DataMatrix rejected by EDA" });
        Assert.Equal(HttpStatusCode.OK, quarantine.StatusCode);

        using (var payload = JsonDocument.Parse(await quarantine.Content.ReadAsStringAsync()))
        {
            Assert.Equal("QUARANTINED", payload.RootElement.GetProperty("status").GetString());
            Assert.Equal(6m, payload.RootElement.GetProperty("quarantined").GetDecimal());
        }

        var batches = await client.GetAsync($"/batches?productId={productId}&includeEmpty=true");
        batches.EnsureSuccessStatusCode();
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        var batch = Assert.Single(batchesPayload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("QUARANTINED", batch.GetProperty("status").GetString());
        Assert.Equal(0m, batch.GetProperty("onHand").GetDecimal());

        var events = await client.GetAsync("/traceability/events?q=" + Uri.EscapeDataString(serial));
        using var eventsPayload = JsonDocument.Parse(await events.Content.ReadAsStringAsync());
        var row = Assert.Single(eventsPayload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("QUARANTINED", row.GetProperty("batchStatus").GetString());

        var again = await client.PostAsJsonAsync($"/traceability/batches/{batchId}/quarantine", new { reason = "again" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using var conflictPayload = JsonDocument.Parse(await again.Content.ReadAsStringAsync());
        Assert.Equal("BATCH_BLOCKED", conflictPayload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_unknown_batch_cannot_be_quarantined()
    {
        var (client, _) = await SignedInClientAsync();

        var quarantine = await client.PostAsJsonAsync($"/traceability/batches/{Guid.NewGuid()}/quarantine",
            new { reason = "test" });

        Assert.Equal(HttpStatusCode.NotFound, quarantine.StatusCode);
    }
}
