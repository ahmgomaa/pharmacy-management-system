using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The prescriptions the terminal can see without a server. A pharmacy that cannot find a prescription at the
/// counter is not a pharmacy, so the search and the list read the terminal's own database; the server is only
/// the fallback for a copy that still points at one.
/// </summary>
public sealed class PrescriptionGateway(IApiClient apiClient, Func<PmsDbContext>? contextFactory, SessionContext session)
{
    public string? UnavailableReason { get; private set; }

    public async Task<ApiResult<IReadOnlyList<PrescriptionDto>>> SearchAsync(string? term, string? status,
        int limit, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = contextFactory is null
                ? "No database connection on this terminal."
                : "No branch on this session.";
            return await apiClient.GetPrescriptionsAsync(term, status, cancellationToken);
        }

        try
        {
            var wanted = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
            var wantedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();

            var rows = await db(contextFactory).Database.SqlQuery<PrescriptionRow>($"""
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
                  AND (CAST({wanted} AS text) IS NULL
                       OR p.prescription_number ILIKE '%' || CAST({wanted} AS text) || '%'
                       OR p.patient_name ILIKE '%' || CAST({wanted} AS text) || '%'
                       OR p.prescriber_name ILIKE '%' || CAST({wanted} AS text) || '%'
                       OR c.full_name ILIKE '%' || CAST({wanted} AS text) || '%')
                  AND (CAST({wantedStatus} AS text) IS NULL OR p.status = CAST({wantedStatus} AS text))
                ORDER BY p.created_at DESC
                LIMIT {Math.Clamp(limit, 1, 200)}
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<PrescriptionDto>>.Ok(
                rows.Select(row => new PrescriptionDto(row.Id, row.PrescriptionNumber, row.CustomerId,
                    row.CustomerName, row.PatientName, row.PrescriberName, row.PrescriberLicense, row.IssueDate,
                    row.ValidUntil, row.Status, row.RefillsAllowed, row.RefillsUsed, row.ItemCount, row.ItemsComplete,
                    row.CreatedAt)).ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.Message;
            return await apiClient.GetPrescriptionsAsync(term, status, cancellationToken);
        }
    }

    /// <summary>
    /// One prescription and its items, from the terminal's own copy. The pane under the list used to be a server
    /// read, so on an installed machine it was empty while the prescription and its lines sat in the database.
    /// </summary>
    public async Task<ApiResult<PrescriptionDetailDto>> GetDetailAsync(Guid prescriptionId,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = "No database connection on this terminal.";
            return await apiClient.GetPrescriptionAsync(prescriptionId, cancellationToken);
        }

        try
        {
            await using var database = contextFactory();

            var header = await database.Database.SqlQuery<PrescriptionRow>($"""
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
                WHERE p.id = {prescriptionId} AND p.branch_id = {branchId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (header is null)
            {
                return ApiResult<PrescriptionDetailDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No prescription exists with this identifier for this branch.", null),
                    404);
            }

            var items = await database.Database.SqlQuery<PrescriptionItemRow>($"""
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
                WHERE pi.prescription_id = {prescriptionId}
                ORDER BY m.name_en
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            var dto = new PrescriptionDto(header.Id, header.PrescriptionNumber, header.CustomerId,
                header.CustomerName, header.PatientName, header.PrescriberName, header.PrescriberLicense,
                header.IssueDate, header.ValidUntil, header.Status, header.RefillsAllowed, header.RefillsUsed,
                header.ItemCount, header.ItemsComplete, header.CreatedAt);
            return ApiResult<PrescriptionDetailDto>.Ok(new PrescriptionDetailDto(dto,
                items.Select(item => new PrescriptionItemDto(item.Id, item.MedicineId, item.Sku, item.NameAr,
                    item.NameEn, item.ControlledClass, item.RequiresPrescription, item.PrescribedQuantity,
                    item.DispensedQuantity, item.Instructions, item.Dose, item.Frequency, item.Duration,
                    item.OnHand)).ToList()), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.Message;
            return await apiClient.GetPrescriptionAsync(prescriptionId, cancellationToken);
        }
    }

    /// <summary>
    /// The pre-check the till runs before it takes the money: the prescription may be dispensed at all, and the
    /// cart fits what it prescribes. It applies the same rules as the server, from the same file, so a till and
    /// a server cannot disagree about whether a customer may take the medicine.
    /// </summary>
    public async Task<ApiResult<PrescriptionCheckDto>> ValidateAsync(Guid prescriptionId,
        IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = "No database connection on this terminal.";
            return await apiClient.ValidatePrescriptionAsync(prescriptionId, lines, cancellationToken);
        }

        if (lines.Count == 0)
        {
            return ApiResult<PrescriptionCheckDto>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "There is nothing to check.", null), 400);
        }

        if (lines.Any(line => line.Quantity <= 0m))
        {
            return ApiResult<PrescriptionCheckDto>.Fail(
                new ApiErrorBody("INVALID_REQUEST", "Every line needs a quantity above zero.", null), 400);
        }

        await using var database = contextFactory();

        var state = await database.Database.SqlQuery<PrescriptionStateRow>($"""
            SELECT p.id AS "Id", p.status AS "Status", p.valid_until AS "ValidUntil",
                   p.patient_name AS "PatientName", p.refills_allowed::int AS "RefillsAllowed",
                   p.refills_used::int AS "RefillsUsed"
            FROM prescriptions p
            WHERE p.id = {prescriptionId} AND p.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (state is null)
        {
            return ApiResult<PrescriptionCheckDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "No prescription exists with this identifier for this branch.", null), 404);
        }

        var refusal = Pharmacy.Domain.Rules.PrescriptionRules.CheckState(state.Status, state.ValidUntil,
            state.RefillsUsed, state.RefillsAllowed, Pharmacy.Domain.Rules.CairoTime.Today);
        if (refusal is not null)
        {
            return ApiResult<PrescriptionCheckDto>.Fail(new ApiErrorBody(refusal.Code, refusal.Detail, null), 409);
        }

        var items = (await database.Database.SqlQuery<PrescriptionLineRow>($"""
            SELECT pi.medicine_id AS "MedicineId", pi.prescribed_quantity AS "PrescribedQuantity",
                   pi.dispensed_quantity AS "DispensedQuantity"
            FROM prescription_items pi
            WHERE pi.prescription_id = {prescriptionId}
            """).ToListAsync(cancellationToken))
            .Select(row => new Pharmacy.Domain.Rules.PrescriptionItem(row.MedicineId, row.PrescribedQuantity,
                row.DispensedQuantity))
            .ToList();

        var cartRefusal = Pharmacy.Domain.Rules.PrescriptionRules.CheckCart(items,
            lines.Select(line => new Pharmacy.Domain.Rules.PrescriptionCartLine(line.MedicineId, line.Quantity)).ToList());
        if (cartRefusal is not null)
        {
            return ApiResult<PrescriptionCheckDto>.Fail(new ApiErrorBody(cartRefusal.Code, cartRefusal.Detail, null), 409);
        }

        return ApiResult<PrescriptionCheckDto>.Ok(
            new PrescriptionCheckDto(true, state.Id, state.PatientName, state.Status), 200);
    }

