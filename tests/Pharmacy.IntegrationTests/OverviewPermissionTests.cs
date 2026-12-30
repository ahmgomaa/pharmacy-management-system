using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Contracts.V1.Users;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The owner's summary is read from elsewhere over HTTPS, by an account that is not at the counter: the
/// design document gives the owner a branch summary and puts no owner screen among the fifteen of section 11,
/// so the route stays on the server and nothing in the program calls it. That leaves the permission as the
/// only thing between a cashier's token and the branch's takings, so it is proven here rather than assumed.
/// One account, both halves: refused with the permission's own code, then answered once the grant is written.
/// </summary>
public sealed class OverviewPermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task The_owner_summary_is_refused_without_owner_view_summary_and_answered_once_the_grant_is_written()
    {
        using var adminClient = factory.CreateClient();
        var signInAsAdmin = await adminClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("admin", "Admin#2026"));
        signInAsAdmin.EnsureSuccessStatusCode();
        using var adminPayload = JsonDocument.Parse(await signInAsAdmin.Content.ReadAsStringAsync());
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", adminPayload.RootElement.GetProperty("token").GetString());
        var branchId = adminPayload.RootElement.GetProperty("defaultBranchId").GetGuid();

        var rolesResponse = await adminClient.GetAsync("/api/v1/roles");
        rolesResponse.EnsureSuccessStatusCode();
        using var rolesPayload = JsonDocument.Parse(await rolesResponse.Content.ReadAsStringAsync());
        var cashierRoleId = rolesPayload.RootElement.GetProperty("roles").EnumerateArray()
            .Single(role => role.GetProperty("name").GetString() == "Cashier")
            .GetProperty("id").GetGuid();

        var username = $"summary_{Guid.NewGuid():N}"[..20];
        var created = await adminClient.PostAsJsonAsync("/api/v1/users", new CreateUserRequest(
            username, "Summary Reader", "Summary#2026", null, null, [cashierRoleId], [branchId], branchId));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var user = await created.Content.ReadFromJsonAsync<UserSummaryDto>();
        Assert.NotNull(user);

        try
        {
            using var tillClient = factory.CreateClient();
            var signIn = await tillClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(username, "Summary#2026"));
            Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
            tillClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer", (await signIn.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
            tillClient.DefaultRequestHeaders.Add("X-Branch-Id", branchId.ToString());

            // A temporary password has to be replaced before the account may read anything else.
            var changed = await tillClient.PostAsJsonAsync("/api/v1/auth/change-password",
                new ChangePasswordRequest("Summary#2026", "Summary#2027"));
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

            // A cashier's token is not the owner's: the summary is refused, and it says which permission.
            var refused = await tillClient.GetAsync("/api/v1/overview/summary");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            using (var error = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()))
            {
                Assert.Equal("FORBIDDEN", error.RootElement.GetProperty("code").GetString());
                Assert.Contains("owner.view_summary", error.RootElement.GetProperty("message").GetString());
            }

            // The same account, let in by a grant written the way the program writes one: through a role.
            await using (var db = NewContext())
            {
                await PermissionGrants.GrantAsync(db, user!.Id, "owner.view_summary");
            }

            var summary = await tillClient.GetAsync("/api/v1/overview/summary");
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var payload = JsonDocument.Parse(await summary.Content.ReadAsStringAsync());
            Assert.Equal(branchId, payload.RootElement.GetProperty("branchId").GetGuid());
            Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("branchName").GetString()));

            // The figures the owner opens the page for are on the answer, not just a 200.
            var sales = payload.RootElement.GetProperty("sales");
            Assert.True(sales.GetProperty("receipts").GetInt32() >= 0);
            Assert.True(sales.GetProperty("total").GetDecimal() >= 0m);
            Assert.True(payload.RootElement.GetProperty("receivables").GetDecimal() >= 0m);
            Assert.True(payload.RootElement.GetProperty("expiringBatches").GetInt32() >= 0);
            Assert.True(payload.RootElement.GetProperty("lowStockItems").GetInt32() >= 0);
        }
        finally
        {
            await using var db = NewContext();
            await db.Database.ExecuteSqlRawAsync("DELETE FROM audit_logs WHERE entity_id = {0} OR user_id = {0}", user!.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM login_events WHERE user_id = {0}", user.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM user_sessions WHERE user_id = {0}", user.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM user_roles WHERE user_id = {0}", user.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM branch_users WHERE user_id = {0}", user.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", user.Id);
        }
    }
}
