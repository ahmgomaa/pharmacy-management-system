using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// Supplier invoices read and corrected straight from the database. The invoice records what we owe the
/// supplier: saving an edit recomputes the money and never touches a batch, a balance or a movement,
/// because the stock moved when the receipt was posted.
/// </summary>
public sealed class EfSupplierInvoiceRepository(PmsDbContext db) : ISupplierInvoiceRepository
{
    public async Task<SupplierInvoiceRecord?> GetAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var header = await db.Database.SqlQuery<InvoiceHeaderRow>($"""
            SELECT i.id AS "Id", i.supplier_id AS "SupplierId", s.name AS "SupplierName",
                   i.goods_receipt_id AS "GoodsReceiptId", i.invoice_number AS "InvoiceNumber",
                   i.invoice_date AS "InvoiceDate", i.due_date AS "DueDate", i.subtotal AS "Subtotal",
                   i.discount_amount AS "DiscountAmount", i.tax_amount AS "TaxAmount",
                   i.total_amount AS "TotalAmount", i.status AS "Status", i.row_version AS "RowVersion"
            FROM supplier_invoices i
            JOIN suppliers s ON s.id = i.supplier_id
            WHERE i.id = {invoiceId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        var lines = await LoadLinesAsync(invoiceId, cancellationToken);
        return Map(header, lines);
    }

    public async Task<SupplierInvoiceSaveResult> SaveAsync(Guid invoiceId, SupplierInvoiceEdit edit, Guid userId,
        CancellationToken cancellationToken = default)
    {
        var header = await db.Database.SqlQuery<InvoiceHeaderRow>($"""
            SELECT i.id AS "Id", i.supplier_id AS "SupplierId", s.name AS "SupplierName",
                   i.goods_receipt_id AS "GoodsReceiptId", i.invoice_number AS "InvoiceNumber",
                   i.invoice_date AS "InvoiceDate", i.due_date AS "DueDate", i.subtotal AS "Subtotal",
                   i.discount_amount AS "DiscountAmount", i.tax_amount AS "TaxAmount",
                   i.total_amount AS "TotalAmount", i.status AS "Status", i.row_version AS "RowVersion"
            FROM supplier_invoices i
            JOIN suppliers s ON s.id = i.supplier_id
            WHERE i.id = {invoiceId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return SupplierInvoiceSaveResult.Refused("NOT_FOUND", "No supplier invoice exists with that identifier.");
        }

        // Money recorded against the invoice closes it, whatever the status column still says.
        var payment = await LatestPaymentAsync(invoiceId, cancellationToken);
        if (payment is not null)
        {
            return SupplierInvoiceSaveResult.Refused("NOT_EDITABLE",
                $"Payment {payment} is recorded against this invoice, so it can no longer be edited.");
        }

        if (!string.Equals(header.Status, "UNPAID", StringComparison.OrdinalIgnoreCase))
        {
            return SupplierInvoiceSaveResult.Refused("NOT_EDITABLE",
                $"This invoice is {header.Status} and can no longer be edited.");
        }

        if (edit.RowVersion != header.RowVersion)
        {
            return SupplierInvoiceSaveResult.Refused("STALE",
                "Someone else saved this invoice while it was open here. Reload it and make the change again.");
        }

        var validation = Validate(edit);
        if (validation is not null)
        {
            return SupplierInvoiceSaveResult.Refused("INVALID_REQUEST", validation);
        }

        var number = edit.InvoiceNumber.Trim();
        var duplicate = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM supplier_invoices
            WHERE supplier_id = {header.SupplierId} AND invoice_number = {number} AND id <> {invoiceId}
            """).SingleAsync(cancellationToken);

        if (duplicate > 0)
        {
            return SupplierInvoiceSaveResult.Refused("INVALID_REQUEST",
                $"The supplier already has an invoice numbered {number}.");
        }

        var prepared = edit.Lines
            .Select(line => new
            {
                Description = line.Description.Trim(),
                line.Quantity,
                line.UnitCost,
                line.DiscountAmount,
                line.TaxAmount,
                LineTotal = Math.Round(line.Quantity * line.UnitCost - line.DiscountAmount + line.TaxAmount, 2,
                    MidpointRounding.AwayFromZero)
            })
            .ToList();

        var subtotal = prepared.Sum(line => line.LineTotal);
        var total = Math.Round(subtotal - edit.DiscountAmount + edit.TaxAmount, 2, MidpointRounding.AwayFromZero);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE supplier_invoices
            SET invoice_number = {number}, invoice_date = {edit.InvoiceDate}, due_date = {edit.DueDate},
                subtotal = {subtotal}, discount_amount = {edit.DiscountAmount}, tax_amount = {edit.TaxAmount},
                total_amount = {total}, row_version = row_version + 1
            WHERE id = {invoiceId} AND row_version = {edit.RowVersion}
            """, cancellationToken);