    /// <summary>
    /// Dispensing against the receipt the sale was posted on: the link, the quantities, the controlled register
    /// and the refill counters, from the same repository the server calls. The permission the controller carried
    /// is asked of the roles table here, because the write is the only place that can refuse it.
    /// </summary>
    public async Task<ApiResult<PrescriptionDetailDto>> DispenseAsync(Guid prescriptionId, Guid saleId,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            UnavailableReason = "No database connection on this terminal.";
            return await apiClient.DispensePrescriptionAsync(prescriptionId, saleId, cancellationToken);
        }

        await using var database = contextFactory();

        if (!await InProcessPermissions.HasAsync(database, userId, InProcessPermissions.PrescriptionsValidate,
                cancellationToken))
        {
            return ApiResult<PrescriptionDetailDto>.Fail(
                new ApiErrorBody("FORBIDDEN", "Dispensing a prescription needs the prescriptions.validate permission.",
                    null), 403);
        }

        var dispensed = await new EfPrescriptionDispenseRepository(database)
            .DispenseAsync(prescriptionId, saleId, branchId, userId, cancellationToken);

        if (!dispensed.Success)
        {
            return ApiResult<PrescriptionDetailDto>.Fail(
                new ApiErrorBody(dispensed.ErrorCode, dispensed.ErrorMessage, null), dispensed.StatusCode);
        }

