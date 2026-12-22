using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The orders screen's reads called in process, with the server gateway behind them only for the writes.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class PurchasingDbGatewayTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static async Task<Guid> BranchIdAsync()
    {
        await using var db = NewContext();
        return await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1")
            .FirstAsync();
    }

    [Fact]
    public async Task Suppliers_and_orders_read_from_the_database_without_a_server()
    {
        var branchId = await BranchIdAsync();
        var gateway = new EfPurchaseOrderReadRepository(NewContext());

        var suppliers = await gateway.ListSuppliersAsync(null);
        Assert.NotEmpty(suppliers);

        var orders = await gateway.ListOrdersAsync(branchId, null, null, null, null, 1, 25);
        Assert.All(orders, order => Assert.False(string.IsNullOrWhiteSpace(order.Number)));
    }

    [Fact]
    public async Task An_order_detail_carries_its_lines_and_an_unknown_id_reads_as_not_found()
    {
        var branchId = await BranchIdAsync();
        var gateway = new EfPurchaseOrderReadRepository(NewContext());

        var orders = await gateway.ListOrdersAsync(branchId, null, null, null, null, 1, 25);
        var first = orders.FirstOrDefault();
        if (first is not null)
        {
            var detail = await gateway.GetOrderAsync(branchId, first.Id);
            Assert.NotNull(detail);
            Assert.Equal(first.Id, detail!.Header.Id);
            Assert.All(detail.Lines, line => Assert.False(string.IsNullOrWhiteSpace(line.ProductName)));
        }

        var missing = await gateway.GetOrderAsync(branchId, Guid.NewGuid());
        Assert.Null(missing);
    }
}
