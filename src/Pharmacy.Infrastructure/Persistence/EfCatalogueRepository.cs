using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>The catalogue read the desktop does against its own database.</summary>
public sealed class EfCatalogueRepository(PmsDbContext db) : ICatalogueRepository
{
    public const string CodePrefix = "MED-";

    /// <summary>
    /// Sets the level the shortage list watches. Editing an item's figures is medicines.edit, asked of the roles
    /// table here because the write is the only place that can refuse it.
    /// </summary>
    public async Task<CataloguePriceHistory> GetLastPriceChangeAsync(Guid productId,
        CancellationToken cancellationToken = default)
    {
        var change = await db.Database.SqlQuery<CataloguePriceChange>($"""
            SELECT selling_price AS "LastPrice", previous_price AS "PreviousPrice", reason AS "Reason",
                   effective_from AS "ChangedAt"
            FROM medicine_price_history
            WHERE medicine_id = {productId}
            ORDER BY effective_from DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        // The database answered either way: no row means the price has never changed, not that we could not ask.
        return new CataloguePriceHistory(true, change);
    }

    public async Task<IReadOnlyList<ReceivableLedgerLine>> GetCustomerLedgerAsync(Guid customerId,
        CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ReceivableLedgerLine>($"""
            SELECT l.customer_id AS "CustomerId", c.customer_code AS "CustomerCode", c.full_name AS "FullName",
                   c.phone AS "Phone", c.credit_limit AS "CreditLimit", c.is_blacklisted AS "IsBlacklisted",
                   l.created_at AS "EntryDate", l.debit AS "Debit", l.credit AS "Credit"
            FROM customer_ledger l
            JOIN customers c ON c.id = l.customer_id
            WHERE l.customer_id = {customerId}
            ORDER BY l.created_at
            """).ToListAsync(cancellationToken);

    public async Task<MinimumStockResult> SetMinimumStockAsync(Guid productId, decimal minimum, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.MedicinesEdit, cancellationToken))
        {
            return MinimumStockResult.Fail("FORBIDDEN", "Setting an item's minimum stock needs the medicines.edit permission.", 403);
        }

        if (minimum < 0m)
        {
            return MinimumStockResult.Fail("INVALID_REQUEST", "A minimum stock cannot be negative.", 400);
        }

        var touched = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE medicines
            SET minimum_stock = {minimum}, row_version = row_version + 1, updated_at = NOW()
            WHERE id = {productId}
            """, cancellationToken);

        if (touched == 0)
        {
            return MinimumStockResult.Fail("NOT_FOUND", "No item exists with this identifier.", 404);
        }

        var rowVersion = await db.Database.SqlQuery<int>($"""
            SELECT row_version AS "Value" FROM medicines WHERE id = {productId}
            """).SingleAsync(cancellationToken);

        return new MinimumStockResult(true, minimum, rowVersion);
    }

    public Task<string> NextProductCodeAsync(CancellationToken cancellationToken) =>
        NextCodeAsync(CodePrefix, cancellationToken);

