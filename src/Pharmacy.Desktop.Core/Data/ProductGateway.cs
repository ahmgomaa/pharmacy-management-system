using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The product dialog's save, answered by the database in process when there is one. It carries the rules the
/// server carried for it - the duplicate SKU, the row version the dialog was opened with, and the reason a
/// selling price needs - because moving the screen moved the method and left those rules behind in a controller
/// the program no longer runs. With no database it falls back to the server, which is the state it is in on a
/// terminal that still points at one.
/// </summary>
public sealed class ProductGateway(IApiClient apiClient, Func<PmsDbContext>? contextFactory, SessionContext session)
{
    /// <summary>Why the database was not used, when it was not, so the status line can say it.</summary>
    public string? UnavailableReason { get; private set; }

    public async Task<ApiResult<ProductEditDto>> SaveAsync(ProductWrite write, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.UserId is not { } userId)
        {
            // The same rule the till learned: an item saved on a server this shop cannot read is an item the
            // till will never find on its shelf. A terminal with no database says so and writes nothing.
            UnavailableReason = contextFactory is null
                ? "No database connection on this terminal."
                : "No signed-in user to attribute the change to.";
            return ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("NO_DATABASE",
                    "This terminal has no database of its own, so the item was not saved. Nothing was written.",
                    null), 503);
        }

        return await SaveInProcessAsync(write, userId, cancellationToken);
    }

    private async Task<ApiResult<ProductEditDto>> SaveInProcessAsync(ProductWrite write, Guid userId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(write.Sku) || string.IsNullOrWhiteSpace(write.NameEn)
            || string.IsNullOrWhiteSpace(write.NameAr))
        {
            return ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "A product needs a code and both of its names.", null), 400);
        }

        if (write.SellingPrice < 0m)
        {
            return ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "A selling price cannot be negative.", null), 400);
        }

        await using var db = contextFactory!();

        // The controller carried these as attributes; in process the write asks the roles table itself.
        var required = write.Id is null ? InProcessPermissions.MedicinesCreate : InProcessPermissions.MedicinesEdit;
        if (!await InProcessPermissions.HasAsync(db, userId, required, cancellationToken))
        {
            return ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("FORBIDDEN", $"Saving a product needs the {required} permission.", null), 403);
        }

        if (write.MinimumStock < 0m)
        {
            return ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "A minimum stock cannot be negative.", null), 400);
        }

        var taxRateId = await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM tax_rates
            WHERE tax_code = 'EG-EXEMPT' AND is_active
            ORDER BY effective_from DESC LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (taxRateId is null)
        {
            return ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "The tax code does not exist.", null), 400);
        }

        var defaultLocationId = await ResolveLocationAsync(db, write.DefaultLocationCode, cancellationToken);

        if (write.Id is null)
        {
            var duplicate = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM medicines WHERE sku = {write.Sku}
                """).SingleAsync(cancellationToken);
            if (duplicate > 0)
            {
                return ApiResult<ProductEditDto>.Fail(
                    new ApiErrorBody("DUPLICATE_SKU", "A product with this SKU already exists.", null), 409);
            }

            var id = Guid.NewGuid();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicines (id, sku, name_en, name_ar, generic_name, pharmaceutical_form,
                                       units_per_pack, tax_rate_id, selling_price, prescription_required,
                                       controlled_class, is_active, created_by, default_location_id, minimum_stock)
                VALUES ({id}, {write.Sku.Trim()}, {write.NameEn.Trim()}, {write.NameAr.Trim()},
                        {Blank(write.GenericName)}, {Blank(write.DosageForm)}, {write.UnitsPerPack},
                        {taxRateId.Value}, {write.SellingPrice}, {write.RequiresRx},
                        {(string.IsNullOrWhiteSpace(write.ControlSchedule) ? "NONE" : write.ControlSchedule.Trim())},
                        {write.IsActive}, {userId}, {defaultLocationId}, {write.MinimumStock})
                """, cancellationToken);

            // A pack of more than one piece gets its units here, so the till can sell a box, a strip or a
            // single piece and convert between them - the same units the server creates.
            var piecesPerPack = write.UnitsPerPack is > 0 ? write.UnitsPerPack.Value : 1;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                            is_base_unit, is_default_sale_unit, is_default_purchase_unit)
                VALUES ({Guid.NewGuid()}, {id}, 'Piece', 'قطعة', 1, TRUE, TRUE, TRUE)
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

            var created = await LoadAsync(db, id, cancellationToken);
            return created is null
                ? ApiResult<ProductEditDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "The product was written and could not be read back.", null), 500)
                : ApiResult<ProductEditDto>.Ok(created, 201);
        }

        var productId = write.Id.Value;
        var currentPrice = await db.Database.SqlQuery<decimal?>($"""
            SELECT selling_price AS "Value" FROM medicines WHERE id = {productId}
            """).SingleOrDefaultAsync(cancellationToken);

        if (currentPrice is null)
        {
            return ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No product exists with this identifier.", null), 404);
        }

        // A selling price that changes silently is what a customer disputes at the counter, so the reason is
        // required and the permission is asked of the roles table, not of the screen that hid the box.
        var priceChanged = currentPrice.Value != write.SellingPrice;
        if (priceChanged)
        {
            if (string.IsNullOrWhiteSpace(write.PriceChangeReason))
            {
                return ApiResult<ProductEditDto>.Fail(
                    new ApiErrorBody("INVALID_REQUEST", "A price change needs a reason.", null), 400);
            }

            if (!await InProcessPermissions.HasAsync(db, userId, "medicines.change_price", cancellationToken))
            {
                return ApiResult<ProductEditDto>.Fail(
                    new ApiErrorBody("PRICE_PERMISSION_REQUIRED",
                        "Changing a selling price needs the medicines.change_price permission.", null), 403);
            }
        }

        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE medicines
            SET name_en = {write.NameEn.Trim()},
                name_ar = {write.NameAr.Trim()},
                generic_name = {Blank(write.GenericName)},
                pharmaceutical_form = {Blank(write.DosageForm)},
                units_per_pack = {write.UnitsPerPack},
                tax_rate_id = {taxRateId.Value},
                selling_price = {write.SellingPrice},
                prescription_required = {write.RequiresRx},
                controlled_class = {(string.IsNullOrWhiteSpace(write.ControlSchedule) ? "NONE" : write.ControlSchedule.Trim())},
                is_active = {write.IsActive},
                minimum_stock = {write.MinimumStock},
                default_location_id = {defaultLocationId},
                row_version = row_version + 1,
                updated_at = NOW(),
                updated_by = {userId}
            WHERE id = {productId} AND row_version = {write.RowVersion}
            """, cancellationToken);

        if (affected == 0)
        {
            var exists = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM medicines WHERE id = {productId}
                """).SingleAsync(cancellationToken);
            return exists == 0
                ? ApiResult<ProductEditDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No product exists with this identifier.", null), 404)
                : ApiResult<ProductEditDto>.Fail(
                    new ApiErrorBody("ROW_VERSION_CONFLICT",
                        "The product was modified by another user. Reload it and try again.", null), 409);
        }

        if (priceChanged)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_price_history (medicine_id, selling_price, previous_price, changed_by, reason,
                                                    effective_from, effective_date)
                VALUES ({productId}, {write.SellingPrice}, {currentPrice.Value}, {userId},
                        {write.PriceChangeReason!.Trim()}, NOW(), CURRENT_DATE)
                """, cancellationToken);
        }

        var updated = await LoadAsync(db, productId, cancellationToken);
        return updated is null
            ? ApiResult<ProductEditDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "The product was written and could not be read back.", null), 500)
            : ApiResult<ProductEditDto>.Ok(updated, 200);
    }

    /// <summary>
    /// A shelf code typed for the first time becomes a location for this branch, the way the goods receipt
    /// screen does it, so the product dialog and the receiving grid agree on what a shelf is.
    /// </summary>
    private async Task<Guid?> ResolveLocationAsync(PmsDbContext db, string? locationCode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(locationCode) || session.BranchId is not { } branch)
        {
            return null;
        }

        var code = locationCode.Trim().ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO storage_locations (id, branch_id, location_code, is_active)
            VALUES ({Guid.NewGuid()}, {branch}, {code}, TRUE)
            ON CONFLICT (branch_id, location_code) DO UPDATE SET is_active = TRUE
            """, cancellationToken);

        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM storage_locations WHERE branch_id = {branch} AND location_code = {code}
            """).SingleAsync(cancellationToken);
    }

    /// <summary>
    /// Reads the row back the way the dialog expects it. It is mapped from a row of its own rather than
    /// straight into the dialog's record: the record carries fields the table does not have (the reason this
    /// save carried, for one), and asking SQL for them is how a projection ends up naming a column that
    /// does not exist.
    /// </summary>
    private static async Task<ProductEditDto?> LoadAsync(PmsDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var row = await db.Database.SqlQuery<ProductRow>($"""
            SELECT m.id AS "Id", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.generic_name AS "GenericName", m.pharmaceutical_form AS "DosageForm",
                   m.units_per_pack::int AS "UnitsPerPack", m.selling_price AS "SellingPrice",
                   m.prescription_required AS "RequiresRx", m.controlled_class AS "ControlSchedule",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion", m.minimum_stock AS "MinimumStock",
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

        return row is null
            ? null
            : new ProductEditDto(row.Id, row.Sku, row.NameEn, row.NameAr, row.GenericName, row.DosageForm,
                row.UnitsPerPack, row.SellingPrice, row.RequiresRx, row.ControlSchedule, row.IsActive, row.RowVersion,
                null, row.LastPrice, row.PreviousPrice, row.LastPriceReason, row.LastPriceChangedAt,
                row.DefaultLocationCode, row.MinimumStock);
    }

    private sealed record ProductRow(Guid Id, string Sku, string NameEn, string NameAr, string? GenericName,
        string? DosageForm, int? UnitsPerPack, decimal SellingPrice, bool RequiresRx, string? ControlSchedule,
        bool IsActive, int RowVersion, decimal MinimumStock, string? DefaultLocationCode, decimal? LastPrice,
        decimal? PreviousPrice, string? LastPriceReason, DateTimeOffset? LastPriceChangedAt);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
