using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Two opens on one register: the second must come back with the shift that is already open, not with the
/// unique index's refusal. This is the till's first minute of the day, where a failed read used to become a
/// second open shift and then a blank screen.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class OpenShiftCollisionTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task A_second_open_shift_on_one_register_returns_the_shift_already_open()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var registerId = Guid.NewGuid();
        var containerId = Guid.NewGuid();

        await using var db = NewContext();

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, username, password_hash, full_name) VALUES ({userId}, {"shift-" + tag}, 'x', 'Shift test')
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO branches (id, code, name_en, name_ar) VALUES ({branchId}, {"BR-" + tag}, {"Branch " + tag}, {"فرع " + tag})
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO registers (id, branch_id, register_code, register_name)
                VALUES ({registerId}, {branchId}, {"R-" + tag}, {"Register " + tag})
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_containers (id, branch_id, register_id, container_type, name_en, name_ar)
                VALUES ({containerId}, {branchId}, {registerId}, 'DRAWER', 'Main drawer', 'درج رئيسي')
                """);

            var repository = new EfSaleRepository(db);

            var first = await repository.OpenShiftAsync(branchId, userId, 0m, registerId);

            // The same register, opened again - what the till did when its read had failed.
            var second = await repository.OpenShiftAsync(branchId, userId, 0m, registerId);

            Assert.Equal(first.Id, second.Id);
            Assert.Equal("OPEN", second.Status);
            Assert.Equal(1, await db.Database
                .SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cash_sessions WHERE register_id = {0} AND status = 'OPEN'", registerId)
                .SingleAsync());
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM cash_sessions WHERE register_id = {0}", registerId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM cash_containers WHERE id = {0}", containerId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM registers WHERE id = {0}", registerId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM branches WHERE id = {0}", branchId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", userId);
        }
    }
}
