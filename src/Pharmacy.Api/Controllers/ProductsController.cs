using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class ProductsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/products")]
    [RequirePermission("medicines.view")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Page must be 1 or greater.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var term = (q ?? string.Empty).Trim();
        var offset = (page - 1) * pageSize;

        var items = await db.Database.SqlQuery<ProductRow>($"""
            SELECT m.id AS "Id", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.dosage AS "Dosage", m.pharmaceutical_form AS "DosageForm",
                   m.units_per_pack::int AS "UnitsPerPack", m.selling_price AS "SellingPrice",
                   m.prescription_required AS "RequiresRx", m.controlled_class AS "ControlSchedule",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion",
                   location.location_code AS "DefaultLocationCode",
                   history.selling_price AS "LastPrice", history.previous_price AS "PreviousPrice",
                   history.reason AS "LastPriceReason", history.effective_from AS "LastPriceChangedAt"
            FROM medicines m
            LEFT JOIN storage_locations location ON location.id = m.default_location_id
            LEFT JOIN LATERAL (
                SELECT selling_price, previous_price, reason, effective_from
                FROM medicine_price_history
                WHERE medicine_id = m.id
                ORDER BY effective_from DESC
                LIMIT 1
            ) history ON TRUE
            WHERE m.is_active
              AND ({term} = ''
                   OR m.name_ar ILIKE '%' || {term} || '%'
                   OR m.name_en ILIKE '%' || {term} || '%'
                   OR m.sku ILIKE '%' || {term} || '%'
                   OR coalesce(m.generic_name, '') ILIKE '%' || {term} || '%')
            ORDER BY m.name_ar
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var totalCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM medicines m
            WHERE m.is_active
              AND ({term} = ''
                   OR m.name_ar ILIKE '%' || {term} || '%'
                   OR m.name_en ILIKE '%' || {term} || '%'
                   OR m.sku ILIKE '%' || {term} || '%'
                   OR coalesce(m.generic_name, '') ILIKE '%' || {term} || '%')
            """).SingleAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount });
    }

    [HttpGet("/products/{id:guid}")]
    [RequirePermission("medicines.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var product = await db.Database.SqlQuery<ProductRow>($"""
            SELECT m.id AS "Id", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.dosage AS "Dosage", m.pharmaceutical_form AS "DosageForm",
                   m.units_per_pack::int AS "UnitsPerPack", m.selling_price AS "SellingPrice",
                   m.prescription_required AS "RequiresRx", m.controlled_class AS "ControlSchedule",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion",
                   history.selling_price AS "LastPrice", history.previous_price AS "PreviousPrice",
                   history.reason AS "LastPriceReason", history.effective_from AS "LastPriceChangedAt",
                   location.location_code AS "DefaultLocationCode"
            FROM medicines m
            LEFT JOIN storage_locations location ON location.id = m.default_location_id
            LEFT JOIN LATERAL (
                SELECT selling_price, previous_price, reason, effective_from
                FROM medicine_price_history
                WHERE medicine_id = m.id
                ORDER BY effective_from DESC
                LIMIT 1
            ) history ON TRUE
            WHERE m.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

        return product is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No product exists with this identifier.")
            : Ok(product);
    }

    /// <summary>The next free MED-nnnn code, so the New product dialog opens with a code that prints on the label.</summary>
    [HttpGet("/products/next-code")]
    [RequirePermission("medicines.create")]
    public async Task<IActionResult> NextCode(CancellationToken cancellationToken)
    {
        var highest = await db.Database.SqlQuery<int?>($"""
            SELECT COALESCE(MAX(NULLIF(regexp_replace(sku, '\D', '', 'g'), '')::int), 0) AS "Value"
            FROM medicines
            WHERE sku LIKE 'MED-%'
            """).SingleAsync(cancellationToken);

        return Ok(new { code = "MED-" + ((highest ?? 0) + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture) });
    }

    [HttpPost("/products")]
    [RequirePermission("medicines.create")]
    public async Task<IActionResult> Create([FromBody] ProductWriteRequest request, CancellationToken cancellationToken)
    {
        var validation = Validate(request);
        if (validation is not null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", validation);
        }

        var skuExists = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM medicines WHERE sku = {request.Sku}")
            .SingleAsync(cancellationToken);
        if (skuExists > 0)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_SKU", "A product with this SKU already exists.");
        }

        var taxRateId = await ResolveTaxRateIdAsync(request.TaxCode, cancellationToken);
        if (taxRateId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The tax code does not exist.");
        }

        var id = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var defaultLocationId = await ResolveLocationAsync(request.DefaultLocationCode, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, generic_name, dosage, pharmaceutical_form, route,
                                   units_per_pack, tax_rate_id, selling_price, prescription_required,
                                   controlled_class, is_active, created_by, default_location_id)
            VALUES ({id}, {request.Sku!}, {request.NameEn!}, {request.NameAr!}, {request.GenericName}, {request.Dosage},
                    {request.DosageForm}, {request.Route}, {request.UnitsPerPack}, {taxRateId.Value},
                    {request.SellingPrice}, {request.RequiresRx}, {request.ControlSchedule ?? "NONE"}, TRUE,
                    {requestContext.UserId}, {defaultLocationId})
            """, cancellationToken);

        // A pack of more than one piece gets its own units, so the till can sell a box, a strip or a
        // single piece and convert between them.
        var piecesPerPack = request.UnitsPerPack is > 0 ? request.UnitsPerPack.Value : 1;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                        is_base_unit, is_default_sale_unit, is_default_purchase_unit)
            VALUES ({unitId}, {id}, 'Piece', 'قطعة', 1, TRUE, TRUE, TRUE)
            """, cancellationToken);

        if (piecesPerPack > 1)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                            is_base_unit, is_default_sale_unit, is_default_purchase_unit)
                VALUES ({Guid.NewGuid()}, {id}, 'Box', 'علبة', {piecesPerPack}, FALSE, TRUE, TRUE)
                ON CONFLICT (medicine_id, unit_name_en) DO NOTHING
                """, cancellationToken);

            if (piecesPerPack % 10 == 0 && piecesPerPack > 10)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                                is_base_unit, is_default_sale_unit, is_default_purchase_unit)
                    VALUES ({Guid.NewGuid()}, {id}, 'Strip', 'شريط', 10, FALSE, FALSE, FALSE)
                    ON CONFLICT (medicine_id, unit_name_en) DO NOTHING
                    """, cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);

        var created = await LoadAsync(id, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id }, created);
    }

    [HttpGet("/products/{id:guid}/units")]
    [RequirePermission("medicines.view")]
    public async Task<IActionResult> Units(Guid id, CancellationToken cancellationToken)
    {
        var units = await db.Database.SqlQuery<MedicineUnitRow>($"""
            SELECT id AS "Id", unit_name_en AS "NameEn", unit_name_ar AS "NameAr",
                   conversion_to_base AS "Conversion", is_base_unit AS "IsBaseUnit",
                   is_default_sale_unit AS "IsDefaultSale"
            FROM medicine_units WHERE medicine_id = {id}
            ORDER BY conversion_to_base
            """).ToListAsync(cancellationToken);

        return units.Count == 0
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "This product has no units.")
            : Ok(new { items = units });
    }

    [HttpPut("/products/{id:guid}")]
    [RequirePermission("medicines.edit")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ProductWriteRequest request, CancellationToken cancellationToken)
    {
        var validation = Validate(request);
        if (validation is not null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", validation);
        }

        var taxRateId = await ResolveTaxRateIdAsync(request.TaxCode, cancellationToken);
        if (taxRateId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The tax code does not exist.");
        }

        // A selling price that changes silently is the thing a customer disputes at the counter, and the schema
        // already carries medicine_price_history with a mandatory reason. The old price is read before the
        // update so the history row has both figures.
        var currentPrice = await db.Database.SqlQuery<decimal?>($"""
            SELECT selling_price AS "Value" FROM medicines WHERE id = {id}
            """).SingleOrDefaultAsync(cancellationToken);

        var priceChanged = currentPrice is { } previous && previous != request.SellingPrice;
        if (priceChanged)
        {
            if (string.IsNullOrWhiteSpace(request.PriceChangeReason))
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "PRICE_REASON_REQUIRED",
                    "A price change needs a reason.");
            }

            if (!requestContext.HasPermission("medicines.change_price"))
            {
                return this.ProblemWithCode(StatusCodes.Status403Forbidden, "PRICE_PERMISSION_REQUIRED",
                    "Changing a selling price needs the medicines.change_price permission.");
            }
        }

        var defaultLocationId = await ResolveLocationAsync(request.DefaultLocationCode, cancellationToken);

        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE medicines
            SET name_en = {request.NameEn},
                name_ar = {request.NameAr},
                generic_name = {request.GenericName},
                dosage = {request.Dosage},
                pharmaceutical_form = {request.DosageForm},
                route = {request.Route},
                units_per_pack = {request.UnitsPerPack},
                tax_rate_id = {taxRateId.Value},
                selling_price = {request.SellingPrice},
                prescription_required = {request.RequiresRx},
                controlled_class = {request.ControlSchedule ?? "NONE"},
                default_location_id = {defaultLocationId},
                row_version = row_version + 1,
                updated_at = NOW(),
                updated_by = {requestContext.UserId}
            WHERE id = {id} AND row_version = {request.RowVersion}
            """, cancellationToken);

        if (affected == 0)
        {
            var exists = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM medicines WHERE id = {id}")
                .SingleAsync(cancellationToken);

            return exists == 0
                ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No product exists with this identifier.")
                : this.ProblemWithCode(StatusCodes.Status409Conflict, "ROW_VERSION_CONFLICT",
                    "The product was modified by another user. Reload it and try again.");
        }

        if (priceChanged && requestContext.UserId is { } changedBy)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_price_history (medicine_id, selling_price, previous_price, changed_by, reason,
                                                    effective_from, effective_date)
                VALUES ({id}, {request.SellingPrice}, {currentPrice!.Value}, {changedBy},
                        {request.PriceChangeReason!.Trim()}, NOW(), CURRENT_DATE)
                """, cancellationToken);
        }

        return Ok(await LoadAsync(id, cancellationToken));
    }

    private Task<ProductRow?> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<ProductRow>($"""
            SELECT m.id AS "Id", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.dosage AS "Dosage", m.pharmaceutical_form AS "DosageForm",
                   m.units_per_pack::int AS "UnitsPerPack", m.selling_price AS "SellingPrice",
                   m.prescription_required AS "RequiresRx", m.controlled_class AS "ControlSchedule",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion",
                   location.location_code AS "DefaultLocationCode",
                   history.selling_price AS "LastPrice", history.previous_price AS "PreviousPrice",
                   history.reason AS "LastPriceReason", history.effective_from AS "LastPriceChangedAt"
            FROM medicines m
            LEFT JOIN storage_locations location ON location.id = m.default_location_id
            LEFT JOIN LATERAL (
                SELECT selling_price, previous_price, reason, effective_from
                FROM medicine_price_history
                WHERE medicine_id = m.id
                ORDER BY effective_from DESC
                LIMIT 1
            ) history ON TRUE
            WHERE m.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Turns a shelf code like "Z1-C03-S2-B1" into a storage location. A code typed for the first time is
    /// created for the branch, the same way the goods receipt screen does it, so the product dialog and the
    /// receiving grid agree on what a shelf is.
    /// </summary>
    private async Task<Guid?> ResolveLocationAsync(string? locationCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(locationCode))
        {
            return null;
        }

        var code = locationCode.Trim().ToUpperInvariant();
        if (requestContext.BranchId is not { } branch)
        {
            return null;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO storage_locations (id, branch_id, location_code, is_active)
            VALUES ({Guid.NewGuid()}, {branch}, {code}, TRUE)
            ON CONFLICT (branch_id, location_code) DO UPDATE SET is_active = TRUE
            """, cancellationToken);

        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM storage_locations WHERE branch_id = {branch} AND location_code = {code}
            """).SingleAsync(cancellationToken);
    }

    private async Task<Guid?> ResolveTaxRateIdAsync(string? taxCode, CancellationToken cancellationToken)
    {
        var code = string.IsNullOrWhiteSpace(taxCode) ? "EG-EXEMPT" : taxCode.Trim();
        var ids = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {code} AND is_active ORDER BY effective_from DESC LIMIT 1")
            .ToListAsync(cancellationToken);

        return ids.Count == 0 ? null : ids[0];
    }

    private static string? Validate(ProductWriteRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Sku)) return "SKU is required.";
        if (string.IsNullOrWhiteSpace(request.NameEn)) return "The English name is required.";
        if (string.IsNullOrWhiteSpace(request.NameAr)) return "The Arabic name is required.";
        if (request.SellingPrice < 0) return "The selling price cannot be negative.";
        if (request.UnitsPerPack is <= 0) return "Units per pack must be greater than zero.";
        return null;
    }
}

public sealed record MedicineUnitRow(Guid Id, string NameEn, string? NameAr, decimal Conversion,
    bool IsBaseUnit, bool IsDefaultSale);

public sealed record ProductRow(
    Guid Id,
    string Sku,
    string NameEn,
    string NameAr,
    string? Dosage,
    string? DosageForm,
    int? UnitsPerPack,
    decimal SellingPrice,
    bool RequiresRx,
    string ControlSchedule,
    bool IsActive,
    int RowVersion,
    decimal? LastPrice = null,
    decimal? PreviousPrice = null,
    string? LastPriceReason = null,
    DateTimeOffset? LastPriceChangedAt = null,
    string? DefaultLocationCode = null);

public sealed record ProductWriteRequest(
    string? Sku,
    string? NameEn,
    string? NameAr,
    string? GenericName = null,
    string? Dosage = null,
    string? DosageForm = null,
    string? Route = null,
    int? UnitsPerPack = null,
    decimal SellingPrice = 0,
    bool RequiresRx = false,
    string? ControlSchedule = null,
    string? TaxCode = null,
    string? PriceChangeReason = null,
    int RowVersion = 0,
    string? DefaultLocationCode = null);
