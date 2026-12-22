using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// Resolves a barcode to every item that carries it. Two products can share a supplier's barcode, so the
/// answer is a list: the till adds the one match and lists the several. A route that picked one would
/// hand the cashier the wrong pack and never say so.
/// </summary>
[ApiController]
[Authorize]
public sealed class BarcodesController(PmsDbContext db) : ControllerBase
{
    [HttpGet("/barcodes/{code}")]
    [RequirePermission("medicines.view")]
    public async Task<IActionResult> Resolve(string code, CancellationToken cancellationToken)
    {
        var value = (code ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A barcode is required.");
        }

        if (value.Length > 100)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A barcode is at most 100 characters.");
        }

        var matches = await LookupAsync(value, cancellationToken);

        // An internal code prints with a prefix and leading zeros (PH-000001) while the row stores the
        // plain number, so the printed form is resolved back to the stored one before giving up.
        if (matches.Count == 0)
        {
            var stored = BarcodeFormats.ForLookup(value);
            if (stored is not null)
            {
                matches = await LookupAsync(stored, cancellationToken);
            }
        }

        return matches.Count == 0
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No item carries this barcode.")
            : Ok(new { matches, count = matches.Count });
    }

    private Task<List<BarcodeProductRow>> LookupAsync(string value, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<BarcodeProductRow>($"""
            SELECT m.id AS "Id", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.generic_name AS "GenericName", m.dosage AS "Dosage",
                   m.pharmaceutical_form AS "DosageForm", m.route AS "Route",
                   m.units_per_pack::int AS "UnitsPerPack", m.selling_price AS "SellingPrice",
                   m.prescription_required AS "RequiresRx", m.controlled_class AS "ControlSchedule",
                   m.is_active AS "IsActive", b.barcode AS "Barcode", b.barcode_type AS "BarcodeType"
            FROM medicine_barcodes b
            JOIN medicines m ON m.id = b.medicine_id
            WHERE b.barcode = {value}
              AND m.is_active
            ORDER BY b.is_primary DESC, m.name_en
            LIMIT 20
            """).ToListAsync(cancellationToken);
}

public sealed record BarcodeProductRow(
    Guid Id,
    string Sku,
    string NameEn,
    string NameAr,
    string? GenericName,
    string? Dosage,
    string? DosageForm,
    string? Route,
    int? UnitsPerPack,
    decimal SellingPrice,
    bool RequiresRx,
    string ControlSchedule,
    bool IsActive,
    string Barcode,
    string BarcodeType);
