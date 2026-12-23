using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class CustomerCreditController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/customers/{id:guid}/statement")]
    [RequirePermission("customers.view")]
    public async Task<IActionResult> Statement(Guid id, [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null, CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var customer = await LoadCustomerAsync(id, cancellationToken);
        if (customer is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No customer exists with this identifier.");
        }

        var start = from ?? CairoTime.Today.AddDays(-30);
        var end = to ?? CairoTime.Today;
        if (end < start)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The end of the range is before its start.");
        }

        // A Cairo business day, not a UTC one, and this branch's ledger only: a branch user has no
        // business reading another branch's customer account.
        var startAt = CairoTime.StartOfDayUtc(start);
        var endAt = CairoTime.StartOfDayUtc(end.AddDays(1));

        var opening = await db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(SUM(l.debit - l.credit), 0)::numeric AS "Value"
            FROM customer_ledger l
            WHERE l.customer_id = {id} AND l.branch_id = {branchId} AND l.entry_date < {startAt}
            """).SingleAsync(cancellationToken);

        var items = await db.Database.SqlQuery<StatementLine>($"""
            SELECT l.id AS "Id", l.entry_date AS "EntryDate", l.document_type AS "DocumentType",
                   l.document_id AS "DocumentId", COALESCE(s.invoice_number, '') AS "DocumentNumber",
                   l.debit AS "Debit", l.credit AS "Credit", l.balance_after AS "BalanceAfter"
            FROM customer_ledger l
            LEFT JOIN sales s ON s.id = l.document_id AND l.document_type = 'SALE'
            WHERE l.customer_id = {id} AND l.branch_id = {branchId}
              AND l.entry_date >= {startAt} AND l.entry_date < {endAt}
            ORDER BY l.entry_date, l.id
            """).ToListAsync(cancellationToken);

        var closing = items.Count > 0 ? items[^1].BalanceAfter : opening;

        return Ok(new CustomerStatement(customer, DateOnly.FromDateTime(startAt.Date), DateOnly.FromDateTime(endAt.AddDays(-1).Date),
            opening, closing, items.Sum(x => x.Debit), items.Sum(x => x.Credit), items));
    }

    [HttpGet("/customers/receivables")]
    [RequirePermission("customers.view")]
    public async Task<IActionResult> Receivables(CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var lines = await db.Database.SqlQuery<LedgerLine>($"""
            SELECT l.customer_id AS "CustomerId", c.customer_code AS "CustomerCode", c.full_name AS "FullName",
                   c.phone AS "Phone", c.credit_limit AS "CreditLimit", c.is_blacklisted AS "IsBlacklisted",
                   l.entry_date AS "EntryDate", l.debit AS "Debit", l.credit AS "Credit"
            FROM customer_ledger l
            JOIN customers c ON c.id = l.customer_id
            WHERE c.deleted_at IS NULL AND l.branch_id = {branchId}
            ORDER BY l.customer_id, l.entry_date, l.id
            """).ToListAsync(cancellationToken);

        var today = DateTimeOffset.UtcNow;
        var customers = Pharmacy.Application.Abstractions.ReceivablesCalculator.Compute(
                lines.Select(line => new Pharmacy.Application.Abstractions.ReceivableLedgerLine(line.CustomerId,
                    line.CustomerCode, line.FullName, line.Phone, line.CreditLimit, line.IsBlacklisted,
                    line.EntryDate, line.Debit, line.Credit)).ToList(),
                today)
            .Select(row => new ReceivableRow(row.CustomerId, row.CustomerCode, row.FullName, row.Phone,
                row.Balance, row.CreditLimit, row.CreditLimit - row.Balance, row.IsBlacklisted,
                row.OldestOpenDate, row.DaysOutstanding, row.Current, row.Days31To60, row.Days61To90, row.Over90))
            .ToList();

        var ordered = customers;
        return Ok(new { asOf = today, totalOwed = ordered.Sum(x => x.Balance), count = ordered.Count, customers = ordered });
    }

    [HttpPost("/customers/{id:guid}/payments")]
    [RequirePermission("finance.manage_payments")]
    public async Task<IActionResult> TakePayment(Guid id, [FromBody] CustomerPaymentRequest request,
        CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Amount <= 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The amount must be greater than zero.");
        }

        var method = (request.Method ?? "CASH").Trim().ToUpperInvariant();
        if (method is not ("CASH" or "INSTAPAY" or "WALLET"))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "The method must be CASH, INSTAPAY or WALLET.");
        }

        var customer = await LoadCustomerAsync(id, cancellationToken);
        if (customer is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No customer exists with this identifier.");
        }

        var branchId = requestContext.BranchId.Value;

        // A press whose answer was lost is pressed again. The same request id answers with the receipt already
        // written instead of taking the money twice and doubling the drawer movement.
        if (request.RequestId is { } requestId
            && await ExistingReceiptAsync(branchId, requestId, cancellationToken) is { } already)
        {
            return Ok(already);
        }

        var paymentId = Guid.NewGuid();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Everything that decides the receipt is read inside the transaction with the rows locked: two
        // cashiers taking a payment for the same customer must not both pass the balance check, and a shift
        // that closes while the payment is being written must not still receive it.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM customers WHERE id = {id} FOR UPDATE
            """, cancellationToken);

        var balance = await db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(SUM(l.debit - l.credit), 0)::numeric AS "Value"
            FROM customer_ledger l
            WHERE l.customer_id = {id}
            """).SingleAsync(cancellationToken);

        if (balance <= 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NOTHING_OUTSTANDING", "This customer owes nothing.");
        }

        if (request.Amount > balance)
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "AMOUNT_EXCEEDS_BALANCE",
                $"The customer owes {balance:0.00}; the payment is larger than that.");
        }

        ShiftCashState? shift = null;
        if (method == "CASH")
        {
            shift = await db.Database.SqlQuery<ShiftCashState>($"""
                SELECT s.id AS "Id", s.cash_container_id AS "ContainerId"
                FROM cash_sessions s
                WHERE s.branch_id = {branchId} AND s.status IN ('OPEN', 'REOPENED')
                ORDER BY s.opened_at DESC
                LIMIT 1
                FOR UPDATE
                """).FirstOrDefaultAsync(cancellationToken);

            if (shift is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "NO_OPEN_SHIFT", "No shift is open for this branch.");
            }
        }

        var balanceAfter = balance - request.Amount;

        var periodKey = DateTime.UtcNow.Year.ToString();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO number_sequences (document_type, branch_id, period_key, prefix, last_value)
            VALUES ('CUSTOMER_RECEIPT', {branchId}, {periodKey}, 'RCP-', 1)
            ON CONFLICT (document_type, branch_id, period_key)
            DO UPDATE SET last_value = number_sequences.last_value + 1
            """, cancellationToken);

        var sequence = await db.Database.SqlQuery<long>($"""
            SELECT last_value AS "Value"
            FROM number_sequences
            WHERE document_type = 'CUSTOMER_RECEIPT' AND branch_id = {branchId} AND period_key = {periodKey}
            """).SingleAsync(cancellationToken);

        // payments.payment_number is globally unique, so the branch code belongs in the number: two branches
        // reaching the same yearly sequence used to hand out the same receipt number.
        var branchCode = await db.Database.SqlQuery<string>($"""
            SELECT code AS "Value" FROM branches WHERE id = {branchId}
            """).SingleAsync(cancellationToken);

        var paymentNumber = $"RCP-{branchCode}-{DateTime.UtcNow.Year}-{sequence:D6}";

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (id, branch_id, payment_number, payment_direction, customer_id, amount,
                                  payment_method, cash_container_id, cash_session_id, reference_number, notes,
                                  created_by, request_id)
            VALUES ({paymentId}, {branchId}, {paymentNumber}, 'CUSTOMER_IN', {id}, {request.Amount}, {method},
                    {(Guid?)shift?.ContainerId}, {(Guid?)shift?.Id}, {request.Reference}, {request.Notes},
                    {requestContext.UserId.Value}, {request.RequestId})
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
            VALUES ({id}, {branchId}, 'RECEIPT', {paymentId}, 0, {request.Amount}, {balanceAfter})
            """, cancellationToken);

        if (shift is not null)
        {
            var movementId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_movements (id, branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                            reference_type, reference_id, description, created_by)
                VALUES ({movementId}, {branchId}, {shift.ContainerId}, {shift.Id}, 'CUSTOMER_RECEIPT', {request.Amount},
                        'CUSTOMER_RECEIPT', {paymentId}, {paymentNumber}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new CustomerPaymentResult(paymentId, paymentNumber, id, customer.FullName, request.Amount, method,
            balance, balanceAfter, shift?.Id));
    }

    /// <summary>The receipt already written for this request id, or null.</summary>
    private async Task<CustomerPaymentResult?> ExistingReceiptAsync(Guid branchId, Guid requestId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CustomerPaymentResult>($"""
            SELECT p.id AS "PaymentId", p.payment_number AS "PaymentNumber", p.customer_id AS "CustomerId",
                   c.full_name AS "CustomerName", p.amount AS "Amount", p.payment_method AS "Method",
                   l.balance_after + p.amount AS "BalanceBefore", l.balance_after AS "BalanceAfter",
                   p.cash_session_id AS "ShiftId"
            FROM payments p
            JOIN customers c ON c.id = p.customer_id
            LEFT JOIN customer_ledger l ON l.document_id = p.id AND l.document_type = 'RECEIPT'
            WHERE p.payment_direction = 'CUSTOMER_IN' AND p.branch_id = {branchId} AND p.request_id = {requestId}
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

    private async Task<CustomerHead?> LoadCustomerAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CustomerHead>($"""
            SELECT c.id AS "Id", c.customer_code AS "CustomerCode", c.full_name AS "FullName", c.phone AS "Phone",
                   c.credit_limit AS "CreditLimit", c.is_blacklisted AS "IsBlacklisted"
            FROM customers c
            WHERE c.id = {id} AND c.deleted_at IS NULL
            """).FirstOrDefaultAsync(cancellationToken);

    private sealed record ShiftCashState(Guid Id, Guid ContainerId);
}

