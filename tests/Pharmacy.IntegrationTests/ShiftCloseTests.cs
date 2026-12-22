using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class ShiftCloseTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> OpenShiftAsync(HttpClient client, decimal openingAmount)
    {
        var current = await client.GetAsync("/shifts/current");
        if (current.StatusCode == HttpStatusCode.OK)
        {
            using var currentPayload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            var openId = currentPayload.RootElement.GetProperty("id").GetGuid();
            await client.PostAsJsonAsync($"/shifts/{openId}/close", new { actualClosingAmount = 0m });
        }

        var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount });
        opened.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Expected_cash_counts_pay_ins_and_pay_outs()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client, 200m);

        var payIn = await client.PostAsJsonAsync("/cash-movements",
            new { kind = "in", amount = 100m, reason = "Change float top-up", shiftId });
        Assert.Equal(HttpStatusCode.OK, payIn.StatusCode);

        var expense = await client.PostAsJsonAsync("/cash-movements",
            new { kind = "expense", amount = 40m, reason = "Packaging bags", shiftId });
        Assert.Equal(HttpStatusCode.OK, expense.StatusCode);

        var closed = await client.PostAsJsonAsync($"/shifts/{shiftId}/close", new { actualClosingAmount = 260m });
        closed.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await closed.Content.ReadAsStringAsync());
        var root = payload.RootElement;
        Assert.Equal(260m, root.GetProperty("expectedClosingAmount").GetDecimal());
        Assert.Equal(260m, root.GetProperty("actualClosingAmount").GetDecimal());
        Assert.Equal(0m, root.GetProperty("variance").GetDecimal());
        Assert.Equal("CLOSED", root.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_short_drawer_shows_a_negative_variance()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await OpenShiftAsync(client, 150m);

        var payOut = await client.PostAsJsonAsync("/cash-movements",
            new { kind = "out", amount = 50m, reason = "Bank drop", shiftId });
        Assert.Equal(HttpStatusCode.OK, payOut.StatusCode);

        var closed = await client.PostAsJsonAsync($"/shifts/{shiftId}/close", new { actualClosingAmount = 80m });
        closed.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await closed.Content.ReadAsStringAsync());
        var root = payload.RootElement;
        Assert.Equal(100m, root.GetProperty("expectedClosingAmount").GetDecimal());
        Assert.Equal(-20m, root.GetProperty("variance").GetDecimal());
    }
}
