using Microsoft.EntityFrameworkCore;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// Dispensing a prescription against a receipt, in one transaction under a row lock: the link, the quantities,
/// the controlled register and the refill counters. It lives here rather than in the controller because the till
/// has to do the same thing with no server, and two copies of this would be two answers to whether a controlled
/// medicine went out of the door.
/// </summary>
public sealed class EfPrescriptionDispenseRepository(PmsDbContext db)
{
    public async Task<PrescriptionDispenseResult> DispenseAsync(Guid id, Guid saleId, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await DispenseWithinAsync(id, saleId, branchId, userId, cancellationToken);
        if (result.Success)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// The same dispense with no transaction of its own. Posting a sale already holds one, and there the link,
    /// the quantities, the register entry and the sale have to commit or vanish together: a controlled medicine
    /// that left the shelf with no MED-014 entry is a sale the pharmacy cannot account for.
    /// </summary>
    public async Task<PrescriptionDispenseResult> DispenseWithinAsync(Guid id, Guid saleId, Guid branchId,
        Guid userId, CancellationToken cancellationToken = default)
    {
        if (saleId == Guid.Empty)
        {
            return PrescriptionDispenseResult.Fail("INVALID_REQUEST", "A dispense needs the receipt it was sold on.", 400);
        }

        // Everything the dispense decides on is read under a row lock, in the same transaction that writes the
        // link, the quantities, the register and the status. Reading outside the transaction let two tills
        // dispense the same prescription (or the same receipt twice) and over-count both the stock and the register.
        var prescription = await db.Database.SqlQuery<PrescriptionState>($"""
            SELECT p.id AS "Id", p.status AS "Status", p.valid_until AS "ValidUntil",
                   p.patient_name AS "PatientName", p.prescriber_name AS "PrescriberName",
                   p.prescriber_license AS "PrescriberLicense", p.refills_allowed::int AS "RefillsAllowed",
                   p.refills_used::int AS "RefillsUsed"
            FROM prescriptions p
            WHERE p.id = {id} AND p.branch_id = {branchId}
            FOR UPDATE
            """).FirstOrDefaultAsync(cancellationToken);

        if (prescription is null)
        {
            return PrescriptionDispenseResult.Fail("NOT_FOUND", "No prescription exists with this identifier for this branch.", 404);
        }

        var sale = await db.Database.SqlQuery<SaleState>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber"
            FROM sales s
            WHERE s.id = {saleId} AND s.branch_id = {branchId}
            FOR UPDATE
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            return PrescriptionDispenseResult.Fail("NOT_FOUND", "No sale exists with this identifier for this branch.", 404);
        }

        // A retry after a lost response must not count the receipt twice, and must answer the same way.
        var already = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM sale_prescriptions WHERE sale_id = {sale.Id} AND prescription_id = {id}")
            .SingleAsync(cancellationToken);

        if (already > 0)
        {
            return PrescriptionDispenseResult.Ok(id);
        }

        var refusal = CheckState(prescription);
        if (refusal is not null)
        {
            return PrescriptionDispenseResult.Fail(refusal.Value.Code, refusal.Value.Detail, 409);
        }

        var items = await db.Database.SqlQuery<PrescriptionItemState>($"""
            SELECT pi.id AS "Id", pi.medicine_id AS "MedicineId", pi.prescribed_quantity AS "PrescribedQuantity",
                   pi.dispensed_quantity AS "DispensedQuantity"
            FROM prescription_items pi
            WHERE pi.prescription_id = {id}
            FOR UPDATE
            """).ToListAsync(cancellationToken);

        var saleLines = await db.Database.SqlQuery<SaleLineState>($"""
            SELECT si.id AS "Id", si.medicine_id AS "MedicineId", si.quantity AS "Quantity",
                   m.name_en AS "NameEn", m.controlled_class AS "ControlledClass",
                   (SELECT sib.batch_id FROM sale_item_batches sib WHERE sib.sale_item_id = si.id LIMIT 1) AS "BatchId"
            FROM sale_items si
            JOIN medicines m ON m.id = si.medicine_id
            WHERE si.sale_id = {sale.Id}
            FOR UPDATE OF si
            """).ToListAsync(cancellationToken);

        if (saleLines.Count == 0)
        {
            return PrescriptionDispenseResult.Fail("INVALID_REQUEST", "That receipt has no lines to dispense.", 400);
        }

        var byMedicine = saleLines
            .GroupBy(line => line.MedicineId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));

        var cartRefusal = CheckCart(items, saleLines.Select(line => new CartLine(line.MedicineId, line.Quantity, line.NameEn)).ToList());
        if (cartRefusal is not null)
        {
            return PrescriptionDispenseResult.Fail(cartRefusal.Value.Code, cartRefusal.Value.Detail, 409);
        }