        if (updated == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SupplierInvoiceSaveResult.Refused("STALE",
                "Someone else saved this invoice while it was open here. Reload it and make the change again.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM supplier_invoice_items WHERE supplier_invoice_id = {invoiceId}
            """, cancellationToken);

        foreach (var line in prepared)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO supplier_invoice_items (supplier_invoice_id, description, quantity, unit_cost,
                                                    discount_amount, tax_amount, line_total)
                VALUES ({invoiceId}, {line.Description}, {line.Quantity}, {line.UnitCost}, {line.DiscountAmount},
                        {line.TaxAmount}, {line.LineTotal})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        var saved = await GetAsync(invoiceId, cancellationToken);
        return saved is null
            ? SupplierInvoiceSaveResult.Refused("NOT_FOUND", "No supplier invoice exists with that identifier.")
            : SupplierInvoiceSaveResult.Saved(saved);
    }

    private async Task<string?> LatestPaymentAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<string?>($"""
            SELECT p.payment_number AS "Value"
            FROM payment_allocations a
            JOIN payments p ON p.id = a.payment_id
            WHERE a.supplier_invoice_id = {invoiceId}
            ORDER BY p.payment_date DESC
            LIMIT 1
            """).ToListAsync(cancellationToken);

        return rows.FirstOrDefault();
    }

    private static string? Validate(SupplierInvoiceEdit edit)
    {
        if (string.IsNullOrWhiteSpace(edit.InvoiceNumber))
        {
            return "An invoice needs a number.";
        }

        if (edit.Lines.Count == 0)
        {
            return "An invoice needs at least one line.";
        }

        if (edit.DiscountAmount < 0 || edit.TaxAmount < 0)
        {
            return "The discount and the tax cannot be negative.";
        }

        if (edit.DueDate is { } due && due < edit.InvoiceDate)
        {
            return "The due date cannot come before the invoice date.";
        }

        foreach (var line in edit.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Description))
            {
                return "Every line needs a description.";
            }

            if (line.Quantity <= 0)
            {
                return "Every line needs a quantity above zero.";
            }

            if (line.UnitCost < 0 || line.DiscountAmount < 0 || line.TaxAmount < 0)
            {
                return "A line cannot carry a negative cost, discount or tax.";
            }
        }

        return null;
    }

    private async Task<List<SupplierInvoiceLineRecord>> LoadLinesAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<InvoiceLineRow>($"""
            SELECT l.id AS "Id", l.goods_receipt_item_id AS "GoodsReceiptItemId", l.description AS "Description",
                   l.quantity AS "Quantity", l.unit_cost AS "UnitCost", l.discount_amount AS "DiscountAmount",
                   l.tax_amount AS "TaxAmount", l.line_total AS "LineTotal"
            FROM supplier_invoice_items l
            WHERE l.supplier_invoice_id = {invoiceId}
            ORDER BY l.description
            """).ToListAsync(cancellationToken);

        return rows.Select(row => new SupplierInvoiceLineRecord(row.Id, row.GoodsReceiptItemId, row.Description,
            row.Quantity, row.UnitCost, row.DiscountAmount, row.TaxAmount, row.LineTotal)).ToList();
    }

    private static SupplierInvoiceRecord Map(InvoiceHeaderRow header, IReadOnlyList<SupplierInvoiceLineRecord> lines) =>
        new(header.Id, header.SupplierId, header.SupplierName, header.GoodsReceiptId, header.InvoiceNumber,
            header.InvoiceDate, header.DueDate, header.Subtotal, header.DiscountAmount, header.TaxAmount,
            header.TotalAmount, header.Status, header.RowVersion, lines);

    private sealed record InvoiceHeaderRow(Guid Id, Guid SupplierId, string SupplierName, Guid? GoodsReceiptId,
        string InvoiceNumber, DateOnly InvoiceDate, DateOnly? DueDate, decimal Subtotal, decimal DiscountAmount,
        decimal TaxAmount, decimal TotalAmount, string Status, int RowVersion);

    private sealed record InvoiceLineRow(Guid Id, Guid? GoodsReceiptItemId, string Description, decimal Quantity,
        decimal UnitCost, decimal DiscountAmount, decimal TaxAmount, decimal LineTotal);
}
