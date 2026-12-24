using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Application.Import;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The item import, moved off ProductImportController and onto the database in process. The statements are
/// the controller's own; what is new is the shape: one batch, one transaction, and a savepoint per row, so a
/// row that throws is rolled back on its own and never costs the batch or leaves half an item behind. The
/// offset comes back with the result, so an interrupted import resumes where it stopped instead of starting
/// his 38,728 rows again.
/// </summary>
public sealed class EfItemImportWriter(PmsDbContext db) : IItemImportWriter
{
    public async Task<bool> CanReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\"").SingleAsync(cancellationToken) == 1;
        }
        catch
        {
            return false;
        }
    }

    public async Task<KnownData> LoadKnownAsync(CancellationToken cancellationToken = default)
    {
        var barcodes = await db.Database.SqlQuery<string>($"""
            SELECT barcode AS "Value" FROM medicine_barcodes
            """).ToListAsync(cancellationToken);

        var keys = await db.Database.SqlQuery<string>($"""
            SELECT lower(m.name_en) || '|' || coalesce(lower(manufacturer.name), '') AS "Value"
            FROM medicines m
            LEFT JOIN manufacturers manufacturer ON manufacturer.id = m.manufacturer_id
            """).ToListAsync(cancellationToken);

        var skus = await db.Database.SqlQuery<string>($"""
            SELECT sku AS "Value" FROM medicines
            """).ToListAsync(cancellationToken);

        return new KnownData(
            new HashSet<string>(barcodes.Where(value => !string.IsNullOrWhiteSpace(value)), StringComparer.Ordinal),
            new HashSet<string>(keys.Where(value => !string.IsNullOrWhiteSpace(value)), StringComparer.Ordinal),
            new HashSet<string>(skus.Where(value => !string.IsNullOrWhiteSpace(value)), StringComparer.Ordinal));
    }

    public async Task<ItemImportBatch> WriteBatchAsync(IReadOnlyList<ImportRow> rows, int from, int count,
        string barcodePolicy, CancellationToken cancellationToken = default) =>
        await WriteBatchAsync(rows, from, count, barcodePolicy, Guid.Empty, Guid.Empty, cancellationToken);

    /// <summary>
    /// The same batch, with the branch and the user that stock has to be recorded against. Without them the
    /// import can only write the catalogue; with them a row that states a quantity also puts stock on a shelf.
    /// </summary>
    public async Task<ItemImportBatch> WriteBatchAsync(IReadOnlyList<ImportRow> rows, int from, int count,
        string barcodePolicy, Guid branchId, Guid userId, CancellationToken cancellationToken = default)
    {
        // The import is the one action that can create hundreds of products at once, so it asks the same
        // permission the API's controller carried before it writes a single row. The CLI importer passes no
        // user and keeps its own behaviour; a signed-in user has to hold medicines.create.
        if (userId != Guid.Empty
            && !await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.MedicinesCreate,
                cancellationToken))
        {
            return ItemImportBatch.Refused(from, "NOT_ALLOWED",
                "Importing items needs the medicines.create permission. Nothing was written.");
        }

        var known = await LoadKnownAsync(cancellationToken);
        var seenBarcodes = new Dictionary<string, int>(StringComparer.Ordinal);
        var conflicts = new List<ImportConflict>();
        var failures = new List<ImportFailure>();
        var added = 0;
        var skipped = 0;
        var failed = 0;
        var withPackSize = 0;
        var needsPackSize = 0;
        var singleContainers = 0;
        var packRows = new List<ImportPackRow>();
        var needsRows = new List<ImportNeedsRow>();
        var taxRateId = await DefaultTaxRateAsync(cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The window is walked by index, and the count is of the rows this batch wrote, not of every row the
        // loop has walked past: adding an offset to a counter that already held the skipped prefix doubled it
        // on every resume, so the third batch started at twice its own offset and whole slices of the file
        // were never read.
        var inBatch = 0;
        for (var index = from; index < rows.Count && inBatch < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var row = rows[index];

            // Only the rows in this window are classified, so the conflicts and the pack numbers this batch
            // reports are its own and not the ones an earlier batch already showed.
            var status = ItemClassifier.Classify(row, known, seenBarcodes, conflicts, barcodePolicy);
            inBatch++;

            if (status != ItemClassifier.AddStatus)
            {
                if (status == ItemClassifier.ErrorStatus)
                {
                    failed++;
                    failures.Add(new ImportFailure(row.RowNumber, row.Reason ?? "Invalid row."));
                }
                else
                {
                    skipped++;
                }

                continue;
            }

            // The row's own savepoint: the inserts inside it are all or nothing, and a failure rolls back to
            // here rather than taking the batch with it. PostgreSQL does not accept a parameter for an
            // identifier, so the name is not built from anything in the file: it is the loop's own counter,
            // checked against the shape a savepoint name may have before it reaches the statement.
            var savepoint = SavepointName(index);
            await db.Database.ExecuteSqlRawAsync($"SAVEPOINT {savepoint}", cancellationToken);
            try
            {
                await AddAsync(row, taxRateId, branchId, userId, cancellationToken);
                await db.Database.ExecuteSqlRawAsync($"RELEASE SAVEPOINT {savepoint}", cancellationToken);
                added++;
                ItemClassifier.CountPack(row, ref withPackSize, ref needsPackSize, packRows, needsRows);
                if (row.IsSingleContainer)
                {
                    singleContainers++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Release as well as roll back: a savepoint that is only rolled back stays alive for the rest
                // of the batch, so a file with many bad rows would carry one for each of them.
                await db.Database.ExecuteSqlRawAsync($"ROLLBACK TO SAVEPOINT {savepoint}", cancellationToken);
                await db.Database.ExecuteSqlRawAsync($"RELEASE SAVEPOINT {savepoint}", cancellationToken);
                failed++;
                failures.Add(new ImportFailure(row.RowNumber, exception.GetBaseException().Message));
            }
        }

        await transaction.CommitAsync(cancellationToken);

        var next = from + inBatch;
        return new ItemImportBatch(from, inBatch, next, next < rows.Count, added, skipped, failed,
            failures.Take(200).ToList(), conflicts.Count, conflicts, withPackSize, needsPackSize, singleContainers,
            packRows.Take(200).ToList(), needsRows.Take(200).ToList());
    }

    /// <summary>
    /// A savepoint name made only of the loop's own counter: letters, digits and underscores, never anything a
    /// file could put there. PostgreSQL takes no parameter for an identifier, so this is the one place a name
    /// has to be built into the statement - and it is built from a number the importer owns.
    /// </summary>
    private static string SavepointName(int index)
    {
        var name = "import_row_" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
            ? name
            : throw new InvalidOperationException("A savepoint name may only contain letters, digits and underscores.");
    }

    private async Task AddAsync(ImportRow row, Guid taxRateId, Guid branchId, Guid userId, CancellationToken cancellationToken)
    {
        var sku = row.Code!.Trim();
        // The pack size stored on the item is the one the row states, never a guess; a row with none
        // keeps null here and the units table carries only its base piece.
        short? unitsPerPack = row.PiecesPerPack is > 1 ? (short)row.PiecesPerPack.Value : null;
        var manufacturerId = await ResolveMasterAsync("manufacturers", row.Company, cancellationToken);
        var categoryId = await ResolveMasterAsync("categories", row.Category, cancellationToken);
        var route = await ResolveRouteAsync(row.Route, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, generic_name, dosage, pharmaceutical_form, route,
                                   units_per_pack, description_en, description_ar, dosage_instructions_ar,
                                   tax_rate_id, selling_price, previous_price, category_id, manufacturer_id, data_source,
                                   prescription_required)
            VALUES ({sku}, {row.Name}, {row.NameAr ?? string.Empty}, {row.Ingredients}, {row.Strength},
                    {row.Form}, {route}, {unitsPerPack}, {row.DescriptionEn}, {row.DescriptionAr},
                    {row.DosingAr}, {taxRateId}, {row.Price}, NULL, {categoryId}, {manufacturerId}, 'owner_file',
                    {row.PrescriptionRequired})
            """, cancellationToken);

        var medicineId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM medicines WHERE sku = {sku} LIMIT 1
            """).SingleAsync(cancellationToken);

        // Every imported item gets a base unit, or the till has nothing to price a line against. The
        // piece is the base; a pack of more than one piece also gets a Box so a box can be sold whole.
        var piecesPerPack = unitsPerPack ?? 1;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                        is_base_unit, is_default_sale_unit, is_default_purchase_unit)
            VALUES ({Guid.NewGuid()}, {medicineId}, 'Piece', 'قطعة', 1, TRUE, {piecesPerPack == 1}, {piecesPerPack == 1})
            ON CONFLICT (medicine_id, unit_name_en) DO NOTHING
            """, cancellationToken);

        if (piecesPerPack > 1)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                            is_base_unit, is_default_sale_unit, is_default_purchase_unit)
                VALUES ({Guid.NewGuid()}, {medicineId}, 'Box', 'علبة', {piecesPerPack}, FALSE, TRUE, TRUE)
                ON CONFLICT (medicine_id, unit_name_en) DO NOTHING
                """, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(row.Barcode) && !row.DropBarcode)
        {
            // A barcode is unique per item, so two items may carry the same international barcode. The
            // row keeps its barcode, and the till lists both when that code is scanned.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_barcodes (medicine_id, barcode, source, is_primary)
                VALUES ({medicineId}, {row.Barcode}, 'OWNER_FILE', TRUE)
                ON CONFLICT (medicine_id, barcode) DO NOTHING
                """, cancellationToken);
        }

        // A row that states an opening quantity gets a batch and its balance, or the catalogue imports and
        // nothing can be sold: the first sale is where that failure would show, not the import.
        if (row.Quantity > 0)
        {
            var batchId = Guid.NewGuid();
            // The expiry is the row's when it states one. A file that states stock without an expiry gets a
            // batch dated two years out and says so in its source, so the pharmacist can correct it rather
            // than find a batch that cannot be sold at all.
            var expiry = row.ExpiryDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddYears(2));
            var source = row.ExpiryDate is null ? "owner_file: opening quantity, expiry not stated" : "owner_file: opening quantity";

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO batches (id, medicine_id, batch_number, expiration_date, effective_unit_cost, status, source_document)
                VALUES ({batchId}, {medicineId}, {"OPEN-" + sku}, {expiry}, 0, 'ACTIVE', {source})
                ON CONFLICT (medicine_id, batch_number, expiration_date) DO NOTHING
                """, cancellationToken);

            var stored = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM batches
                WHERE medicine_id = {medicineId} AND batch_number = {"OPEN-" + sku}
                ORDER BY expiration_date LIMIT 1
                """).FirstAsync(cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand)
                VALUES ({branchId}, {stored}, {row.Quantity})
                ON CONFLICT (branch_id, batch_id) DO UPDATE
                SET on_hand = stock_balances.on_hand + EXCLUDED.on_hand, updated_at = NOW()
                """, cancellationToken);

            // The ledger has to agree with the balance, or the reconciliation step reports drift the import
            // itself created.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {stored}, 'OPENING_BALANCE', {row.Quantity}, 'IMPORT', {stored},
                        'Imported opening quantity', {userId})
                """, cancellationToken);
        }

        foreach (var ingredient in row.IngredientNames)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ingredients (name) VALUES ({ingredient}) ON CONFLICT (name) DO NOTHING
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_ingredients (medicine_id, ingredient_id, strength)
                SELECT {medicineId}, id, {row.Strength} FROM ingredients WHERE name = {ingredient}
                ON CONFLICT (medicine_id, ingredient_id) DO NOTHING
                """, cancellationToken);
        }
    }

    /// <summary>The route is a lookup code; a value the catalogue does not know is stored as no route, not invented.</summary>
    private async Task<string?> ResolveRouteAsync(string? value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = value.Trim();
        var known = await db.Database.SqlQuery<string?>($"""
            SELECT code AS "Value" FROM medicine_routes WHERE lower(code) = lower({code}) LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);

        return known;
    }

    private async Task<Guid?> ResolveMasterAsync(string table, string? value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var name = value.Trim();
        if (table == "manufacturers")
        {
            var existing = await db.Database.SqlQuery<Guid?>($"""
                SELECT id AS "Value" FROM manufacturers WHERE lower(name) = lower({name}) LIMIT 1
                """).SingleOrDefaultAsync(cancellationToken);
            if (existing is not null)
            {
                return existing;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO manufacturers (name) VALUES ({name}) ON CONFLICT (name) DO NOTHING
                """, cancellationToken);

            return await db.Database.SqlQuery<Guid?>($"""
                SELECT id AS "Value" FROM manufacturers WHERE lower(name) = lower({name}) LIMIT 1
                """).SingleOrDefaultAsync(cancellationToken);
        }

        var found = await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM categories WHERE lower(name_en) = lower({name}) LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);
        if (found is not null)
        {
            return found;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO categories (name_en) VALUES ({name})
            """, cancellationToken);

        return await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM categories WHERE lower(name_en) = lower({name}) LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<Guid> DefaultTaxRateAsync(CancellationToken cancellationToken)
    {
        var id = await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM tax_rates WHERE is_active ORDER BY effective_from DESC LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);

        if (id is not null)
        {
            return id.Value;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ('IMPORT0', 'Import default', 'افتراضي', 0, DATE '2020-01-01')
            ON CONFLICT (tax_code, effective_from) DO NOTHING
            """, cancellationToken);

        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM tax_rates WHERE tax_code = 'IMPORT0' LIMIT 1
            """).SingleAsync(cancellationToken);
    }
}
