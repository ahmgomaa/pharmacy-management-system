using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class SupplierCatalogueController(PmsDbContext db) : ControllerBase
{
    [HttpGet("/suppliers/{supplierId:guid}/items")]
    [RequirePermission("inventory.view")]
    public async Task<IActionResult> ListItems(Guid supplierId, [FromQuery] string? q,
        CancellationToken cancellationToken = default)
    {
        var term = string.IsNullOrWhiteSpace(q) ? null : $"%{q.Trim()}%";

        var rows = await db.Database.SqlQuery<SupplierItemRow>($"""
            SELECT si.id AS "Id", si.supplier_id AS "SupplierId", si.medicine_id AS "ProductId",
                   m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   coalesce(si.supplier_code, '') AS "SupplierCode",
                   coalesce(h.unit_cost, si.last_price)::numeric AS "LastPrice",
                   coalesce(h.order_date, si.last_order_date) AS "LastOrderDate"
            FROM supplier_items si
            JOIN medicines m ON m.id = si.medicine_id
            LEFT JOIN LATERAL (
                SELECT poi.unit_cost, po.order_date
                FROM purchase_order_items poi
                JOIN purchase_orders po ON po.id = poi.purchase_order_id
                WHERE po.supplier_id = si.supplier_id AND poi.medicine_id = si.medicine_id
                ORDER BY po.order_date DESC, po.created_at DESC
                LIMIT 1
            ) h ON TRUE
            WHERE si.supplier_id = {supplierId} AND si.is_active
              AND ({term}::text IS NULL OR m.name_en ILIKE {term}::text OR m.name_ar ILIKE {term}::text
                   OR m.sku ILIKE {term}::text OR coalesce(si.supplier_code, '') ILIKE {term}::text)
            ORDER BY m.name_en
            """).ToListAsync(cancellationToken);

        return Ok(new { items = rows, count = rows.Count });
    }

    [HttpGet("/products/{productId:guid}/suppliers")]
    [RequirePermission("inventory.view")]
    public async Task<IActionResult> ListProductSuppliers(Guid productId, CancellationToken cancellationToken = default)
    {
        var rows = await db.Database.SqlQuery<ProductSupplierRow>($"""
            SELECT si.id AS "Id", si.supplier_id AS "SupplierId", s.name AS "SupplierName",
                   coalesce(si.supplier_code, '') AS "SupplierCode",
                   coalesce(h.unit_cost, si.last_price)::numeric AS "LastPrice",
                   coalesce(h.order_date, si.last_order_date) AS "LastOrderDate"
            FROM supplier_items si
            JOIN suppliers s ON s.id = si.supplier_id
            LEFT JOIN LATERAL (
                SELECT poi.unit_cost, po.order_date
                FROM purchase_order_items poi
                JOIN purchase_orders po ON po.id = poi.purchase_order_id
                WHERE po.supplier_id = si.supplier_id AND poi.medicine_id = si.medicine_id
                ORDER BY po.order_date DESC, po.created_at DESC
                LIMIT 1
            ) h ON TRUE
            WHERE si.medicine_id = {productId} AND si.is_active
            ORDER BY s.name
            """).ToListAsync(cancellationToken);

        return Ok(new { items = rows, count = rows.Count });
    }

    [HttpPost("/suppliers/{supplierId:guid}/items")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> AddItem(Guid supplierId, [FromBody] SupplierItemRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ProductId == Guid.Empty)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A product is required.");
        }

        if (request.LastPrice < 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A price cannot be negative.");
        }

        var supplierExists = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM suppliers WHERE id = {supplierId}")
            .SingleAsync(cancellationToken);
        if (supplierExists == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No supplier with that id.");
        }

        var productExists = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM medicines WHERE id = {request.ProductId}")
            .SingleAsync(cancellationToken);
        if (productExists == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No product with that id.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO supplier_items (id, supplier_id, medicine_id, supplier_code, last_price, last_order_date)
            VALUES ({Guid.NewGuid()}, {supplierId}, {request.ProductId}, {request.SupplierCode}, {request.LastPrice}, {request.LastOrderDate})
            ON CONFLICT (supplier_id, medicine_id) DO UPDATE
                SET supplier_code = EXCLUDED.supplier_code,
                    last_price = EXCLUDED.last_price,
                    last_order_date = EXCLUDED.last_order_date,
                    is_active = TRUE,
                    row_version = supplier_items.row_version + 1,
                    updated_at = NOW()
            """, cancellationToken);

        var id = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM supplier_items
            WHERE supplier_id = {supplierId} AND medicine_id = {request.ProductId}
            """).SingleAsync(cancellationToken);

        return Ok(new { id });
    }

    [HttpPut("/supplier-items/{id:guid}")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> UpdateItem(Guid id, [FromBody] SupplierItemRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.LastPrice < 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A price cannot be negative.");
        }

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE supplier_items
               SET supplier_code = {request.SupplierCode},
                   last_price = {request.LastPrice},
                   last_order_date = {request.LastOrderDate},
                   row_version = row_version + 1,
                   updated_at = NOW()
             WHERE id = {id}
            """, cancellationToken);

        if (updated == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No catalogue row with that id.");
        }

        return Ok(new { id });
    }

    [HttpDelete("/supplier-items/{id:guid}")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> RemoveItem(Guid id, CancellationToken cancellationToken = default)
    {
        var removed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM supplier_items WHERE id = {id}
            """, cancellationToken);

        if (removed == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No catalogue row with that id.");
        }

        return Ok(new { id });
    }
}

public sealed record SupplierItemRequest(Guid ProductId, string? SupplierCode, decimal LastPrice, DateOnly? LastOrderDate);

public sealed record SupplierItemRow(Guid Id, Guid SupplierId, Guid ProductId, string Sku, string NameEn, string NameAr,
    string SupplierCode, decimal LastPrice, DateOnly? LastOrderDate);

public sealed record ProductSupplierRow(Guid Id, Guid SupplierId, string SupplierName, string SupplierCode,
    decimal LastPrice, DateOnly? LastOrderDate);
