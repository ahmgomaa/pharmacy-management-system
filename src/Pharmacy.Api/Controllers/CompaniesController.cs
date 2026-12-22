using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class CompaniesController(PmsDbContext db) : ControllerBase
{
    [HttpGet("/companies")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();

        var items = await db.Database.SqlQuery<CompanyRow>($"""
            SELECT m.id AS "Id", m.name AS "Name", m.name_ar AS "NameAr", m.country AS "Country",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.manufacturer_id = m.id AND md.is_active) AS "ProductCount"
            FROM manufacturers m
            WHERE ({term} IS NULL OR m.name ILIKE '%' || {term} || '%'
                   OR m.name_ar ILIKE '%' || {term} || '%')
            ORDER BY m.name
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count });
    }

    [HttpGet("/companies/{id:guid}")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var company = await LoadAsync(id, cancellationToken);
        return company is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No company exists with this identifier.")
            : Ok(company);
    }

    [HttpGet("/companies/{id:guid}/products")]
    [RequirePermission("basicdata.view")]
    public async Task<IActionResult> Products(Guid id, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, cancellationToken) is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No company exists with this identifier.");
        }

        var items = await db.Database.SqlQuery<CompanyProductRow>($"""
            SELECT md.id AS "Id", md.sku AS "Sku", md.name_en AS "NameEn", md.name_ar AS "NameAr",
                   md.is_active AS "IsActive", md.selling_price AS "SellingPrice"
            FROM medicines md
            WHERE md.manufacturer_id = {id}
            ORDER BY md.name_en
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    [HttpPost("/companies")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Create([FromBody] CompanyWriteRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A company needs a name.");
        }

        var name = request.Name.Trim();
        if (await NameTakenAsync(name, null, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_NAME", "A company with that name already exists.");
        }

        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO manufacturers (id, name, name_ar, country, is_active)
            VALUES ({id}, {name}, {Clean(request.NameAr)}, {Clean(request.Country)}, TRUE)
            """, cancellationToken);

        return CreatedAtAction(nameof(Get), new { id }, await LoadAsync(id, cancellationToken));
    }

    [HttpPut("/companies/{id:guid}")]
    [RequirePermission("basicdata.manage")]
    public async Task<IActionResult> Update(Guid id, [FromBody] CompanyWriteRequest request, CancellationToken cancellationToken)
    {
        var existing = await LoadAsync(id, cancellationToken);
        if (existing is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No company exists with this identifier.");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A company needs a name.");
        }

        var name = request.Name.Trim();
        if (await NameTakenAsync(name, id, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_NAME", "A company with that name already exists.");
        }

        if (request.RowVersion is not null && request.RowVersion != existing.RowVersion)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ROW_VERSION_CONFLICT",
                "The company changed since it was loaded.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE manufacturers
            SET name = {name},
                name_ar = {Clean(request.NameAr)},
                country = {Clean(request.Country)},
                is_active = {request.IsActive ?? existing.IsActive},
                row_version = row_version + 1,
                updated_at = NOW()
            WHERE id = {id}
            """, cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<bool> NameTakenAsync(string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        var taken = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM manufacturers
            WHERE lower(name) = lower({name}) AND ({exceptId}::uuid IS NULL OR id <> {exceptId}::uuid)
            """).SingleAsync(cancellationToken);

        return taken > 0;
    }

    private async Task<CompanyRow?> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CompanyRow>($"""
            SELECT m.id AS "Id", m.name AS "Name", m.name_ar AS "NameAr", m.country AS "Country",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.manufacturer_id = m.id AND md.is_active) AS "ProductCount"
            FROM manufacturers m
            WHERE m.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record CompanyWriteRequest(string Name, string? NameAr = null, string? Country = null,
    bool? IsActive = null, int? RowVersion = null);

public sealed record CompanyRow(Guid Id, string Name, string? NameAr, string? Country, bool IsActive,
    int RowVersion, int ProductCount);

public sealed record CompanyProductRow(Guid Id, string Sku, string NameEn, string NameAr, bool IsActive,
    decimal SellingPrice);
