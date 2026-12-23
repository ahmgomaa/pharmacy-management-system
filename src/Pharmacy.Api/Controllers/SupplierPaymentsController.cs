using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// What the pharmacy owes each supplier and what it pays them. A balance is what was bought on
/// posted goods receipts, less what has been paid, on top of the supplier's opening balance.
/// </summary>
[ApiController]
[Authorize]
public sealed class SupplierPaymentsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    // A supplier is paid from the drawer, the safe, InstaPay or a wallet. Card and Visa are not
    // payment methods this pharmacy books, so they are refused instead of stored.
    private static readonly string[] AllowedMethods = ["CASH", "INSTAPAY", "WALLET"];

    [HttpGet("/supplier-balances")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> Balances(
        [FromQuery] string? q = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var search = q?.Trim() ?? string.Empty;

        var rows = await db.Database.SqlQuery<SupplierBalanceRow>($"""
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
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items = rows, page, pageSize, totalCount = rows.Count });
    }

    [HttpGet("/supplier-payments")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> List(
        [FromQuery] Guid? supplierId = null,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        pageSize = Math.Clamp(pageSize, 1, 200);
        var windowFrom = from ?? CairoTime.Today.AddDays(-30);
        var windowTo = to ?? CairoTime.Today;

        // A Cairo business day, not a UTC one. payment_date is a timestamp, and casting it to a date takes the
        // session's time zone - UTC on a server - so a payment made at 23:30 UTC on the 22nd was being read as
        // the 22nd and fell outside a 23rd-to-23rd Cairo window. The bounds are worked out in Cairo and compared
        // against the timestamp itself.
        var windowStart = CairoTime.StartOfDayUtc(windowFrom);
        var windowEnd = CairoTime.StartOfDayUtc(windowTo.AddDays(1));

        var items = await db.Database.SqlQuery<SupplierPaymentRow>($"""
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

        return Ok(new { items, from = windowFrom, to = windowTo });
    }

    [HttpPost("/supplier-payments")]
    [RequirePermission("finance.manage_payments")]
    public async Task<IActionResult> Create([FromBody] SupplierPaymentWrite request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var method = NormaliseMethod(request.PaymentMethod);
        if (method is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_TENDER",
                $"{request.PaymentMethod} is not a method this pharmacy pays a supplier with. Use cash, InstaPay or wallet.");
        }

        if (request.Amount <= 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The amount must be greater than zero.");
        }

        var branchId = requestContext.BranchId.Value;
        var supplier = await db.Database.SqlQuery<SupplierNameRow>($"""
            SELECT s.id AS "Id", s.name AS "Name" FROM suppliers s WHERE s.id = {request.SupplierId} AND s.is_active
            """).FirstOrDefaultAsync(cancellationToken);

        if (supplier is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No supplier exists with this identifier.");
        }

        var container = await ResolveContainerAsync(branchId, method, request.CashContainerId, cancellationToken);
        if (container.Error is not null)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, container.Code!, container.Error);
        }

        var paymentId = Guid.NewGuid();
        var number = $"PAY-{DateTime.UtcNow:yyyyMMdd}-{paymentId.ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (id, branch_id, payment_number, payment_direction, supplier_id, amount, payment_method,
                                  cash_container_id, cash_session_id, reference_number, notes, created_by)
            VALUES ({paymentId}, {branchId}, {number}, 'SUPPLIER_OUT', {request.SupplierId}, {request.Amount}, {method},
                    {container.ContainerId}, {container.ShiftId}, {request.Reference}, {request.Notes},
                    {requestContext.UserId.Value})
            """, cancellationToken);

        // Cash leaving the drawer belongs to the shift, so the close reconciles against it.
        if (method == "CASH" && container.ContainerId is { } drawer)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_movements (branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                            reference_type, reference_id, description, created_by)
                VALUES ({branchId}, {drawer}, {container.ShiftId}, 'SUPPLIER_PAYMENT', {-request.Amount},
                        'SUPPLIER_PAYMENT', {paymentId}, {BuildDescription(supplier.Name, number, request.Reference)},
                        {requestContext.UserId.Value})
                """, cancellationToken);
        }

        // The ledger is append-only and its convention is set by the receipts: a delivery credits the supplier and
        // raises what is owed, a return debits it and lowers it. A payment lowers it, so it is a debit.
        var balanceNow = await db.Database.SqlQuery<decimal>($"""
            SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
            FROM suppliers s
            LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
            WHERE s.id = {request.SupplierId}
            GROUP BY s.opening_balance
            """).SingleAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO supplier_ledger (supplier_id, branch_id, document_type, document_id, debit, credit, balance_after)
            VALUES ({request.SupplierId}, {branchId}, 'SUPPLIER_PAYMENT', {paymentId}, {request.Amount}, 0,
                    {balanceNow - request.Amount})
            """, cancellationToken);

        // The books: the supplier is owed less and the money left the drawer or the bank for it.
        var paidFrom = string.Equals(request.PaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase)
            ? JournalWriter.Cash
            : "1020";
        await new JournalWriter(db).PostAsync(branchId, requestContext.UserId.Value, "SUPPLIER_PAYMENT", paymentId,
            "Supplier payment " + number,
            [
                new JournalLine(JournalWriter.AccountsPayable, request.Amount, 0m, "Paid to supplier"),
                new JournalLine(paidFrom, 0m, request.Amount, "Paid to supplier")
            ], cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var payment = await db.Database.SqlQuery<SupplierPaymentRow>($"""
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
                                WHERE gr.supplier_id = s.id AND gr.branch_id = {branchId} AND gr.status = 'POSTED'), 0)
                    - coalesce((SELECT sum(p.amount) FROM payments p
                                WHERE p.supplier_id = s.id AND p.branch_id = {branchId}
                                  AND p.payment_direction = 'SUPPLIER_OUT'), 0))::numeric AS "Value"
            FROM suppliers s
            WHERE s.id = {request.SupplierId}
            """).SingleAsync(cancellationToken);

        return Ok(new { payment, balance });
    }

    private static string BuildDescription(string supplierName, string number, string? reference) =>
        string.IsNullOrWhiteSpace(reference)
            ? $"Payment to {supplierName} ({number})"
            : $"Payment to {supplierName} ({number}), ref {reference}";

    private static string? NormaliseMethod(string? method)
    {
        var normalised = (method ?? "CASH").Trim().ToUpperInvariant();
        return AllowedMethods.Contains(normalised) ? normalised : null;
    }

    /// <summary>
    /// Where the money comes from. Cash leaves a drawer or a safe and, when it is the drawer of the
    /// open shift, it belongs to that shift; InstaPay and wallet are labels with no container.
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

    private sealed record OpenDrawer(Guid ShiftId, Guid ContainerId);
}

public sealed record SupplierPaymentWrite(
    Guid SupplierId,
    decimal Amount,
    string? PaymentMethod = null,
    string? Reference = null,
    Guid? CashContainerId = null,
    string? Notes = null);

public sealed record SupplierBalanceRow(
    Guid Id,
    string SupplierCode,
    string Name,
    string? Phone,
    decimal OpeningBalance,
    decimal Purchased,
    decimal Paid,
    decimal Owed);

public sealed record SupplierPaymentRow(
    Guid Id,
    string Number,
    Guid SupplierId,
    string SupplierName,
    DateTimeOffset PaidAt,
    decimal Amount,
    string PaymentMethod,
    string? Reference,
    string? ContainerName,
    string? CreatedByName);

internal sealed record SupplierNameRow(Guid Id, string Name);
