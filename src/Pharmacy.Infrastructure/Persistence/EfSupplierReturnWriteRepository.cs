using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;
namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// A supplier return written straight into the tables, in one transaction, carrying the rules
/// PurchasingController.CreateSupplierReturn carried because a terminal with no server calls this one:
/// a signed-in user holding purchases.create, at least one line, a reason, a return type of STANDARD or
/// EXPIRY, a positive quantity on every line, and, when the return is posted rather than kept as a draft,
/// enough on the shelf to take the units. The credit comes from the batch's own effective cost, never from
/// the screen. A posted return takes the units off the shelf, writes their movements, lowers what the
/// supplier is owed and books the credit (accounts payable down, inventory down) in the same transaction;
/// a draft writes the return and its lines and moves nothing.
/// </summary>
public sealed class EfSupplierReturnWriteRepository(PmsDbContext db) : ISupplierReturnWriteRepository
{
    public async Task<SupplierReturnCreateResult> CreateAsync(SupplierReturnWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return SupplierReturnCreateResult.Fail("NOT_ALLOWED", "A signed-in user and a branch are required.", 401);
        }

        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.PurchasesCreate,
                cancellationToken))
        {
            return SupplierReturnCreateResult.Fail("FORBIDDEN",
                "Raising a supplier return needs the purchases.create permission.", 403);
        }

        if (request.Lines.Count == 0)
        {
            return SupplierReturnCreateResult.Fail("INVALID_REQUEST", "A supplier return needs at least one line.", 400);
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return SupplierReturnCreateResult.Fail("INVALID_REQUEST", "A supplier return needs a reason.", 400);
        }

        var returnType = (request.ReturnType ?? "STANDARD").Trim().ToUpperInvariant();
        if (returnType is not ("STANDARD" or "EXPIRY"))
        {
            return SupplierReturnCreateResult.Fail("INVALID_REQUEST", "The return type must be STANDARD or EXPIRY.", 400);
        }

        var supplier = await ResolveSupplierAsync(request.SupplierId, cancellationToken);
        if (supplier is null)
        {
            return SupplierReturnCreateResult.Fail("INVALID_REQUEST", "A supplier is required and none exists.", 400);
        }

        var prepared = new List<(Guid LineId, Guid BatchId, string BatchNumber, string ProductName, decimal Quantity,
            decimal Credit)>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0m)
            {
                return SupplierReturnCreateResult.Fail("INVALID_REQUEST",
                    "Every line needs a positive quantity.", 400);
            }

            if (!request.Draft)
            {
                var available = await OnHandAsync(line.BatchId, request.BranchId, cancellationToken);
                if (available < line.Quantity)
                {
                    return SupplierReturnCreateResult.Fail("OUT_OF_STOCK",
                        $"The batch holds {available:0.###} units and {line.Quantity:0.###} were requested.", 409);
                }
            }

            var batch = await db.Database.SqlQuery<BatchCost>($"""
                SELECT b.id AS "Id", b.effective_unit_cost AS "Cost", b.batch_number AS "Number",
                       m.name_en AS "ProductName"
                FROM batches b
                JOIN medicines m ON m.id = b.medicine_id
                WHERE b.id = {line.BatchId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (batch is null)
            {
                return SupplierReturnCreateResult.Fail("NOT_FOUND",
                    "A line points at a batch that does not exist.", 404);
            }

            var unitCost = batch.Cost;

            prepared.Add((Guid.NewGuid(), line.BatchId, batch.Number, batch.ProductName, line.Quantity,
                Math.Round(unitCost * line.Quantity, 2, MidpointRounding.AwayFromZero)));
        }

        var returnId = Guid.NewGuid();
        var number = $"PRET-{CairoTime.Today:yyyyMMdd}-{returnId.ToString("N")[..6].ToUpperInvariant()}";
        var totalCredit = prepared.Sum(line => line.Credit);
        var status = request.Draft ? "DRAFT" : "POSTED";
        var reason = request.Reason.Trim();
        DateTime? postedAt = request.Draft ? null : CairoTime.Now.UtcDateTime;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_returns (id, return_number, return_type, supplier_id, branch_id, reason,
                                          total_credit_amount, status, created_by, posted_at)
            VALUES ({returnId}, {number}, {returnType}, {supplier.Id}, {request.BranchId}, {reason},
                    {totalCredit}, {status}, {request.UserId}, {postedAt})
            """, cancellationToken);

        foreach (var line in prepared)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO purchase_return_items (purchase_return_id, batch_id, quantity, credit_amount)
                VALUES ({returnId}, {line.BatchId}, {line.Quantity}, {line.Credit})
                """, cancellationToken);
        }

        if (!request.Draft)
        {
            var applied = await ApplyMovementsAsync(returnId, request.BranchId, supplier.Id, returnType, reason,
                request.UserId, prepared, cancellationToken);
            if (!applied)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SupplierReturnCreateResult.Fail("OUT_OF_STOCK",
                    "The shelf ran out while this return was being written.", 409);
            }
        }

        await AuditSql.WriteAsync(db, request.BranchId, request.UserId, "SUPPLIER_RETURN_CREATED", "purchase_returns",
            returnId, new { number, supplierId = supplier.Id, returnType, status, totalCredit, lines = prepared.Count },
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return SupplierReturnCreateResult.Ok(new SupplierReturnCreated(returnId, number, returnType, supplier.Id,
            supplier.Name, CairoTime.Today, status, reason, totalCredit,
            prepared.Select(line => new SupplierReturnCreatedLine(line.LineId, line.BatchId, line.BatchNumber,
                line.ProductName, line.Quantity, line.Credit)).ToList()));
    }

    /// <summary>
    /// Takes the returned units off the shelf, writes their movements, and books the credit the supplier owes
    /// us: their balance goes down and the goods come out of inventory. Returns false when the shelf ran out
    /// between the check above and this update, because an update that matched nothing must not be followed
    /// by a movement, or the ledger says units left a shelf that never had them.
    /// </summary>
    private async Task<bool> ApplyMovementsAsync(Guid returnId, Guid branchId, Guid supplierId, string returnType,
        string reason, Guid userId,
        IReadOnlyList<(Guid LineId, Guid BatchId, string BatchNumber, string ProductName, decimal Quantity,
            decimal Credit)> lines,
        CancellationToken cancellationToken)
    {
        foreach (var line in lines)
        {
            var moved = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = on_hand - {line.Quantity}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId} AND on_hand >= {line.Quantity}
                """, cancellationToken);

            if (moved == 0)
            {
                return false;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, {(returnType == "EXPIRY" ? "EXPIRY_RETURN" : "PURCHASE_RETURN")},
                        {-line.Quantity}, {Math.Round(line.Credit / line.Quantity, 4)}, 'SUPPLIER_RETURN',
                        {returnId}, {reason}, {userId})
                """, cancellationToken);
        }

        var totalCredit = lines.Sum(line => line.Credit);
        if (totalCredit > 0m)
        {
            var balance = await db.Database.SqlQuery<decimal>($"""
                SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
                FROM suppliers s
                LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
                WHERE s.id = {supplierId}
                GROUP BY s.opening_balance
                """).SingleAsync(cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO supplier_ledger (supplier_id, branch_id, document_type, document_id, debit, credit, balance_after)
                VALUES ({supplierId}, {branchId}, 'PURCHASE_RETURN', {returnId}, {totalCredit}, 0, {balance - totalCredit})
                """, cancellationToken);

            await new JournalWriter(db).PostAsync(branchId, userId, "SUPPLIER_RETURN", returnId,
                "Supplier return " + returnType,
                [
                    new JournalLine(JournalWriter.AccountsPayable, totalCredit, 0m, "Owed to supplier reduced"),
                    new JournalLine(JournalWriter.Inventory, 0m, totalCredit, "Goods returned")
                ], cancellationToken);
        }

        return true;
    }

    private async Task<decimal> OnHandAsync(Guid batchId, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
            FROM stock_balances WHERE batch_id = {batchId} AND branch_id = {branchId}
            """).SingleAsync(cancellationToken);

    /// <summary>
    /// The supplier the return goes against: the one the screen named when it exists and is active, or the
    /// first active one, which is what the controller did. Null when the pharmacy has no supplier at all.
    /// </summary>
    private async Task<SupplierRef?> ResolveSupplierAsync(Guid? supplierId, CancellationToken cancellationToken)
    {
        if (supplierId is { } named)
        {
            return await db.Database.SqlQuery<SupplierRef>($"""
                SELECT id AS "Id", name AS "Name" FROM suppliers WHERE id = {named} AND is_active
                """).FirstOrDefaultAsync(cancellationToken);
        }

        return await db.Database.SqlQuery<SupplierRef>($"""
            SELECT id AS "Id", name AS "Name" FROM suppliers WHERE is_active ORDER BY name LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);
    }

    private sealed record SupplierRef(Guid Id, string Name);

    private sealed record BatchCost(Guid Id, decimal Cost, string Number, string ProductName);
}
