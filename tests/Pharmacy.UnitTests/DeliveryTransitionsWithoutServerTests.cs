using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The delivery board's two moves with no server behind it: dispatch and deliver go to the terminal's own
/// tables, and a terminal with no database says so by answering nothing, which is what leaves the screen asking
/// its server - the way a copy without a database has always worked.
///
/// What FakeDeliveryOrders deliberately does not enforce: the audit line, the row version the update bumps and
/// the timestamps the database would stamp. Those live in EfDeliveryOrdersWriteRepository and are proved
/// against the tables.
/// </summary>
public sealed class DeliveryTransitionsWithoutServerTests
{
    private static (DeliveryOrdersGateway Gateway, FakeDeliveryOrders Store) Gateway(
        FakeDeliveryOrders? store = null)
    {
        store ??= new FakeDeliveryOrders();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = store.BranchId };
        var gateway = new DeliveryOrdersGateway(() => throw new InvalidOperationException("no database in this test"),
            session, () => store);
        return (gateway, store);
    }

    [Fact]
    public async Task Dispatching_an_order_puts_it_out_for_delivery_with_the_courier()
    {
        var (gateway, store) = Gateway();
        var order = store.Add("PENDING");

        var result = await gateway.DispatchAsync(order, store.CourierId, CancellationToken.None);

        Assert.True(result!.IsSuccess, result.Error?.Message);
        Assert.Equal("OUT_FOR_DELIVERY", store.StatusOf(order));
        Assert.Equal(store.CourierId, store.CourierOf(order));
    }

    [Fact]
    public async Task A_courier_that_does_not_exist_on_this_branch_is_refused()
    {
        var (gateway, store) = Gateway();
        var order = store.Add("PENDING");

        var result = await gateway.DispatchAsync(order, Guid.NewGuid(), CancellationToken.None);

        Assert.False(result!.IsSuccess);
        Assert.Equal("NOT_FOUND", result.Error?.Code);
        Assert.Equal("PENDING", store.StatusOf(order));
    }

    [Fact]
    public async Task An_order_that_already_left_cannot_be_dispatched_again()
    {
        var (gateway, store) = Gateway();
        var order = store.Add("DELIVERED");

        var result = await gateway.DispatchAsync(order, store.CourierId, CancellationToken.None);

        Assert.False(result!.IsSuccess);
        Assert.Equal("INVALID_TRANSITION", result.Error?.Code);
        Assert.Equal("DELIVERED", store.StatusOf(order));
    }

    [Fact]
    public async Task A_user_without_sales_create_cannot_move_an_order()
    {
        var (gateway, store) = Gateway();
        store.MayMove = false;
        var order = store.Add("PENDING");

        var dispatch = await gateway.DispatchAsync(order, store.CourierId, CancellationToken.None);
        var deliver = await gateway.DeliverAsync(order, CancellationToken.None);

        Assert.Equal("FORBIDDEN", dispatch!.Error?.Code);
        Assert.Equal("FORBIDDEN", deliver!.Error?.Code);
        Assert.Equal("PENDING", store.StatusOf(order));
    }

    [Fact]
    public async Task An_order_that_never_left_cannot_be_delivered()
    {
        var (gateway, store) = Gateway();
        var order = store.Add("PENDING");

        var result = await gateway.DeliverAsync(order, CancellationToken.None);

        Assert.False(result!.IsSuccess);
        Assert.Equal("INVALID_TRANSITION", result.Error?.Code);
        Assert.Equal("PENDING", store.StatusOf(order));
    }

    [Fact]
    public async Task Delivering_an_order_that_left_marks_it_delivered_once()
    {
        var (gateway, store) = Gateway();
        var order = store.Add("OUT_FOR_DELIVERY");

        var first = await gateway.DeliverAsync(order, CancellationToken.None);
        var again = await gateway.DeliverAsync(order, CancellationToken.None);

        Assert.True(first!.IsSuccess, first.Error?.Message);
        Assert.Equal("DELIVERED", store.StatusOf(order));
        Assert.False(again!.IsSuccess);
        Assert.Equal("INVALID_TRANSITION", again.Error?.Code);
    }

    [Fact]
    public async Task A_terminal_with_no_database_answers_nothing_so_the_screen_asks_its_server()
    {
        var store = new FakeDeliveryOrders();
        var gateway = new DeliveryOrdersGateway(() => throw new InvalidOperationException("no database in this test"),
            new SessionContext { UserId = Guid.NewGuid(), BranchId = store.BranchId });
        var order = store.Add("PENDING");

        Assert.Null(await gateway.DispatchAsync(order, store.CourierId, CancellationToken.None));
        Assert.Null(await gateway.DeliverAsync(order, CancellationToken.None));
        Assert.Equal("PENDING", store.StatusOf(order));
    }
}

