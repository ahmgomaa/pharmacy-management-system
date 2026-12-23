using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Raising a purchase order straight into the tables with no server in the path. It asserts the rows, not a
/// response body: the order and its lines are there with their total, and nothing moved - no stock, no money,
/// no entry in the books - because an order is a commitment to buy, not a delivery.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class PurchaseOrderWriteRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task An_order_is_written_with_its_lines_and_nothing_moves()
    {
        await using var db = NewContext();
        var repository = new EfPurchaseOrderWriteRepository(db);

        var productId = await db.Database.SqlQuery<Guid>($"""
            SELECT m.id AS "Value" FROM medicines m
            JOIN medicine_units mu ON mu.medicine_id = m.id AND mu.is_base_unit
            ORDER BY m.sku LIMIT 1
            """).FirstAsync();
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY name_en LIMIT 1
            """).FirstAsync();
        var userId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM users ORDER BY id LIMIT 1
            """).FirstAsync();
        await PermissionGrants.GrantAsync(db, userId, "purchases.create");

        // No supplier named: the order goes to the first active one, which is what the controller did.
        var result = await repository.CreateAsync(new PurchaseOrderWriteRequest(null, new DateOnly(2027, 1, 15),
            "monthly restock", [new PurchaseOrderWriteLine(productId, 10m, 5m)], branchId, userId));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.StartsWith("PO-", result.Order!.Number);
        Assert.Equal(50m, result.Order.Total);
        Assert.NotEqual(Guid.Empty, result.Order.SupplierId);

        var header = await db.Database.SqlQuery<OrderRow>($"""
            SELECT order_number AS "Number", status AS "Status", expected_date AS "ExpectedDate",
                   supplier_id AS "SupplierId", notes AS "Notes"
            FROM purchase_orders WHERE id = {result.Order.Id}
            """).SingleAsync();
        Assert.Equal(result.Order.Number, header.Number);
        Assert.Equal("APPROVED", header.Status);
        Assert.Equal(new DateOnly(2027, 1, 15), header.ExpectedDate);
        Assert.Equal("monthly restock", header.Notes);

        var line = await db.Database.SqlQuery<LineRow>($"""
            SELECT medicine_id AS "ProductId", quantity AS "Quantity", unit_cost AS "UnitCost"
            FROM purchase_order_items WHERE purchase_order_id = {result.Order.Id}
            """).SingleAsync();
        Assert.Equal(productId, line.ProductId);
        Assert.Equal(10m, line.Quantity);
        Assert.Equal(5m, line.UnitCost);

        // An order moves nothing: no entry in the books, and no delivery was booked against it.
        var entries = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM journal_entries WHERE source_id = {result.Order.Id}
            """).SingleAsync();
        Assert.Equal(0, entries);
        var receipts = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM goods_receipts WHERE purchase_order_number = {result.Order.Number}
            """).SingleAsync();
        Assert.Equal(0, receipts);
    }

    [Fact]
    public async Task A_user_without_the_permission_cannot_raise_an_order()
    {
        await using var db = NewContext();
        var repository = new EfPurchaseOrderWriteRepository(db);

        var productId = await db.Database.SqlQuery<Guid>($"""
            SELECT m.id AS "Value" FROM medicines m
            JOIN medicine_units mu ON mu.medicine_id = m.id AND mu.is_base_unit
            ORDER BY m.sku LIMIT 1
            """).FirstAsync();
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM branches WHERE is_active ORDER BY name_en LIMIT 1
            """).FirstAsync();

        // A user id with no roles at all: the write has to say no, not the button.
        var result = await repository.CreateAsync(new PurchaseOrderWriteRequest(null, null, null,
            [new PurchaseOrderWriteLine(productId, 1m, 1m)], branchId, Guid.NewGuid()));

        Assert.False(result.Success);
        Assert.Equal("FORBIDDEN", result.ErrorCode);
    }

    private sealed record OrderRow(string Number, string Status, DateOnly? ExpectedDate, Guid SupplierId,
        string? Notes);

    private sealed record LineRow(Guid ProductId, decimal Quantity, decimal UnitCost);
}
