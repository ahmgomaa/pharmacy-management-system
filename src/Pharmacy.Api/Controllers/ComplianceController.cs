using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// The Egyptian compliance queues: the e-invoice and e-receipt documents that go to the Tax Authority,
/// the EDA DataMatrix reporting events, and the settings both depend on.
/// A retry puts the document back to PENDING and queues it again in the integration outbox, so the
/// sender reads one queue and the screen never reports a state the sender cannot see.
/// </summary>
[ApiController]
[Authorize]
public sealed class ComplianceController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    private const string TaxpayerKey = "eta.taxpayer_registration";
    private const string EnvironmentKey = "eta.environment";
    private const string TestEnvironment = "TEST";

    [HttpGet("/tax-documents")]
    [RequirePermission("finance.view")]
    public async Task<IActionResult> TaxDocuments([FromQuery] string? q = null, [FromQuery] string? status = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var wanted = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<TaxDocumentRow>($"""
            SELECT t.id AS "Id", t.document_type AS "DocumentType", t.internal_reference_id AS "InternalReferenceId",
                   t.external_uuid AS "ExternalUuid", t.status AS "Status", t.error_message AS "ErrorMessage",
                   t.submitted_at AS "SubmittedAt", t.last_updated AS "LastUpdated",
                   s.invoice_number AS "InvoiceNumber", s.total_amount AS "TotalAmount",
                   c.full_name AS "CustomerName"
            FROM tax_document_submissions t
            LEFT JOIN sales s ON s.id = t.internal_reference_id
            LEFT JOIN customers c ON c.id = s.customer_id
            WHERE t.branch_id = {branchId}
              AND (CAST({term} AS text) IS NULL
                   OR t.external_uuid ILIKE '%' || CAST({term} AS text) || '%'
                   OR t.error_message ILIKE '%' || CAST({term} AS text) || '%'
                   OR s.invoice_number ILIKE '%' || CAST({term} AS text) || '%')
              AND (CAST({wanted} AS text) IS NULL OR t.status = CAST({wanted} AS text))
            ORDER BY t.last_updated DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count });
    }

    [HttpPost("/tax-documents/{id:guid}/retry")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> RetryTaxDocument(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var document = await db.Database.SqlQuery<TaxDocumentState>($"""
            SELECT t.id AS "Id", t.status AS "Status", t.submission_payload AS "SubmissionPayload"
            FROM tax_document_submissions t
            WHERE t.id = {id} AND t.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (document is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND",
                "No tax document exists with this identifier for this branch.");
        }

        if (document.Status == "PENDING")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ALREADY_PENDING", "The document is already queued.");
        }

        if (document.Status == "VALID")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ALREADY_ACCEPTED",
                "The Tax Authority already accepted this document.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE tax_document_submissions
            SET status = 'PENDING', error_message = NULL, submitted_at = NULL, last_updated = NOW()
            WHERE id = {id}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO integration_outbox (target_system, event_type, internal_reference_type, internal_reference_id,
                                            external_reference, request_payload)
            VALUES ('ETA', 'TAX_DOCUMENT_SUBMIT', 'tax_document_submission', {id}, {document.Status},
                    {document.SubmissionPayload}::jsonb)
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { id, status = "PENDING", queued = true });
    }

    [HttpGet("/tax-settings")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> TaxSettings(CancellationToken cancellationToken)
    {
        var values = await db.Database.SqlQuery<SettingValueRow>($"""
            SELECT s.setting_key AS "Key", s.setting_value::text AS "Value"
            FROM system_settings s
            WHERE s.branch_id IS NULL AND s.setting_key IN ({TaxpayerKey}, {EnvironmentKey})
            """).ToListAsync(cancellationToken);

        var registration = ReadSetting(values, TaxpayerKey);
        var environment = ReadSetting(values, EnvironmentKey);

        return Ok(new
        {
            taxpayerRegistration = registration,
            environment = string.IsNullOrWhiteSpace(environment) ? TestEnvironment : environment,
            environments = new[] { TestEnvironment, "PRODUCTION" },
            ready = !string.IsNullOrWhiteSpace(registration)
        });
    }

    [HttpPut("/tax-settings")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> SaveTaxSettings([FromBody] TaxSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var environment = string.IsNullOrWhiteSpace(request.Environment)
            ? TestEnvironment
            : request.Environment.Trim().ToUpperInvariant();

        if (environment is not ("TEST" or "PRODUCTION"))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "The environment is TEST or PRODUCTION.");
        }

        if (request.TaxpayerRegistration is { Length: > 60 })
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "The taxpayer registration is at most 60 characters.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await UpsertSettingAsync(TaxpayerKey, request.TaxpayerRegistration?.Trim() ?? string.Empty,
            "Tax Authority taxpayer registration (RIN)", cancellationToken);
        await UpsertSettingAsync(EnvironmentKey, environment,
            "Tax Authority environment: TEST or PRODUCTION", cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            taxpayerRegistration = request.TaxpayerRegistration?.Trim() ?? string.Empty,
            environment,
            environments = new[] { TestEnvironment, "PRODUCTION" },
            ready = !string.IsNullOrWhiteSpace(request.TaxpayerRegistration)
        });
    }

    [HttpGet("/traceability/events")]
    [RequirePermission("inventory.view")]
    public async Task<IActionResult> TraceabilityEvents([FromQuery] string? q = null, [FromQuery] string? status = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var wanted = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();

        var items = await db.Database.SqlQuery<TraceabilityRow>($"""
            SELECT e.id AS "Id", e.event_type AS "EventType", e.event_time AS "EventTime",
                   e.submitted_status AS "SubmittedStatus", e.location_reference AS "LocationReference",
                   b.id AS "BatchId", b.batch_number AS "BatchNumber", b.status AS "BatchStatus",
                   m.sku AS "Sku", m.name_ar AS "MedicineNameAr", m.name_en AS "MedicineNameEn",
                   p.serial_number AS "SerialNumber"
            FROM traceability_events e
            JOIN batches b ON b.id = e.batch_id
            JOIN medicines m ON m.id = b.medicine_id
            LEFT JOIN package_serials p ON p.id = e.package_serial_id
            WHERE (CAST({term} AS text) IS NULL
                   OR p.serial_number ILIKE '%' || CAST({term} AS text) || '%'
                   OR b.batch_number ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.name_en ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.name_ar ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({term} AS text) || '%')
              AND (CAST({wanted} AS text) IS NULL OR e.submitted_status = CAST({wanted} AS text))
            ORDER BY e.event_time DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count });
    }

    [HttpPost("/traceability/events/{id:guid}/retry")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> RetryTraceabilityEvent(Guid id, CancellationToken cancellationToken)
    {
        var trace = await db.Database.SqlQuery<TraceabilityState>($"""
            SELECT e.id AS "Id", e.submitted_status AS "SubmittedStatus", e.event_type AS "EventType",
                   e.batch_id AS "BatchId"
            FROM traceability_events e
            WHERE e.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

        if (trace is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND",
                "No traceability event exists with this identifier.");
        }

        if (trace.SubmittedStatus == "PENDING")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ALREADY_PENDING", "The event is already queued.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE traceability_events SET submitted_status = 'PENDING' WHERE id = {id}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO integration_outbox (target_system, event_type, internal_reference_type, internal_reference_id,
                                            external_reference, request_payload)
            VALUES ('EDA_DTTS', {trace.EventType}, 'traceability_event', {id}, {trace.SubmittedStatus},
                    jsonb_build_object('eventType', {trace.EventType}, 'batchId', {trace.BatchId}::text))
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { id, submittedStatus = "PENDING", queued = true });
    }

    /// <summary>
    /// A batch whose DataMatrix event the authority refuses cannot stay sellable: quarantining it blocks the
    /// serials and takes the branch stock out of the shelf in one transaction, the same way a recall does.
    /// </summary>
    [HttpPost("/traceability/batches/{id:guid}/quarantine")]
    [RequirePermission("inventory.adjust")]
    public async Task<IActionResult> QuarantineBatch(Guid id, [FromBody] QuarantineRequest request,
        CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var branchId = requestContext.BranchId.Value;
        var batch = await db.Database.SqlQuery<BatchBlockState>($"""
            SELECT b.id AS "Id", b.batch_number AS "BatchNumber", b.status AS "Status",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb
                             WHERE sb.batch_id = b.id AND sb.branch_id = {branchId}), 0)::numeric AS "OnHand"
            FROM batches b WHERE b.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

        if (batch is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No batch exists with this identifier.");
        }

        if (batch.Status is "QUARANTINED" or "RECALLED")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "BATCH_BLOCKED",
                "This batch is already quarantined or recalled.");
        }

        var reason = string.IsNullOrWhiteSpace(request.Reason)
            ? "DataMatrix reporting rejected by the EDA"
            : request.Reason.Trim();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE batches SET status = 'QUARANTINED', updated_at = NOW(), row_version = row_version + 1 WHERE id = {id}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE package_serials SET status = 'QUARANTINED' WHERE batch_id = {id} AND status = 'IN_STOCK'
            """, cancellationToken);

        if (batch.OnHand > 0)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = 0, row_version = row_version + 1
                WHERE batch_id = {id} AND branch_id = {branchId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {id}, 'QUARANTINE_IN', {-batch.OnHand}, 'DTTS', {id}, {reason},
                        {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { id, batchNumber = batch.BatchNumber, status = "QUARANTINED", quarantined = batch.OnHand, reason });
    }

    private async Task UpsertSettingAsync(string key, string value, string description, CancellationToken cancellationToken)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(value);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO system_settings (setting_key, branch_id, setting_value, description)
            VALUES ({key}, NULL, {json}::jsonb, {description})
            ON CONFLICT (setting_key) DO UPDATE
            SET setting_value = EXCLUDED.setting_value,
                description = EXCLUDED.description,
                row_version = system_settings.row_version + 1,
                updated_by = {requestContext.UserId},
                updated_at = NOW()
            """, cancellationToken);
    }

    private static string ReadSetting(IReadOnlyList<SettingValueRow> values, string key)
    {
        var raw = values.FirstOrDefault(row => row.Key == key)?.Value;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return raw.Trim().Trim('"');
    }
}

public sealed record TaxSettingsRequest(string? TaxpayerRegistration, string? Environment);

public sealed record QuarantineRequest(string? Reason);

public sealed record TaxDocumentRow(Guid Id, string DocumentType, Guid InternalReferenceId, string? ExternalUuid,
    string Status, string? ErrorMessage, DateTimeOffset? SubmittedAt, DateTimeOffset LastUpdated,
    string? InvoiceNumber, decimal? TotalAmount, string? CustomerName);

public sealed record TraceabilityRow(Guid Id, string EventType, DateTimeOffset EventTime, string SubmittedStatus,
    string? LocationReference, Guid BatchId, string BatchNumber, string BatchStatus, string Sku,
    string MedicineNameAr, string MedicineNameEn, string? SerialNumber);

internal sealed record TaxDocumentState(Guid Id, string Status, string SubmissionPayload);

internal sealed record TraceabilityState(Guid Id, string SubmittedStatus, string EventType, Guid BatchId);

internal sealed record BatchBlockState(Guid Id, string BatchNumber, string Status, decimal OnHand);

internal sealed record SettingValueRow(string Key, string Value);
