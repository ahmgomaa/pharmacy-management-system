using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

public sealed class BasicDataTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static string Unique(string prefix) => prefix + " " + Guid.NewGuid().ToString("N")[..6];

    [Fact]
    public async Task A_company_is_created_renamed_and_deactivated()
    {
        using var client = await SignedInClientAsync();
        var name = Unique("شركة");

        var created = await client.PostAsJsonAsync("/companies", new { name, nameAr = name, country = "EG" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var root = createdPayload.RootElement;
        var id = root.GetProperty("id").GetGuid();
        Assert.Equal(name, root.GetProperty("name").GetString());
        Assert.True(root.GetProperty("isActive").GetBoolean());
        Assert.Equal(0, root.GetProperty("productCount").GetInt32());

        var renamed = await client.PutAsJsonAsync($"/companies/{id}",
            new { name = name + " Ltd", nameAr = name, country = "EG", rowVersion = root.GetProperty("rowVersion").GetInt32() });
        renamed.EnsureSuccessStatusCode();
        using var renamedPayload = JsonDocument.Parse(await renamed.Content.ReadAsStringAsync());
        Assert.Equal(name + " Ltd", renamedPayload.RootElement.GetProperty("name").GetString());

        var deactivated = await client.PutAsJsonAsync($"/companies/{id}", new { name = name + " Ltd", isActive = false });
        deactivated.EnsureSuccessStatusCode();
        using var deactivatedPayload = JsonDocument.Parse(await deactivated.Content.ReadAsStringAsync());
        Assert.False(deactivatedPayload.RootElement.GetProperty("isActive").GetBoolean());

        var search = await client.GetAsync("/companies?q=" + Uri.EscapeDataString(name[..8]));
        search.EnsureSuccessStatusCode();
        using var searchPayload = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
        Assert.Contains(searchPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task A_company_name_cannot_be_used_twice()
    {
        using var client = await SignedInClientAsync();
        var name = Unique("Duplicate");

        var first = await client.PostAsJsonAsync("/companies", new { name });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await client.PostAsJsonAsync("/companies", new { name });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var blank = await client.PostAsJsonAsync("/companies", new { name = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
    }

    [Fact]
    public async Task A_company_lists_the_products_that_belong_to_it()
    {
        using var client = await SignedInClientAsync();
        var name = Unique("Company");

        var created = await client.PostAsJsonAsync("/companies", new { name });
        created.EnsureSuccessStatusCode();
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var companyId = createdPayload.RootElement.GetProperty("id").GetGuid();

        var sku = "CO-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products",
            new { sku, nameEn = "Company product " + sku, nameAr = "صنف شركة " + sku, unitsPerPack = 1, sellingPrice = 25m });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE medicines SET manufacturer_id = {companyId} WHERE id = {productId}");
        }

        var products = await client.GetAsync($"/companies/{companyId}/products");
        products.EnsureSuccessStatusCode();
        using var productsPayload = JsonDocument.Parse(await products.Content.ReadAsStringAsync());
        Assert.Contains(productsPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == productId);

        var reloaded = await client.GetAsync($"/companies/{companyId}");
        reloaded.EnsureSuccessStatusCode();
        using var reloadedPayload = JsonDocument.Parse(await reloaded.Content.ReadAsStringAsync());
        Assert.Equal(1, reloadedPayload.RootElement.GetProperty("productCount").GetInt32());
    }

    [Fact]
    public async Task A_category_keeps_its_name_unique_under_one_parent()
    {
        using var client = await SignedInClientAsync();
        var parentName = Unique("أدوية");
        var childName = Unique("مضادات");

        var parent = await client.PostAsJsonAsync("/categories", new { nameEn = parentName, nameAr = parentName });
        parent.EnsureSuccessStatusCode();
        using var parentPayload = JsonDocument.Parse(await parent.Content.ReadAsStringAsync());
        var parentId = parentPayload.RootElement.GetProperty("id").GetGuid();

        var child = await client.PostAsJsonAsync("/categories", new { nameEn = childName, nameAr = childName, parentId });
        Assert.Equal(HttpStatusCode.Created, child.StatusCode);

        using var childPayload = JsonDocument.Parse(await child.Content.ReadAsStringAsync());
        Assert.Equal(parentName, childPayload.RootElement.GetProperty("parentName").GetString());

        var repeated = await client.PostAsJsonAsync("/categories", new { nameEn = childName, parentId });
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);

        var ownParent = await client.PutAsJsonAsync($"/categories/{parentId}", new { nameEn = parentName, parentId });
        Assert.Equal(HttpStatusCode.BadRequest, ownParent.StatusCode);
    }

    [Fact]
    public async Task A_shelf_code_is_unique_inside_the_branch()
    {
        using var client = await SignedInClientAsync();
        var code = "S-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

        var created = await client.PostAsJsonAsync("/storage-locations",
            new { locationCode = code, zone = "Z1", cabinet = "C03", shelf = "S2", description = "Back shelf" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdPayload.RootElement.GetProperty("id").GetGuid();
        Assert.Equal(code, createdPayload.RootElement.GetProperty("locationCode").GetString());

        var repeated = await client.PostAsJsonAsync("/storage-locations", new { locationCode = code });
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);

        var renamed = await client.PutAsJsonAsync($"/storage-locations/{id}",
            new { locationCode = code, description = "Front shelf" });
        renamed.EnsureSuccessStatusCode();
        using var renamedPayload = JsonDocument.Parse(await renamed.Content.ReadAsStringAsync());
        Assert.Equal("Front shelf", renamedPayload.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public async Task A_doctor_lists_the_prescriptions_written_by_them()
    {
        using var client = await SignedInClientAsync();
        var doctorName = "Dr " + Guid.NewGuid().ToString("N")[..6];

        var doctor = await client.PostAsJsonAsync("/doctors",
            new { fullName = doctorName, clinic = "Shubra clinic", phone = "0223456789" });
        Assert.Equal(HttpStatusCode.Created, doctor.StatusCode);
        using var doctorPayload = JsonDocument.Parse(await doctor.Content.ReadAsStringAsync());
        var doctorId = doctorPayload.RootElement.GetProperty("id").GetGuid();

        var sku = "DR-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products",
            new { sku, nameEn = "Doctor product " + sku, nameAr = "صنف طبيب " + sku, unitsPerPack = 1, sellingPrice = 30m });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var prescription = await client.PostAsJsonAsync("/prescriptions", new
        {
            patientName = "مريض اختبار",
            prescriberName = doctorName,
            prescriberLicense = "EG-PH-9911",
            issueDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            validUntil = DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-dd"),
            refillsAllowed = 0,
            items = new[] { new { medicineId = productId, prescribedQuantity = 1m, instructions = "بعد الأكل" } }
        });
        Assert.Equal(HttpStatusCode.Created, prescription.StatusCode);
        using var prescriptionPayload = JsonDocument.Parse(await prescription.Content.ReadAsStringAsync());
        var prescriptionId = prescriptionPayload.RootElement.GetProperty("header").GetProperty("id").GetGuid();

        var written = await client.GetAsync($"/doctors/{doctorId}/prescriptions");
        written.EnsureSuccessStatusCode();
        using var writtenPayload = JsonDocument.Parse(await written.Content.ReadAsStringAsync());
        Assert.Contains(writtenPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == prescriptionId);

        var reloaded = await client.GetAsync($"/doctors/{doctorId}");
        reloaded.EnsureSuccessStatusCode();
        using var reloadedPayload = JsonDocument.Parse(await reloaded.Content.ReadAsStringAsync());
        Assert.Equal(1, reloadedPayload.RootElement.GetProperty("prescriptionCount").GetInt32());
    }

    [Fact]
    public async Task A_courier_needs_a_phone_and_can_be_deactivated()
    {
        using var client = await SignedInClientAsync();
        var name = "Courier " + Guid.NewGuid().ToString("N")[..6];

        var withoutPhone = await client.PostAsJsonAsync("/couriers", new { fullName = name });
        Assert.Equal(HttpStatusCode.BadRequest, withoutPhone.StatusCode);

        var created = await client.PostAsJsonAsync("/couriers", new { fullName = name, phone = "01099998888" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdPayload.RootElement.GetProperty("id").GetGuid();

        var deactivated = await client.PutAsJsonAsync($"/couriers/{id}",
            new { fullName = name, phone = "01099998888", isActive = false });
        deactivated.EnsureSuccessStatusCode();
        using var deactivatedPayload = JsonDocument.Parse(await deactivated.Content.ReadAsStringAsync());
        Assert.False(deactivatedPayload.RootElement.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task A_courier_edit_is_refused_when_the_record_moved()
    {
        using var client = await SignedInClientAsync();
        var name = "Courier " + Guid.NewGuid().ToString("N")[..6];

        var created = await client.PostAsJsonAsync("/couriers", new { fullName = name, phone = "01099990000" });
        created.EnsureSuccessStatusCode();
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdPayload.RootElement.GetProperty("id").GetGuid();
        var rowVersion = createdPayload.RootElement.GetProperty("rowVersion").GetInt32();

        var first = await client.PutAsJsonAsync($"/couriers/{id}",
            new { fullName = name, phone = "01099990001", rowVersion });
        first.EnsureSuccessStatusCode();

        var stale = await client.PutAsJsonAsync($"/couriers/{id}",
            new { fullName = name, phone = "01099990002", rowVersion });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var reloaded = await client.GetAsync($"/couriers/{id}");
        reloaded.EnsureSuccessStatusCode();
        using var reloadedPayload = JsonDocument.Parse(await reloaded.Content.ReadAsStringAsync());
        Assert.Equal("01099990001", reloadedPayload.RootElement.GetProperty("phone").GetString());
        Assert.Equal(rowVersion + 1, reloadedPayload.RootElement.GetProperty("rowVersion").GetInt32());
    }

    [Fact]
    public async Task A_doctor_carries_the_licence_a_prescription_picker_needs()
    {
        using var client = await SignedInClientAsync();
        var name = "Dr " + Guid.NewGuid().ToString("N")[..6];

        var created = await client.PostAsJsonAsync("/doctors",
            new { fullName = name, clinic = "Shubra clinic", phone = "0223456700", license = "EG-PH-9001" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal("EG-PH-9001", createdPayload.RootElement.GetProperty("license").GetString());
        Assert.True(createdPayload.RootElement.GetProperty("isActive").GetBoolean());

        var search = await client.GetAsync("/doctors?q=" + Uri.EscapeDataString(name[..9]));
        search.EnsureSuccessStatusCode();
        using var searchPayload = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
        var listed = searchPayload.RootElement.GetProperty("items").EnumerateArray()
            .First(item => item.GetProperty("fullName").GetString() == name);
        Assert.Equal("EG-PH-9001", listed.GetProperty("license").GetString());
    }

    [Fact]
    public async Task Banks_and_wallets_are_listed_by_kind()
    {
        using var client = await SignedInClientAsync();
        var bank = "CIB " + Guid.NewGuid().ToString("N")[..6];
        var wallet = "Vodafone Cash " + Guid.NewGuid().ToString("N")[..6];

        var createdBank = await client.PostAsJsonAsync("/payment-accounts",
            new { name = bank, kind = "BANK", accountNumber = "1002003004005006", holderName = "Ahmed Gomaa" });
        Assert.Equal(HttpStatusCode.Created, createdBank.StatusCode);

        var createdWallet = await client.PostAsJsonAsync("/payment-accounts", new { name = wallet, kind = "WALLET" });
        Assert.Equal(HttpStatusCode.Created, createdWallet.StatusCode);

        var repeated = await client.PostAsJsonAsync("/payment-accounts", new { name = bank, kind = "BANK" });
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);

        var badKind = await client.PostAsJsonAsync("/payment-accounts", new { name = "Cash box " + Guid.NewGuid().ToString("N")[..4], kind = "CASH" });
        Assert.Equal(HttpStatusCode.BadRequest, badKind.StatusCode);

        var banks = await client.GetAsync("/payment-accounts?kind=BANK&q=" + Uri.EscapeDataString(bank[..4]));
        banks.EnsureSuccessStatusCode();
        using var banksPayload = JsonDocument.Parse(await banks.Content.ReadAsStringAsync());
        var items = banksPayload.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, item => item.GetProperty("name").GetString() == bank);
        Assert.DoesNotContain(items, item => item.GetProperty("name").GetString() == wallet);
    }
}
