using System.Net;
using System.Text.Json;

namespace Pharmacy.IntegrationTests;

public sealed class HealthEndpointTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Health_reports_the_database_and_the_90_table_schema()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", payload.RootElement.GetProperty("status").GetString());
        Assert.Equal("connected", payload.RootElement.GetProperty("database").GetString());
        Assert.Equal(90, payload.RootElement.GetProperty("tables").GetInt32());
    }
}
