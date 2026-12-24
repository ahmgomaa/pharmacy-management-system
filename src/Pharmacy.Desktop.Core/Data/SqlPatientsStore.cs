using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The patient card, from the terminal's own tables: the people list, one person's card, and the note on it.
/// A patient is either a named customer or a prescription written for someone who never became one, and the
/// card is where a pharmacist reads what that person was given. All of it was a server read on a screen the
/// counter opens with a customer standing in front of it.
/// </summary>
public sealed class SqlPatientsStore(Func<PmsDbContext>? contextFactory, SessionContext session) : IPatientsStore
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// What the screen says when this terminal cannot reach its own database: what was tried, and what to do.
    /// </summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public async Task<ApiResult<IReadOnlyList<PatientSummaryDto>>> SearchAsync(string? query, int limit,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = contextFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch is signed in on this terminal";
            return Unreachable<IReadOnlyList<PatientSummaryDto>>();
        }

        if (session.UserId is not { } userId)
        {
            return ApiResult<IReadOnlyList<PatientSummaryDto>>.Fail(
                new ApiErrorBody("NOT_ALLOWED", "A signed-in user is required.", null), 401);
        }

        try
        {
            await using var database = contextFactory();

            if (!await InProcessPermissions.HasAsync(database, userId, "prescriptions.view", cancellationToken))
            {
                return ApiResult<IReadOnlyList<PatientSummaryDto>>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the prescriptions.view permission.", null), 403);
            }

            var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
            var take = Math.Clamp(limit, 1, 200);

            var rows = await database.Database.SqlQuery<PatientRow>($"""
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
                LIMIT {take}
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<PatientSummaryDto>>.Ok(rows
                .Select(row => new PatientSummaryDto(row.Key, row.Name, row.CustomerId, row.Phone, row.CustomerCode,
                    row.PrescriptionCount, row.LastPrescription, row.Note))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return Unreachable<IReadOnlyList<PatientSummaryDto>>();
        }
    }

    /// <summary>
    /// The note the pharmacy keeps by hand against a patient. The server's endpoint carried prescriptions.manage
    /// and refused a note longer than 2000 characters; both rules live here now, because in process nothing else
    /// carries them. A patient the card cannot find is refused rather than given a note nobody will read.
    /// </summary>
    public async Task<ApiResult<string>> SaveNoteAsync(string key, string? note, CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            UnavailableReason = "No database connection on this terminal.";
            return ApiResult<string>.Fail(new ApiErrorBody("NO_DATABASE", UnavailableReason, null), 503);
        }

        if (session.BranchId is not { } branchId)
        {
            return ApiResult<string>.Fail(
                new ApiErrorBody("NOT_ALLOWED", "A branch is required.", null), 401);
        }

        if (session.UserId is not { } userId)
        {
            return ApiResult<string>.Fail(
                new ApiErrorBody("NOT_ALLOWED", "A signed-in user is required.", null), 401);
        }

        if (note is { Length: > 2000 })
        {
            return ApiResult<string>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "The note is at most 2000 characters.", null), 400);
        }

        try
        {
            await using var database = contextFactory();

            if (!await InProcessPermissions.HasAsync(database, userId, "prescriptions.manage", cancellationToken))
            {
                return ApiResult<string>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the prescriptions.manage permission.", null), 403);
            }

            // The name is read here rather than through the card: the card is prescriptions.view's, and a
            // pharmacist allowed to write the note need not hold the card's read. The server resolved the name
            // the same way, from the key alone.
            var name = await database.Database.SqlQuery<string?>($"""
                SELECT coalesce(
                    (SELECT c.full_name FROM customers c WHERE 'customer:' || c.id::text = {key}),
                    (SELECT min(p.patient_name) FROM prescriptions p
                     WHERE p.branch_id = {branchId}
                       AND 'name:' || lower(trim(p.patient_name)) = {key})) AS "Value"
                """).FirstOrDefaultAsync(cancellationToken);

            if (string.IsNullOrWhiteSpace(name))
            {
                return ApiResult<string>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No patient matches this card.", null), 404);
            }
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO patient_notes (patient_key, patient_name, note, updated_by)
                VALUES ({key}, {name}, {note}, {userId})
                ON CONFLICT (patient_key) DO UPDATE
                SET note = EXCLUDED.note,
                    patient_name = EXCLUDED.patient_name,
                    row_version = patient_notes.row_version + 1,
                    updated_by = EXCLUDED.updated_by,
                    updated_at = NOW()
                """, cancellationToken);

            UnavailableReason = null;
            return ApiResult<string>.Ok(note ?? string.Empty, 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return ApiResult<string>.Fail(
                new ApiErrorBody("NOT_SAVED", "The note was not saved: " + UnavailableReason, null), 500);
        }
    }

    /// <summary>
    /// One patient's card: their details, the prescriptions written for them, what was dispensed against those
    /// prescriptions, and the controlled register entries. The same four reads the API makes, from the same
    /// tables, so a card cannot say one thing on this machine and another over HTTP.
    /// </summary>
    public async Task<ApiResult<PatientCardDto>> GetCardAsync(string key, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = contextFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch is signed in on this terminal";
            return Unreachable<PatientCardDto>();
        }

        if (session.UserId is not { } userId)
        {
            return ApiResult<PatientCardDto>.Fail(
                new ApiErrorBody("NOT_ALLOWED", "A signed-in user is required.", null), 401);
        }

        try
        {
            await using var database = contextFactory();

            if (!await InProcessPermissions.HasAsync(database, userId, "prescriptions.view", cancellationToken))
            {
                return ApiResult<PatientCardDto>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the prescriptions.view permission.", null), 403);
            }

            var customerId = ParseCustomerId(key);
            var name = key.StartsWith("name:", StringComparison.OrdinalIgnoreCase) ? key[5..].Trim() : null;
            if (customerId is null && string.IsNullOrWhiteSpace(name))
            {
                return ApiResult<PatientCardDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No patient matches this card.", null), 404);
            }

            var patient = await database.Database.SqlQuery<PatientCardRow>($"""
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
                """).FirstOrDefaultAsync(cancellationToken);

            if (patient is not { Name: not null })
            {
                return ApiResult<PatientCardDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No patient matches this card.", null), 404);
            }

            var prescriptions = await database.Database.SqlQuery<PatientCardPrescriptionRow>($"""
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

            var dispensed = await database.Database.SqlQuery<PatientCardDispensedRow>($"""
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

            var controlled = await database.Database.SqlQuery<PatientCardControlledRow>($"""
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

            UnavailableReason = null;
            return ApiResult<PatientCardDto>.Ok(new PatientCardDto(
                new PatientDetailDto(patient.Key, patient.Name, patient.CustomerId, patient.Phone, patient.CustomerCode,
                    patient.Address, patient.PrescriptionCount, patient.LastPrescription, patient.Note),
                prescriptions.Select(row => new PatientPrescriptionDto(row.Id, row.PrescriptionNumber, row.IssueDate,
                    row.ValidUntil, row.Status, row.PrescriberName, row.PrescriberLicense, row.RefillsAllowed,
                    row.RefillsUsed, row.ItemCount)).ToList(),
                dispensed.Select(row => new PatientDispensedDto(row.SaleId, row.InvoiceNumber, row.SaleDate,
                    row.PrescriptionNumber, row.Sku, row.NameAr, row.NameEn, row.Quantity, row.LineTotal,
                    row.PrescriberName)).ToList(),
                controlled.Select(row => new PatientControlledDto(row.Id, row.RegisterSeq, row.DispensedAt,
                    row.ControlledClass, row.QuantityDispensed, row.NameAr, row.NameEn, row.BatchNumber,
                    row.PrescriptionNumber, row.PharmacistName)).ToList()), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return Unreachable<PatientCardDto>();
        }
    }

    private static Guid? ParseCustomerId(string key) =>
        key.StartsWith("customer:", StringComparison.OrdinalIgnoreCase)
        && Guid.TryParse(key[9..], out var id)
            ? id
            : null;

    private sealed record PatientRow(string Key, string Name, Guid? CustomerId, string? Phone, string? CustomerCode,
        int PrescriptionCount, DateOnly? LastPrescription, string? Note);

    private sealed record PatientCardRow(string Key, string? Name, Guid? CustomerId, string? Phone, string? CustomerCode,
        string? Address, int PrescriptionCount, DateOnly? LastPrescription, string? Note);

    private sealed record PatientCardPrescriptionRow(Guid Id, string PrescriptionNumber, DateOnly IssueDate,
        DateOnly ValidUntil, string Status, string PrescriberName, string? PrescriberLicense, int RefillsAllowed,
        int RefillsUsed, int ItemCount);

    private sealed record PatientCardDispensedRow(Guid SaleId, string InvoiceNumber, DateTimeOffset SaleDate,
        string PrescriptionNumber, string Sku, string NameAr, string NameEn, decimal Quantity, decimal LineTotal,
        string PrescriberName);

    private sealed record PatientCardControlledRow(Guid Id, long RegisterSeq, DateTimeOffset DispensedAt,
        string ControlledClass, decimal QuantityDispensed, string NameAr, string NameEn, string BatchNumber,
        string PrescriptionNumber, string PharmacistName);
}
