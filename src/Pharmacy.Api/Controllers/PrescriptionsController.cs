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
/// Prescriptions and the MED-014 controlled-substance register.
/// A prescription is recorded against a customer and the items the prescriber wrote. It is dispensed
/// against a receipt: the dispense call links the sale, moves the dispensed quantities forward and writes
/// one append-only register entry per controlled line of that sale. Nothing here changes stock; the sale
/// already did that.
/// </summary>
[ApiController]
[Authorize]
public sealed class PrescriptionsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    private const int DefaultValidityDays = 30;

    [HttpGet("/prescriptions")]
    [RequirePermission("prescriptions.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] string? status = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var wantedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<PrescriptionRow>($"""
            SELECT p.id AS "Id", p.prescription_number AS "PrescriptionNumber", p.customer_id AS "CustomerId",
                   c.full_name AS "CustomerName", p.patient_name AS "PatientName",
                   p.prescriber_name AS "PrescriberName", p.prescriber_license AS "PrescriberLicense",
                   p.issue_date AS "IssueDate", p.valid_until AS "ValidUntil", p.status AS "Status",
                   p.refills_allowed::int AS "RefillsAllowed", p.refills_used::int AS "RefillsUsed",
                   (SELECT count(*)::int FROM prescription_items pi WHERE pi.prescription_id = p.id) AS "ItemCount",
                   (SELECT count(*)::int FROM prescription_items pi
                    WHERE pi.prescription_id = p.id
                      AND pi.prescribed_quantity IS NOT NULL
                      AND pi.dispensed_quantity >= pi.prescribed_quantity) AS "ItemsComplete",
                   p.created_at AS "CreatedAt"
            FROM prescriptions p
            LEFT JOIN customers c ON c.id = p.customer_id
            WHERE p.branch_id = {branchId}
              AND (CAST({term} AS text) IS NULL
                   OR p.prescription_number ILIKE '%' || CAST({term} AS text) || '%'
                   OR p.patient_name ILIKE '%' || CAST({term} AS text) || '%'
                   OR p.prescriber_name ILIKE '%' || CAST({term} AS text) || '%'
                   OR c.full_name ILIKE '%' || CAST({term} AS text) || '%')
              AND (CAST({wantedStatus} AS text) IS NULL OR p.status = CAST({wantedStatus} AS text))
            ORDER BY p.created_at DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM prescriptions p
            LEFT JOIN customers c ON c.id = p.customer_id
            WHERE p.branch_id = {branchId}
              AND (CAST({term} AS text) IS NULL
                   OR p.prescription_number ILIKE '%' || CAST({term} AS text) || '%'
                   OR p.patient_name ILIKE '%' || CAST({term} AS text) || '%'
                   OR p.prescriber_name ILIKE '%' || CAST({term} AS text) || '%'
                   OR c.full_name ILIKE '%' || CAST({term} AS text) || '%')
              AND (CAST({wantedStatus} AS text) IS NULL OR p.status = CAST({wantedStatus} AS text))
            """).SingleAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = total });
    }

    [HttpGet("/prescriptions/{id:guid}")]
    [RequirePermission("prescriptions.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var detail = await LoadAsync(id, cancellationToken);
        return detail is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No prescription exists with this identifier.")
            : Ok(detail);
    }

    [HttpPost("/prescriptions")]
    [RequirePermission("prescriptions.manage")]
    public async Task<IActionResult> Create([FromBody] PrescriptionWriteRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        if (string.IsNullOrWhiteSpace(request.PatientName))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A prescription needs a patient name.");
        }

        if (string.IsNullOrWhiteSpace(request.PrescriberName))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A prescription needs the prescriber's name.");
        }

        if (request.Items.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A prescription needs at least one item.");
        }

        if (request.RefillsAllowed is < 0 or > 99)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "The refill count has to be between 0 and 99.");
        }

        var prescriberLicense = string.IsNullOrWhiteSpace(request.PrescriberLicense) ? null : request.PrescriberLicense.Trim();
        if (prescriberLicense is { Length: > 80 })
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "The prescriber's licence number is longer than 80 characters.");
        }

        var issueDate = request.IssueDate ?? CairoTime.Today;
        var validUntil = request.ValidUntil ?? issueDate.AddDays(DefaultValidityDays);
        if (validUntil < issueDate)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "A prescription cannot expire before it is issued.");
        }

        if (request.CustomerId is { } customerId)
        {
            var customerExists = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM customers WHERE id = {customerId} AND deleted_at IS NULL")
                .SingleAsync(cancellationToken);

            if (customerExists == 0)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No customer exists with this identifier.");
            }
        }

        var items = new List<PricedItem>();
        var seenMedicines = new HashSet<Guid>();
        foreach (var item in request.Items)
        {
            if (item.PrescribedQuantity <= 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "Every item needs a prescribed quantity above zero.");
            }

            if (!seenMedicines.Add(item.MedicineId))
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "Each medicine may appear only once on a prescription; combine the quantities instead.");
            }

            var medicine = await db.Database.SqlQuery<MedicineState>($"""
                SELECT m.id AS "Id", m.name_en AS "NameEn", m.controlled_class AS "ControlledClass"
                FROM medicines m
                WHERE m.id = {item.MedicineId} AND m.is_active
                """).FirstOrDefaultAsync(cancellationToken);

            if (medicine is null)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND",
                    "An item points at a medicine that does not exist or is not active.");
            }

            var dose = Clean(item.Dose);
            var frequency = Clean(item.Frequency);
            var duration = Clean(item.Duration);
            if (dose is { Length: > 60 } || frequency is { Length: > 60 } || duration is { Length: > 60 })
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "A dose, a frequency or a duration is longer than 60 characters.");
            }

            items.Add(new PricedItem(medicine.Id, item.PrescribedQuantity, Clean(item.Instructions, 250), dose,
                frequency, duration, medicine.ControlledClass != "NONE"));
        }

        // The register row records the licence, so a controlled medicine cannot be prescribed without one.
        if (prescriberLicense is null && items.Any(item => item.IsControlled))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "A prescription that carries a controlled medicine needs the prescriber's licence number.");
        }

        var branchId = requestContext.BranchId.Value;
        var prescriptionId = Guid.NewGuid();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var prescriptionNumber = await NextNumberAsync(branchId, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescriptions (id, prescription_number, branch_id, customer_id, patient_name,
                                       prescriber_name, prescriber_license, issue_date, valid_until,
                                       refills_allowed, refills_used, status)
            VALUES ({prescriptionId}, {prescriptionNumber}, {branchId}, {request.CustomerId},
                    {request.PatientName.Trim()}, {request.PrescriberName.Trim()}, {prescriberLicense},
                    {issueDate}, {validUntil}, {(short)request.RefillsAllowed}, 0, 'PENDING')
            """, cancellationToken);

        foreach (var item in items)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO prescription_items (id, prescription_id, medicine_id, prescribed_quantity, dispensed_quantity,
                                                instructions, dose, frequency, duration)
                VALUES ({Guid.NewGuid()}, {prescriptionId}, {item.MedicineId}, {item.Quantity}, 0, {item.Instructions},
                        {item.Dose}, {item.Frequency}, {item.Duration})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return CreatedAtAction(nameof(Get), new { id = prescriptionId }, await LoadAsync(prescriptionId, cancellationToken));
    }

    [HttpPost("/prescriptions/{id:guid}/dispense")]
    [RequirePermission("prescriptions.validate")]
    public async Task<IActionResult> Dispense(Guid id, [FromBody] DispenseRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.SaleId == Guid.Empty)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A dispense needs the receipt it was sold on.");
        }

        var branchId = requestContext.BranchId.Value;
        var userId = requestContext.UserId.Value;

        // Everything the dispense decides on is read under a row lock, in the same transaction that writes the
        // link, the quantities, the register and the status. Reading outside the transaction let two tills
        // dispense the same prescription (or the same receipt twice) and over-count both the stock and the register.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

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
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No prescription exists with this identifier for this branch.");
        }

        var sale = await db.Database.SqlQuery<SaleState>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber"
            FROM sales s
            WHERE s.id = {request.SaleId} AND s.branch_id = {branchId}
            FOR UPDATE
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No sale exists with this identifier for this branch.");
        }

        // A retry after a lost response must not count the receipt twice, and must answer the same way.
        var already = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM sale_prescriptions WHERE sale_id = {sale.Id} AND prescription_id = {id}")
            .SingleAsync(cancellationToken);

        if (already > 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Ok(await LoadAsync(id, cancellationToken));
        }

        var refusal = CheckState(prescription);
        if (refusal is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, refusal.Value.Code, refusal.Value.Detail);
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
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "That receipt has no lines to dispense.");
        }

        var byMedicine = saleLines
            .GroupBy(line => line.MedicineId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));

        var cartRefusal = CheckCart(items, saleLines.Select(line => new CartLine(line.MedicineId, line.Quantity, line.NameEn)).ToList());
        if (cartRefusal is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, cartRefusal.Value.Code, cartRefusal.Value.Detail);
        }

        var controlledLines = saleLines.Where(line => line.ControlledClass != "NONE").ToList();
        if (controlledLines.Any(line => line.BatchId is null))
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "INVALID_REQUEST",
                "A controlled line has no batch recorded against it, so it cannot go in the register.");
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

        await transaction.CommitAsync(cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    /// <summary>
    /// The pre-check the till calls before it takes payment. It answers with the same refusals the dispense
    /// would give, and writes nothing.
    /// </summary>
    [HttpPost("/prescriptions/{id:guid}/validate")]
    [RequirePermission("prescriptions.validate")]
    public async Task<IActionResult> Validate(Guid id, [FromBody] PrescriptionValidateRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "There is nothing to check.");
        }

        if (request.Lines.Any(line => line.Quantity <= 0))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "Every line needs a quantity above zero.");
        }

        var branchId = requestContext.BranchId.Value;
        var prescription = await db.Database.SqlQuery<PrescriptionState>($"""
            SELECT p.id AS "Id", p.status AS "Status", p.valid_until AS "ValidUntil",
                   p.patient_name AS "PatientName", p.prescriber_name AS "PrescriberName",
                   p.prescriber_license AS "PrescriberLicense", p.refills_allowed::int AS "RefillsAllowed",
                   p.refills_used::int AS "RefillsUsed"
            FROM prescriptions p
            WHERE p.id = {id} AND p.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (prescription is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No prescription exists with this identifier for this branch.");
        }

        var refusal = CheckState(prescription);
        if (refusal is not null)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, refusal.Value.Code, refusal.Value.Detail);
        }

        var items = await db.Database.SqlQuery<PrescriptionItemState>($"""
            SELECT pi.id AS "Id", pi.medicine_id AS "MedicineId", pi.prescribed_quantity AS "PrescribedQuantity",
                   pi.dispensed_quantity AS "DispensedQuantity"
            FROM prescription_items pi
            WHERE pi.prescription_id = {id}
            """).ToListAsync(cancellationToken);

        var cartRefusal = CheckCart(items, request.Lines.Select(line => new CartLine(line.MedicineId, line.Quantity, "")).ToList());
        if (cartRefusal is not null)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, cartRefusal.Value.Code, cartRefusal.Value.Detail);
        }

        var remaining = items
            .Where(item => item.PrescribedQuantity is not null)
            .Select(item => new
            {
                medicineId = item.MedicineId,
                prescribedQuantity = item.PrescribedQuantity,
                dispensedQuantity = item.DispensedQuantity,
                remaining = Math.Max(0, item.PrescribedQuantity!.Value - item.DispensedQuantity)
            })
            .ToList();

        return Ok(new
        {
            ok = true,
            prescriptionId = prescription.Id,
            patientName = prescription.PatientName,
            status = prescription.Status,
            items = remaining
        });
    }

    [HttpGet("/controlled-register")]
    [RequirePermission("clinical.view_controlled")]
    public async Task<IActionResult> Register([FromQuery] string? q = null, [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<RegisterRow>($"""
            SELECT e.id AS "Id", e.register_seq AS "RegisterSeq", e.dispensed_at AS "DispensedAt",
                   e.controlled_class AS "ControlledClass", e.quantity_dispensed AS "QuantityDispensed",
                   m.sku AS "Sku", m.name_ar AS "MedicineNameAr", m.name_en AS "MedicineNameEn",
                   b.batch_number AS "BatchNumber", e.patient_name AS "PatientName",
                   e.prescriber_name AS "PrescriberName", e.prescriber_license AS "PrescriberLicense",
                   u.full_name AS "PharmacistName", p.prescription_number AS "PrescriptionNumber",
                   s.invoice_number AS "InvoiceNumber", e.sale_id AS "SaleId", e.prescription_id AS "PrescriptionId"
            FROM controlled_register_entries e
            JOIN medicines m ON m.id = e.medicine_id
            JOIN batches b ON b.id = e.batch_id
            JOIN users u ON u.id = e.pharmacist_id
            JOIN prescriptions p ON p.id = e.prescription_id
            JOIN sales s ON s.id = e.sale_id
            WHERE e.branch_id = {branchId}
              AND (CAST({from} AS date) IS NULL OR (e.dispensed_at AT TIME ZONE 'Africa/Cairo')::date >= CAST({from} AS date))
              AND (CAST({to} AS date) IS NULL OR (e.dispensed_at AT TIME ZONE 'Africa/Cairo')::date <= CAST({to} AS date))
              AND (CAST({term} AS text) IS NULL
                   OR m.name_en ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.name_ar ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({term} AS text) || '%'
                   OR e.patient_name ILIKE '%' || CAST({term} AS text) || '%'
                   OR p.prescription_number ILIKE '%' || CAST({term} AS text) || '%'
                   OR s.invoice_number ILIKE '%' || CAST({term} AS text) || '%')
            ORDER BY e.dispensed_at DESC, e.register_seq DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM controlled_register_entries e
            JOIN medicines m ON m.id = e.medicine_id
            JOIN prescriptions p ON p.id = e.prescription_id
            JOIN sales s ON s.id = e.sale_id
            WHERE e.branch_id = {branchId}
              AND (CAST({from} AS date) IS NULL OR (e.dispensed_at AT TIME ZONE 'Africa/Cairo')::date >= CAST({from} AS date))
              AND (CAST({to} AS date) IS NULL OR (e.dispensed_at AT TIME ZONE 'Africa/Cairo')::date <= CAST({to} AS date))
              AND (CAST({term} AS text) IS NULL
                   OR m.name_en ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.name_ar ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({term} AS text) || '%'
                   OR e.patient_name ILIKE '%' || CAST({term} AS text) || '%'
                   OR p.prescription_number ILIKE '%' || CAST({term} AS text) || '%'
                   OR s.invoice_number ILIKE '%' || CAST({term} AS text) || '%')
            """).SingleAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = total });
    }

    private static string? Clean(string? value, int max = 60) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];

    private static (string Code, string Detail)? CheckState(PrescriptionState prescription)
    {
        if (prescription.Status == "REJECTED")
        {
            return ("PRESCRIPTION_REJECTED", "This prescription was rejected and cannot be dispensed.");
        }

        if (prescription.Status == "EXHAUSTED")
        {
            return ("PRESCRIPTION_EXHAUSTED",
                $"No refills left: {prescription.RefillsUsed} of {prescription.RefillsAllowed} refills used and everything on it was dispensed.");
        }

        if (prescription.Status == "EXPIRED" || prescription.ValidUntil < CairoTime.Today)
        {
            return ("PRESCRIPTION_EXPIRED", "This prescription is past its validity date.");
        }

        return null;
    }

    /// <summary>
    /// The one rule both the pre-check and the dispense apply: every line has to be on the prescription, and no
    /// line may take a medicine past the quantity that is still prescribed.
    /// </summary>
    private static (string Code, string Detail)? CheckCart(IReadOnlyList<PrescriptionItemState> items, IReadOnlyList<CartLine> lines)
    {
        var offPrescription = lines
            .Where(line => items.All(item => item.MedicineId != line.MedicineId))
            .Select(line => string.IsNullOrWhiteSpace(line.NameEn) ? line.MedicineId.ToString() : line.NameEn)
            .Distinct()
            .ToList();

        if (offPrescription.Count > 0)
        {
            return ("PRESCRIPTION_MISMATCH",
                "These items are not on this prescription: " + string.Join(", ", offPrescription) + ".");
        }

        foreach (var group in lines.GroupBy(line => line.MedicineId))
        {
            var item = items.First(candidate => candidate.MedicineId == group.Key);
            var wanted = group.Sum(line => line.Quantity);
            var prescribed = item.PrescribedQuantity ?? item.DispensedQuantity + wanted;
            if (item.DispensedQuantity + wanted > prescribed)
            {
                return ("OVER_DISPENSED",
                    $"{item.DispensedQuantity + wanted:0.###} units of one item are being taken against {prescribed:0.###} prescribed.");
            }
        }

        return null;
    }

    private async Task<string> NextNumberAsync(Guid branchId, CancellationToken cancellationToken)
    {
        var periodKey = CairoTime.Today.Year.ToString();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO number_sequences (document_type, branch_id, period_key, prefix, last_value)
            VALUES ('PRESCRIPTION', {branchId}, {periodKey}, 'RX-', 1)
            ON CONFLICT (document_type, branch_id, period_key)
            DO UPDATE SET last_value = number_sequences.last_value + 1
            """, cancellationToken);

        var sequence = await db.Database.SqlQuery<long>($"""
            SELECT last_value AS "Value"
            FROM number_sequences
            WHERE document_type = 'PRESCRIPTION' AND branch_id = {branchId} AND period_key = {periodKey}
            """).SingleAsync(cancellationToken);

        return $"RX-{CairoTime.Today.Year}-{sequence:D6}";
    }

    private async Task<PrescriptionDetail?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return null;
        }

        var branchId = requestContext.BranchId.Value;
        var header = await db.Database.SqlQuery<PrescriptionRow>($"""
            SELECT p.id AS "Id", p.prescription_number AS "PrescriptionNumber", p.customer_id AS "CustomerId",
                   c.full_name AS "CustomerName", p.patient_name AS "PatientName",
                   p.prescriber_name AS "PrescriberName", p.prescriber_license AS "PrescriberLicense",
                   p.issue_date AS "IssueDate", p.valid_until AS "ValidUntil", p.status AS "Status",
                   p.refills_allowed::int AS "RefillsAllowed", p.refills_used::int AS "RefillsUsed",
                   (SELECT count(*)::int FROM prescription_items pi WHERE pi.prescription_id = p.id) AS "ItemCount",
                   (SELECT count(*)::int FROM prescription_items pi
                    WHERE pi.prescription_id = p.id
                      AND pi.prescribed_quantity IS NOT NULL
                      AND pi.dispensed_quantity >= pi.prescribed_quantity) AS "ItemsComplete",
                   p.created_at AS "CreatedAt"
            FROM prescriptions p
            LEFT JOIN customers c ON c.id = p.customer_id
            WHERE p.id = {id} AND p.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        var items = await db.Database.SqlQuery<PrescriptionItemRow>($"""
            SELECT pi.id AS "Id", pi.medicine_id AS "MedicineId", m.sku AS "Sku", m.name_ar AS "NameAr",
                   m.name_en AS "NameEn", m.controlled_class AS "ControlledClass",
                   m.prescription_required AS "RequiresPrescription",
                   pi.prescribed_quantity AS "PrescribedQuantity", pi.dispensed_quantity AS "DispensedQuantity",
                   pi.instructions AS "Instructions", pi.dose AS "Dose", pi.frequency AS "Frequency",
                   pi.duration AS "Duration",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb
                             JOIN batches b ON b.id = sb.batch_id
                             WHERE b.medicine_id = m.id AND sb.branch_id = {branchId}), 0)::numeric AS "OnHand"
            FROM prescription_items pi
            JOIN medicines m ON m.id = pi.medicine_id
            WHERE pi.prescription_id = {id}
            ORDER BY m.name_en
            """).ToListAsync(cancellationToken);

        return new PrescriptionDetail(header, items);
    }

    private sealed record PricedItem(Guid MedicineId, decimal Quantity, string? Instructions, string? Dose,
        string? Frequency, string? Duration, bool IsControlled);

    private sealed record CartLine(Guid MedicineId, decimal Quantity, string NameEn);
}

public sealed record PrescriptionWriteRequest(Guid? CustomerId, string PatientName, string PrescriberName,
    string? PrescriberLicense, DateOnly? IssueDate, DateOnly? ValidUntil, int RefillsAllowed,
    IReadOnlyList<PrescriptionItemRequest> Items);

public sealed record PrescriptionItemRequest(Guid MedicineId, decimal PrescribedQuantity, string? Instructions,
    string? Dose, string? Frequency, string? Duration);

public sealed record DispenseRequest(Guid SaleId);

public sealed record PrescriptionValidateRequest(IReadOnlyList<PrescriptionCartLine> Lines);

public sealed record PrescriptionCartLine(Guid MedicineId, decimal Quantity);

public sealed record PrescriptionRow(Guid Id, string PrescriptionNumber, Guid? CustomerId, string? CustomerName,
    string PatientName, string PrescriberName, string? PrescriberLicense, DateOnly IssueDate, DateOnly ValidUntil,
    string Status, int RefillsAllowed, int RefillsUsed, int ItemCount, int ItemsComplete, DateTimeOffset CreatedAt);

public sealed record PrescriptionItemRow(Guid Id, Guid MedicineId, string Sku, string NameAr, string NameEn,
    string ControlledClass, bool RequiresPrescription, decimal? PrescribedQuantity, decimal DispensedQuantity,
    string? Instructions, string? Dose, string? Frequency, string? Duration, decimal OnHand);

public sealed record PrescriptionDetail(PrescriptionRow Header, IReadOnlyList<PrescriptionItemRow> Items);

public sealed record RegisterRow(Guid Id, long RegisterSeq, DateTimeOffset DispensedAt, string ControlledClass,
    decimal QuantityDispensed, string Sku, string MedicineNameAr, string MedicineNameEn, string BatchNumber,
    string PatientName, string PrescriberName, string? PrescriberLicense, string PharmacistName,
    string PrescriptionNumber, string InvoiceNumber, Guid SaleId, Guid PrescriptionId);

internal sealed record PrescriptionState(Guid Id, string Status, DateOnly ValidUntil, string PatientName,
    string PrescriberName, string? PrescriberLicense, int RefillsAllowed, int RefillsUsed);

internal sealed record PrescriptionItemState(Guid Id, Guid MedicineId, decimal? PrescribedQuantity, decimal DispensedQuantity);

internal sealed record SaleState(Guid Id, string InvoiceNumber);

internal sealed record SaleLineState(Guid Id, Guid MedicineId, decimal Quantity, string NameEn,
    string ControlledClass, Guid? BatchId);

internal sealed record DispensedState(int Remaining, int Total);

internal sealed record MedicineState(Guid Id, string NameEn, string ControlledClass);
