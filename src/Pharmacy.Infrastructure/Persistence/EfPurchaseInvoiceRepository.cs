using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The purchase invoice list and its editor, in process. The list is what the pharmacy has been given; the
/// editor changes the invoice's own figures and nothing else, because the goods are the delivery's record and
/// rewriting them from here would move stock behind the shelf's back.
/// </summary>
public sealed class EfPurchaseInvoiceRepository(PmsDbContext db) : IPurchaseInvoiceRepository
{
    public async Task<IReadOnlyList<PurchaseInvoiceSummary>> ListAsync(Guid branchId, string? term, int limit,
        CancellationToken cancellationToken = default)
    {
        var wanted = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
        var rows = await db.Database.SqlQuery<InvoiceListRow>($"""
            SELECT i.id AS "Id", i.invoice_number AS "InvoiceNumber", s.name AS "SupplierName",
                   i.invoice_date AS "InvoiceDate", i.due_date AS "DueDate", i.total_amount AS "Total",
                   i.cash_paid AS "CashPaid",
                   (i.cash_paid + coalesce(paid.amount, 0))::numeric AS "PaidTotal",
                   i.status AS "Status", i.row_version AS "RowVersion"
            FROM supplier_invoices i
            JOIN suppliers s ON s.id = i.supplier_id
            LEFT JOIN (
                SELECT a.supplier_invoice_id, sum(a.amount) AS amount
                FROM payment_allocations a
                GROUP BY a.supplier_invoice_id
            ) paid ON paid.supplier_invoice_id = i.id
            WHERE i.branch_id = {branchId}
              AND ({wanted}::text IS NULL OR i.invoice_number ILIKE '%' || {wanted} || '%'
                   OR s.name ILIKE '%' || {wanted} || '%')
            ORDER BY i.invoice_date DESC, i.invoice_number DESC
            LIMIT {Math.Clamp(limit, 1, 500)}
            """).ToListAsync(cancellationToken);

        return rows.Select(row => new PurchaseInvoiceSummary(row.Id, row.InvoiceNumber, row.SupplierName,
            row.InvoiceDate, row.DueDate, row.Total, row.CashPaid, row.PaidTotal, row.Status, row.RowVersion)).ToList();
    }

    public async Task<PurchaseInvoiceDetail?> GetAsync(Guid invoiceId, Guid branchId,
        CancellationToken cancellationToken = default)
    {
        var row = await db.Database.SqlQuery<InvoiceDetailRow>($"""
            SELECT i.id AS "Id", i.invoice_number AS "InvoiceNumber", s.name AS "SupplierName",
                   i.invoice_date AS "InvoiceDate", i.due_date AS "DueDate", i.subtotal AS "Subtotal",
                   i.discount_amount AS "DiscountAmount", i.total_amount AS "Total", i.cash_paid AS "CashPaid",
                   i.company_discount_amount AS "CompanyDiscount", i.real_purchase_price AS "RealPurchasePrice",
                   i.notes AS "Notes", i.status AS "Status", i.row_version AS "RowVersion",
                   entered.full_name AS "EnteredBy", edited.full_name AS "LastEditedBy",
                   i.last_edited_at AS "LastEditedAt"
            FROM supplier_invoices i
            JOIN suppliers s ON s.id = i.supplier_id
            LEFT JOIN users entered ON entered.id = i.entered_by
            LEFT JOIN users edited ON edited.id = i.last_edited_by
            WHERE i.id = {invoiceId} AND i.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : ToDetail(row);
    }

    public async Task<PurchaseInvoiceEditResult> UpdateAsync(PurchaseInvoiceEdit edit, Guid userId,
        CancellationToken cancellationToken = default)
    {
        // Editing a posted invoice was [RequirePermission("purchases.edit")] on the server. In process the write
        // asks the roles table itself, because a screen that hides the button has refused nobody.
        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.PurchasesEdit, cancellationToken))
        {
            return PurchaseInvoiceEditResult.Fail("FORBIDDEN",
                "Editing a purchase invoice needs the purchases.edit permission.", 403);
        }

        var existing = await db.Database.SqlQuery<InvoiceEditRow>($"""
            SELECT id AS "Id", branch_id AS "BranchId", total_amount AS "Total", cash_paid AS "CashPaid",
                   row_version AS "RowVersion", status AS "Status"
            FROM supplier_invoices WHERE id = {edit.Id}
            """).FirstOrDefaultAsync(cancellationToken);

        if (existing is null)
        {
            return PurchaseInvoiceEditResult.Fail("NOT_FOUND", "No purchase invoice exists with this identifier.", 404);
        }

        if (edit.CashPaid < 0m || edit.CompanyDiscount < 0m)
        {
            return PurchaseInvoiceEditResult.Fail("INVALID_REQUEST",
                "The cash paid and the company discount cannot be negative.", 400);
        }

        if (edit.RealPurchasePrice is < 0m)
        {
            return PurchaseInvoiceEditResult.Fail("INVALID_REQUEST", "The real purchase price cannot be negative.", 400);
        }

        if (edit.CashPaid > existing.Total)
        {
            return PurchaseInvoiceEditResult.Fail("CASH_EXCEEDS_PAYABLE",
                "The cash paid is more than the invoice leaves to pay.", 400);
        }

        if (edit.RowVersion is not null && edit.RowVersion != existing.RowVersion)
        {
            return PurchaseInvoiceEditResult.Fail("ROW_VERSION_CONFLICT",
                "The invoice changed since it was opened.", 409);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE supplier_invoices
            SET cash_paid = {edit.CashPaid},
                company_discount_amount = {edit.CompanyDiscount},
                real_purchase_price = {edit.RealPurchasePrice},
                due_date = {edit.DueDate},
                notes = {(string.IsNullOrWhiteSpace(edit.Notes) ? null : edit.Notes.Trim())},
                last_edited_by = {userId},
                last_edited_at = NOW(),
                row_version = row_version + 1
            WHERE id = {edit.Id}
            """, cancellationToken);

        return new PurchaseInvoiceEditResult(true, await GetAsync(edit.Id, existing.BranchId, cancellationToken));
    }

    private static PurchaseInvoiceDetail ToDetail(InvoiceDetailRow row) =>
        new(row.Id, row.InvoiceNumber, row.SupplierName, row.InvoiceDate, row.DueDate, row.Subtotal,
            row.DiscountAmount, row.Total, row.CashPaid, row.CompanyDiscount, row.RealPurchasePrice, row.Notes,
            row.Status, row.RowVersion, row.EnteredBy, row.LastEditedBy, row.LastEditedAt);

    private sealed record InvoiceListRow(Guid Id, string InvoiceNumber, string SupplierName, DateOnly InvoiceDate,
        DateOnly? DueDate, decimal Total, decimal CashPaid, decimal PaidTotal, string Status, int RowVersion);

    private sealed record InvoiceDetailRow(Guid Id, string InvoiceNumber, string SupplierName, DateOnly InvoiceDate,
        DateOnly? DueDate, decimal Subtotal, decimal DiscountAmount, decimal Total, decimal CashPaid,
        decimal CompanyDiscount, decimal? RealPurchasePrice, string? Notes, string Status, int RowVersion,
        string? EnteredBy, string? LastEditedBy, DateTimeOffset? LastEditedAt);

    private sealed record InvoiceEditRow(Guid Id, Guid BranchId, decimal Total, decimal CashPaid, int RowVersion,
        string Status);
}
