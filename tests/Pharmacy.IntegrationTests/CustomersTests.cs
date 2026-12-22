using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

public sealed class CustomersTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    [Fact]
    public async Task A_customer_is_created_and_found_by_name()
    {
        using var client = await SignedInClientAsync();
        var name = "عميل اختبار " + Guid.NewGuid().ToString("N")[..6];

        var created = await client.PostAsJsonAsync("/customers", new
        {
            fullName = name,
            phone = "01000000000",
            address = "Giza",
            creditLimit = 250m
        });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var root = createdPayload.RootElement;
        var id = root.GetProperty("id").GetGuid();
        var code = root.GetProperty("customerCode").GetString();
        Assert.False(string.IsNullOrWhiteSpace(code));
        Assert.Equal(250m, root.GetProperty("creditLimit").GetDecimal());

        var search = await client.GetAsync("/customers?q=" + Uri.EscapeDataString(name[..12]));
        search.EnsureSuccessStatusCode();
        using var searchPayload = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
        var items = searchPayload.RootElement.GetProperty("items");
        Assert.Contains(items.EnumerateArray(), item => item.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task Updating_a_customer_keeps_the_code_and_bumps_the_row_version()
    {
        using var client = await SignedInClientAsync();
        var created = await client.PostAsJsonAsync("/customers", new { fullName = "Dialog Test " + Guid.NewGuid().ToString("N")[..6] });
        created.EnsureSuccessStatusCode();
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdPayload.RootElement.GetProperty("id").GetGuid();
        var code = createdPayload.RootElement.GetProperty("customerCode").GetString();
        var version = createdPayload.RootElement.GetProperty("rowVersion").GetInt32();

        var updated = await client.PutAsJsonAsync($"/customers/{id}", new
        {
            fullName = "Dialog Test Renamed",
            phone = "01111111111",
            creditLimit = 1000m,
            isActive = true,
            rowVersion = version
        });

        updated.EnsureSuccessStatusCode();
        using var updatedPayload = JsonDocument.Parse(await updated.Content.ReadAsStringAsync());
        var root = updatedPayload.RootElement;
        Assert.Equal(code, root.GetProperty("customerCode").GetString());
        Assert.Equal("Dialog Test Renamed", root.GetProperty("fullName").GetString());
        Assert.Equal(1000m, root.GetProperty("creditLimit").GetDecimal());
        Assert.Equal(version + 1, root.GetProperty("rowVersion").GetInt32());
    }

    [Fact]
    public async Task A_stale_row_version_is_refused()
    {
        using var client = await SignedInClientAsync();
        var created = await client.PostAsJsonAsync("/customers", new { fullName = "Stale Test " + Guid.NewGuid().ToString("N")[..6] });
        created.EnsureSuccessStatusCode();
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdPayload.RootElement.GetProperty("id").GetGuid();

        var updated = await client.PutAsJsonAsync($"/customers/{id}", new
        {
            fullName = "Stale Test",
            creditLimit = 0m,
            rowVersion = 99
        });

        Assert.Equal(HttpStatusCode.Conflict, updated.StatusCode);
    }

    [Fact]
    public async Task A_customer_without_a_name_is_refused()
    {
        using var client = await SignedInClientAsync();

        var created = await client.PostAsJsonAsync("/customers", new { fullName = "   " });

        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
    }
}