public sealed record CustomerHead(Guid Id, string CustomerCode, string FullName, string? Phone, decimal CreditLimit,
    bool IsBlacklisted);

public sealed record StatementLine(Guid Id, DateTimeOffset EntryDate, string DocumentType, Guid DocumentId,
    string DocumentNumber, decimal Debit, decimal Credit, decimal BalanceAfter);

public sealed record CustomerStatement(CustomerHead Customer, DateOnly From, DateOnly To, decimal OpeningBalance,
    decimal ClosingBalance, decimal TotalDebit, decimal TotalCredit, IReadOnlyList<StatementLine> Items);

public sealed record ReceivableRow(Guid CustomerId, string CustomerCode, string FullName, string? Phone,
    decimal Balance, decimal CreditLimit, decimal CreditAvailable, bool IsBlacklisted, DateTimeOffset OldestOpenDate,
    int DaysOutstanding, decimal Current, decimal Days31To60, decimal Days61To90, decimal Over90);

public sealed record CustomerPaymentRequest(decimal Amount, string? Method = "CASH", string? Reference = null,
    string? Notes = null, Guid? RequestId = null);

public sealed record CustomerPaymentResult(Guid PaymentId, string PaymentNumber, Guid CustomerId, string CustomerName,
    decimal Amount, string Method, decimal BalanceBefore, decimal BalanceAfter, Guid? ShiftId);

internal sealed record LedgerLine(Guid CustomerId, string CustomerCode, string FullName, string? Phone,
    decimal CreditLimit, bool IsBlacklisted, DateTimeOffset EntryDate, decimal Debit, decimal Credit);
