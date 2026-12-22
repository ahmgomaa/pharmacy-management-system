using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// The patient card: everything the pharmacy holds about one person in one read - their details, the
/// prescriptions written for them, what was actually dispensed against those prescriptions, the controlled
/// register entries that came out of them, and the note the pharmacy keeps by hand. Everything is derived
/// from the prescriptions and the sales; only the note is written from here.
/// </summary>
[ApiController]
[Authorize]
public sealed class PatientsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/patients")]
    [RequirePermission("prescriptions.view")]
    public async Task<IActionResult> Search([FromQuery] string? q = null, [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        limit = Math.Clamp(limit, 1, 200);
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<PatientSearchRow>($"""
            WITH people AS (
                SELECT 'customer:' || c.id::text AS "Key", c.full_name AS "Name", c.id AS "CustomerId",
                       c.phone AS "Phone", c.customer_code AS "CustomerCode"
                FROM customers c
                WHERE c.deleted_at IS NULL
                UNION ALL
                SELECT 'name:' || lower(trim(p.patient_name)) AS "Key", min(p.patient_name) AS "Name",
                       NULL::uuid AS "CustomerId", NULL::varchar AS "Phone", NULL::varchar AS "CustomerCode"
                FROM prescriptions p
                WHERE p.branch_id = {branchId} AND p.customer_id IS NULL
                GROUP BY lower(trim(p.patient_name))
            )
            SELECT people."Key", people."Name", people."CustomerId", people."Phone", people."CustomerCode",
                   (SELECT count(*)::int FROM prescriptions p
                    WHERE p.branch_id = {branchId}
                      AND ((people."CustomerId" IS NOT NULL AND p.customer_id = people."CustomerId")
                           OR (people."CustomerId" IS NULL AND lower(trim(p.patient_name)) = lower(trim(people."Name"))))) AS "PrescriptionCount",
                   (SELECT max(p.issue_date) FROM prescriptions p
                    WHERE p.branch_id = {branchId}
                      AND ((people."CustomerId" IS NOT NULL AND p.customer_id = people."CustomerId")
                           OR (people."CustomerId" IS NULL AND lower(trim(p.patient_name)) = lower(trim(people."Name"))))) AS "LastPrescription",
                   (SELECT n.note FROM patient_notes n WHERE n.patient_key = people."Key") AS "Note"
            FROM people
            WHERE CAST({term} AS text) IS NULL
               OR people."Name" ILIKE '%' || CAST({term} AS text) || '%'
               OR people."Phone" ILIKE '%' || CAST({term} AS text) || '%'
               OR people."CustomerCode" ILIKE '%' || CAST({term} AS text) || '%'
            ORDER BY "LastPrescription" DESC NULLS LAST, people."Name"
            LIMIT {limit}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, totalCount = items.Count });
    }

    [HttpGet("/patients/{key}")]
    [RequirePermission("prescriptions.view")]
    public async Task<IActionResult> Get(string key, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var patient = await LoadPatientAsync(key, branchId, cancellationToken);
        if (patient is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No patient matches this card.");
        }

        var customerId = ParseCustomerId(key);
        var name = key.StartsWith("name:", StringComparison.OrdinalIgnoreCase) ? key[5..].Trim() : null;

        var prescriptions = await db.Database.SqlQuery<PatientPrescriptionRow>($"""
            SELECT p.id AS "Id", p.prescription_number AS "PrescriptionNumber", p.issue_date AS "IssueDate",
                   p.valid_until AS "ValidUntil", p.status AS "Status", p.prescriber_name AS "PrescriberName",
                   p.prescriber_license AS "PrescriberLicense", p.refills_allowed::int AS "RefillsAllowed",
                   p.refills_used::int AS "RefillsUsed",
                   (SELECT count(*)::int FROM prescription_items pi WHERE pi.prescription_id = p.id) AS "ItemCount"
            FROM prescriptions p
            WHERE p.branch_id = {branchId} AND (({customerId}::uuid IS NOT NULL AND p.customer_id = {customerId})
                           OR ({customerId}::uuid IS NULL AND lower(trim(p.patient_name)) = {name}))
            ORDER BY p.issue_date DESC
            """).ToListAsync(cancellationToken);

        var dispensed = await db.Database.SqlQuery<PatientDispensedRow>($"""
            SELECT s.id AS "SaleId", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                   p.prescription_number AS "PrescriptionNumber", m.sku AS "Sku", m.name_ar AS "NameAr",
                   m.name_en AS "NameEn", si.quantity AS "Quantity", si.line_total AS "LineTotal",
                   p.prescriber_name AS "PrescriberName"
            FROM sale_prescriptions sp
            JOIN sales s ON s.id = sp.sale_id
            JOIN sale_items si ON si.sale_id = s.id
            JOIN medicines m ON m.id = si.medicine_id
            JOIN prescriptions p ON p.id = sp.prescription_id
            WHERE p.branch_id = {branchId} AND (({customerId}::uuid IS NOT NULL AND p.customer_id = {customerId})
                           OR ({customerId}::uuid IS NULL AND lower(trim(p.patient_name)) = {name}))
            ORDER BY s.sale_date DESC
            """).ToListAsync(cancellationToken);

        var controlled = await db.Database.SqlQuery<PatientControlledRow>($"""
            SELECT e.id AS "Id", e.register_seq AS "RegisterSeq", e.dispensed_at AS "DispensedAt",
                   e.controlled_class AS "ControlledClass", e.quantity_dispensed AS "QuantityDispensed",
                   m.name_ar AS "NameAr", m.name_en AS "NameEn", b.batch_number AS "BatchNumber",
                   p.prescription_number AS "PrescriptionNumber", u.full_name AS "PharmacistName"
            FROM controlled_register_entries e
            JOIN medicines m ON m.id = e.medicine_id
            JOIN batches b ON b.id = e.batch_id
            JOIN prescriptions p ON p.id = e.prescription_id
            JOIN users u ON u.id = e.pharmacist_id
            WHERE e.branch_id = {branchId} AND (({customerId}::uuid IS NOT NULL AND p.customer_id = {customerId})
                           OR ({customerId}::uuid IS NULL AND lower(trim(p.patient_name)) = {name}))
            ORDER BY e.dispensed_at DESC
            """).ToListAsync(cancellationToken);

        return Ok(new { patient, prescriptions, dispensed, controlled });
    }

    [HttpPut("/patients/{key}/note")]
    [RequirePermission("prescriptions.manage")]
    public async Task<IActionResult> SaveNote(string key, [FromBody] PatientNoteRequest request,
        CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var patient = await LoadPatientAsync(key, requestContext.BranchId.Value, cancellationToken);
        if (patient is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No patient matches this card.");
        }

        if (request.Note is { Length: > 2000 })
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "The note is at most 2000 characters.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO patient_notes (patient_key, patient_name, note, updated_by)
            VALUES ({key}, {patient.Name}, {request.Note}, {requestContext.UserId})
            ON CONFLICT (patient_key) DO UPDATE
            SET note = EXCLUDED.note,
                patient_name = EXCLUDED.patient_name,
                row_version = patient_notes.row_version + 1,
                updated_by = EXCLUDED.updated_by,
                updated_at = NOW()
            """, cancellationToken);

        return Ok(new { patientKey = key, note = request.Note });
    }

    private async Task<PatientRow?> LoadPatientAsync(string key, Guid branchId, CancellationToken cancellationToken)
    {
        var customerId = ParseCustomerId(key);
        var name = key.StartsWith("name:", StringComparison.OrdinalIgnoreCase) ? key[5..].Trim() : null;

        if (customerId is null && string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return await db.Database.SqlQuery<PatientRow>($"""
            SELECT {key}::text AS "Key",
                   coalesce((SELECT c.full_name FROM customers c WHERE c.id = {customerId}),
                            (SELECT min(p.patient_name) FROM prescriptions p
                             WHERE p.branch_id = {branchId} AND lower(trim(p.patient_name)) = {name})) AS "Name",
                   {customerId}::uuid AS "CustomerId",
                   (SELECT c.phone FROM customers c WHERE c.id = {customerId}) AS "Phone",
                   (SELECT c.customer_code FROM customers c WHERE c.id = {customerId}) AS "CustomerCode",
                   (SELECT c.address FROM customers c WHERE c.id = {customerId}) AS "Address",
                   (SELECT count(*)::int FROM prescriptions p
                    WHERE p.branch_id = {branchId}
                      AND (({customerId}::uuid IS NOT NULL AND p.customer_id = {customerId})
                           OR ({customerId}::uuid IS NULL AND lower(trim(p.patient_name)) = {name}))) AS "PrescriptionCount",
                   (SELECT max(p.issue_date) FROM prescriptions p
                    WHERE p.branch_id = {branchId}
                      AND (({customerId}::uuid IS NOT NULL AND p.customer_id = {customerId})
                           OR ({customerId}::uuid IS NULL AND lower(trim(p.patient_name)) = {name}))) AS "LastPrescription",
                   (SELECT n.note FROM patient_notes n WHERE n.patient_key = {key}) AS "Note"
            """).FirstOrDefaultAsync(cancellationToken) is { Name: not null } row
            ? row
            : null;
    }

    private static Guid? ParseCustomerId(string key) =>
        key.StartsWith("customer:", StringComparison.OrdinalIgnoreCase)
        && Guid.TryParse(key[9..], out var id)
            ? id
            : null;
}

public sealed record PatientNoteRequest(string? Note);

public sealed record PatientSearchRow(string Key, string Name, Guid? CustomerId, string? Phone, string? CustomerCode,
    int PrescriptionCount, DateOnly? LastPrescription, string? Note);

public sealed record PatientRow(string Key, string? Name, Guid? CustomerId, string? Phone, string? CustomerCode,
    string? Address, int PrescriptionCount, DateOnly? LastPrescription, string? Note);

public sealed record PatientPrescriptionRow(Guid Id, string PrescriptionNumber, DateOnly IssueDate, DateOnly ValidUntil,
    string Status, string PrescriberName, string? PrescriberLicense, int RefillsAllowed, int RefillsUsed, int ItemCount);

public sealed record PatientDispensedRow(Guid SaleId, string InvoiceNumber, DateTimeOffset SaleDate,
    string PrescriptionNumber, string Sku, string NameAr, string NameEn, decimal Quantity, decimal LineTotal,
    string PrescriberName);

public sealed record PatientControlledRow(Guid Id, long RegisterSeq, DateTimeOffset DispensedAt, string ControlledClass,
    decimal QuantityDispensed, string NameAr, string NameEn, string BatchNumber, string PrescriptionNumber,
    string PharmacistName);
