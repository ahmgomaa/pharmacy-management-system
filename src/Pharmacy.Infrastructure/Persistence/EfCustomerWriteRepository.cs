using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The customers screen's writes, straight into the tables. It carries the rules the API's controller carries,
/// because a terminal with no server calls this one: a code is issued from the highest number already used, a
/// duplicate code is a refusal rather than a second customer, an update only lands on the row version it was
/// loaded from, and a receipt is written with the ledger line and the drawer movement in one transaction.
/// </summary>
public sealed class EfCustomerWriteRepository(PmsDbContext db) : ICustomerWriteRepository
{
    private const string ManageCustomers = "customers.manage";

    public async Task<CustomerSaveResult> SaveAsync(CustomerSaveRequest request, Guid userId,
        CancellationToken cancellationToken = default)
    {
        // The screen hides the button; this decides. A caller that reaches the method directly still has to
        // hold the permission the API asked for.
        if (!await InProcessPermissions.HasAsync(db, userId, ManageCustomers, cancellationToken))
        {
            return CustomerSaveResult.Fail("FORBIDDEN", "Saving a customer needs the customers.manage permission.", 403);
        }

        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return CustomerSaveResult.Fail("INVALID_REQUEST", "A customer needs a name.", 400);
        }

        if (request.CreditLimit < 0)
        {
            return CustomerSaveResult.Fail("INVALID_REQUEST", "The credit limit cannot be negative.", 400);
        }

