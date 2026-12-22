using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>The receiving screen's supplier picker, read in process with no server between it and the database.</summary>
[Collection(ShiftCollection.Name)]
public sealed class ReceivingRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task The_supplier_picker_reads_active_distributors_with_their_balance()
    {
        await using var db = NewContext();
        var repository = new EfReceivingRepository(db);

        Assert.True(await repository.CanReadAsync());
        Assert.Contains("/", repository.Target);

        var suppliers = await repository.ListSuppliersAsync(null);
        Assert.NotEmpty(suppliers);
        Assert.All(suppliers, supplier => Assert.False(string.IsNullOrWhiteSpace(supplier.Name)));

        var first = suppliers[0];
        var filtered = await repository.ListSuppliersAsync(first.Name[..Math.Min(4, first.Name.Length)]);
        Assert.Contains(filtered, supplier => supplier.Id == first.Id);
    }
}