/// <summary>
/// A stand-in for the delivery tables that refuses what the real write refuses: no permission, an order that is
/// not on this branch, a courier that does not exist and a transition that does not make sense. Its comment
/// above names what it does not do.
/// </summary>
public sealed class FakeDeliveryOrders : IDeliveryOrdersWriteRepository
{
    public Guid BranchId { get; set; } = Guid.NewGuid();
    public Guid CourierId { get; set; } = Guid.NewGuid();
    public bool MayMove { get; set; } = true;

    private readonly Dictionary<Guid, (string Status, Guid? Courier)> _orders = new();

    public Guid Add(string status)
    {
        var id = Guid.NewGuid();
        _orders[id] = (status, null);
        return id;
    }

    public string StatusOf(Guid id) => _orders[id].Status;

    public Guid? CourierOf(Guid id) => _orders[id].Courier;

    public Task<DeliveryOrderTransitionResult> DispatchAsync(Guid orderId, Guid branchId, Guid userId,
        Guid courierId, CancellationToken cancellationToken = default)
    {
        if (!MayMove || userId == Guid.Empty || branchId != BranchId)
        {
            return Task.FromResult(MayMove
                ? DeliveryOrderTransitionResult.Fail("NOT_FOUND", "No delivery order exists with this identifier.", 404)
                : DeliveryOrderTransitionResult.Fail("FORBIDDEN",
                    "Moving a delivery order needs the sales.create permission.", 403));
        }

        if (!_orders.TryGetValue(orderId, out var order))
        {
            return Task.FromResult(DeliveryOrderTransitionResult.Fail("NOT_FOUND",
                "No delivery order exists with this identifier.", 404));
        }

        if (order.Status is not ("PENDING" or "ASSIGNED"))
        {
            return Task.FromResult(DeliveryOrderTransitionResult.Fail("INVALID_TRANSITION",
                $"An order that is {order.Status} cannot be dispatched.", 409));
        }

        if (courierId != CourierId)
        {
            return Task.FromResult(DeliveryOrderTransitionResult.Fail("NOT_FOUND",
                "No courier exists with this identifier for this branch.", 404));
        }

        _orders[orderId] = ("OUT_FOR_DELIVERY", courierId);
        return Task.FromResult(DeliveryOrderTransitionResult.Ok(new DeliveryOrderTransition(orderId,
            "OUT_FOR_DELIVERY", courierId, DateTimeOffset.UtcNow, null)));
    }

    public Task<DeliveryOrderTransitionResult> DeliverAsync(Guid orderId, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (!MayMove || userId == Guid.Empty || branchId != BranchId)
        {
            return Task.FromResult(MayMove
                ? DeliveryOrderTransitionResult.Fail("NOT_FOUND", "No delivery order exists with this identifier.", 404)
                : DeliveryOrderTransitionResult.Fail("FORBIDDEN",
                    "Moving a delivery order needs the sales.create permission.", 403));
        }

        if (!_orders.TryGetValue(orderId, out var order))
        {
            return Task.FromResult(DeliveryOrderTransitionResult.Fail("NOT_FOUND",
                "No delivery order exists with this identifier.", 404));
        }

        if (order.Status != "OUT_FOR_DELIVERY")
        {
            return Task.FromResult(DeliveryOrderTransitionResult.Fail("INVALID_TRANSITION",
                $"An order that is {order.Status} cannot be marked delivered.", 409));
        }

        _orders[orderId] = ("DELIVERED", order.Courier);
        return Task.FromResult(DeliveryOrderTransitionResult.Ok(new DeliveryOrderTransition(orderId, "DELIVERED",
            order.Courier, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)));
    }
}
