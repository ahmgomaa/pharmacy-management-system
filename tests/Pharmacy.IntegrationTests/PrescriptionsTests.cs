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
public sealed class PrescriptionsTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> CreateCustomerAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync("/customers", new { fullName = "Rx Customer " + Guid.NewGuid().ToString("N")[..6] });
        created.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private async Task<Guid> CreateProductAsync(HttpClient client, bool controlled = false)
    {
        var sku = "RX-" + Guid.NewGuid().ToString("N")[..8];
        var created = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Rx product " + sku,
            nameAr = "صنف وصفة " + sku,
            unitsPerPack = 1,
            sellingPrice = 40m
        });
        created.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = payload.RootElement.GetProperty("id").GetGuid();

        if (controlled)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE medicines SET controlled_class = 'SCHEDULE_2', prescription_required = TRUE WHERE id = {id}
                """);
        }

        return id;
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
                    batchNumber = "RXB-" + Guid.NewGuid().ToString("N")[..6],
                    expiryDate = "2028-09-01",
                    quantity,
                    unitCost = 25m
                }
            }
        });
        receipt.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();
    }

    private static async Task<Guid> OpenShiftAsync(HttpClient client)
    {
        var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 200m });
        if (opened.StatusCode == HttpStatusCode.Conflict)
        {
            var current = await client.GetAsync("/shifts/current");
            using var currentPayload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            var openId = currentPayload.RootElement.GetProperty("id").GetGuid();
            await client.PostAsJsonAsync($"/shifts/{openId}/close", new { actualClosingAmount = 200m });
            opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 200m });
        }

        opened.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<(Guid Id, string Number)> CreatePrescriptionAsync(HttpClient client, Guid? customerId,
        Guid medicineId, decimal quantity, string? issueDate = null, string? validUntil = null)
    {
        var created = await client.PostAsJsonAsync("/prescriptions", new
        {
            customerId,
            patientName = "سلمى محمود",
            prescriberName = "Dr. Hany Farouk",
            prescriberLicense = "EG-PH-4471",
            issueDate = issueDate ?? DateTime.UtcNow.ToString("yyyy-MM-dd"),
            validUntil = validUntil ?? DateTime.UtcNow.AddDays(14).ToString("yyyy-MM-dd"),
            refillsAllowed = 0,
            items = new[] { new { medicineId, prescribedQuantity = quantity, instructions = "قرص بعد الأكل" } }
        });

        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var header = payload.RootElement.GetProperty("header");
        return (header.GetProperty("id").GetGuid(), header.GetProperty("prescriptionNumber").GetString()!);
    }

    /// <summary>
    /// A sale the API refuses, and the code that names why. A sale that carries a prescription dispenses inside
    /// its own transaction, so a dispense that would be refused refuses the sale instead of leaving an invoice
    /// with no register entry behind it.
    /// </summary>
    private static async Task<(HttpStatusCode Status, string Code)> RefusedSaleAsync(HttpClient client,
        Guid shiftId, Guid batchId, decimal units, Guid prescriptionId)
    {
        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            prescriptionId,
            lines = new[] { new { batchId, units } },
            payments = new[] { new { method = "cash", amount = 500m } }
        });

        using var payload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        return (sale.StatusCode, payload.RootElement.GetProperty("code").GetString() ?? string.Empty);
    }

    private static async Task<(Guid SaleId, string Invoice)> SellAsync(HttpClient client, Guid shiftId, Guid batchId,
        decimal units, Guid? prescriptionId = null)
    {
        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            prescriptionId,
            lines = new[] { new { batchId, units } },
            payments = new[] { new { method = "cash", amount = 500m } }
        });

        Assert.Equal(HttpStatusCode.Created, sale.StatusCode);
        using var payload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        return (payload.RootElement.GetProperty("id").GetGuid(), payload.RootElement.GetProperty("invoiceNumber").GetString()!);
    }

    [Fact]
    public async Task A_prescription_is_recorded_against_a_customer_with_its_items()
    {
        using var client = await SignedInClientAsync();
        var customerId = await CreateCustomerAsync(client);
        var medicineId = await CreateProductAsync(client);

        var (id, number) = await CreatePrescriptionAsync(client, customerId, medicineId, 2m);

        Assert.StartsWith("RX-", number);

        var detail = await client.GetAsync($"/prescriptions/{id}");
        detail.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var header = payload.RootElement.GetProperty("header");
        Assert.Equal("PENDING", header.GetProperty("status").GetString());
        Assert.Equal("سلمى محمود", header.GetProperty("patientName").GetString());
        Assert.Equal("Dr. Hany Farouk", header.GetProperty("prescriberName").GetString());
        Assert.Equal(1, header.GetProperty("itemCount").GetInt32());

        var item = Assert.Single(payload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(medicineId, item.GetProperty("medicineId").GetGuid());
        Assert.Equal(2m, item.GetProperty("prescribedQuantity").GetDecimal());
        Assert.Equal(0m, item.GetProperty("dispensedQuantity").GetDecimal());

        var search = await client.GetAsync("/prescriptions?q=" + Uri.EscapeDataString(number));
        search.EnsureSuccessStatusCode();
        using var searchPayload = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
        Assert.Contains(searchPayload.RootElement.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task A_prescription_without_a_patient_or_items_is_refused()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client);

        var noPatient = await client.PostAsJsonAsync("/prescriptions", new
        {
            patientName = "   ",
            prescriberName = "Dr. Hany Farouk",
            items = new[] { new { medicineId, prescribedQuantity = 1m } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, noPatient.StatusCode);

        var noItems = await client.PostAsJsonAsync("/prescriptions", new
        {
            patientName = "سلمى محمود",
            prescriberName = "Dr. Hany Farouk",
            items = Array.Empty<object>()
        });
        Assert.Equal(HttpStatusCode.BadRequest, noItems.StatusCode);
    }

    [Fact]
    public async Task Dispensing_a_receipt_writes_the_controlled_register_entry()
    {
        using var client = await SignedInClientAsync();
        var customerId = await CreateCustomerAsync(client);
        var medicineId = await CreateProductAsync(client, controlled: true);
        var batchId = await ReceiveStockAsync(client, medicineId, 20m);
        var shiftId = await OpenShiftAsync(client);
        var (prescriptionId, number) = await CreatePrescriptionAsync(client, customerId, medicineId, 3m);
        var (saleId, invoice) = await SellAsync(client, shiftId, batchId, 2m, prescriptionId);

        var dispensed = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/dispense", new { saleId });
        Assert.Equal(HttpStatusCode.OK, dispensed.StatusCode);

        using var payload = JsonDocument.Parse(await dispensed.Content.ReadAsStringAsync());
        var header = payload.RootElement.GetProperty("header");
        Assert.Equal("VALIDATED", header.GetProperty("status").GetString());
        var item = Assert.Single(payload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(2m, item.GetProperty("dispensedQuantity").GetDecimal());

        var register = await client.GetAsync("/controlled-register?q=" + Uri.EscapeDataString(invoice));
        register.EnsureSuccessStatusCode();
        using var registerPayload = JsonDocument.Parse(await register.Content.ReadAsStringAsync());
        var entry = Assert.Single(registerPayload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("SCHEDULE_2", entry.GetProperty("controlledClass").GetString());
        Assert.Equal(2m, entry.GetProperty("quantityDispensed").GetDecimal());
        Assert.Equal("سلمى محمود", entry.GetProperty("patientName").GetString());
        Assert.Equal("Dr. Hany Farouk", entry.GetProperty("prescriberName").GetString());
        Assert.Equal("EG-PH-4471", entry.GetProperty("prescriberLicense").GetString());
        Assert.Equal(number, entry.GetProperty("prescriptionNumber").GetString());
        Assert.Equal(invoice, entry.GetProperty("invoiceNumber").GetString());
        Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("pharmacistName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("batchNumber").GetString()));
        Assert.True(entry.GetProperty("registerSeq").GetInt64() > 0);
    }

    [Fact]
    public async Task The_same_receipt_dispensed_twice_counts_once()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client, controlled: true);
        var batchId = await ReceiveStockAsync(client, medicineId, 10m);
        var shiftId = await OpenShiftAsync(client);
        var (prescriptionId, _) = await CreatePrescriptionAsync(client, null, medicineId, 4m);
        var (saleId, invoice) = await SellAsync(client, shiftId, batchId, 1m, prescriptionId);

        var first = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/dispense", new { saleId });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/dispense", new { saleId });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var payload = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        var item = Assert.Single(payload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(1m, item.GetProperty("dispensedQuantity").GetDecimal());

        var register = await client.GetAsync("/controlled-register?q=" + Uri.EscapeDataString(invoice));
        register.EnsureSuccessStatusCode();
        using var registerPayload = JsonDocument.Parse(await register.Content.ReadAsStringAsync());
        Assert.Single(registerPayload.RootElement.GetProperty("items").EnumerateArray().ToList());
    }

    [Fact]
    public async Task The_pre_check_answers_without_writing_anything()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client);
        var other = await CreateProductAsync(client);
        var (prescriptionId, _) = await CreatePrescriptionAsync(client, null, medicineId, 2m);

        var accepted = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/validate", new
        {
            lines = new[] { new { medicineId, quantity = 2m } }
        });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using (var payload = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync()))
        {
            Assert.True(payload.RootElement.GetProperty("ok").GetBoolean());
            var line = Assert.Single(payload.RootElement.GetProperty("items").EnumerateArray().ToList());
            Assert.Equal(2m, line.GetProperty("remaining").GetDecimal());
        }

        var mismatch = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/validate", new
        {
            lines = new[] { new { medicineId = other, quantity = 1m } }
        });
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        using (var payload = JsonDocument.Parse(await mismatch.Content.ReadAsStringAsync()))
        {
            Assert.Equal("PRESCRIPTION_MISMATCH", payload.RootElement.GetProperty("code").GetString());
        }

        var tooMany = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/validate", new
        {
            lines = new[] { new { medicineId, quantity = 3m } }
        });
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);
        using (var payload = JsonDocument.Parse(await tooMany.Content.ReadAsStringAsync()))
        {
            Assert.Equal("OVER_DISPENSED", payload.RootElement.GetProperty("code").GetString());
        }

        var detail = await client.GetAsync($"/prescriptions/{prescriptionId}");
        detail.EnsureSuccessStatusCode();
        using var detailPayload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        Assert.Equal("PENDING", detailPayload.RootElement.GetProperty("header").GetProperty("status").GetString());
        var item = Assert.Single(detailPayload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(0m, item.GetProperty("dispensedQuantity").GetDecimal());
    }

    [Fact]
    public async Task A_controlled_medicine_cannot_be_sold_without_a_prescription()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client, controlled: true);
        var batchId = await ReceiveStockAsync(client, medicineId, 10m);
        var shiftId = await OpenShiftAsync(client);

        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 1m } },
            payments = new[] { new { method = "cash", amount = 100m } }
        });

        Assert.Equal(HttpStatusCode.Conflict, sale.StatusCode);
        using var payload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        Assert.Equal("PRESCRIPTION_REQUIRED", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_receipt_with_an_item_that_is_not_on_the_prescription_is_refused()
    {
        using var client = await SignedInClientAsync();
        var onPrescription = await CreateProductAsync(client);
        var other = await CreateProductAsync(client);
        var otherBatch = await ReceiveStockAsync(client, other, 10m);
        var shiftId = await OpenShiftAsync(client);
        var (prescriptionId, _) = await CreatePrescriptionAsync(client, null, onPrescription, 2m);
        var (saleId, _) = await SellAsync(client, shiftId, otherBatch, 1m);

        var dispensed = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/dispense", new { saleId });

        Assert.Equal(HttpStatusCode.Conflict, dispensed.StatusCode);
        using var payload = JsonDocument.Parse(await dispensed.Content.ReadAsStringAsync());
        Assert.Equal("PRESCRIPTION_MISMATCH", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Dispensing_more_than_was_prescribed_is_refused()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client, controlled: true);
        var batchId = await ReceiveStockAsync(client, medicineId, 20m);
        var shiftId = await OpenShiftAsync(client);
        var (prescriptionId, _) = await CreatePrescriptionAsync(client, null, medicineId, 1m);

        // Three on the cart against one prescribed. The dispense is written inside the sale now, so the
        // refusal lands on the sale: no invoice, and nothing to dispense afterwards.
        var (status, code) = await RefusedSaleAsync(client, shiftId, batchId, 3m, prescriptionId);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("OVER_DISPENSED", code);

        var detail = await client.GetAsync($"/prescriptions/{prescriptionId}");
        using var payload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        Assert.Equal("PENDING", payload.RootElement.GetProperty("header").GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_expired_prescription_cannot_be_dispensed()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client, controlled: true);
        var batchId = await ReceiveStockAsync(client, medicineId, 10m);
        var shiftId = await OpenShiftAsync(client);
        var (prescriptionId, _) = await CreatePrescriptionAsync(client, null, medicineId, 2m,
            issueDate: DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-dd"),
            validUntil: DateTime.UtcNow.AddDays(-5).ToString("yyyy-MM-dd"));

        // The sale carries the prescription and dispenses it in its own transaction, so an expired one refuses
        // the sale rather than posting an invoice and refusing the dispense afterwards.
        var (status, code) = await RefusedSaleAsync(client, shiftId, batchId, 1m, prescriptionId);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("PRESCRIPTION_EXPIRED", code);
    }

    [Fact]
    public async Task The_last_round_of_a_prescription_exhausts_it()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client, controlled: true);
        var batchId = await ReceiveStockAsync(client, medicineId, 10m);
        var shiftId = await OpenShiftAsync(client);
        var (prescriptionId, _) = await CreatePrescriptionAsync(client, null, medicineId, 2m);
        var (saleId, _) = await SellAsync(client, shiftId, batchId, 2m, prescriptionId);

        var dispensed = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/dispense", new { saleId });
        Assert.Equal(HttpStatusCode.OK, dispensed.StatusCode);

        using var payload = JsonDocument.Parse(await dispensed.Content.ReadAsStringAsync());
        Assert.Equal("EXHAUSTED", payload.RootElement.GetProperty("header").GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_line_keeps_its_dose_its_frequency_and_its_duration()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client);

        var created = await client.PostAsJsonAsync("/prescriptions", new
        {
            patientName = "S", prescriberName = "Dr. Hany Farouk", prescriberLicense = "EG-PH-4471",
            issueDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            validUntil = DateTime.UtcNow.AddDays(14).ToString("yyyy-MM-dd"),
            refillsAllowed = 2,
            items = new[]
            {
                new { medicineId, prescribedQuantity = 1m, instructions = "after food",
                      dose = "1 tab", frequency = "every 8 hours", duration = "5 days" }
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = payload.RootElement.GetProperty("header").GetProperty("id").GetGuid();
        Assert.Equal(2, payload.RootElement.GetProperty("header").GetProperty("refillsAllowed").GetInt32());

        var detail = await client.GetAsync($"/prescriptions/{id}");
        detail.EnsureSuccessStatusCode();
        using var detailPayload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var item = Assert.Single(detailPayload.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("1 tab", item.GetProperty("dose").GetString());
        Assert.Equal("every 8 hours", item.GetProperty("frequency").GetString());
        Assert.Equal("5 days", item.GetProperty("duration").GetString());
        Assert.Equal("after food", item.GetProperty("instructions").GetString());
    }

    [Fact]
    public async Task A_controlled_line_without_the_prescriber_licence_is_refused()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client, controlled: true);

        var refused = await client.PostAsJsonAsync("/prescriptions", new
        {
            patientName = "S",
            prescriberName = "Dr. Hany Farouk",
            issueDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            validUntil = DateTime.UtcNow.AddDays(14).ToString("yyyy-MM-dd"),
            refillsAllowed = 0,
            items = new[] { new { medicineId, prescribedQuantity = 1m } }
        });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using var payload = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
        Assert.Contains("licence", payload.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_refill_count_outside_the_range_is_refused()
    {
        using var client = await SignedInClientAsync();
        var medicineId = await CreateProductAsync(client);

        var refused = await client.PostAsJsonAsync("/prescriptions", new
        {
            patientName = "S",
            prescriberName = "Dr. Hany Farouk",
            refillsAllowed = 100,
            items = new[] { new { medicineId, prescribedQuantity = 1m } }
        });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using var payload = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
        Assert.Contains("between 0 and 99", payload.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_refill_past_the_last_one_says_how_many_were_used()
    {
        using var client = await SignedInClientAsync();
        // Not controlled on purpose: this test is about the refill counter, not the register.
        var medicineId = await CreateProductAsync(client);
        var batchId = await ReceiveStockAsync(client, medicineId, 10m);
        var shiftId = await OpenShiftAsync(client);
        var (prescriptionId, _) = await CreatePrescriptionAsync(client, null, medicineId, 2m);

        var (firstSale, _) = await SellAsync(client, shiftId, batchId, 2m, prescriptionId);
        var first = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/dispense", new { saleId = firstSale });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var (secondSale, _) = await SellAsync(client, shiftId, batchId, 1m);
        var refused = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/dispense", new { saleId = secondSale });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        using var payload = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
        Assert.Equal("PRESCRIPTION_EXHAUSTED", payload.RootElement.GetProperty("code").GetString());
        Assert.Equal("No refills left: 0 of 0 refills used and everything on it was dispensed.",
            payload.RootElement.GetProperty("detail").GetString());
    }
}
