using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

public sealed class ProductsEndpointTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> CreateSignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = payload.RootElement.GetProperty("token").GetString();
        var branch = payload.RootElement.GetProperty("defaultBranchId").GetString();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Branch-Id", branch);
        return client;
    }

    [Fact]
    public async Task Spec_login_route_returns_a_token()
    {
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("token").GetString()));
    }

    [Fact]
    public async Task Product_search_requires_a_signed_in_user()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/products?q=");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Product_search_returns_the_paged_shape()
    {
        using var client = await CreateSignedInClientAsync();

        var response = await client.GetAsync("/products?q=&page=1&pageSize=25");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, payload.RootElement.GetProperty("items").ValueKind);
        Assert.Equal(1, payload.RootElement.GetProperty("page").GetInt32());
        Assert.Equal(25, payload.RootElement.GetProperty("pageSize").GetInt32());
        Assert.True(payload.RootElement.GetProperty("totalCount").GetInt32() >= 0);
    }

    [Fact]
    public async Task Product_search_rejects_an_invalid_page_with_problem_details()
    {
        using var client = await CreateSignedInClientAsync();

        var response = await client.GetAsync("/products?q=&page=0");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_REQUEST", payload.RootElement.GetProperty("code").GetString());
    }
}