        var controlledLines = saleLines.Where(line => line.ControlledClass != "NONE").ToList();
        if (controlledLines.Any(line => line.BatchId is null))
        {
            return PrescriptionDispenseResult.Fail("INVALID_REQUEST",
                "A controlled line has no batch recorded against it, so it cannot go in the register.", 409);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sale_prescriptions (sale_id, prescription_id)
            VALUES ({sale.Id}, {id})
            ON CONFLICT (sale_id, prescription_id) DO NOTHING
            """, cancellationToken);

        foreach (var (medicineId, sold) in byMedicine)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE prescription_items
                SET dispensed_quantity = dispensed_quantity + {sold}
                WHERE prescription_id = {id} AND medicine_id = {medicineId}
                """, cancellationToken);
        }

        // The register sequence is per branch and UNIQUE, so a whole block of line numbers is taken in one
        // atomic upsert. max() + 1 could hand the same number to two pharmacists dispensing at once.
        var nextSequence = 0L;
        if (controlledLines.Count > 0)
        {
            // INSERT ... RETURNING is not composable through SqlQuery, so allocate first and read the
            // block back with a plain SELECT.
            // The first block starts after whatever the register already holds, so an existing database
            // cannot collide with numbers issued before the sequence existed.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO number_sequences (document_type, branch_id, period_key, prefix, last_value)
                SELECT 'CONTROLLED_REGISTER', {branchId}, 'ALL', 'MED-014-',
                       (SELECT coalesce(max(register_seq), 0) FROM controlled_register_entries WHERE branch_id = {branchId})
                       + {controlledLines.Count}
                ON CONFLICT (document_type, branch_id, period_key)
                DO UPDATE SET last_value = number_sequences.last_value + {controlledLines.Count}
                """, cancellationToken);

            var blockEnd = await db.Database.SqlQuery<long>($"""
                SELECT last_value AS "Value" FROM number_sequences
                WHERE document_type = 'CONTROLLED_REGISTER' AND branch_id = {branchId} AND period_key = 'ALL'
                """).SingleAsync(cancellationToken);

            nextSequence = blockEnd - controlledLines.Count + 1;
        }

        foreach (var line in controlledLines)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO controlled_register_entries (branch_id, register_seq, sale_id, sale_item_id, prescription_id,
                                                         medicine_id, batch_id, controlled_class, quantity_dispensed,
                                                         patient_name, prescriber_name, prescriber_license,
                                                         pharmacist_id, dispensed_at)
                VALUES ({branchId}, {nextSequence}, {sale.Id}, {line.Id}, {id},
                        {line.MedicineId}, {line.BatchId}, {line.ControlledClass}, {line.Quantity},
                        {prescription.PatientName}, {prescription.PrescriberName}, {prescription.PrescriberLicense},
                        {userId}, NOW())
                """, cancellationToken);

            nextSequence++;
        }

        var dispensed = await db.Database.SqlQuery<DispensedState>($"""
            SELECT count(*) FILTER (WHERE prescribed_quantity IS NOT NULL AND dispensed_quantity < prescribed_quantity)::int AS "Remaining",
                   count(*)::int AS "Total"
            FROM prescription_items
            WHERE prescription_id = {id}
            """).SingleAsync(cancellationToken);

        var completed = dispensed.Remaining == 0 && dispensed.Total > 0;
        var refillsUsed = prescription.RefillsUsed;
        var status = "VALIDATED";

        if (completed)
        {
            if (refillsUsed < prescription.RefillsAllowed)
            {
                // The round is complete and the prescriber allowed another one: the counters start over.
                refillsUsed++;
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE prescription_items SET dispensed_quantity = 0 WHERE prescription_id = {id}
                    """, cancellationToken);
            }
            else
            {
                status = "EXHAUSTED";
            }
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE prescriptions
            SET status = {status}, refills_used = {(short)refillsUsed}, validated_by = {userId},
                validated_at = NOW(), row_version = row_version + 1
            WHERE id = {id}
            """, cancellationToken);

        await AuditSql.WriteAsync(db, branchId, userId, "PRESCRIPTION_DISPENSED", "prescriptions", id,
            new { saleId = sale.Id, controlledEntries = controlledLines.Count, status }, cancellationToken);

        return PrescriptionDispenseResult.Ok(id);
    }


    private static (string Code, string Detail)? CheckState(PrescriptionState prescription)
    {
        var refusal = PrescriptionRules.CheckState(prescription.Status, prescription.ValidUntil,
            prescription.RefillsUsed, prescription.RefillsAllowed, CairoTime.Today);
        return refusal is null ? null : (refusal.Code, refusal.Detail);
    }

    private static (string Code, string Detail)? CheckCart(IReadOnlyList<PrescriptionItemState> items,
        IReadOnlyList<CartLine> lines)
    {
        var refusal = PrescriptionRules.CheckCart(
            items.Select(item => new PrescriptionItem(item.MedicineId, item.PrescribedQuantity, item.DispensedQuantity))
                .ToList(),
            lines.Select(line => new PrescriptionCartLine(line.MedicineId, line.Quantity, line.NameEn)).ToList());
        return refusal is null ? null : (refusal.Code, refusal.Detail);
    }

    private sealed record CartLine(Guid MedicineId, decimal Quantity, string NameEn);

    private sealed record PrescriptionState(Guid Id, string Status, DateOnly ValidUntil, string PatientName,
        string PrescriberName, string? PrescriberLicense, int RefillsAllowed, int RefillsUsed);

    private sealed record PrescriptionItemState(Guid Id, Guid MedicineId, decimal? PrescribedQuantity,
        decimal DispensedQuantity);

    private sealed record SaleState(Guid Id, string InvoiceNumber);

    private sealed record SaleLineState(Guid Id, Guid MedicineId, decimal Quantity, string NameEn,
        string ControlledClass, Guid? BatchId);

    private sealed record DispensedState(int Remaining, int Total);
}
