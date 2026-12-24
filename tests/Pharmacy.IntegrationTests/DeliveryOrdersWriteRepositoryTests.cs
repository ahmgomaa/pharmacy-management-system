using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The delivery board's two moves straight into the tables with no server in the path. It asserts the rows: an
/// order that is out for delivery carries the courier and the time it left, one that is delivered carries the
/// time it arrived, and neither move can be made twice. Each test seeds its own branch and sale, so the rows it
/// reads are the rows it wrote.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class DeliveryOrdersWriteRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task An_order_is_dispatched_and_then_delivered_and_neither_move_repeats()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create");
        var (orderId, courierId) = await DeliveryAsync(db, seed);
        var repository = new EfDeliveryOrdersWriteRepository(db);

        var dispatched = await repository.DispatchAsync(orderId, seed.BranchId, seed.UserId, courierId);
        Assert.True(dispatched.Success, dispatched.ErrorMessage);
        Assert.Equal("OUT_FOR_DELIVERY", dispatched.Order!.Status);
        Assert.Equal(courierId, dispatched.Order.CourierId);

        var afterDispatch = await RowAsync(db, orderId);
        Assert.Equal("OUT_FOR_DELIVERY", afterDispatch.Status);
        Assert.Equal(courierId, afterDispatch.CourierId);
        Assert.NotNull(afterDispatch.DispatchedAt);
        Assert.Null(afterDispatch.DeliveredAt);

        var delivered = await repository.DeliverAsync(orderId, seed.BranchId, seed.UserId);
        Assert.True(delivered.Success, delivered.ErrorMessage);
        Assert.Equal("DELIVERED", delivered.Order!.Status);

        var afterDeliver = await RowAsync(db, orderId);
        Assert.Equal("DELIVERED", afterDeliver.Status);
        Assert.NotNull(afterDeliver.DeliveredAt);

        // Neither move can be made twice: the second of each is refused and changes nothing.
        var again = await repository.DispatchAsync(orderId, seed.BranchId, seed.UserId, courierId);
        var againDeliver = await repository.DeliverAsync(orderId, seed.BranchId, seed.UserId);
        Assert.False(again.Success);
        Assert.Equal("INVALID_TRANSITION", again.ErrorCode);
        Assert.False(againDeliver.Success);
        Assert.Equal("INVALID_TRANSITION", againDeliver.ErrorCode);
        Assert.Equal("DELIVERED", (await RowAsync(db, orderId)).Status);
    }

    [Fact]
    public async Task A_courier_from_another_branch_is_refused_and_the_order_stays_pending()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        await PermissionGrants.GrantAsync(db, seed.UserId, "sales.create");
        var (orderId, _) = await DeliveryAsync(db, seed);
        var repository = new EfDeliveryOrdersWriteRepository(db);

        // A courier on a different branch: the order is not theirs to take.
        var otherBranch = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE id <> {seed.BranchId} ORDER BY created_at LIMIT 1
            """).FirstAsync();
        var stranger = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO couriers (id, branch_id, full_name, phone) VALUES ({stranger}, {otherBranch}, 'Other branch courier', '0100')
            """);

        var result = await repository.DispatchAsync(orderId, seed.BranchId, seed.UserId, stranger);

        Assert.False(result.Success);
        Assert.Equal("NOT_FOUND", result.ErrorCode);
        Assert.Equal("PENDING", (await RowAsync(db, orderId)).Status);
    }

    [Fact]
    public async Task A_user_without_sales_create_is_refused()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var (orderId, courierId) = await DeliveryAsync(db, seed);
        var repository = new EfDeliveryOrdersWriteRepository(db);

        // A user of this test's own, with no grants at all: another account in the seed may hold everything, so
        // picking one and assuming it lacks sales.create is how this test went red on a tree nobody touched.
        var stranger = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({stranger}, {"delivery-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Delivery user', TRUE)
            """);

        var dispatch = await repository.DispatchAsync(orderId, seed.BranchId, stranger, courierId);
        var deliver = await repository.DeliverAsync(orderId, seed.BranchId, stranger);

        Assert.Equal("FORBIDDEN", dispatch.ErrorCode);
        Assert.Equal("FORBIDDEN", deliver.ErrorCode);
        Assert.Equal("PENDING", (await RowAsync(db, orderId)).Status);
    }

    /// <summary>A sale with a delivery order on it and a courier to take it, on the seed's own branch.</summary>
    private static async Task<(Guid OrderId, Guid CourierId)> DeliveryAsync(PmsDbContext db, SaleSeed.Seed seed)
    {
        var sale = await new EfSaleWriteRepository(db).CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId,
            seed.UserId, [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)], [new SaleWritePayment("CASH", 57m)]));
        Assert.True(sale.Success, sale.ErrorMessage);

        var courierId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO couriers (id, branch_id, full_name, phone) VALUES ({courierId}, {seed.BranchId}, 'Delivery courier', '0100')
            """);

        var orderId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO delivery_orders (id, branch_id, sale_id, delivery_address, delivery_fee, cod_amount, status)
            VALUES ({orderId}, {seed.BranchId}, {sale.SaleId}, '14 Nile Street, Giza', 15, 0, 'PENDING')
            """);

        return (orderId, courierId);
    }

    private static Task<OrderRow> RowAsync(PmsDbContext db, Guid orderId) =>
        db.Database.SqlQuery<OrderRow>($"""
            SELECT status AS "Status", courier_id AS "CourierId", dispatched_at AS "DispatchedAt",
                   delivered_at AS "DeliveredAt"
            FROM delivery_orders WHERE id = {orderId}
            """).SingleAsync();

    private sealed record OrderRow(string Status, Guid? CourierId, DateTimeOffset? DispatchedAt,
        DateTimeOffset? DeliveredAt);
}
