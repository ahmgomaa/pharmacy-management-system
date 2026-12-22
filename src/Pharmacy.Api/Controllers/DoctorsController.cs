using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class DoctorsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/doctors")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<DoctorRow>($"""
            SELECT d.id AS "Id", d.full_name AS "FullName", d.clinic AS "Clinic", d.phone AS "Phone",
                   d.license AS "License", d.is_active AS "IsActive", d.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM prescriptions p
                    WHERE p.doctor_id = d.id
                       OR (p.doctor_id IS NULL AND p.prescriber_name = d.full_name)) AS "PrescriptionCount"
            FROM doctors d
            WHERE d.branch_id = {branchId}
              AND ({term} IS NULL OR d.full_name ILIKE '%' || {term} || '%'
                   OR d.clinic ILIKE '%' || {term} || '%'
                   OR d.phone ILIKE '%' || {term} || '%')
            ORDER BY d.full_name
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count });
    }

    [HttpGet("/doctors/{id:guid}")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var doctor = await LoadAsync(id, requestContext.BranchId.Value, cancellationToken);
        return doctor is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No doctor exists with this identifier.")
            : Ok(doctor);
    }

    [HttpGet("/doctors/{id:guid}/prescriptions")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> Prescriptions(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var doctor = await LoadAsync(id, requestContext.BranchId.Value, cancellationToken);
        if (doctor is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No doctor exists with this identifier.");
        }

        var items = await db.Database.SqlQuery<DoctorPrescriptionRow>($"""
            SELECT p.id AS "Id", p.prescription_number AS "PrescriptionNumber", p.patient_name AS "PatientName",
                   p.issue_date AS "IssueDate", p.status AS "Status"
            FROM prescriptions p
            WHERE p.branch_id = {requestContext.BranchId.Value}
              AND (p.doctor_id = {id} OR (p.doctor_id IS NULL AND p.prescriber_name = {doctor.FullName}))
            ORDER BY p.issue_date DESC
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    [HttpPost("/doctors")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Create([FromBody] DoctorWriteRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A doctor needs a name.");
        }

        var branchId = requestContext.BranchId.Value;
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO doctors (id, branch_id, full_name, clinic, phone, license, is_active)
            VALUES ({id}, {branchId}, {request.FullName.Trim()}, {Clean(request.Clinic)}, {Clean(request.Phone)},
                    {Clean(request.License)}, TRUE)
            """, cancellationToken);

        return CreatedAtAction(nameof(Get), new { id }, await LoadAsync(id, branchId, cancellationToken));
    }

    [HttpPut("/doctors/{id:guid}")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Update(Guid id, [FromBody] DoctorWriteRequest request,
        CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var existing = await LoadAsync(id, branchId, cancellationToken);
        if (existing is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No doctor exists with this identifier.");
        }

        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A doctor needs a name.");
        }

        if (request.RowVersion is not null && request.RowVersion != existing.RowVersion)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ROW_VERSION_CONFLICT",
                "The doctor changed since it was loaded.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE doctors
            SET full_name = {request.FullName.Trim()},
                clinic = {Clean(request.Clinic)},
                phone = {Clean(request.Phone)},
                license = {Clean(request.License)},
                is_active = {request.IsActive ?? existing.IsActive},
                row_version = row_version + 1,
                updated_at = NOW()
            WHERE id = {id}
            """, cancellationToken);

        return Ok(await LoadAsync(id, branchId, cancellationToken));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<DoctorRow?> LoadAsync(Guid id, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<DoctorRow>($"""
            SELECT d.id AS "Id", d.full_name AS "FullName", d.clinic AS "Clinic", d.phone AS "Phone",
                   d.license AS "License", d.is_active AS "IsActive", d.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM prescriptions p
                    WHERE p.doctor_id = d.id
                       OR (p.doctor_id IS NULL AND p.prescriber_name = d.full_name)) AS "PrescriptionCount"
            FROM doctors d
            WHERE d.id = {id} AND d.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record DoctorWriteRequest(string FullName, string? Clinic = null, string? Phone = null,
    string? License = null, bool? IsActive = null, int? RowVersion = null);

public sealed record DoctorRow(Guid Id, string FullName, string? Clinic, string? Phone, string? License,
    bool IsActive, int RowVersion, int PrescriptionCount);

public sealed record DoctorPrescriptionRow(Guid Id, string PrescriptionNumber, string PatientName,
    DateOnly IssueDate, string Status);
