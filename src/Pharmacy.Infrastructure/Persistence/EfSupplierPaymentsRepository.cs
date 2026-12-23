using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The supplier payments screen's reads and its write, taken straight from the terminal's database. Each query
/// is the one the API answers with, so a balance, a payment or a source cannot mean one thing on the screen and
/// another over HTTP: what the branch received from a supplier, what it paid them, and the drawer the cash left.
/// A payment books the payment row, the drawer movement, the credit on the supplier's ledger and the entry in the
/// books in one transaction, carrying the rules the controller carried.
/// </summary>
public sealed class EfSupplierPaymentsRepository(PmsDbContext db) : ISupplierPaymentsRepository
{
    public async Task<IReadOnlyList<SupplierBalanceSummary>> GetBalancesAsync(Guid branchId, string? query,
        int pageSize, CancellationToken cancellationToken)
    {
        var search = query?.Trim() ?? string.Empty;
        pageSize = Math.Clamp(pageSize, 1, 200);

        return await db.Database.SqlQuery<SupplierBalanceSummary>($"""
            SELECT s.id AS "Id", s.supplier_code AS "SupplierCode", s.name AS "Name", s.phone AS "Phone",
                   s.opening_balance AS "OpeningBalance",
                   coalesce(bought.total, 0)::numeric AS "Purchased",
                   coalesce(paid.total, 0)::numeric AS "Paid",
                   (s.opening_balance + coalesce(bought.total, 0) - coalesce(paid.total, 0))::numeric AS "Owed"
            FROM suppliers s
            LEFT JOIN (
                SELECT gr.supplier_id,
                       sum(gri.quantity_received * gri.unit_cost - gri.discount_amount) AS total
                FROM goods_receipts gr
                JOIN goods_receipt_items gri ON gri.goods_receipt_id = gr.id
                WHERE gr.branch_id = {branchId} AND gr.status = 'POSTED'
                GROUP BY gr.supplier_id
            ) bought ON bought.supplier_id = s.id
            LEFT JOIN (
                SELECT p.supplier_id, sum(p.amount) AS total
                FROM payments p
                WHERE p.branch_id = {branchId} AND p.payment_direction = 'SUPPLIER_OUT'
                GROUP BY p.supplier_id
            ) paid ON paid.supplier_id = s.id
            WHERE s.is_active
              AND ({search} = '' OR s.name ILIKE '%' || {search} || '%' OR s.supplier_code ILIKE '%' || {search} || '%')
            ORDER BY (s.opening_balance + coalesce(bought.total, 0) - coalesce(paid.total, 0)) DESC, s.name
            LIMIT {pageSize}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SupplierPaymentSummary>> GetPaymentsAsync(Guid branchId, Guid? supplierId,
        DateOnly from, DateOnly to, int pageSize, CancellationToken cancellationToken)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);

        // A Cairo business day, not a UTC one: payment_date is a timestamp, so the window is worked out in
        // Cairo and compared against the timestamp itself rather than against a cast date.
        var windowStart = CairoTime.StartOfDayUtc(from);
        var windowEnd = CairoTime.StartOfDayUtc(to.AddDays(1));

        return await db.Database.SqlQuery<SupplierPaymentSummary>($"""
            SELECT p.id AS "Id", p.payment_number AS "Number", p.supplier_id AS "SupplierId", s.name AS "SupplierName",
                   p.payment_date AS "PaidAt", p.amount AS "Amount", p.payment_method AS "PaymentMethod",
                   p.reference_number AS "Reference", cc.name_en AS "ContainerName",
                   coalesce(u.full_name, u.username) AS "CreatedByName"
            FROM payments p
            JOIN suppliers s ON s.id = p.supplier_id
            LEFT JOIN cash_containers cc ON cc.id = p.cash_container_id
            LEFT JOIN users u ON u.id = p.created_by
            WHERE p.branch_id = {branchId}
              AND p.payment_direction = 'SUPPLIER_OUT'
              AND p.payment_date >= {windowStart} AND p.payment_date < {windowEnd}
              AND (CAST({supplierId} AS uuid) IS NULL OR p.supplier_id = CAST({supplierId} AS uuid))
            ORDER BY p.payment_date DESC
            LIMIT {pageSize}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CashContainerSummary>> GetContainersAsync(Guid branchId,
        CancellationToken cancellationToken)
    {
        return await db.Database.SqlQuery<CashContainerSummary>($"""
            SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr", c.container_type AS "ContainerType"
            FROM cash_containers c
            WHERE c.branch_id = {branchId} AND c.is_active
            ORDER BY CASE c.container_type WHEN 'DRAWER' THEN 0 WHEN 'PHARMACY_SAFE' THEN 1 ELSE 2 END, c.name_en
            """).ToListAsync(cancellationToken);
    }

    public async Task<SupplierPaymentWriteResult> CreateAsync(SupplierPaymentWriteRequest request,
        CancellationToken cancellationToken)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return SupplierPaymentWriteResult.Fail("NOT_ALLOWED", "A signed-in user and a branch are required.", 401);
        }

        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.FinanceManagePayments,
                cancellationToken))
        {
            return SupplierPaymentWriteResult.Fail("FORBIDDEN",
                "Paying a supplier needs the finance.manage_payments permission.", 403);
        }

        var method = (request.PaymentMethod ?? "CASH").Trim().ToUpperInvariant();
        if (method is not ("CASH" or "INSTAPAY" or "WALLET"))
        {
            return SupplierPaymentWriteResult.Fail("INVALID_TENDER",
                $"{request.PaymentMethod} is not a method this pharmacy pays a supplier with. Use cash, InstaPay or wallet.",
                400);
        }

        if (request.Amount <= 0m)
        {
            return SupplierPaymentWriteResult.Fail("INVALID_REQUEST", "The amount must be greater than zero.", 400);
        }

        var supplier = await db.Database.SqlQuery<SupplierRef>($"""
            SELECT s.id AS "Id", s.name AS "Name" FROM suppliers s WHERE s.id = {request.SupplierId} AND s.is_active
            """).FirstOrDefaultAsync(cancellationToken);
        if (supplier is null)
        {
            return SupplierPaymentWriteResult.Fail("NOT_FOUND",
                "No supplier exists with this identifier.", 404);
        }

        var container = await ResolveContainerAsync(request.BranchId, method, request.CashContainerId,
            cancellationToken);
        if (container.Error is not null)
        {
            return SupplierPaymentWriteResult.Fail(container.Code ?? "INVALID_REQUEST", container.Error,
                container.Code == "NO_OPEN_SHIFT" ? 409 : 409);
        }

        var paymentId = Guid.NewGuid();
        var number = $"PAY-{CairoTime.Today:yyyyMMdd}-{paymentId.ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (id, branch_id, payment_number, payment_direction, supplier_id, amount, payment_method,
                                  cash_container_id, cash_session_id, reference_number, notes, created_by)
            VALUES ({paymentId}, {request.BranchId}, {number}, 'SUPPLIER_OUT', {request.SupplierId}, {request.Amount},
                    {method}, {container.ContainerId}, {container.ShiftId}, {request.Reference}, {request.Notes},
                    {request.UserId})
            """, cancellationToken);

        // Cash leaving the drawer belongs to the shift, so the close reconciles against it.
        if (method == "CASH" && container.ContainerId is { } drawer)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_movements (branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                            reference_type, reference_id, description, created_by)
                VALUES ({request.BranchId}, {drawer}, {container.ShiftId}, 'SUPPLIER_PAYMENT', {-request.Amount},
                        'SUPPLIER_PAYMENT', {paymentId}, {Description(supplier.Name, number, request.Reference)},
                        {request.UserId})
                """, cancellationToken);
        }

        // The ledger is append-only and its convention is set by the receipts: a delivery credits the supplier
        // and raises what is owed, a return debits it and lowers it. A payment lowers it, so it is a debit -
        // writing it as a credit left the row's own balance_after disagreeing with the entry beside it.
        var balanceNow = await db.Database.SqlQuery<decimal>($"""
            SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
            FROM suppliers s
            LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
            WHERE s.id = {request.SupplierId}
            GROUP BY s.opening_balance
            """).SingleAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO supplier_ledger (supplier_id, branch_id, document_type, document_id, debit, credit, balance_after)
            VALUES ({request.SupplierId}, {request.BranchId}, 'SUPPLIER_PAYMENT', {paymentId}, {request.Amount}, 0,
                    {balanceNow - request.Amount})
            """, cancellationToken);

        // The books: the supplier is owed less and the money left the drawer or the bank for it.
        var paidFrom = method == "CASH" ? JournalWriter.Cash : JournalWriter.Bank;
        await new JournalWriter(db).PostAsync(request.BranchId, request.UserId, "SUPPLIER_PAYMENT", paymentId,
            "Supplier payment " + number,
            [
                new JournalLine(JournalWriter.AccountsPayable, request.Amount, 0m, "Paid to supplier"),
                new JournalLine(paidFrom, 0m, request.Amount, "Paid to supplier")
            ], cancellationToken);

        await AuditSql.WriteAsync(db, request.BranchId, request.UserId, "SUPPLIER_PAYMENT", "payments", paymentId,
            new { number, amount = request.Amount, method, supplierId = request.SupplierId }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var payment = await db.Database.SqlQuery<SupplierPaymentSummary>($"""
            SELECT p.id AS "Id", p.payment_number AS "Number", p.supplier_id AS "SupplierId", s.name AS "SupplierName",
                   p.payment_date AS "PaidAt", p.amount AS "Amount", p.payment_method AS "PaymentMethod",
                   p.reference_number AS "Reference", cc.name_en AS "ContainerName",
                   coalesce(u.full_name, u.username) AS "CreatedByName"
            FROM payments p
            JOIN suppliers s ON s.id = p.supplier_id
            LEFT JOIN cash_containers cc ON cc.id = p.cash_container_id
            LEFT JOIN users u ON u.id = p.created_by
            WHERE p.id = {paymentId}
            """).SingleAsync(cancellationToken);

        // The same figure the balances list shows: what was bought, less what has been paid.
        var balance = await db.Database.SqlQuery<decimal>($"""
            SELECT (s.opening_balance
                    + coalesce((SELECT sum(gri.quantity_received * gri.unit_cost - gri.discount_amount)
                                FROM goods_receipts gr
                                JOIN goods_receipt_items gri ON gri.goods_receipt_id = gr.id
                                WHERE gr.supplier_id = s.id AND gr.branch_id = {request.BranchId} AND gr.status = 'POSTED'), 0)
                    - coalesce((SELECT sum(p.amount) FROM payments p
                                WHERE p.supplier_id = s.id AND p.branch_id = {request.BranchId}
                                  AND p.payment_direction = 'SUPPLIER_OUT'), 0))::numeric AS "Value"
            FROM suppliers s
            WHERE s.id = {request.SupplierId}
            """).SingleAsync(cancellationToken);

        return SupplierPaymentWriteResult.Ok(new SupplierPaymentWritten(payment, balance));
    }

    private static string Description(string supplierName, string number, string? reference) =>
        string.IsNullOrWhiteSpace(reference)
            ? $"Payment to {supplierName} ({number})"
            : $"Payment to {supplierName} ({number}), ref {reference}";

    /// <summary>
    /// Where the money comes from. Cash leaves a drawer or a safe that belongs to the branch, and when it is the
    /// drawer of the open shift it belongs to that shift; InstaPay and wallet are labels with no container. A
    /// cash payment with no open shift is refused, because a drawer nobody counted cannot reconcile.
    /// </summary>
    private async Task<(Guid? ContainerId, Guid? ShiftId, string? Error, string? Code)> ResolveContainerAsync(
        Guid branchId, string method, Guid? requestedContainerId, CancellationToken cancellationToken)
    {
        if (method != "CASH")
        {
            return (null, null, null, null);
        }

        var openShift = await db.Database.SqlQuery<OpenDrawer>($"""
            SELECT s.id AS "ShiftId", s.cash_container_id AS "ContainerId"
            FROM cash_sessions s
            WHERE s.branch_id = {branchId} AND s.status IN ('OPEN', 'REOPENED')
            ORDER BY s.opened_at DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (openShift is null)
        {
            return (null, null, "A cash payment needs an open shift so the drawer reconciles.", "NO_OPEN_SHIFT");
        }

        var containerId = requestedContainerId ?? openShift.ContainerId;
        if (containerId != openShift.ContainerId)
        {
            var belongs = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cash_containers
                WHERE id = {containerId} AND branch_id = {branchId} AND is_active
                """).SingleAsync(cancellationToken);

            if (belongs == 0)
            {
                return (null, null, "That cash container does not belong to this branch.", "INVALID_REQUEST");
            }
        }

        var shiftId = containerId == openShift.ContainerId ? openShift.ShiftId : (Guid?)null;
        return (containerId, shiftId, null, null);
    }

    private sealed record SupplierRef(Guid Id, string Name);

    private sealed record OpenDrawer(Guid ShiftId, Guid ContainerId);
}
