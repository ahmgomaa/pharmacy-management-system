using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// Everything the item card shows about one product in one read: the catalogue fields the card's
/// General tab edits, the units with their conversion, the active ingredients, the stock figures the
/// stock report defines, and the newest price change with who made it and why.
/// </summary>
[ApiController]
[Authorize]
public sealed class ProductCardController(PmsDbContext db) : ControllerBase
{
    [HttpGet("/products/{id:guid}/card")]
    [RequirePermission("medicines.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var product = await db.Database.SqlQuery<ProductCardHeader>($"""
            SELECT m.id AS "Id", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.generic_name AS "GenericName", m.dosage AS "Dosage",
                   m.pharmaceutical_form AS "DosageForm", m.route AS "Route",
                   m.units_per_pack::int AS "UnitsPerPack", m.minimum_stock AS "MinimumStock",
                   category.name_en AS "Category", manufacturer.name AS "Manufacturer",
                   location.location_code AS "DefaultShelf",
                   (SELECT barcode FROM medicine_barcodes WHERE medicine_id = m.id
                     ORDER BY is_primary DESC, barcode LIMIT 1) AS "Barcode",
                   m.selling_price AS "SellingPrice", m.previous_price AS "PreviousPrice",
                   m.prescription_required AS "RequiresRx", m.controlled_class AS "ControlSchedule",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion"
            FROM medicines m
            LEFT JOIN categories category ON category.id = m.category_id
            LEFT JOIN manufacturers manufacturer ON manufacturer.id = m.manufacturer_id
            LEFT JOIN storage_locations location ON location.id = m.default_location_id
            WHERE m.id = {id}
            """).SingleOrDefaultAsync(cancellationToken);

        if (product is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND",
                "No product exists with this identifier.");
        }

        var units = await db.Database.SqlQuery<ProductCardUnit>($"""
            SELECT unit_name_en AS "Name", unit_name_ar AS "NameAr",
                   conversion_to_base AS "Conversion", is_base_unit AS "IsBase"
            FROM medicine_units
            WHERE medicine_id = {id}
            ORDER BY conversion_to_base
            """).ToListAsync(cancellationToken);

        var ingredients = await db.Database.SqlQuery<ProductCardIngredient>($"""
            SELECT i.name AS "Name", mi.strength AS "Strength"
            FROM medicine_ingredients mi
            JOIN ingredients i ON i.id = mi.ingredient_id
            WHERE mi.medicine_id = {id}
            ORDER BY i.name
            """).ToListAsync(cancellationToken);

        // The stock report's definition: on hand is what the branch holds, reserved is promised to a
        // customer, quarantined and expired are held but not sellable, available is what a sale may take.
        var stock = await db.Database.SqlQuery<ProductCardStock>($"""
            SELECT coalesce(sum(balance.on_hand), 0) AS "OnHand",
                   coalesce(sum(balance.reserved), 0) AS "Reserved",
                   coalesce(sum(CASE WHEN batch.status = 'QUARANTINED' THEN balance.on_hand ELSE 0 END), 0) AS "Quarantined",
                   coalesce(sum(CASE WHEN batch.expiration_date < CURRENT_DATE THEN balance.on_hand ELSE 0 END), 0) AS "Expired",
                   coalesce(sum(balance.on_hand), 0) - coalesce(sum(balance.reserved), 0)
                     - coalesce(sum(CASE WHEN batch.status = 'QUARANTINED' THEN balance.on_hand ELSE 0 END), 0)
                     - coalesce(sum(CASE WHEN batch.expiration_date < CURRENT_DATE THEN balance.on_hand ELSE 0 END), 0)
                     AS "Available"
            FROM stock_balances balance
            JOIN batches batch ON batch.id = balance.batch_id
            WHERE batch.medicine_id = {id}
            """).SingleAsync(cancellationToken);

        var price = await db.Database.SqlQuery<ProductCardPriceChange>($"""
            SELECT history.selling_price AS "Price", history.previous_price AS "PreviousPrice",
                   history.effective_from AS "ChangedAt", users.username AS "ChangedBy",
                   history.reason AS "Reason"
            FROM medicine_price_history history
            LEFT JOIN users ON users.id = history.changed_by
            WHERE history.medicine_id = {id}
            ORDER BY history.effective_from DESC
            LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);

        var batches = await db.Database.SqlQuery<ProductCardBatch>($"""
            SELECT batch.batch_number AS "BatchNumber", batch.expiration_date AS "Expiry",
                   batch.status AS "Status", batch.effective_unit_cost AS "UnitCost",
                   coalesce((SELECT sum(balance.on_hand) FROM stock_balances balance
                             WHERE balance.batch_id = batch.id), 0) AS "OnHand"
            FROM batches batch
            WHERE batch.medicine_id = {id}
            ORDER BY batch.expiration_date
            """).ToListAsync(cancellationToken);

        return Ok(new ProductCard(product, units, ingredients, stock, price, batches));
    }
}

public sealed record ProductCardHeader(
    Guid Id, string Sku, string NameEn, string NameAr, string? GenericName, string? Dosage, string? DosageForm,
    string? Route, int? UnitsPerPack, decimal MinimumStock, string? Category, string? Manufacturer,
    string? DefaultShelf, string? Barcode, decimal SellingPrice, decimal? PreviousPrice, bool RequiresRx,
    string ControlSchedule, bool IsActive, int RowVersion);

public sealed record ProductCardUnit(string Name, string? NameAr, decimal Conversion, bool IsBase);

public sealed record ProductCardIngredient(string Name, string? Strength);

public sealed record ProductCardStock(decimal OnHand, decimal Available, decimal Reserved, decimal Quarantined,
    decimal Expired);

public sealed record ProductCardPriceChange(decimal Price, decimal? PreviousPrice, DateTimeOffset ChangedAt,
    string? ChangedBy, string? Reason);

public sealed record ProductCardBatch(string BatchNumber, DateOnly Expiry, string Status, decimal UnitCost, decimal OnHand);

public sealed record ProductCard(ProductCardHeader Product, IReadOnlyList<ProductCardUnit> Units,
    IReadOnlyList<ProductCardIngredient> Ingredients, ProductCardStock Stock, ProductCardPriceChange? Price,
    IReadOnlyList<ProductCardBatch> Batches);
