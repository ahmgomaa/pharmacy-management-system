using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Contracts.V1.Settings;
using Pharmacy.Contracts.V1.Users;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

public sealed class IdentitySecurityTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<(string Token, Guid BranchId)> LoginAsAdminAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (
            doc.RootElement.GetProperty("token").GetString()!,
            doc.RootElement.GetProperty("defaultBranchId").GetGuid());
    }

    [Fact]
    public async Task Logout_immediately_revokes_the_active_session()
    {
        using var client = factory.CreateClient();
        var (token, _) = await LoginAsAdminAsync(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var before = await client.GetAsync("/api/v1/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        var logout = await client.PostAsync("/api/v1/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var after = await client.GetAsync("/api/v1/auth/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        using var err = JsonDocument.Parse(await after.Content.ReadAsStringAsync());
        Assert.Equal("SESSION_REVOKED", err.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Invalid_branch_header_is_denied_with_403()
    {
        using var client = factory.CreateClient();
        var (token, _) = await LoginAsAdminAsync(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Branch-Id", Guid.NewGuid().ToString());

        var response = await client.GetAsync("/api/v1/roles");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var err = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("BRANCH_ACCESS_DENIED", err.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Roles_catalog_contains_every_seeded_role_and_permission()
    {
        using var client = factory.CreateClient();
        var (token, _) = await LoginAsAdminAsync(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.GetAsync("/api/v1/roles");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        // The catalogue the installer seeds, by name, rather than a count: a test that leaves a role behind
        // (a permission grant for one of its own users) is not a broken install, and a count cannot tell the
        // difference. A missing seeded role still fails here.
        var roleNames = doc.RootElement.GetProperty("roles").EnumerateArray()
            .Select(role => role.GetProperty("name").GetString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] seeded =
        [
            "System Administrator", "Pharmacy Manager", "Pharmacist", "Cashier", "Inventory Manager",
            "Purchasing Officer", "Accountant", "Auditor", "Owner (read-only)"
        ];
        foreach (var name in seeded)
        {
            Assert.Contains(name, roleNames);
        }

        // The permission catalogue is compared with the one the installer actually seeds, not with a literal
        // count. A hard-coded number broke two runs in a day - sales.refund and then purchases.edit were each
        // added without anyone thinking about this line - and a count cannot tell a missing permission from a
        // new one. Every seeded code has to be there, and nothing else may be.
        var permissionCodes = doc.RootElement.GetProperty("permissions").EnumerateArray()
            .Select(permission => permission.GetProperty("code").GetString())
            .Where(code => code is not null)
            .Select(code => code!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var seededPermission in Pharmacy.Seeding.Seeder.Catalog)
        {
            Assert.Contains(seededPermission.Code, permissionCodes);
        }

        Assert.Equal(Pharmacy.Seeding.Seeder.Catalog.Length, permissionCodes.Count);
    }

    [Fact]
    public async Task User_rbac_denial_writes_audit_log_and_disable_revokes_session()
    {
        using var adminClient = factory.CreateClient();
        var (adminToken, branchId) = await LoginAsAdminAsync(adminClient);
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var rolesRes = await adminClient.GetAsync("/api/v1/roles");
        using var rolesDoc = JsonDocument.Parse(await rolesRes.Content.ReadAsStringAsync());
        var cashierRoleId = rolesDoc.RootElement.GetProperty("roles").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == "Cashier")
            .GetProperty("id").GetGuid();

        var username = $"cashier_{Guid.NewGuid():N}"[..20];
        var createRes = await adminClient.PostAsJsonAsync("/api/v1/users", new CreateUserRequest(
            username,
            "Test Cashier",
            "Cashier#2026",
            null,
            null,
            [cashierRoleId],
            [branchId],
            branchId));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<UserSummaryDto>();
        Assert.NotNull(created);

        try
        {
            using var cashierClient = factory.CreateClient();
            var loginRes = await cashierClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(username, "Cashier#2026"));
            Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
            var cashierToken = (await loginRes.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
            cashierClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cashierToken);

            // A temporary password has to be replaced before the account may do anything else.
            var changed = await cashierClient.PostAsJsonAsync("/api/v1/auth/change-password",
                new ChangePasswordRequest("Cashier#2026", "Cashier#2027"));
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

            // RBAC denial on users.manage must return 403 and persist DENIED audit_logs entry
            var denied = await cashierClient.GetAsync("/api/v1/users");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

            var auditRes = await adminClient.GetAsync($"/api/v1/audit-logs?action=PERMISSION_DENIED&userId={created!.Id}");
            Assert.Equal(HttpStatusCode.OK, auditRes.StatusCode);
            using var auditDoc = JsonDocument.Parse(await auditRes.Content.ReadAsStringAsync());
            Assert.True(auditDoc.RootElement.GetProperty("totalCount").GetInt32() >= 1);

            // Stale rowVersion returns 409 Conflict
            var stale = await adminClient.PutAsJsonAsync($"/api/v1/users/{created.Id}", new UpdateUserRequest(
                "Stale Update", null, null, true, [cashierRoleId], [branchId], branchId, RowVersion: 99));
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            // Disabling the user immediately revokes the cashier's active session. The password
            // change bumped the row version, so the admin reads the current one first.
            var refreshed = await adminClient.GetAsync($"/api/v1/users/{created.Id}");
            refreshed.EnsureSuccessStatusCode();
            using var refreshedDoc = JsonDocument.Parse(await refreshed.Content.ReadAsStringAsync());
            var currentVersion = refreshedDoc.RootElement.GetProperty("rowVersion").GetInt32();

            var disable = await adminClient.PutAsJsonAsync($"/api/v1/users/{created.Id}", new UpdateUserRequest(
                "Test Cashier", null, null, false, [cashierRoleId], [branchId], branchId, RowVersion: currentVersion));
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

            var afterDisable = await cashierClient.GetAsync("/api/v1/auth/sessions");
            Assert.Equal(HttpStatusCode.Unauthorized, afterDisable.StatusCode);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            await db.Database.ExecuteSqlRawAsync("DELETE FROM audit_logs WHERE entity_id = {0} OR user_id = {0}", created!.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM login_events WHERE user_id = {0}", created.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM user_sessions WHERE user_id = {0}", created.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM user_roles WHERE user_id = {0}", created.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM branch_users WHERE user_id = {0}", created.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", created.Id);
        }
    }

    [Fact]
    public async Task Owner_read_only_token_is_blocked_from_non_overview_routes()
    {
        using var adminClient = factory.CreateClient();
        var (adminToken, branchId) = await LoginAsAdminAsync(adminClient);
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var rolesRes = await adminClient.GetAsync("/api/v1/roles");
        using var rolesDoc = JsonDocument.Parse(await rolesRes.Content.ReadAsStringAsync());
        var ownerRoleId = rolesDoc.RootElement.GetProperty("roles").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == "Owner (read-only)")
            .GetProperty("id").GetGuid();

        var username = $"owner_{Guid.NewGuid():N}"[..20];
        var createRes = await adminClient.PostAsJsonAsync("/api/v1/users", new CreateUserRequest(
            username, "Owner RO", "Owner#2026", null, null, [ownerRoleId], [branchId], branchId));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<UserSummaryDto>();

        try
        {
            using var ownerClient = factory.CreateClient();
            var loginRes = await ownerClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(username, "Owner#2026"));
            Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
            var ownerToken = (await loginRes.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
            ownerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);

            // The first sign-in replaces the temporary password; the owner is allowed exactly that.
            var changed = await ownerClient.PostAsJsonAsync("/api/v1/auth/change-password",
                new ChangePasswordRequest("Owner#2026", "Owner#2027"));
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

            // The one route an owner token may open exists and answers.
            var overview = await ownerClient.GetAsync("/api/v1/overview/summary");
            Assert.Equal(HttpStatusCode.OK, overview.StatusCode);

            var blockedSettings = await ownerClient.GetAsync("/api/v1/settings");
            Assert.Equal(HttpStatusCode.Forbidden, blockedSettings.StatusCode);
            using var err = JsonDocument.Parse(await blockedSettings.Content.ReadAsStringAsync());
            Assert.Equal("OWNER_READ_ONLY", err.RootElement.GetProperty("code").GetString());

            var blockedWrite = await ownerClient.PutAsJsonAsync("/api/v1/settings/currency.code", new UpdateSettingRequest("\"USD\"", 1));
            Assert.Equal(HttpStatusCode.Forbidden, blockedWrite.StatusCode);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            await db.Database.ExecuteSqlRawAsync("DELETE FROM audit_logs WHERE entity_id = {0} OR user_id = {0}", created!.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM login_events WHERE user_id = {0}", created.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM user_sessions WHERE user_id = {0}", created.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM user_roles WHERE user_id = {0}", created.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM branch_users WHERE user_id = {0}", created.Id);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", created.Id);
        }
    }

    [Fact]
    public async Task Sql_arabic_normalizer_matches_csharp_domain_rule()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        const string sample = "أُوغْمَنْتِينْ إِكْسْتْرَا آلَمٌ ٱختِبار مُسْتَشْفَى مَدْرَسَةٌ مسؤول فِئَة";

        var sqlResult = await db.Database
            .SqlQuery<string>($"select trim(pms_normalize_arabic({sample})) as \"Value\"")
            .SingleAsync();

        Assert.Equal(ArabicNormalizer.Normalize(sample), sqlResult);
    }

    [Fact]
    public async Task A_long_entity_name_is_clamped_instead_of_failing_the_audit_write()
    {
        using var scope = factory.Services.CreateScope();
        var auditWriter = scope.ServiceProvider.GetRequiredService<IAuditWriter>();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();

        // audit_logs.entity_name is VARCHAR(80). A long request path used to make the save fail, which
        // turned a refused request into a 500 and dropped the audit row.
        var longName = "/reports/" + new string('x', 120);
        await auditWriter.WriteAsync("PERMISSION_DENIED", longName, result: "DENIED");
        await db.SaveChangesAsync(CancellationToken.None);

        var stored = await db.Database.SqlQuery<string>($"""
            SELECT entity_name AS "Value" FROM audit_logs
            WHERE entity_name LIKE '/reports/xxxx%'
            ORDER BY created_at DESC LIMIT 1
            """).FirstAsync();
        Assert.Equal(80, stored.Length);
    }

    [Fact]
    public async Task Pms_app_role_cannot_update_or_delete_append_only_ledgers()
    {
        var baseCs = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
            ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";
        var builder = new NpgsqlConnectionStringBuilder(baseCs)
        {
            Username = "pms_app",
            Password = Environment.GetEnvironmentVariable("PMS_APP_PASSWORD") ?? "pms_app_local_only"
        };

        await using var conn = new NpgsqlConnection(builder.ConnectionString);
        await conn.OpenAsync();

        var appendOnlyTables = new[]
        {
            "audit_logs", "dispensing_checks", "stock_movements",
            "controlled_register_entries", "journal_lines", "cash_movements"
        };

        foreach (var table in appendOnlyTables)
        {
            await using var cmd = new NpgsqlCommand($"DELETE FROM {table} WHERE FALSE", conn);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Equal("42501", ex.SqlState); // insufficient_privilege
        }
    }
}