    /// <summary>
    /// The products screen's list, moved off ConsumptionController with its query unchanged: sold minus returned
    /// in each window, divided by the days in it, and the shelf beside it.
    /// </summary>
    public async Task<IReadOnlyList<CatalogueConsumption>> GetConsumptionAsync(Guid branchId, string? term,
        int pageSize, CancellationToken cancellationToken)
    {
        var wanted = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
        var limit = Math.Clamp(pageSize, 1, 200);

        return await db.Database.SqlQuery<CatalogueConsumption>($"""
            WITH sold AS (
                SELECT si.medicine_id,
                       sum(si.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '30 days') AS qty30,
                       sum(si.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '90 days') AS qty90,
                       max(s.sale_date) AS last_sale
                FROM sale_items si
                JOIN sales s ON s.id = si.sale_id
                WHERE s.branch_id = {branchId} AND s.status = 'COMPLETED'
                GROUP BY si.medicine_id
            ),
            returned AS (
                SELECT si.medicine_id,
                       sum(sri.quantity) FILTER (WHERE sr.posted_at >= NOW() - INTERVAL '30 days') AS qty30,
                       sum(sri.quantity) FILTER (WHERE sr.posted_at >= NOW() - INTERVAL '90 days') AS qty90
                FROM sales_return_items sri
                JOIN sales_returns sr ON sr.id = sri.sales_return_id
                JOIN sale_items si ON si.id = sri.sale_item_id
                WHERE sr.branch_id = {branchId} AND sr.status = 'POSTED'
                GROUP BY si.medicine_id
            )
            SELECT m.id AS "ProductId", m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   coalesce(sold.qty30, 0) - coalesce(returned.qty30, 0) AS "Units30",
                   coalesce(sold.qty90, 0) - coalesce(returned.qty90, 0) AS "Units90",
                   round(((coalesce(sold.qty30, 0) - coalesce(returned.qty30, 0)) / 30.0)::numeric, 3) AS "PerDay30",
                   round(((coalesce(sold.qty90, 0) - coalesce(returned.qty90, 0)) / 90.0)::numeric, 3) AS "PerDay90",
                   sold.last_sale AS "LastSaleDate",
                   coalesce(sold.qty30, 0) AS "Sold30",
                   coalesce(returned.qty30, 0) AS "Returned30",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb
                             JOIN batches b ON b.id = sb.batch_id
                             WHERE b.medicine_id = m.id AND sb.branch_id = {branchId}), 0)::numeric AS "OnHand"
            FROM medicines m
            LEFT JOIN sold ON sold.medicine_id = m.id
            LEFT JOIN returned ON returned.medicine_id = m.id
            WHERE m.is_active
              AND (CAST({wanted} AS text) IS NULL
                   OR m.name_ar ILIKE '%' || CAST({wanted} AS text) || '%'
                   OR m.name_en ILIKE '%' || CAST({wanted} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({wanted} AS text) || '%')
            ORDER BY m.name_en
            LIMIT {limit}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CustomerSummary>> SearchCustomersAsync(string? term, int limit,
        CancellationToken cancellationToken)
    {
        var wanted = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
        return await db.Database.SqlQuery<CustomerSummary>($"""
            SELECT id AS "Id", customer_code AS "CustomerCode", full_name AS "FullName", phone AS "Phone",
                   address AS "Address", credit_limit AS "CreditLimit", is_active AS "IsActive",
                   row_version AS "RowVersion", is_blacklisted AS "IsBlacklisted"
            FROM customers
            WHERE deleted_at IS NULL
              AND (CAST({wanted} AS text) IS NULL
                   OR full_name ILIKE '%' || CAST({wanted} AS text) || '%'
                   OR customer_code ILIKE '%' || CAST({wanted} AS text) || '%'
                   OR coalesce(phone, '') ILIKE '%' || CAST({wanted} AS text) || '%')
            ORDER BY full_name
            LIMIT {Math.Clamp(limit, 1, 200)}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ReceivableLedgerLine>> GetReceivableLinesAsync(Guid branchId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ReceivableLedgerLine>($"""
            SELECT l.customer_id AS "CustomerId", c.customer_code AS "CustomerCode", c.full_name AS "FullName",
                   c.phone AS "Phone", c.credit_limit AS "CreditLimit", c.is_blacklisted AS "IsBlacklisted",
                   l.entry_date AS "EntryDate", l.debit AS "Debit", l.credit AS "Credit"
            FROM customer_ledger l
            JOIN customers c ON c.id = l.customer_id
            WHERE c.deleted_at IS NULL AND l.branch_id = {branchId}
            ORDER BY l.customer_id, l.entry_date, l.id
            """).ToListAsync(cancellationToken);

    public async Task<CatalogueProduct?> GetProductAsync(Guid productId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CatalogueProduct>($"""
            SELECT id AS "Id", sku AS "Sku", name_en AS "NameEn", name_ar AS "NameAr", generic_name AS "GenericName",
                   pharmaceutical_form AS "DosageForm", units_per_pack AS "UnitsPerPack", selling_price AS "SellingPrice",
                   prescription_required AS "RequiresRx", controlled_class AS "ControlSchedule", is_active AS "IsActive",
                   row_version AS "RowVersion"
            FROM medicines WHERE id = {productId}
            """).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<CatalogueProduct>> SearchProductsAsync(string? term, int limit,
        CancellationToken cancellationToken)
    {
        var wanted = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
        return await db.Database.SqlQuery<CatalogueProduct>($"""
            SELECT m.id AS "Id", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.generic_name AS "GenericName", m.pharmaceutical_form AS "DosageForm",
                   m.units_per_pack AS "UnitsPerPack", m.selling_price AS "SellingPrice",
                   m.prescription_required AS "RequiresRx", m.controlled_class AS "ControlSchedule",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion"
            FROM medicines m
            WHERE m.is_active
              AND (CAST({wanted} AS text) IS NULL
                   OR m.sku ILIKE '%' || CAST({wanted} AS text) || '%'
                   OR m.name_en ILIKE '%' || CAST({wanted} AS text) || '%'
                   OR m.name_ar ILIKE '%' || CAST({wanted} AS text) || '%')
            ORDER BY m.name_en
            LIMIT {Math.Clamp(limit, 1, 50)}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CatalogueAlternative>> GetAlternativesAsync(Guid productId, Guid branchId,
        CancellationToken cancellationToken = default)
    {
        // The server's own rule, copied: a substitute has to be the same medicine in the same strength and form.
        // A syrup for a tablet, or a 5 mg for a 50 mg, is not one. Expired and reserved units are not stock a
        // pharmacist can hand over, so they are not counted.
        var today = CairoTime.Today;
        return await db.Database.SqlQuery<CatalogueAlternative>($"""
            WITH source AS (
                SELECT id, generic_name, dosage, pharmaceutical_form, route FROM medicines WHERE id = {productId}
            )
            SELECT DISTINCT m.id AS "Id", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.selling_price AS "SellingPrice",
                   coalesce(m.units_per_pack, 1)::int AS "UnitsPerPack",
                   coalesce((SELECT sum(sb.on_hand - sb.reserved)
                             FROM batches b
                             JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                             WHERE b.medicine_id = m.id AND b.status = 'ACTIVE'
                               AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision) >= {today}), 0)::numeric AS "OnHand",
                   CASE WHEN me.medicine_id IS NOT NULL OR me2.medicine_id IS NOT NULL THEN 'linked' ELSE 'same generic' END AS "Source",
                   m.prescription_required AS "RequiresRx",
                   m.controlled_class AS "ControlSchedule",
                   m.pharmaceutical_form AS "PharmaceuticalForm"
            FROM medicines m
            LEFT JOIN medicine_equivalents me ON me.medicine_id = {productId} AND me.equivalent_id = m.id
            LEFT JOIN medicine_equivalents me2 ON me2.equivalent_id = {productId} AND me2.medicine_id = m.id
            WHERE m.id <> {productId}
              AND m.is_active
              AND (me.medicine_id IS NOT NULL OR me2.medicine_id IS NOT NULL
                   OR (m.generic_name IS NOT NULL
                       AND m.generic_name = (SELECT generic_name FROM source)
                       AND m.pharmaceutical_form IS NOT DISTINCT FROM (SELECT pharmaceutical_form FROM source)
                       AND m.route IS NOT DISTINCT FROM (SELECT route FROM source)
                       AND (m.dosage IS NULL OR (SELECT dosage FROM source) IS NULL
                            OR m.dosage = (SELECT dosage FROM source))))
            ORDER BY "OnHand" DESC, m.name_ar
            LIMIT 50
            """).ToListAsync(cancellationToken);
    }

    public async Task<decimal> GetStatementOpeningAsync(Guid customerId, Guid branchId, DateOnly from,
        CancellationToken cancellationToken)
    {
        // A Cairo business day, not a UTC one: entry_date is a timestamp, so the window is worked out in
        // Cairo and compared against the timestamp itself.
        var startAt = CairoTime.StartOfDayUtc(from);
        return await db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(SUM(l.debit - l.credit), 0)::numeric AS "Value"
            FROM customer_ledger l
            WHERE l.customer_id = {customerId} AND l.branch_id = {branchId} AND l.entry_date < {startAt}
            """).SingleAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<StatementLedgerLine>> GetStatementLinesAsync(Guid customerId, Guid branchId,
        DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var startAt = CairoTime.StartOfDayUtc(from);
        var endAt = CairoTime.StartOfDayUtc(to.AddDays(1));

        return await db.Database.SqlQuery<StatementLedgerLine>($"""
            SELECT l.id AS "Id", l.entry_date AS "EntryDate", l.document_type AS "DocumentType",
                   l.document_id AS "DocumentId", COALESCE(s.invoice_number, '') AS "DocumentNumber",
                   l.debit AS "Debit", l.credit AS "Credit", l.balance_after AS "BalanceAfter"
            FROM customer_ledger l
            LEFT JOIN sales s ON s.id = l.document_id AND l.document_type = 'SALE'
            WHERE l.customer_id = {customerId} AND l.branch_id = {branchId}
              AND l.entry_date >= {startAt} AND l.entry_date < {endAt}
            ORDER BY l.entry_date, l.id
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CatalogueBatch>> GetBatchesAsync(Guid productId, Guid branchId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CatalogueBatch>($"""
            SELECT b.id AS "Id", b.medicine_id AS "ProductId", b.batch_number AS "BatchNumber",
                   b.expiration_date AS "ExpiryDate", b.status AS "Status",
                   coalesce(sb.on_hand, 0)::numeric AS "OnHand",
                   coalesce(b.effective_unit_cost, 0)::numeric AS "UnitCost"
            FROM batches b
            LEFT JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
            WHERE b.medicine_id = {productId}
            ORDER BY b.expiration_date, b.batch_number
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CatalogueMovement>> GetMovementsAsync(Guid productId, Guid branchId, int limit,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CatalogueMovement>($"""
            SELECT m.created_at AS "At", m.movement_type AS "MovementType",
                   m.quantity_change::numeric AS "QuantityChange", b.batch_number AS "BatchNumber",
                   m.reference_type AS "ReferenceType", m.reference_id AS "ReferenceId",
                   coalesce(s.invoice_number, m.reference_type) AS "Reference"
            FROM stock_movements m
            JOIN batches b ON b.id = m.batch_id
            LEFT JOIN sales s ON s.id = m.reference_id AND m.reference_type = 'SALE'
            WHERE b.medicine_id = {productId} AND m.branch_id = {branchId}
            ORDER BY m.created_at DESC, m.id DESC
            LIMIT {Math.Clamp(limit, 1, 200)}
            """).ToListAsync(cancellationToken);

    /// <summary>
    /// The highest numeric suffix on the codes with this prefix, not the last row inserted: an item
    /// added out of order must not hand out a code that is already printed on a label.
    /// </summary>
    public async Task<string> NextCodeAsync(string prefix, CancellationToken cancellationToken)
    {
        var highest = await db.Database.SqlQuery<int?>($"""
            SELECT COALESCE(MAX(NULLIF(regexp_replace(sku, '\D', '', 'g'), '')::int), 0) AS "Value"
            FROM medicines
            WHERE sku LIKE {prefix + "%"}
            """).SingleAsync(cancellationToken);

        return prefix + ((highest ?? 0) + 1).ToString("D4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The label data for these items, read from the terminal's own catalogue. The barcode is the one the item
    /// already carries; an item with none gets an internal EAN-13 made here and stored, so the label can be
    /// scanned and the same item always gets the same code. A code another item already holds moves on to the
    /// next attempt, and a lost race reads the stored row back instead of making a second code.
    /// </summary>
    public async Task<IReadOnlyList<CatalogueLabel>> GetLabelsAsync(IReadOnlyList<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        var ids = productIds.Where(id => id != Guid.Empty).Distinct().Take(200).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var idList = string.Join(",", ids.Select(id => id.ToString("D")));
        var products = await db.Database.SqlQuery<LabelRow>($"""
            SELECT m.id AS "ProductId", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.selling_price AS "SellingPrice"
            FROM medicines m
            WHERE m.id = ANY(string_to_array({idList}, ',')::uuid[])
              AND m.is_active
            """).ToListAsync(cancellationToken);

        var byId = products.ToDictionary(product => product.ProductId);
        var labels = new List<CatalogueLabel>();
        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var product))
            {
                continue;
            }

            var (barcode, barcodeType, isNew) = await EnsurePrimaryBarcodeAsync(id, cancellationToken);
            var (internalCode, _, _) = await EnsureInternalBarcodeAsync(id, cancellationToken);
            labels.Add(new CatalogueLabel(product.ProductId, product.Sku, product.NameEn, product.NameAr,
                product.SellingPrice, barcode, barcodeType, isNew, internalCode));
        }

        return labels;
    }

    /// <summary>The item's primary barcode, or an internal one made and stored when it has none.</summary>
    private async Task<(string Barcode, string BarcodeType, bool IsNew)> EnsurePrimaryBarcodeAsync(Guid productId,
        CancellationToken cancellationToken)
    {
        var existing = await ReadBarcodeAsync(productId, true, cancellationToken);
        return existing ?? await MakeInternalBarcodeAsync(productId, cancellationToken);
    }

    /// <summary>
    /// The item's own code, the one the label carries. An international barcode stays on the record and is never
    /// printed, so this looks for an INTERNAL row and makes one when the item has none.
    /// </summary>
    private async Task<(string Barcode, string BarcodeType, bool IsNew)> EnsureInternalBarcodeAsync(Guid productId,
        CancellationToken cancellationToken)
    {
        var existing = await ReadBarcodeAsync(productId, false, cancellationToken);
        return existing ?? await MakeInternalBarcodeAsync(productId, cancellationToken);
    }

    /// <summary>
    /// One stored barcode: the primary one, or the internal one the label prints. The two queries are written out
    /// rather than built from a fragment, because an interpolated fragment becomes a parameter and not SQL.
    /// </summary>
    private async Task<(string Barcode, string BarcodeType, bool IsNew)?> ReadBarcodeAsync(Guid productId,
        bool primary, CancellationToken cancellationToken)
    {
        var row = primary
            ? await db.Database.SqlQuery<ExistingBarcode>($"""
                SELECT barcode AS "Barcode", barcode_type AS "BarcodeType"
                FROM medicine_barcodes
                WHERE medicine_id = {productId}
                ORDER BY is_primary DESC
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken)
            : await db.Database.SqlQuery<ExistingBarcode>($"""
                SELECT barcode AS "Barcode", barcode_type AS "BarcodeType"
                FROM medicine_barcodes
                WHERE medicine_id = {productId} AND barcode_type = {InternalBarcode.BarcodeType}
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : (row.Barcode, row.BarcodeType, false);
    }

    /// <summary>
    /// A code the pharmacy assigns itself. A code another item already holds moves on to the next attempt, and a
    /// lost race reads the stored row back rather than giving the item a second code.
    /// </summary>
    private async Task<(string Barcode, string BarcodeType, bool IsNew)> MakeInternalBarcodeAsync(Guid productId,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var code = InternalBarcode.Create(productId, attempt);
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_barcodes (id, medicine_id, barcode, barcode_type, source, is_primary)
                VALUES ({Guid.NewGuid()}, {productId}, {code}, {InternalBarcode.BarcodeType},
                        {InternalBarcode.Source}, TRUE)
                ON CONFLICT DO NOTHING
                """, cancellationToken);

            if (inserted > 0)
            {
                return (code, InternalBarcode.BarcodeType, true);
            }

            var raced = await ReadBarcodeAsync(productId, false, cancellationToken);
            if (raced is not null)
            {
                return (raced.Value.Barcode, raced.Value.BarcodeType, false);
            }
        }

        return (string.Empty, string.Empty, false);
    }

    private sealed record LabelRow(Guid ProductId, string Sku, string NameEn, string NameAr, decimal SellingPrice);

    private sealed record ExistingBarcode(string Barcode, string BarcodeType);
}
