using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// A supplier return written straight into the tables, in one transaction per write, carrying the rules
/// PurchasingController carried because a terminal with no server calls this one: a signed-in user holding
/// purchases.create, at least one line, a reason, a return type of STANDARD or EXPIRY, a positive quantity on
/// every line, and - when the return is posted rather than kept as a draft - enough on the shelf to take the
/// units. The credit comes from the batch's own effective cost, never from the screen. A posted return takes
/// the units off the shelf, writes their movements, lowers what the supplier is owed and books the credit
/// (accounts payable down, inventory down) in the same transaction; a draft writes the return and its lines
/// and moves nothing. Only a draft can be edited, posted or deleted.
/// </summary>
public sealed class EfSupplierReturnWriteRepository(PmsDbContext db) : ISupplierReturnWriteRepository
{
    public async Task<SupplierReturnWriteResult> CreateAsync(SupplierReturnWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (await RefuseAsync(request.BranchId, request.UserId, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (request.Lines.Count == 0)
        {
            return SupplierReturnWriteResult.Fail("INVALID_REQUEST", "A supplier return needs at least one line.", 400);
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return SupplierReturnWriteResult.Fail("INVALID_REQUEST", "A supplier return needs a reason.", 400);
        }

        var returnType = (request.ReturnType ?? "STANDARD").Trim().ToUpperInvariant();
        if (returnType is not ("STANDARD" or "EXPIRY"))
        {
            return SupplierReturnWriteResult.Fail("INVALID_REQUEST", "The return type must be STANDARD or EXPIRY.", 400);
        }

        var supplier = await ResolveSupplierAsync(request.SupplierId, cancellationToken);
        if (supplier is null)
        {
            return SupplierReturnWriteResult.Fail("INVALID_REQUEST", "A supplier is required and none exists.", 400);
        }

        var prepared = await PrepareAsync(request.Lines, request.BranchId, checkShelf: !request.Draft,
            cancellationToken);
        if (prepared.Error is { } error)
        {
            return error;
        }

        var returnId = Guid.NewGuid();
        var number = $"PRET-{CairoTime.Today:yyyyMMdd}-{returnId.ToString("N")[..6].ToUpperInvariant()}";
        var reason = request.Reason.Trim();
        var totalCredit = prepared.Lines.Sum(line => line.Credit);
        var status = request.Draft ? "DRAFT" : "POSTED";
        DateTime? postedAt = request.Draft ? null : CairoTime.Now.UtcDateTime;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_returns (id, return_number, return_type, supplier_id, branch_id, reason,
                                          total_credit_amount, status, created_by, posted_at)
            VALUES ({returnId}, {number}, {returnType}, {supplier.Id}, {request.BranchId}, {reason},
                    {totalCredit}, {status}, {request.UserId}, {postedAt})
            """, cancellationToken);

        await InsertLinesAsync(returnId, prepared.Lines, cancellationToken);

        if (!request.Draft)
        {
            if (!await ApplyMovementsAsync(returnId, request.BranchId, supplier.Id, returnType, reason,
                    request.UserId, prepared.Lines, cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return SupplierReturnWriteResult.Fail("OUT_OF_STOCK",
                    "The shelf ran out while this return was being written.", 409);
            }
        }

        await AuditSql.WriteAsync(db, request.BranchId, request.UserId, "SUPPLIER_RETURN_CREATED", "purchase_returns",
            returnId, new { number, supplierId = supplier.Id, returnType, status, totalCredit,
                lines = prepared.Lines.Count }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return SupplierReturnWriteResult.Ok(Document(returnId, number, returnType, supplier, status, reason,
            totalCredit, prepared.Lines));
    }

    public async Task<SupplierReturnWriteResult> UpdateAsync(Guid id, string reason,
        IReadOnlyList<SupplierReturnWriteLine> lines, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (await RefuseAsync(branchId, userId, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (lines.Count == 0)
        {
            return SupplierReturnWriteResult.Fail("INVALID_REQUEST", "A supplier return needs at least one line.", 400);
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return SupplierReturnWriteResult.Fail("INVALID_REQUEST", "A supplier return needs a reason.", 400);
        }

        if (await LoadAsync(id, branchId, cancellationToken) is not { } header)
        {
            return SupplierReturnWriteResult.Fail("NOT_FOUND",
                "No supplier return with that id on this branch.", 404);
        }

        if (header.Status != "DRAFT")
        {
            return SupplierReturnWriteResult.Fail("NOT_A_DRAFT",
                $"That supplier return is {header.Status} and only a draft can be edited.", 409);
        }

        var prepared = await PrepareAsync(lines, branchId, checkShelf: false, cancellationToken);
        if (prepared.Error is { } error)
        {
            return error;
        }

        var trimmed = reason.Trim();
        var totalCredit = prepared.Lines.Sum(line => line.Credit);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Claim the draft before rewriting its lines. The status in the WHERE clause is what makes an edit that
        // races a post lose: the poster has already changed it, so this updates no rows and says so.
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE purchase_returns SET reason = {trimmed}, total_credit_amount = {totalCredit},
                                        row_version = row_version + 1
            WHERE id = {id} AND branch_id = {branchId} AND status = 'DRAFT'
            """, cancellationToken);

        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SupplierReturnWriteResult.Fail("NOT_A_DRAFT",
                "That supplier return was posted by someone else while this edit was running.", 409);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM purchase_return_items WHERE purchase_return_id = {id}
            """, cancellationToken);

        await InsertLinesAsync(id, prepared.Lines, cancellationToken);

        await AuditSql.WriteAsync(db, branchId, userId, "SUPPLIER_RETURN_UPDATED", "purchase_returns", id,
            new { header.Number, totalCredit, lines = prepared.Lines.Count }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var supplier = new SupplierRef(header.SupplierId, header.SupplierName);
        return SupplierReturnWriteResult.Ok(Document(id, header.Number, header.ReturnType, supplier, "DRAFT",
            trimmed, totalCredit, prepared.Lines));
    }

    public async Task<SupplierReturnWriteResult> PostAsync(Guid id, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (await RefuseAsync(branchId, userId, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (await LoadAsync(id, branchId, cancellationToken) is not { } header)
        {
            return SupplierReturnWriteResult.Fail("NOT_FOUND",
                "No supplier return with that id on this branch.", 404);
        }

        if (header.Status != "DRAFT")
        {
            return SupplierReturnWriteResult.Fail("NOT_A_DRAFT",
                $"That supplier return is {header.Status} and only a draft can be posted.", 409);
        }

        var lines = await LoadLinesAsync(id, cancellationToken);
        if (lines.Count == 0)
        {
            return SupplierReturnWriteResult.Fail("INVALID_REQUEST", "That draft has no lines left to post.", 409);
        }

        // A fast refusal before the transaction: the real check is the locked read inside it.
        foreach (var line in lines)
        {
            var available = await OnHandAsync(line.BatchId, branchId, cancellationToken);
            if (available < line.Quantity)
            {
                return SupplierReturnWriteResult.Fail("OUT_OF_STOCK",
                    $"The batch holds {available:0.###} units and the draft asks for {line.Quantity:0.###}.", 409);
            }
        }

        var supplier = await ResolveSupplierAsync(header.SupplierId, cancellationToken);
        if (supplier is null)
        {
            return SupplierReturnWriteResult.Fail("NOT_FOUND", "That supplier no longer exists.", 404);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Claim the draft before moving anything. The status in the WHERE clause is what makes the second of two
        // concurrent posts lose: the first has already changed it, so this updates no rows, and the count says
        // so. Without it both posts apply the movements and the supplier is credited twice.
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE purchase_returns SET status = 'POSTED', posted_at = {CairoTime.Now.UtcDateTime},
                                        row_version = row_version + 1
            WHERE id = {id} AND branch_id = {branchId} AND status = 'DRAFT'
            """, cancellationToken);

        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SupplierReturnWriteResult.Fail("NOT_A_DRAFT",
                "That supplier return was posted by someone else while this request was running.", 409);
        }

