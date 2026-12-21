using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

public sealed class AuthEndpointTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Seeded_admin_receives_a_jwt_with_permissions_and_a_branch()
    {
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("admin", "Admin#2026"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("token").GetString()));
        Assert.Equal("admin", payload.RootElement.GetProperty("user").GetProperty("username").GetString());
        Assert.Contains("users.manage", payload.RootElement.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()));
        Assert.NotEqual(JsonValueKind.Null, payload.RootElement.GetProperty("defaultBranchId").ValueKind);
    }

    [Fact]
    public async Task Unknown_user_gets_401_with_the_standard_error_envelope()
    {
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("ghost", "whatever"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_CREDENTIALS", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Empty_credentials_are_rejected_with_400()
    {
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("", ""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
