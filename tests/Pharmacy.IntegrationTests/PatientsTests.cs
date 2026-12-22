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
public sealed class PatientsTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private async Task<Guid> CreateCustomerAsync(HttpClient client, string name)
    {
        var created = await client.PostAsJsonAsync("/customers", new { fullName = name, phone = "01099887766" });
        created.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private async Task<Guid> CreateControlledProductAsync(HttpClient client)
    {
        var sku = "PAT-" + Guid.NewGuid().ToString("N")[..8];
        var created = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Patient product " + sku,
            nameAr = "صنف مريض " + sku,
            unitsPerPack = 1,
            sellingPrice = 20m
        });
        created.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = payload.RootElement.GetProperty("id").GetGuid();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE medicines SET controlled_class = 'SCHEDULE_2', prescription_required = TRUE WHERE id = {id}
            """);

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
                    batchNumber = "PATB-" + Guid.NewGuid().ToString("N")[..6],
                    expiryDate = "2028-09-01",
                    quantity,
                    unitCost = 15m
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

    private static async Task<(Guid Id, string Number)> CreatePrescriptionAsync(HttpClient client, Guid? customerId,
        string patientName, Guid medicineId, decimal quantity)
    {
        var created = await client.PostAsJsonAsync("/prescriptions", new
        {
            customerId,
            patientName,
            prescriberName = "Dr. Hany Farouk",
            prescriberLicense = "EG-PH-4471",
            validUntil = DateTime.UtcNow.AddDays(14).ToString("yyyy-MM-dd"),
            refillsAllowed = 0,
            items = new[] { new { medicineId, prescribedQuantity = quantity } }
        });
        created.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var header = payload.RootElement.GetProperty("header");
        return (header.GetProperty("id").GetGuid(), header.GetProperty("prescriptionNumber").GetString()!);
    }

    private static async Task DispenseAsync(HttpClient client, Guid prescriptionId, Guid batchId, decimal units)
    {
        var shiftId = await OpenShiftAsync(client);
        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            prescriptionId,
            lines = new[] { new { batchId, units } },
            payments = new[] { new { method = "cash", amount = 40m } }
        });
        sale.EnsureSuccessStatusCode();
        using var salePayload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        var saleId = salePayload.RootElement.GetProperty("id").GetGuid();

        var dispense = await client.PostAsJsonAsync($"/prescriptions/{prescriptionId}/dispense", new { saleId });
        dispense.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_patient_card_holds_the_prescriptions_the_dispensed_items_and_the_register_entries()
    {
        using var client = await SignedInClientAsync();
        var token = Guid.NewGuid().ToString("N")[..6];
        var name = "سلمى محمود " + token;
        var customerId = await CreateCustomerAsync(client, name);
        var medicineId = await CreateControlledProductAsync(client);
        var batchId = await ReceiveStockAsync(client, medicineId, 5m);
        var (prescriptionId, number) = await CreatePrescriptionAsync(client, customerId, name, medicineId, 2m);
        await DispenseAsync(client, prescriptionId, batchId, 2m);

        var search = await client.GetAsync("/patients?q=" + Uri.EscapeDataString(token));
        search.EnsureSuccessStatusCode();
        using var searchPayload = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
        var found = Assert.Single(searchPayload.RootElement.GetProperty("items").EnumerateArray().ToList());
        var key = found.GetProperty("key").GetString()!;
        Assert.Equal("customer:" + customerId, key);
        Assert.Equal(1, found.GetProperty("prescriptionCount").GetInt32());

        var card = await client.GetAsync("/patients/" + Uri.EscapeDataString(key));
        card.EnsureSuccessStatusCode();
        using var cardPayload = JsonDocument.Parse(await card.Content.ReadAsStringAsync());
        var root = cardPayload.RootElement;
        Assert.Equal(name, root.GetProperty("patient").GetProperty("name").GetString());
        Assert.Equal("01099887766", root.GetProperty("patient").GetProperty("phone").GetString());

        var prescription = Assert.Single(root.GetProperty("prescriptions").EnumerateArray().ToList());
        Assert.Equal(number, prescription.GetProperty("prescriptionNumber").GetString());
        Assert.Equal("Dr. Hany Farouk", prescription.GetProperty("prescriberName").GetString());

        var dispensed = Assert.Single(root.GetProperty("dispensed").EnumerateArray().ToList());
        Assert.Equal(2m, dispensed.GetProperty("quantity").GetDecimal());
        Assert.False(string.IsNullOrWhiteSpace(dispensed.GetProperty("nameEn").GetString()));

        var controlled = Assert.Single(root.GetProperty("controlled").EnumerateArray().ToList());
        Assert.Equal(2m, controlled.GetProperty("quantityDispensed").GetDecimal());
        Assert.Equal("SCHEDULE_2", controlled.GetProperty("controlledClass").GetString());
        Assert.False(string.IsNullOrWhiteSpace(controlled.GetProperty("pharmacistName").GetString()));
    }

    [Fact]
    public async Task A_patient_without_a_customer_is_found_by_name()
    {
        using var client = await SignedInClientAsync();
        var token = Guid.NewGuid().ToString("N")[..6];
        var name = "يوسف عبد الرحمن " + token;
        var medicineId = await CreateControlledProductAsync(client);
        await CreatePrescriptionAsync(client, null, name, medicineId, 1m);

        var search = await client.GetAsync("/patients?q=" + Uri.EscapeDataString(token));
        search.EnsureSuccessStatusCode();
        using var searchPayload = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
        var found = searchPayload.RootElement.GetProperty("items").EnumerateArray()
            .First(item => item.GetProperty("name").GetString() == name);
        var key = found.GetProperty("key").GetString()!;
        Assert.StartsWith("name:", key);

        var card = await client.GetAsync("/patients/" + Uri.EscapeDataString(key));
        card.EnsureSuccessStatusCode();
        using var cardPayload = JsonDocument.Parse(await card.Content.ReadAsStringAsync());
        Assert.Equal(name, cardPayload.RootElement.GetProperty("patient").GetProperty("name").GetString());
        Assert.Single(cardPayload.RootElement.GetProperty("prescriptions").EnumerateArray().ToList());
    }

    [Fact]
    public async Task The_note_is_saved_on_the_card()
    {
        using var client = await SignedInClientAsync();
        var name = "كريم فتحي " + Guid.NewGuid().ToString("N")[..4];
        var customerId = await CreateCustomerAsync(client, name);
        var key = "customer:" + customerId;

        var saved = await client.PutAsJsonAsync($"/patients/{Uri.EscapeDataString(key)}/note",
            new { note = "حساسية من البنسلين" });
        saved.EnsureSuccessStatusCode();

        var card = await client.GetAsync("/patients/" + Uri.EscapeDataString(key));
        card.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await card.Content.ReadAsStringAsync());
        Assert.Equal("حساسية من البنسلين", payload.RootElement.GetProperty("patient").GetProperty("note").GetString());

        var search = await client.GetAsync("/patients?q=" + Uri.EscapeDataString(name[..8]));
        using var searchPayload = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
        Assert.Contains(searchPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("key").GetString() == key
                    && item.GetProperty("note").GetString() == "حساسية من البنسلين");
    }

    [Fact]
    public async Task An_unknown_patient_has_no_card()
    {
        using var client = await SignedInClientAsync();

        var card = await client.GetAsync("/patients/customer:" + Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, card.StatusCode);
    }
}