        return request.Id is { } id
            ? await UpdateAsync(id, request, cancellationToken)
            : await CreateAsync(request, cancellationToken);
    }

    private async Task<CustomerSaveResult> CreateAsync(CustomerSaveRequest request, CancellationToken cancellationToken)
    {
        var code = string.IsNullOrWhiteSpace(request.CustomerCode) ? await NextCodeAsync(cancellationToken) : request.CustomerCode.Trim();

        var taken = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM customers WHERE customer_code = {code}")
            .SingleAsync(cancellationToken);

        if (taken > 0)
        {
            return CustomerSaveResult.Fail("DUPLICATE_CODE", "That customer code is already used.", 409);
        }

        var id = Guid.NewGuid();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO customers (id, customer_code, full_name, phone, address, credit_limit, is_active)
                    VALUES ({id}, {code}, {request.FullName.Trim()}, {request.Phone}, {request.Address},
                            {request.CreditLimit}, {request.IsActive ?? true})
                    """, cancellationToken);
                break;
            }
            catch (PostgresException exception) when (exception.SqlState == "23505"
                                                      && string.IsNullOrWhiteSpace(request.CustomerCode)
                                                      && attempt < 5)
            {
                // Another till took the code between the read and the insert: the next one is a new number,
                // not an error the cashier has to understand.
                code = await NextCodeAsync(cancellationToken);
            }
        }

        var saved = await LoadAsync(id, cancellationToken);
        return saved is null
            ? CustomerSaveResult.Fail("NOT_FOUND", "The customer was not written.", 500)
            : CustomerSaveResult.Ok(saved);
    }

    private async Task<CustomerSaveResult> UpdateAsync(Guid id, CustomerSaveRequest request,
        CancellationToken cancellationToken)
    {
        var existing = await LoadAsync(id, cancellationToken);
        if (existing is null)
        {
            return CustomerSaveResult.Fail("NOT_FOUND", "No customer exists with this identifier.", 404);
        }

        if (request.RowVersion is not null && request.RowVersion != existing.RowVersion)
        {
            return CustomerSaveResult.Fail("ROW_VERSION_CONFLICT", "The customer changed since it was loaded.", 409);
        }

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE customers
            SET full_name = {request.FullName.Trim()},
                phone = {request.Phone},
                address = {request.Address},
                credit_limit = {request.CreditLimit},
                -- Omitted means "leave it as it is": an edit used to silently reactivate an inactive customer
                -- because null became true.
                is_active = {request.IsActive ?? existing.IsActive},
                row_version = row_version + 1,
                updated_at = NOW()
            WHERE id = {id}
              AND row_version = coalesce({request.RowVersion}::int, row_version)
            """, cancellationToken);

        // The check is in the UPDATE and not only in memory: two screens that loaded the same row both passed
        // the read check, and the second overwrote the first.
        if (updated == 0)
        {
            return CustomerSaveResult.Fail("ROW_VERSION_CONFLICT", "The customer changed since it was loaded.", 409);
        }

        var saved = await LoadAsync(id, cancellationToken);
        return saved is null
            ? CustomerSaveResult.Fail("NOT_FOUND", "The customer was not written.", 500)
            : CustomerSaveResult.Ok(saved);
    }

    public async Task<CustomerReceiptResult> TakePaymentAsync(CustomerReceiptRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return CustomerReceiptResult.Fail("NOT_ALLOWED", "A signed-in user and a branch are required.", 401);
        }

        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.FinanceManagePayments,
                cancellationToken))
        {
            return CustomerReceiptResult.Fail("FORBIDDEN", "Taking a payment needs the finance.manage_payments permission.", 403);
        }

        if (request.Amount <= 0)
        {
            return CustomerReceiptResult.Fail("INVALID_REQUEST", "The amount must be greater than zero.", 400);
        }

        var method = (request.Method ?? "CASH").Trim().ToUpperInvariant();
        if (method is not ("CASH" or "INSTAPAY" or "WALLET"))
        {
            return CustomerReceiptResult.Fail("INVALID_REQUEST", "The method must be CASH, INSTAPAY or WALLET.", 400);
        }

        var customer = await db.Database.SqlQuery<CustomerHead>($"""
            SELECT c.id AS "Id", c.customer_code AS "CustomerCode", c.full_name AS "FullName", c.phone AS "Phone",
                   c.credit_limit AS "CreditLimit", c.is_blacklisted AS "IsBlacklisted"
            FROM customers c
            WHERE c.id = {request.CustomerId} AND c.deleted_at IS NULL
            """).FirstOrDefaultAsync(cancellationToken);

        if (customer is null)
        {
            return CustomerReceiptResult.Fail("NOT_FOUND", "No customer exists with this identifier.", 404);
        }

        // A lost response is normal on a counter network: the cashier presses again. The request id is minted
        // once per attempt and repeated on the retry, so the second press finds the receipt already written
        // instead of taking the money twice.
        if (request.RequestId is { } requestId
            && await ExistingReceiptAsync(request.BranchId, requestId, cancellationToken) is { } already)
        {
            return already;
        }

        var paymentId = Guid.NewGuid();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Everything that decides the receipt is read inside the transaction with the rows locked: two cashiers
        // taking a payment for the same customer must not both pass the balance check.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM customers WHERE id = {request.CustomerId} FOR UPDATE
            """, cancellationToken);

        var balance = await db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(SUM(l.debit - l.credit), 0)::numeric AS "Value"
            FROM customer_ledger l
            WHERE l.customer_id = {request.CustomerId}
            """).SingleAsync(cancellationToken);

        if (balance <= 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return CustomerReceiptResult.Fail("NOTHING_OUTSTANDING", "This customer owes nothing.", 409);
        }

        if (request.Amount > balance)
        {
            await transaction.RollbackAsync(cancellationToken);
            return CustomerReceiptResult.Fail("AMOUNT_EXCEEDS_BALANCE",
                $"The customer owes {balance:0.00}; the payment is larger than that.", 409);
        }

        ShiftCashState? shift = null;
        if (method == "CASH")
        {
            shift = await db.Database.SqlQuery<ShiftCashState>($"""
                SELECT s.id AS "Id", s.cash_container_id AS "ContainerId"
                FROM cash_sessions s
                WHERE s.branch_id = {request.BranchId} AND s.status IN ('OPEN', 'REOPENED')
                ORDER BY s.opened_at DESC
                LIMIT 1
                FOR UPDATE
                """).FirstOrDefaultAsync(cancellationToken);

            if (shift is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return CustomerReceiptResult.Fail("NO_OPEN_SHIFT", "No shift is open for this branch.", 409);
            }
        }

        var balanceAfter = balance - request.Amount;
        var periodKey = DateTime.UtcNow.Year.ToString();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO number_sequences (document_type, branch_id, period_key, prefix, last_value)
            VALUES ('CUSTOMER_RECEIPT', {request.BranchId}, {periodKey}, 'RCP-', 1)
            ON CONFLICT (document_type, branch_id, period_key)
            DO UPDATE SET last_value = number_sequences.last_value + 1
            """, cancellationToken);

        var sequence = await db.Database.SqlQuery<long>($"""
            SELECT last_value AS "Value"
            FROM number_sequences
            WHERE document_type = 'CUSTOMER_RECEIPT' AND branch_id = {request.BranchId} AND period_key = {periodKey}
            """).SingleAsync(cancellationToken);

        // payments.payment_number is globally unique, so the branch code belongs in the number: two branches
        // reaching the same yearly sequence used to hand out the same receipt number.
        var branchCode = await db.Database.SqlQuery<string>($"""
            SELECT code AS "Value" FROM branches WHERE id = {request.BranchId}
            """).SingleAsync(cancellationToken);

        var paymentNumber = $"RCP-{branchCode}-{DateTime.UtcNow.Year}-{sequence:D6}";

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO payments (id, branch_id, payment_number, payment_direction, customer_id, amount,
                                      payment_method, cash_container_id, cash_session_id, reference_number, notes,
                                      created_by, request_id)
                VALUES ({paymentId}, {request.BranchId}, {paymentNumber}, 'CUSTOMER_IN', {request.CustomerId},
                        {request.Amount}, {method}, {(Guid?)shift?.ContainerId}, {(Guid?)shift?.Id},
                        {request.Reference}, {request.Notes}, {request.UserId}, {request.RequestId})
                """, cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == "23505")
        {
            // Two identical receipts at once, or a caller that could not send a request id: the database
            // refused the second, and the answer is the receipt that was written first.
            await transaction.RollbackAsync(cancellationToken);
            if (await ExistingReceiptAsync(request.BranchId, request.RequestId, cancellationToken) is { } byRequest)
            {
                return byRequest;
            }

            if (await ExistingReceiptByShapeAsync(request, cancellationToken) is { } byShape)
            {
                return byShape;
            }

            return CustomerReceiptResult.Fail("DUPLICATE_RECEIPT", "That receipt was already written.", 409);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
            VALUES ({request.CustomerId}, {request.BranchId}, 'RECEIPT', {paymentId}, 0, {request.Amount}, {balanceAfter})
            """, cancellationToken);

        if (shift is not null)
        {
            var movementId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_movements (id, branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                            reference_type, reference_id, description, created_by)
                VALUES ({movementId}, {request.BranchId}, {shift.ContainerId}, {shift.Id}, 'CUSTOMER_RECEIPT',
                        {request.Amount}, 'CUSTOMER_RECEIPT', {paymentId}, {paymentNumber}, {request.UserId})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return new CustomerReceiptResult(true, paymentId, paymentNumber, customer.Id, customer.FullName,
            request.Amount, method, balance, balanceAfter, shift?.Id);
    }

    private async Task<string> NextCodeAsync(CancellationToken cancellationToken)
    {
        // The highest issued number, not the row count: a deleted customer or a concurrent create used to hand
        // out a code that was already taken.
        var next = await db.Database.SqlQuery<int>($"""
            SELECT coalesce(max(substring(customer_code from '^CUS-([0-9]+)$')::int), 0) + 1 AS "Value"
            FROM customers
            WHERE customer_code ~ '^CUS-[0-9]+$'
            """).SingleAsync(cancellationToken);

        return "CUS-" + next.ToString("D5");
    }

    private async Task<CustomerSaved?> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CustomerSaved>($"""
            SELECT c.id AS "Id", c.customer_code AS "CustomerCode", c.full_name AS "FullName", c.phone AS "Phone",
                   c.address AS "Address", c.credit_limit AS "CreditLimit", c.is_active AS "IsActive",
                   c.row_version AS "RowVersion", c.is_blacklisted AS "IsBlacklisted"
            FROM customers c
            WHERE c.id = {id} AND c.deleted_at IS NULL
            """).FirstOrDefaultAsync(cancellationToken);

    private sealed record CustomerHead(Guid Id, string CustomerCode, string FullName, string? Phone,
        decimal CreditLimit, bool IsBlacklisted);

    /// <summary>
    /// The receipt already written for this request id, or null. A retry answers with this rather than writing a
    /// second payment, ledger line and drawer movement.
    /// </summary>
    private async Task<CustomerReceiptResult?> ExistingReceiptAsync(Guid branchId, Guid? requestId,
        CancellationToken cancellationToken)
    {
        if (requestId is not { } id)
        {
            return null;
        }

        return await db.Database.SqlQuery<ReceiptRow>($"""
            SELECT p.id AS "Id", p.payment_number AS "PaymentNumber", p.customer_id AS "CustomerId",
                   c.full_name AS "CustomerName", p.amount AS "Amount", p.payment_method AS "Method",
                   p.cash_session_id AS "ShiftId", l.balance_after AS "BalanceAfter"
            FROM payments p
            JOIN customers c ON c.id = p.customer_id
            LEFT JOIN customer_ledger l ON l.document_id = p.id AND l.document_type = 'RECEIPT'
            WHERE p.payment_direction = 'CUSTOMER_IN' AND p.branch_id = {branchId} AND p.request_id = {id}
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken) is { } row
            ? Receipt(row)
            : null;
    }

    /// <summary>The receipt with this customer, amount, reference and shift, for a caller that sent no request id.</summary>
    private async Task<CustomerReceiptResult?> ExistingReceiptByShapeAsync(CustomerReceiptRequest request,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ReceiptRow>($"""
            SELECT p.id AS "Id", p.payment_number AS "PaymentNumber", p.customer_id AS "CustomerId",
                   c.full_name AS "CustomerName", p.amount AS "Amount", p.payment_method AS "Method",
                   p.cash_session_id AS "ShiftId", l.balance_after AS "BalanceAfter"
            FROM payments p
            JOIN customers c ON c.id = p.customer_id
            LEFT JOIN customer_ledger l ON l.document_id = p.id AND l.document_type = 'RECEIPT'
            WHERE p.payment_direction = 'CUSTOMER_IN' AND p.branch_id = {request.BranchId}
              AND p.customer_id = {request.CustomerId} AND p.amount = {request.Amount}
              AND COALESCE(p.reference_number, '') = {request.Reference ?? string.Empty}
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken) is { } row
            ? Receipt(row)
            : null;

    private static CustomerReceiptResult Receipt(ReceiptRow row) =>
        new(true, row.Id, row.PaymentNumber, row.CustomerId, row.CustomerName, row.Amount, row.Method,
            row.Amount, row.BalanceAfter, row.ShiftId);

    private sealed record ReceiptRow(Guid Id, string PaymentNumber, Guid CustomerId, string CustomerName,
        decimal Amount, string Method, Guid? ShiftId, decimal BalanceAfter);

    private sealed record ShiftCashState(Guid Id, Guid ContainerId);
}