        var rows = await SearchAsync(null, null, 200, cancellationToken);
        var detail = rows.Value?.FirstOrDefault(row => row.Id == prescriptionId);
        return detail is null
            ? ApiResult<PrescriptionDetailDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "The prescription was dispensed and could not be read back.", null), 500)
            : ApiResult<PrescriptionDetailDto>.Ok(new PrescriptionDetailDto(detail, []), 200);
    }

    /// <summary>
    /// The controlled register: every controlled unit dispensed, with its patient, prescriber, batch and the
    /// pharmacist who released it. The screen that chases it is a legal record, and it was a server read.
    /// </summary>
    public async Task<ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>> GetRegisterAsync(string? query,
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = "No database connection on this terminal.";
            return await apiClient.GetControlledRegisterAsync(query, from, to, cancellationToken);
        }

        if (session.UserId is not { } userId)
        {
            return ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>.Fail(
                new ApiErrorBody("NOT_ALLOWED", "A signed-in user is required.", null), 401);
        }

        try
        {
            await using var database = contextFactory();

            if (!await InProcessPermissions.HasAsync(database, userId, "clinical.view_controlled", cancellationToken))
            {
                return ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the clinical.view_controlled permission.", null), 403);
            }

            var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();

            var rows = await database.Database.SqlQuery<RegisterRow>($"""
                SELECT e.id AS "Id", e.register_seq AS "RegisterSeq", e.dispensed_at AS "DispensedAt",
                       e.controlled_class AS "ControlledClass", e.quantity_dispensed AS "QuantityDispensed",
                       m.sku AS "Sku", m.name_ar AS "MedicineNameAr", m.name_en AS "MedicineNameEn",
                       b.batch_number AS "BatchNumber", e.patient_name AS "PatientName",
                       e.prescriber_name AS "PrescriberName", e.prescriber_license AS "PrescriberLicense",
                       u.full_name AS "PharmacistName", p.prescription_number AS "PrescriptionNumber",
                       s.invoice_number AS "InvoiceNumber"
                FROM controlled_register_entries e
                JOIN medicines m ON m.id = e.medicine_id
                JOIN batches b ON b.id = e.batch_id
                JOIN users u ON u.id = e.pharmacist_id
                JOIN prescriptions p ON p.id = e.prescription_id
                JOIN sales s ON s.id = e.sale_id
                WHERE e.branch_id = {branchId}
                  AND (CAST({from} AS date) IS NULL
                       OR (e.dispensed_at AT TIME ZONE 'Africa/Cairo')::date >= CAST({from} AS date))
                  AND (CAST({to} AS date) IS NULL
                       OR (e.dispensed_at AT TIME ZONE 'Africa/Cairo')::date <= CAST({to} AS date))
                  AND (CAST({term} AS text) IS NULL
                       OR m.name_en ILIKE '%' || CAST({term} AS text) || '%'
                       OR m.name_ar ILIKE '%' || CAST({term} AS text) || '%'
                       OR m.sku ILIKE '%' || CAST({term} AS text) || '%'
                       OR e.patient_name ILIKE '%' || CAST({term} AS text) || '%'
                       OR p.prescription_number ILIKE '%' || CAST({term} AS text) || '%'
                       OR s.invoice_number ILIKE '%' || CAST({term} AS text) || '%')
                ORDER BY e.dispensed_at DESC, e.register_seq DESC
                LIMIT 200
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>.Ok(rows
                .Select(row => new ControlledRegisterEntryDto(row.Id, row.RegisterSeq, row.DispensedAt,
                    row.ControlledClass, row.QuantityDispensed, row.Sku, row.MedicineNameAr, row.MedicineNameEn,
                    row.BatchNumber, row.PatientName, row.PrescriberName, row.PrescriberLicense, row.PharmacistName,
                    row.PrescriptionNumber, row.InvoiceNumber))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            // The controlled register is the record the law asks for, and it is this terminal's. Answering it
            // from a server copy when the local read failed is how a register comes back empty, or from
            // another shop's database, while the screen looks like it worked.
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>.Fail(
                new ApiErrorBody("READ_FAILED",
                    Unavailable.Sentence(UnavailableReason)
                    ?? "The controlled register could not be read.", null), 503);
        }
    }

    /// <summary>
    /// Writing a prescription, in the terminal's own tables. A pharmacist on an installed machine could read a
    /// prescription and could not enter one: the dialog posted to a server that is not there. The rules are the
    /// server's own - a patient and a prescriber, at least one item, a refill count in range, a licence for any
    /// controlled medicine, and a number from the branch's own sequence.
    /// </summary>
    public async Task<ApiResult<PrescriptionDetailDto>> CreateAsync(PrescriptionWrite write,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = "No database connection on this terminal.";
            return AsDetail(await apiClient.CreatePrescriptionAsync(write, cancellationToken));
        }

        if (session.UserId is not { } userId)
        {
            return ApiResult<PrescriptionDetailDto>.Fail(
                new ApiErrorBody("NOT_ALLOWED", "A signed-in user is required.", null), 401);
        }

        if (string.IsNullOrWhiteSpace(write.PatientName))
        {
            return Refuse("A prescription needs a patient name.");
        }

        if (string.IsNullOrWhiteSpace(write.PrescriberName))
        {
            return Refuse("A prescription needs the prescriber's name.");
        }

        if (write.Items.Count == 0)
        {
            return Refuse("A prescription needs at least one item.");
        }

        if (write.RefillsAllowed is < 0 or > 99)
        {
            return Refuse("The refill count has to be between 0 and 99.");
        }

        if (write.Items.Any(item => item.PrescribedQuantity <= 0))
        {
            return Refuse("Every item needs a prescribed quantity above zero.");
        }

        var licence = string.IsNullOrWhiteSpace(write.PrescriberLicense) ? null : write.PrescriberLicense.Trim();
        if (licence is { Length: > 80 })
        {
            return Refuse("The prescriber's licence number is longer than 80 characters.");
        }

        var issueDate = write.IssueDate;
        var validUntil = write.ValidUntil;
        if (validUntil < issueDate)
        {
            return Refuse("A prescription cannot expire before it is issued.");
        }

        var committed = false;
        try
        {
            await using var database = contextFactory();

            if (!await InProcessPermissions.HasAsync(database, userId, "prescriptions.manage", cancellationToken))
            {
                return ApiResult<PrescriptionDetailDto>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the prescriptions.manage permission.", null), 403);
            }

            var medicineIds = write.Items.Select(item => item.MedicineId).ToList();
            var controlled = await database.Database.SqlQuery<ControlledRow>($"""
                SELECT m.id AS "Id", m.controlled_class AS "ControlledClass"
                FROM medicines m
                WHERE m.id = ANY({medicineIds}) AND m.is_active
                """).ToListAsync(cancellationToken);

            if (controlled.Count != medicineIds.Distinct().Count())
            {
                return ApiResult<PrescriptionDetailDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "An item points at a medicine that does not exist or is not active.",
                        null), 404);
            }

            // The register records the licence, so a controlled medicine cannot be prescribed without one.
            if (licence is null && controlled.Any(row =>
                    !string.Equals(row.ControlledClass, "NONE", StringComparison.OrdinalIgnoreCase)))
            {
                return Refuse("A prescription that carries a controlled medicine needs the prescriber's licence number.");
            }

            var prescriptionId = Guid.NewGuid();
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            var periodKey = Pharmacy.Domain.Rules.CairoTime.Today.Year.ToString();
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO number_sequences (document_type, branch_id, period_key, prefix, last_value)
                VALUES ('PRESCRIPTION', {branchId}, {periodKey}, 'RX-', 1)
                ON CONFLICT (document_type, branch_id, period_key)
                DO UPDATE SET last_value = number_sequences.last_value + 1
                """, cancellationToken);

            var sequence = await database.Database.SqlQuery<long>($"""
                SELECT last_value AS "Value" FROM number_sequences
                WHERE document_type = 'PRESCRIPTION' AND branch_id = {branchId} AND period_key = {periodKey}
                """).SingleAsync(cancellationToken);
            var number = $"RX-{periodKey}-{sequence:D6}";

            // The sequence can lag behind the table - a restored backup or a seeded database carries prescriptions
            // whose numbers were never counted - and then the first prescription of the year collides with one
            // already there. Taking the next free number, and moving the sequence past it, is the whole fix; a
            // duplicate key here used to reach the pharmacist as "it may already be saved".
            while (await database.Database.SqlQuery<int>($"""
                       SELECT count(*)::int AS "Value" FROM prescriptions WHERE prescription_number = {number}
                       """).SingleAsync(cancellationToken) > 0)
            {
                sequence++;
                number = $"RX-{periodKey}-{sequence:D6}";
                await database.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE number_sequences SET last_value = {sequence}
                    WHERE document_type = 'PRESCRIPTION' AND branch_id = {branchId} AND period_key = {periodKey}
                    """, cancellationToken);
            }

            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO prescriptions (id, prescription_number, branch_id, customer_id, patient_name,
                                           prescriber_name, prescriber_license, issue_date, valid_until,
                                           refills_allowed, refills_used, status)
                VALUES ({prescriptionId}, {number}, {branchId}, {write.CustomerId}, {write.PatientName.Trim()},
                        {write.PrescriberName.Trim()}, {licence}, {issueDate}, {validUntil},
                        {(short)write.RefillsAllowed}, 0, 'PENDING')
                """, cancellationToken);

            foreach (var item in write.Items)
            {
                await database.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO prescription_items (id, prescription_id, medicine_id, prescribed_quantity,
                                                    dispensed_quantity, instructions, dose, frequency, duration)
                    VALUES ({Guid.NewGuid()}, {prescriptionId}, {item.MedicineId}, {item.PrescribedQuantity}, 0,
                            {item.Instructions}, {item.Dose}, {item.Frequency}, {item.Duration})
                    """, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            committed = true;

            var detail = await GetDetailAsync(prescriptionId, cancellationToken);
            if (!detail.IsSuccess)
            {
                return ApiResult<PrescriptionDetailDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "The prescription was written and could not be read back.", null), 500);
            }

            UnavailableReason = null;
            return detail;
        }
        catch (Exception exception)
        {
            // The boundary is the commit, not the try. A throw before it means nothing was written, and saying
            // "it may already be saved" sends the pharmacist looking for a prescription that does not exist or
            // entering it twice. After it, the write may have landed, and then unknown is the honest answer.
            var reason = exception.GetBaseException().Message;
            UnavailableReason = "the database did not answer: " + reason;
            return committed
                ? ApiResult<PrescriptionDetailDto>.Fail(
                    new ApiErrorBody("OUTCOME_UNKNOWN",
                        "The prescription may already be saved: the write reached the terminal's own database and "
                        + "the answer was lost. Check the patient's prescriptions before saving it again.", null), 500)
                : ApiResult<PrescriptionDetailDto>.Fail(
                    new ApiErrorBody("NOT_SAVED",
                        "The prescription was not saved. The terminal's database refused the write: " + reason,
                        null), 500);
        }
    }

    /// <summary>The server answers a write with the header alone; the dialog reads the detail shape.</summary>
    private static ApiResult<PrescriptionDetailDto> AsDetail(ApiResult<PrescriptionDto> result) =>
        result.IsSuccess && result.Value is { } written
            ? ApiResult<PrescriptionDetailDto>.Ok(new PrescriptionDetailDto(written, []), result.StatusCode)
            : ApiResult<PrescriptionDetailDto>.Fail(result.Error!, result.StatusCode);

    private static ApiResult<PrescriptionDetailDto> Refuse(string detail) =>
        ApiResult<PrescriptionDetailDto>.Fail(new ApiErrorBody("INVALID_REQUEST", detail, null), 400);

    private static PmsDbContext db(Func<PmsDbContext> factory) => factory();

    private sealed record ControlledRow(Guid Id, string ControlledClass);

    private sealed record RegisterRow(Guid Id, long RegisterSeq, DateTimeOffset DispensedAt, string ControlledClass,
        decimal QuantityDispensed, string Sku, string MedicineNameAr, string MedicineNameEn, string BatchNumber,
        string PatientName, string PrescriberName, string? PrescriberLicense, string PharmacistName,
        string PrescriptionNumber, string InvoiceNumber);

    private sealed record PrescriptionLineRow(Guid MedicineId, decimal? PrescribedQuantity, decimal DispensedQuantity);

    private sealed record PrescriptionStateRow(Guid Id, string Status, DateOnly ValidUntil, string PatientName,
        int RefillsAllowed, int RefillsUsed);

    private sealed record PrescriptionItemRow(Guid Id, Guid MedicineId, string Sku, string NameAr, string NameEn,
        string ControlledClass, bool RequiresPrescription, decimal? PrescribedQuantity, decimal DispensedQuantity,
        string? Instructions, string? Dose, string? Frequency, string? Duration, decimal OnHand);

    private sealed record PrescriptionRow(Guid Id, string PrescriptionNumber, Guid? CustomerId, string? CustomerName,
        string PatientName, string PrescriberName, string? PrescriberLicense, DateOnly IssueDate, DateOnly ValidUntil,
        string Status, int RefillsAllowed, int RefillsUsed, int ItemCount, int ItemsComplete, DateTimeOffset CreatedAt);
}
