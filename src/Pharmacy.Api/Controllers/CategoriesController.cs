using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class CategoriesController(PmsDbContext db) : ControllerBase
{
    [HttpGet("/categories")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100, CancellationToken cancellationToken = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();

        var items = await db.Database.SqlQuery<CategoryRow>($"""
            SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr", c.parent_id AS "ParentId",
                   p.name_en AS "ParentName", c.is_active AS "IsActive", c.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.category_id = c.id AND md.is_active) AS "ProductCount"
            FROM categories c
            LEFT JOIN categories p ON p.id = c.parent_id
            WHERE ({term} IS NULL OR c.name_en ILIKE '%' || {term} || '%'
                   OR c.name_ar ILIKE '%' || {term} || '%')
            ORDER BY c.name_en
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count });
    }

    [HttpGet("/categories/{id:guid}")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var category = await LoadAsync(id, cancellationToken);
        return category is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No category exists with this identifier.")
            : Ok(category);
    }

    [HttpPost("/categories")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Create([FromBody] CategoryWriteRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.NameEn))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A category needs a name.");
        }

        if (request.ParentId is { } parentId && await LoadAsync(parentId, cancellationToken) is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The parent category does not exist.");
        }

        var name = request.NameEn.Trim();
        if (await NameTakenAsync(name, request.ParentId, null, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_NAME",
                "A category with that name already exists under the same parent.");
        }

        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO categories (id, name_en, name_ar, parent_id, is_active)
            VALUES ({id}, {name}, {Clean(request.NameAr)}, {request.ParentId}::uuid, TRUE)
            """, cancellationToken);

        return CreatedAtAction(nameof(Get), new { id }, await LoadAsync(id, cancellationToken));
    }

    [HttpPut("/categories/{id:guid}")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Update(Guid id, [FromBody] CategoryWriteRequest request, CancellationToken cancellationToken)
    {
        var existing = await LoadAsync(id, cancellationToken);
        if (existing is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No category exists with this identifier.");
        }

        if (string.IsNullOrWhiteSpace(request.NameEn))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A category needs a name.");
        }

        if (request.ParentId is { } parentId)
        {
            if (parentId == id)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A category cannot be its own parent.");
            }

            if (await LoadAsync(parentId, cancellationToken) is null)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The parent category does not exist.");
            }
        }

        var name = request.NameEn.Trim();
        if (await NameTakenAsync(name, request.ParentId, id, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_NAME",
                "A category with that name already exists under the same parent.");
        }

        if (request.RowVersion is not null && request.RowVersion != existing.RowVersion)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ROW_VERSION_CONFLICT",
                "The category changed since it was loaded.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE categories
            SET name_en = {name},
                name_ar = {Clean(request.NameAr)},
                parent_id = {request.ParentId}::uuid,
                is_active = {request.IsActive ?? existing.IsActive},
                row_version = row_version + 1,
                updated_at = NOW()
            WHERE id = {id}
            """, cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<bool> NameTakenAsync(string name, Guid? parentId, Guid? exceptId, CancellationToken cancellationToken)
    {
        var taken = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM categories
            WHERE lower(name_en) = lower({name})
              AND parent_id IS NOT DISTINCT FROM {parentId}::uuid
              AND ({exceptId}::uuid IS NULL OR id <> {exceptId}::uuid)
            """).SingleAsync(cancellationToken);

        return taken > 0;
    }

    private async Task<CategoryRow?> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CategoryRow>($"""
            SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr", c.parent_id AS "ParentId",
                   p.name_en AS "ParentName", c.is_active AS "IsActive", c.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.category_id = c.id AND md.is_active) AS "ProductCount"
            FROM categories c
            LEFT JOIN categories p ON p.id = c.parent_id
            WHERE c.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record CategoryWriteRequest(string NameEn, string? NameAr = null, Guid? ParentId = null,
    bool? IsActive = null, int? RowVersion = null);

public sealed record CategoryRow(Guid Id, string NameEn, string? NameAr, Guid? ParentId, string? ParentName,
    bool IsActive, int RowVersion, int ProductCount);