        // And check the shelf again inside the transaction, holding the balance rows while it is read: the check
        // above the transaction is only a fast refusal, and the units can leave between the two. One row per
        // branch and batch, locked while it is read: an aggregate cannot carry FOR UPDATE.
        foreach (var line in lines)
        {
            var available = await db.Database.SqlQuery<decimal>($"""
                SELECT on_hand AS "Value"
                FROM stock_balances
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                FOR UPDATE
                """).FirstOrDefaultAsync(cancellationToken);

            if (available < line.Quantity)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SupplierReturnWriteResult.Fail("OUT_OF_STOCK",
                    $"The batch holds {available:0.###} units and the draft asks for {line.Quantity:0.###}.", 409);
            }
        }

        if (!await ApplyMovementsAsync(id, branchId, supplier.Id, header.ReturnType, header.Reason, userId, lines,
                cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return SupplierReturnWriteResult.Fail("OUT_OF_STOCK",
                "The shelf ran out while this return was being posted.", 409);
        }

        await AuditSql.WriteAsync(db, branchId, userId, "SUPPLIER_RETURN_POSTED", "purchase_returns", id,
            new { header.Number, totalCredit = lines.Sum(line => line.Credit), lines = lines.Count },
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return SupplierReturnWriteResult.Ok(Document(id, header.Number, header.ReturnType, supplier, "POSTED",
            header.Reason, lines.Sum(line => line.Credit), lines));
    }

    public async Task<SupplierReturnDeleteResult> DeleteAsync(Guid id, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (await RefuseAsync(branchId, userId, cancellationToken) is { } refused)
        {
            return SupplierReturnDeleteResult.Fail(refused.ErrorCode!, refused.ErrorMessage!, refused.StatusCode);
        }

        if (await LoadAsync(id, branchId, cancellationToken) is not { } header)
        {
            return SupplierReturnDeleteResult.Fail("NOT_FOUND",
                "No supplier return with that id on this branch.", 404);
        }

        if (header.Status != "DRAFT")
        {
            return SupplierReturnDeleteResult.Fail("NOT_A_DRAFT",
                $"That supplier return is {header.Status} and only a draft can be deleted.", 409);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Claim the draft before removing anything. The controller deleted the lines first and the header after,
        // which let a post that landed in between keep its header while losing its lines; here the claim comes
        // first, so a draft that was posted in the meantime is left whole.
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE purchase_returns SET row_version = row_version + 1
            WHERE id = {id} AND branch_id = {branchId} AND status = 'DRAFT'
            """, cancellationToken);

        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SupplierReturnDeleteResult.Fail("NOT_A_DRAFT",
                "That supplier return was posted by someone else while this delete was running.", 409);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM purchase_return_items WHERE purchase_return_id = {id}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM purchase_returns WHERE id = {id} AND branch_id = {branchId}
            """, cancellationToken);

        await AuditSql.WriteAsync(db, branchId, userId, "SUPPLIER_RETURN_DELETED", "purchase_returns", id,
            new { header.Number, header.SupplierId }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return SupplierReturnDeleteResult.Ok(id);
    }

    /// <summary>
    /// A signed-in user holding purchases.create, or the refusal the screen shows. Every write asks it first,
    /// because the permission is the same one the controller's attribute asked for.
    /// </summary>
    private async Task<SupplierReturnWriteResult?> RefuseAsync(Guid branchId, Guid userId,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || branchId == Guid.Empty)
        {
            return SupplierReturnWriteResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401);
        }

        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.PurchasesCreate,
                cancellationToken))
        {
            return SupplierReturnWriteResult.Fail("FORBIDDEN",
                "Raising a supplier return needs the purchases.create permission.", 403);
        }

        return null;
    }

    /// <summary>
    /// Turns the screen's lines into what the tables will hold: the batch's own cost times the quantity, rounded
    /// the way the controller rounded it. A line naming a batch that does not exist is refused by name rather
    /// than read as a zero cost, and when the return is going out posted rather than drafted, the shelf has to
    /// hold the units before anything is written.
    /// </summary>
    private async Task<(List<PreparedLine> Lines, SupplierReturnWriteResult? Error)> PrepareAsync(
        IReadOnlyList<SupplierReturnWriteLine> lines, Guid branchId, bool checkShelf,
        CancellationToken cancellationToken)
    {
        var prepared = new List<PreparedLine>();
        foreach (var line in lines)
        {
            if (line.Quantity <= 0m)
            {
                return ([], SupplierReturnWriteResult.Fail("INVALID_REQUEST",
                    "Every line needs a positive quantity.", 400));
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
                return ([], SupplierReturnWriteResult.Fail("NOT_FOUND",
                    "A line points at a batch that does not exist.", 404));
            }

            if (checkShelf)
            {
                var available = await OnHandAsync(line.BatchId, branchId, cancellationToken);
                if (available < line.Quantity)
                {
                    return ([], SupplierReturnWriteResult.Fail("OUT_OF_STOCK",
                        $"The batch holds {available:0.###} units and {line.Quantity:0.###} were requested.", 409));
                }
            }

            prepared.Add(new PreparedLine(Guid.NewGuid(), line.BatchId, batch.Number, batch.ProductName,
                line.Quantity, Math.Round(batch.Cost * line.Quantity, 2, MidpointRounding.AwayFromZero)));
        }

        return (prepared, null);
    }

    private async Task InsertLinesAsync(Guid returnId, IReadOnlyList<PreparedLine> lines,
        CancellationToken cancellationToken)
    {
        foreach (var line in lines)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO purchase_return_items (id, purchase_return_id, batch_id, quantity, credit_amount)
                VALUES ({line.Id}, {returnId}, {line.BatchId}, {line.Quantity}, {line.Credit})
                """, cancellationToken);
        }
    }

    /// <summary>
    /// Takes the returned units off the shelf, writes their movements, and books the credit the supplier owes
    /// us: their balance goes down and the goods come out of inventory. Returns false when the shelf ran out
    /// between the check and this update, because an update that matched nothing must not be followed by a
    /// movement, or the ledger says units left a shelf that never had them.
    /// </summary>
    private async Task<bool> ApplyMovementsAsync(Guid returnId, Guid branchId, Guid supplierId, string returnType,
        string reason, Guid userId, IReadOnlyList<PreparedLine> lines, CancellationToken cancellationToken)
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

    private async Task<SupplierReturnHeader?> LoadAsync(Guid id, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<SupplierReturnHeader>($"""
            SELECT pr.return_number AS "Number", pr.return_type AS "ReturnType", pr.supplier_id AS "SupplierId",
                   s.name AS "SupplierName", pr.reason AS "Reason", pr.status AS "Status"
            FROM purchase_returns pr
            JOIN suppliers s ON s.id = pr.supplier_id
            WHERE pr.id = {id} AND pr.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    private async Task<List<PreparedLine>> LoadLinesAsync(Guid id, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<StoredLine>($"""
            SELECT i.id AS "Id", i.batch_id AS "BatchId", b.batch_number AS "Number",
                   m.name_en AS "ProductName", i.quantity AS "Quantity", i.credit_amount AS "Credit"
            FROM purchase_return_items i
            JOIN batches b ON b.id = i.batch_id
            JOIN medicines m ON m.id = b.medicine_id
            WHERE i.purchase_return_id = {id}
            ORDER BY i.batch_id
            """).ToListAsync(cancellationToken);

        return rows.Select(row => new PreparedLine(row.Id, row.BatchId, row.Number, row.ProductName, row.Quantity,
            row.Credit)).ToList();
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

    private static SupplierReturnCreated Document(Guid id, string number, string returnType, SupplierRef supplier,
        string status, string reason, decimal totalCredit, IReadOnlyList<PreparedLine> lines) =>
        new(id, number, returnType, supplier.Id, supplier.Name, CairoTime.Today, status, reason, totalCredit,
            lines.Select(line => new SupplierReturnCreatedLine(line.Id, line.BatchId, line.BatchNumber,
                line.ProductName, line.Quantity, line.Credit)).ToList());

    private sealed record PreparedLine(Guid Id, Guid BatchId, string BatchNumber, string ProductName,
        decimal Quantity, decimal Credit);

    private sealed record StoredLine(Guid Id, Guid BatchId, string Number, string ProductName, decimal Quantity,
        decimal Credit);

    private sealed record SupplierReturnHeader(string Number, string ReturnType, Guid SupplierId, string SupplierName,
        string Reason, string Status);

    private sealed record SupplierRef(Guid Id, string Name);

    private sealed record BatchCost(Guid Id, decimal Cost, string Number, string ProductName);
}
