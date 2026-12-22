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
public sealed class StorageLocationsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/storage-locations")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100, CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<StorageLocationRow>($"""
            SELECT l.id AS "Id", l.location_code AS "LocationCode", l.zone AS "Zone", l.cabinet AS "Cabinet",
                   l.shelf AS "Shelf", l.bin AS "Bin", l.description AS "Description", l.is_active AS "IsActive",
                   l.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.default_location_id = l.id AND md.is_active) AS "ProductCount"
            FROM storage_locations l
            WHERE l.branch_id = {branchId}
              AND ({term} IS NULL OR l.location_code ILIKE '%' || {term} || '%'
                   OR l.zone ILIKE '%' || {term} || '%'
                   OR l.cabinet ILIKE '%' || {term} || '%'
                   OR l.shelf ILIKE '%' || {term} || '%'
                   OR l.description ILIKE '%' || {term} || '%')
            ORDER BY l.location_code
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count });
    }

    [HttpGet("/storage-locations/{id:guid}")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var location = await LoadAsync(id, requestContext.BranchId.Value, cancellationToken);
        return location is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No shelf exists with this identifier.")
            : Ok(location);
    }

    [HttpPost("/storage-locations")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Create([FromBody] StorageLocationWriteRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        if (string.IsNullOrWhiteSpace(request.LocationCode))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A shelf needs a code.");
        }

        var branchId = requestContext.BranchId.Value;
        var code = request.LocationCode.Trim();
        if (await CodeTakenAsync(code, branchId, null, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_CODE", "That shelf code is already used.");
        }

        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO storage_locations (id, branch_id, location_code, zone, cabinet, shelf, bin, description, is_active)
            VALUES ({id}, {branchId}, {code}, {Clean(request.Zone)}, {Clean(request.Cabinet)}, {Clean(request.Shelf)},
                    {Clean(request.Bin)}, {Clean(request.Description)}, TRUE)
            """, cancellationToken);

        return CreatedAtAction(nameof(Get), new { id }, await LoadAsync(id, branchId, cancellationToken));
    }

    [HttpPut("/storage-locations/{id:guid}")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Update(Guid id, [FromBody] StorageLocationWriteRequest request,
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
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No shelf exists with this identifier.");
        }

        if (string.IsNullOrWhiteSpace(request.LocationCode))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A shelf needs a code.");
        }

        var code = request.LocationCode.Trim();
        if (await CodeTakenAsync(code, branchId, id, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_CODE", "That shelf code is already used.");
        }

        if (request.RowVersion is not null && request.RowVersion != existing.RowVersion)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ROW_VERSION_CONFLICT",
                "The shelf changed since it was loaded.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE storage_locations
            SET location_code = {code},
                zone = {Clean(request.Zone)},
                cabinet = {Clean(request.Cabinet)},
                shelf = {Clean(request.Shelf)},
                bin = {Clean(request.Bin)},
                description = {Clean(request.Description)},
                is_active = {request.IsActive ?? existing.IsActive},
                row_version = row_version + 1
            WHERE id = {id}
            """, cancellationToken);

        return Ok(await LoadAsync(id, branchId, cancellationToken));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<bool> CodeTakenAsync(string code, Guid branchId, Guid? exceptId, CancellationToken cancellationToken)
    {
        var taken = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM storage_locations
            WHERE branch_id = {branchId} AND lower(location_code) = lower({code})
              AND ({exceptId}::uuid IS NULL OR id <> {exceptId}::uuid)
            """).SingleAsync(cancellationToken);

        return taken > 0;
    }

    private async Task<StorageLocationRow?> LoadAsync(Guid id, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<StorageLocationRow>($"""
            SELECT l.id AS "Id", l.location_code AS "LocationCode", l.zone AS "Zone", l.cabinet AS "Cabinet",
                   l.shelf AS "Shelf", l.bin AS "Bin", l.description AS "Description", l.is_active AS "IsActive",
                   l.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.default_location_id = l.id AND md.is_active) AS "ProductCount"
            FROM storage_locations l
            WHERE l.id = {id} AND l.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record StorageLocationWriteRequest(string LocationCode, string? Zone = null, string? Cabinet = null,
    string? Shelf = null, string? Bin = null, string? Description = null, bool? IsActive = null, int? RowVersion = null);

public sealed record StorageLocationRow(Guid Id, string LocationCode, string? Zone, string? Cabinet, string? Shelf,
    string? Bin, string? Description, bool IsActive, int RowVersion, int ProductCount);
