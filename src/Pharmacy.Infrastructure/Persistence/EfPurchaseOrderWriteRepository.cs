using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// A purchase order written straight into the tables, in one transaction: the order and its lines. Nothing
/// moves until a delivery is booked, so there is no stock movement, drawer movement or journal entry here.
/// It carries the rules PurchasingController.CreateOrder carried, because a terminal with no server calls
/// this one: a signed-in user holding purchases.create, at least one line, a supplier that exists or the
/// first active one, a positive quantity and a cost that is not negative on every line, and a product whose
/// base unit exists.
/// </summary>
public sealed class EfPurchaseOrderWriteRepository(PmsDbContext db) : IPurchaseOrderWriteRepository
{
    public async Task<PurchaseOrderCreateResult> CreateAsync(PurchaseOrderWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return PurchaseOrderCreateResult.Fail("NOT_ALLOWED", "A signed-in user and a branch are required.", 401);
        }

        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.PurchasesCreate,
                cancellationToken))
        {
            return PurchaseOrderCreateResult.Fail("FORBIDDEN",
                "Raising a purchase order needs the purchases.create permission.", 403);
        }

        if (request.Lines.Count == 0)
        {
            return PurchaseOrderCreateResult.Fail("INVALID_REQUEST", "An order needs at least one line.", 400);
        }

        var supplier = await ResolveSupplierAsync(request.SupplierId, cancellationToken);
        if (supplier is null)
        {
            return PurchaseOrderCreateResult.Fail("INVALID_REQUEST", "A supplier is required and none exists.", 400);
        }

        var prepared = new List<(Guid ProductId, string ProductName, Guid UnitId, decimal Quantity, decimal UnitCost)>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0m || line.UnitCost < 0m)
            {
                return PurchaseOrderCreateResult.Fail("INVALID_REQUEST",
                    "Quantities must be positive and costs cannot be negative.", 400);
            }

            var unit = await db.Database.SqlQuery<BaseUnit>($"""
                SELECT mu.id AS "UnitId", m.name_en AS "ProductName"
                FROM medicine_units mu
                JOIN medicines m ON m.id = mu.medicine_id
                WHERE mu.medicine_id = {line.ProductId} AND mu.is_base_unit
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (unit is null)
            {
                return PurchaseOrderCreateResult.Fail("NOT_FOUND",
                    "A line points at a product that does not exist.", 404);
            }

            prepared.Add((line.ProductId, unit.ProductName, unit.UnitId, line.Quantity, line.UnitCost));
        }

        var orderId = Guid.NewGuid();
        var number = $"PO-{CairoTime.Today:yyyyMMdd}-{orderId.ToString("N")[..6].ToUpperInvariant()}";
        var orderDate = CairoTime.Today;
        var total = prepared.Sum(line => Math.Round(line.Quantity * line.UnitCost, 2, MidpointRounding.AwayFromZero));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_orders (id, order_number, supplier_id, branch_id, order_date, expected_date, status, notes, created_by)
            VALUES ({orderId}, {number}, {supplier.Id}, {request.BranchId}, {orderDate}, {request.ExpectedDate},
                    'APPROVED', {request.Notes}, {request.UserId})
            """, cancellationToken);

        foreach (var line in prepared)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO purchase_order_items (purchase_order_id, medicine_id, unit_id, quantity, unit_cost)
                VALUES ({orderId}, {line.ProductId}, {line.UnitId}, {line.Quantity}, {line.UnitCost})
                """, cancellationToken);
        }

        await AuditSql.WriteAsync(db, request.BranchId, request.UserId, "PURCHASE_ORDER_CREATED", "purchase_orders",
            orderId, new { number, supplierId = supplier.Id, total, lines = prepared.Count }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return PurchaseOrderCreateResult.Ok(new PurchaseOrderCreated(orderId, number, supplier.Id, supplier.Name,
            orderDate, request.ExpectedDate, "APPROVED", request.Notes, total,
            prepared.Select(line => new PurchaseOrderCreatedLine(line.ProductId, line.ProductName, line.UnitId,
                line.Quantity, line.UnitCost)).ToList()));
    }

    /// <summary>
    /// The supplier the order is raised against: the one the screen named when it exists and is active, or
    /// the first active one, which is what the controller did. Null when the pharmacy has no supplier at all.
    /// </summary>
    private async Task<SupplierRef?> ResolveSupplierAsync(Guid? supplierId, CancellationToken cancellationToken)
    {
        if (supplierId is { } named)
        {
            return await db.Database.SqlQuery<SupplierRef>($"""
                SELECT id AS "Id", name AS "Name" FROM suppliers WHERE id = {named} AND is_active
                """).FirstOrDefaultAsync(cancellationToken);
        }

        return await db.Database.SqlQuery<SupplierRef>($"""
            SELECT id AS "Id", name AS "Name" FROM suppliers WHERE is_active ORDER BY name LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);
    }

    private sealed record SupplierRef(Guid Id, string Name);

    private sealed record BaseUnit(Guid UnitId, string ProductName);
}
