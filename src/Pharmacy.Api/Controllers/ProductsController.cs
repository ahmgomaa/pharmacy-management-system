using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
[RequirePermission("medicines.view")]
public sealed class ProductsController(PmsDbContext db) : ControllerBase
{
    [HttpGet("/products")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid page",
                extensions: new Dictionary<string, object?> { ["code"] = "INVALID_REQUEST" });
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var term = (q ?? string.Empty).Trim();
        var offset = (page - 1) * pageSize;

        var items = await db.Database.SqlQuery<ProductRow>($"""
            SELECT m.id AS "Id",
                   m.sku AS "Sku",
                   m.name_en AS "NameEn",
                   m.name_ar AS "NameAr",
                   m.dosage AS "Dosage",
                   m.pharmaceutical_form AS "DosageForm",
                   m.units_per_pack::int AS "UnitsPerPack",
                   m.selling_price AS "SellingPrice",
                   m.prescription_required AS "RequiresRx",
                   m.controlled_class AS "ControlSchedule",
                   m.is_active AS "IsActive"
            FROM medicines m
            WHERE m.is_active
              AND ({term} = ''
                   OR m.name_ar ILIKE '%' || {term} || '%'
                   OR m.name_en ILIKE '%' || {term} || '%'
                   OR m.sku ILIKE '%' || {term} || '%'
                   OR coalesce(m.generic_name, '') ILIKE '%' || {term} || '%')
            ORDER BY m.name_ar
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var totalCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM medicines m
            WHERE m.is_active
              AND ({term} = ''
                   OR m.name_ar ILIKE '%' || {term} || '%'
                   OR m.name_en ILIKE '%' || {term} || '%'
                   OR m.sku ILIKE '%' || {term} || '%'
                   OR coalesce(m.generic_name, '') ILIKE '%' || {term} || '%')
            """).SingleAsync(cancellationToken);

        return Ok(new
        {
            items,
            page,
            pageSize,
            totalCount
        });
    }
}

public sealed record ProductRow(
    Guid Id,
    string Sku,
    string NameEn,
    string NameAr,
    string? Dosage,
    string? DosageForm,
    int? UnitsPerPack,
    decimal SellingPrice,
    bool RequiresRx,
    string ControlSchedule,
    bool IsActive);
