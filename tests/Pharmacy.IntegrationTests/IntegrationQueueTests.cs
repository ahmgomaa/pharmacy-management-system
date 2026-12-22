using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The queue screen retries a failed message. The row is seeded straight into the outbox because the
/// API has no route that creates one: messages are written by the sales and receiving flows.
/// </summary>
public sealed class IntegrationQueueTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> AdminClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        return client;
    }

    private async Task<Guid> SeedMessageAsync(string status, int retryCount)
    {
        var id = Guid.NewGuid();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO integration_outbox
                (id, target_system, event_type, internal_reference_type, internal_reference_id,
                 request_payload, status, retry_count, last_error)
            VALUES ({id}, 'WEBHOOK', 'STOCK_SNAPSHOT', 'batch', {Guid.NewGuid()},
                    {"{}"}::jsonb, {status}, {retryCount}, {"The endpoint answered 502."})
            """);

        return id;
    }

    private async Task DeleteMessageAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        await db.Database.ExecuteSqlRawAsync("DELETE FROM integration_outbox WHERE id = {0}", id);
    }

    [Fact]
    public async Task A_rejected_message_goes_back_to_pending_and_counts_the_attempt()
    {
        var id = await SeedMessageAsync("REJECTED", 2);
        try
        {
            using var client = await AdminClientAsync();

            var response = await client.PostAsync($"/integration/messages/{id}/retry", null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("PENDING", payload.RootElement.GetProperty("status").GetString());

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            var row = await db.Database
                .SqlQuery<string>($"SELECT status || ':' || retry_count AS \"Value\" FROM integration_outbox WHERE id = {id}")
                .SingleAsync();
            Assert.Equal("PENDING:3", row);
        }
        finally
        {
            await DeleteMessageAsync(id);
        }
    }

    [Fact]
    public async Task A_dead_letter_message_goes_back_to_pending_too()
    {
        var id = await SeedMessageAsync("DEAD_LETTER", 5);
        try
        {
            using var client = await AdminClientAsync();

            var response = await client.PostAsync($"/integration/messages/{id}/retry", null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("PENDING", payload.RootElement.GetProperty("status").GetString());

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            var row = await db.Database
                .SqlQuery<string>($"SELECT status || ':' || retry_count || ':' || coalesce(last_error, 'cleared') AS \"Value\" FROM integration_outbox WHERE id = {id}")
                .SingleAsync();
            Assert.Equal("PENDING:6:cleared", row);
        }
        finally
        {
            await DeleteMessageAsync(id);
        }
    }

    [Fact]
    public async Task Retrying_a_message_already_queued_is_refused()
    {
        var id = await SeedMessageAsync("PENDING", 0);
        try
        {
            using var client = await AdminClientAsync();

            var response = await client.PostAsync($"/integration/messages/{id}/retry", null);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("ALREADY_PENDING", payload.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            await DeleteMessageAsync(id);
        }
    }

    [Fact]
    public async Task An_unknown_message_is_not_found()
    {
        using var client = await AdminClientAsync();

        var response = await client.PostAsync($"/integration/messages/{Guid.NewGuid()}/retry", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("NOT_FOUND", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_queue_answers_with_the_states_the_screen_filters_on()
    {
        var id = await SeedMessageAsync("DEAD_LETTER", 5);
        try
        {
            using var client = await AdminClientAsync();

            var response = await client.GetAsync("/integration/messages");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var seeded = payload.RootElement.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("id").GetGuid() == id);
            Assert.Equal("DEAD_LETTER", seeded.GetProperty("status").GetString());
            Assert.Equal("WEBHOOK", seeded.GetProperty("targetSystem").GetString());
            Assert.Equal(5, seeded.GetProperty("retryCount").GetInt32());
        }
        finally
        {
            await DeleteMessageAsync(id);
        }
    }
}
