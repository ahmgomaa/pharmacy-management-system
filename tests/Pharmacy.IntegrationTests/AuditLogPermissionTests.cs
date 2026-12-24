using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The audit log is the branch's record of who did what, so reading it is audit.view's and nobody else's. One
/// account, both halves: refused with the permission's own code and nothing returned, then let in once the
/// grant is written - and what it then reads is a row this test wrote itself, so the assertion does not depend
/// on what another test left behind.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class AuditLogPermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").FirstAsync();

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"audit-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Audit Reader', TRUE)
            """);
        return id;
    }

    [Fact]
    public async Task The_audit_log_is_refused_without_audit_view_and_read_once_the_grant_is_written()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await NewUserAsync(db);

        // A row this test owns: the trail is read back, not assumed from what the suite happened to write.
        var action = "AUDIT_TEST_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await AuditSql.WriteAsync(db, branchId, userId, action, "medicines", null,
            new { sku = "AUD-1", price = 12.5m });

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new AuditLogGateway(NewContext, session);
        var today = Pharmacy.Domain.Rules.CairoTime.Today;

        var refused = await gateway.SearchAsync(null, null, null, today.AddDays(-1), today, 200,
            CancellationToken.None);

        Assert.False(refused.IsSuccess);
        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("NOT_ALLOWED", refused.Error?.Code);
        Assert.Contains("audit.view", refused.Error!.Message);
        Assert.Null(refused.Value);

        await PermissionGrants.GrantAsync(db, userId, "audit.view");

        var read = await gateway.SearchAsync(action, null, null, today.AddDays(-1), today, 200,
            CancellationToken.None);

        Assert.True(read.IsSuccess, read.Error?.Message);
        var row = Assert.Single(read.Value!);
        Assert.Equal(action, row.Action);
        Assert.Equal("medicines", row.EntityName);
        Assert.Equal("SUCCESS", row.Result);
        Assert.Equal("Audit Reader", row.UserName);

        // The values the write recorded come back with the row, because they are the point of the record.
        Assert.NotNull(row.NewValuesJson);
        Assert.Contains("AUD-1", row.NewValuesJson);
    }
}
