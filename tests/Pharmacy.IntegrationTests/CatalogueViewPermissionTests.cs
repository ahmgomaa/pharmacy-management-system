using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Seeing the catalogue needs medicines.view, asked of the roles table rather than assumed. A refusal is a
/// refusal and not a failure to ask: the read answers nothing and says why, so the screen tells the person no
/// instead of sending them to a server for the same numbers. A user who holds the grant reads normally, which
/// is the half that keeps the guard from closing the screen on the pharmacist.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class CatalogueViewPermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task The_catalogue_is_refused_without_medicines_view_and_read_with_it()
    {
        await using var db = NewContext();
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1").FirstAsync();

        var refused = await NewUserAsync(db);
        var refusal = await ReadAsync(branchId, refused);
        Assert.Null(refusal.Rows);
        Assert.False(string.IsNullOrWhiteSpace(refusal.Refusal));
        Assert.Contains("medicines.view", refusal.Refusal!);

        var allowed = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, allowed, "medicines.view");
        var read = await ReadAsync(branchId, allowed);
        Assert.Null(read.Refusal);
        Assert.NotNull(read.Rows);
        Assert.NotEmpty(read.Rows!);
    }

    private static async Task<(IReadOnlyList<CatalogueConsumption>? Rows, string? Refusal)> ReadAsync(Guid branchId,
        Guid userId)
    {
        var gateway = new CatalogueGateway(
            () => new EfCatalogueRepository(NewContext()),
            new SessionContext { UserId = userId, BranchId = branchId },
            NewContext);
        var rows = await gateway.GetConsumptionAsync(branchId, null, 5, CancellationToken.None);
        return (rows, gateway.Refusal);
    }

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"catalogue-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Catalogue user', TRUE)
            """);
        return id;
    }
}
