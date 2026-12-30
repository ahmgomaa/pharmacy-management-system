using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The till's reads, straight from the tables. Stock is the sum of the branch's stock balances, so the
/// figure on the screen is the figure the sale will take, with no cached counter in between.
/// </summary>
public sealed class EfSaleRepository(PmsDbContext db) : ISaleRepository, ISaleReceiptReader
{
    public string Target
    {
        get
        {
            var builder = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
            return $"{builder.Host}:{builder.Port}/{builder.Database}";
        }
    }

    public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) =>
        db.Database.CanConnectAsync(cancellationToken);

    public async Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId,
        CancellationToken cancellationToken = default)
    {
        var register = registerId ?? await FirstRegisterAsync(branchId, cancellationToken);
        if (register == Guid.Empty)
        {
            return null;
        }

        return await db.Database.SqlQuery<SaleShift>($"""
            SELECT s.id AS "Id", s.register_id AS "RegisterId", s.branch_id AS "BranchId",
                   s.opening_amount AS "OpeningAmount", s.status AS "Status", s.opened_at AS "OpenedAt"
            FROM cash_sessions s
            WHERE s.register_id = {register} AND s.status IN ('OPEN', 'REOPENED')
            ORDER BY s.opened_at DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
        CancellationToken cancellationToken = default)
    {
        var register = registerId ?? await FirstRegisterAsync(branchId, cancellationToken);
        if (register == Guid.Empty)
        {
            throw new InvalidOperationException("No active register exists for this branch.");
        }

        var container = await db.Database
            .SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM cash_containers
                WHERE branch_id = {branchId} AND register_id = {register} AND container_type = 'DRAWER' AND is_active
                ORDER BY name_en LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);
        if (container == Guid.Empty)
        {
            throw new InvalidOperationException("No cash drawer is configured for this register.");
        }

        var shiftId = Guid.NewGuid();
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_sessions (id, branch_id, register_id, cash_container_id, opened_by, opening_amount, status)
                VALUES ({shiftId}, {branchId}, {register}, {container}, {userId}, {openingAmount}, 'OPEN')
                """, cancellationToken);
        }
        catch (Npgsql.PostgresException exception) when (exception.SqlState == "23505")
        {
            // ux_cash_sessions_one_open refusing a second open shift is the database enforcing the rule we
            // want, not a failure: someone opened this register between the read and the insert, so the shift
            // to work on is that one. Throwing here is what left the till on a blank screen.
            var existing = await db.Database.SqlQuery<SaleShift>($"""
                SELECT s.id AS "Id", s.register_id AS "RegisterId", s.branch_id AS "BranchId",
                       s.opening_amount AS "OpeningAmount", s.status AS "Status", s.opened_at AS "OpenedAt"
                FROM cash_sessions s
                WHERE s.register_id = {register} AND s.status IN ('OPEN', 'REOPENED')
                ORDER BY s.opened_at DESC LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (existing is not null)
            {
                return existing;
            }

            throw;
        }

        var opened = await db.Database.SqlQuery<SaleShift>($"""
            SELECT s.id AS "Id", s.register_id AS "RegisterId", s.branch_id AS "BranchId",
                   s.opening_amount AS "OpeningAmount", s.status AS "Status", s.opened_at AS "OpenedAt"
            FROM cash_sessions s WHERE s.id = {shiftId}
            """).FirstAsync(cancellationToken);

        return opened;
    }

    public async Task<IReadOnlyList<SaleSummary>> SearchSalesAsync(Guid branchId, string? receiptNo, Guid? customerId,
        int limit, CancellationToken cancellationToken = default)
    {
        var receipt = string.IsNullOrWhiteSpace(receiptNo) ? null : receiptNo.Trim();
        return await db.Database.SqlQuery<SaleSummary>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                   s.total_amount AS "TotalAmount", s.status AS "Status"
            FROM sales s
            WHERE s.branch_id = {branchId}
              AND (CAST({receipt} AS text) IS NULL OR s.invoice_number = {receipt})
              AND (CAST({customerId} AS uuid) IS NULL OR s.customer_id = CAST({customerId} AS uuid))
            ORDER BY s.sale_date DESC
            LIMIT {Math.Clamp(limit, 1, 200)}
            """).ToListAsync(cancellationToken);
    }

    public async Task<SaleReceipt?> GetReceiptAsync(Guid branchId, string invoiceNumber,
        CancellationToken cancellationToken = default)
    {
        var invoice = (invoiceNumber ?? string.Empty).Trim();
        if (invoice.Length == 0)
        {
            return null;
        }

        var header = await db.Database.SqlQuery<ReceiptHeader>($"""
            SELECT s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                   c.full_name AS "CustomerName", s.subtotal AS "Subtotal",
                   s.discount_amount AS "DiscountAmount", s.tax_amount AS "TaxAmount",
                   s.rounding_amount AS "RoundingAmount", s.total_amount AS "TotalAmount"
            FROM sales s
            LEFT JOIN customers c ON c.id = s.customer_id
            WHERE s.branch_id = {branchId} AND s.invoice_number = {invoice}
            ORDER BY s.sale_date DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        // The line carries the unit it was sold in when that was not the base unit, so a reprint reads the
        // same quantities the customer saw rather than the base units behind them.
        var lines = await db.Database.SqlQuery<SaleReceiptLine>($"""
            SELECT m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   coalesce(si.display_quantity, si.quantity)::numeric AS "Quantity",
                   si.unit_price AS "UnitPrice", si.line_total AS "LineTotal"
            FROM sale_items si
            JOIN medicines m ON m.id = si.medicine_id
            JOIN sales s ON s.id = si.sale_id
            WHERE s.branch_id = {branchId} AND s.invoice_number = {invoice}
            ORDER BY si.id
            """).ToListAsync(cancellationToken);

        var payments = await db.Database.SqlQuery<SaleReceiptPayment>($"""
            SELECT sp.payment_method AS "Method", sp.amount AS "Amount",
                   sp.tendered_amount AS "TenderedAmount", sp.change_amount AS "ChangeAmount"
            FROM sale_payments sp
            JOIN sales s ON s.id = sp.sale_id
            WHERE s.branch_id = {branchId} AND s.invoice_number = {invoice}
            ORDER BY sp.id
            """).ToListAsync(cancellationToken);

        return new SaleReceipt(header.InvoiceNumber, header.SaleDate, header.CustomerName, header.Subtotal,
            header.DiscountAmount, header.TaxAmount, header.RoundingAmount, header.TotalAmount, lines, payments);
    }

    private sealed record ReceiptHeader(string InvoiceNumber, DateTimeOffset SaleDate, string? CustomerName,
        decimal Subtotal, decimal DiscountAmount, decimal TaxAmount, decimal RoundingAmount, decimal TotalAmount);

    public async Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var text = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
        return await db.Database.SqlQuery<SaleCatalogueItem>($"""
            SELECT m.id AS "ProductId", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.selling_price AS "SellingPrice", m.prescription_required AS "RequiresPrescription",
                   coalesce(m.units_per_pack, 1)::int AS "UnitsPerPack",
                   (SELECT sl.location_code FROM storage_locations sl WHERE sl.id = m.default_location_id)
                       AS "DefaultLocationCode",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb
                             JOIN batches b ON b.id = sb.batch_id
                             WHERE b.medicine_id = m.id AND sb.branch_id = {branchId}), 0)::numeric AS "OnHand"
            FROM medicines m
            WHERE m.is_active
              AND (CAST({text} AS text) IS NULL
                   OR m.name_ar ILIKE '%' || CAST({text} AS text) || '%'
                   OR m.name_ar_normalized LIKE '%' || pms_normalize_arabic(CAST({text} AS text)) || '%'
                   OR m.name_en ILIKE '%' || CAST({text} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({text} AS text) || '%'
                   OR coalesce(m.generic_name, '') ILIKE '%' || CAST({text} AS text) || '%')
            ORDER BY m.name_en
            LIMIT {limit}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
        CancellationToken cancellationToken = default)
    {
        var value = (code ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return [];
        }

        return await db.Database.SqlQuery<SaleCatalogueItem>($"""
            SELECT m.id AS "ProductId", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.selling_price AS "SellingPrice", m.prescription_required AS "RequiresPrescription",
                   coalesce(m.units_per_pack, 1)::int AS "UnitsPerPack",
                   (SELECT sl.location_code FROM storage_locations sl WHERE sl.id = m.default_location_id)
                       AS "DefaultLocationCode",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb
                             JOIN batches b ON b.id = sb.batch_id
                             WHERE b.medicine_id = m.id AND sb.branch_id = {branchId}), 0)::numeric AS "OnHand"
            FROM medicine_barcodes bc
            JOIN medicines m ON m.id = bc.medicine_id
            WHERE bc.barcode = {value} AND m.is_active
            ORDER BY bc.is_primary DESC, m.name_en
            LIMIT 20
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId,
        CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<SaleUnit>($"""
            SELECT id AS "Id", unit_name_en AS "NameEn", unit_name_ar AS "NameAr",
                   conversion_to_base AS "Conversion", is_base_unit AS "IsBaseUnit"
            FROM medicine_units
            WHERE medicine_id = {productId}
            ORDER BY conversion_to_base
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
        CancellationToken cancellationToken = default)
    {
        return await db.Database.SqlQuery<SaleBatch>($"""
            SELECT b.id AS "Id", b.medicine_id AS "ProductId", b.batch_number AS "BatchNumber",
                   b.expiration_date AS "ExpiryDate", b.expiry_precision AS "ExpiryPrecision", b.status AS "Status",
                   b.effective_unit_cost AS "UnitCost",
                   coalesce(sum(sb.on_hand), 0)::numeric AS "OnHand"
            FROM batches b
            LEFT JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
            WHERE b.medicine_id = {productId}
            GROUP BY b.id, b.medicine_id, b.batch_number, b.expiration_date, b.expiry_precision, b.status, b.effective_unit_cost
            HAVING coalesce(sum(sb.on_hand), 0) <> 0
            ORDER BY b.expiration_date, b.batch_number
            """).ToListAsync(cancellationToken);
    }

    private Task<Guid> FirstRegisterAsync(Guid branchId, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM registers
            WHERE branch_id = {branchId} AND is_active
            ORDER BY register_code LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);
}
