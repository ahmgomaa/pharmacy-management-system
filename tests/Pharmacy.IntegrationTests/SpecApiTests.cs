using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class SpecApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static object ProductBody(string sku, decimal price = 25m) => new
    {
        sku,
        nameEn = "Test product " + sku,
        nameAr = "صنف اختبار " + sku,
        genericName = "Paracetamol",
        dosageForm = "Tablets",
        route = "ORAL",
        unitsPerPack = 20,
        sellingPrice = price,
        requiresRx = false,
        controlSchedule = "NONE"
    };

    [Fact]
    public async Task Product_is_created_read_and_updated_with_row_version()
    {
        using var client = await SignedInClientAsync();
        var sku = "TEST-" + Guid.NewGuid().ToString("N")[..8];

        var created = await client.PostAsJsonAsync("/products", ProductBody(sku));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdPayload.RootElement.GetProperty("id").GetString();
        Assert.Equal(sku, createdPayload.RootElement.GetProperty("sku").GetString());
        Assert.Equal(1, createdPayload.RootElement.GetProperty("rowVersion").GetInt32());

        var fetched = await client.GetAsync($"/products/{id}");
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);

        var updateBody = new
        {
            sku,
            nameEn = "Test product renamed",
            nameAr = "صنف اختبار معدل",
            unitsPerPack = 20,
            sellingPrice = 30m,
            priceChangeReason = "Test repricing",
            rowVersion = 1
        };
        var updated = await client.PutAsJsonAsync($"/products/{id}", updateBody);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var updatedPayload = JsonDocument.Parse(await updated.Content.ReadAsStringAsync());
        Assert.Equal(2, updatedPayload.RootElement.GetProperty("rowVersion").GetInt32());
        Assert.Equal(30m, updatedPayload.RootElement.GetProperty("sellingPrice").GetDecimal());

        var stale = await client.PutAsJsonAsync($"/products/{id}", updateBody);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var stalePayload = JsonDocument.Parse(await stale.Content.ReadAsStringAsync());
        Assert.Equal("ROW_VERSION_CONFLICT", stalePayload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Duplicate_sku_is_refused_with_problem_details()
    {
        using var client = await SignedInClientAsync();
        var sku = "DUP-" + Guid.NewGuid().ToString("N")[..8];

        var first = await client.PostAsJsonAsync("/products", ProductBody(sku));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await client.PostAsJsonAsync("/products", ProductBody(sku));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        using var payload = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Equal("DUPLICATE_SKU", payload.RootElement.GetProperty("code").GetString());
        Assert.Equal("application/problem+json", second.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Product_without_names_is_rejected()
    {
        using var client = await SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/products", new { sku = "NO-NAME" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_REQUEST", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Batches_are_listed_for_a_product()
    {
        using var client = await SignedInClientAsync();
        var sku = "BATCH-" + Guid.NewGuid().ToString("N")[..8];
        var created = await client.PostAsJsonAsync("/products", ProductBody(sku));
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var productId = createdPayload.RootElement.GetProperty("id").GetString();

        var response = await client.GetAsync($"/batches?productId={productId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, payload.RootElement.GetProperty("items").ValueKind);
        Assert.Equal(0, payload.RootElement.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Shift_opens_closes_and_reports_its_variance()
    {
        using var client = await SignedInClientAsync();

        var existing = await client.GetAsync("/shifts/current");
        if (existing.StatusCode == HttpStatusCode.OK)
        {
            using var openPayload = JsonDocument.Parse(await existing.Content.ReadAsStringAsync());
            var openId = openPayload.RootElement.GetProperty("id").GetString();
            await client.PostAsJsonAsync($"/shifts/{openId}/close", new { actualClosingAmount = 0m });
        }

        var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 100m });
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        using var openedPayload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
        var shiftId = openedPayload.RootElement.GetProperty("id").GetString();
        Assert.Equal("OPEN", openedPayload.RootElement.GetProperty("status").GetString());

        var second = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 50m });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        using var secondPayload = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Equal("SHIFT_ALREADY_OPEN", secondPayload.RootElement.GetProperty("code").GetString());

        var closed = await client.PostAsJsonAsync($"/shifts/{shiftId}/close", new { actualClosingAmount = 90m });
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        using var closedPayload = JsonDocument.Parse(await closed.Content.ReadAsStringAsync());
        Assert.Equal("CLOSED", closedPayload.RootElement.GetProperty("status").GetString());
        Assert.Equal(100m, closedPayload.RootElement.GetProperty("expectedClosingAmount").GetDecimal());
        Assert.Equal(-10m, closedPayload.RootElement.GetProperty("variance").GetDecimal());
    }
}
