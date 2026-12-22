using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// What a shelf label prints. The client sends the items it wants labels for and gets back one row each,
/// with the barcode that belongs on the label. An item that never had a barcode gets an internal EAN-13
/// generated here and stored on the item, so the same code comes back every time after that.
/// </summary>
[ApiController]
[Authorize]
public sealed class LabelsController(PmsDbContext db) : ControllerBase
{
    private const int MaxItems = 200;
    private const int GenerationAttempts = 5;

    [HttpPost("/labels/products")]
    [RequirePermission("medicines.edit")]
    public async Task<IActionResult> ForProducts([FromBody] LabelProductsRequest? request,
        CancellationToken cancellationToken)
    {
        var ids = (request?.ProductIds ?? [])
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();

        if (ids.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Choose at least one item.");
        }

        if (ids.Count > MaxItems)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                $"Labels can be prepared for at most {MaxItems} items at a time.");
        }

        var idList = string.Join(",", ids.Select(id => id.ToString("D")));
        var products = await db.Database.SqlQuery<LabelProductQueryRow>($"""
            SELECT m.id AS "ProductId", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                   m.selling_price AS "SellingPrice"
            FROM medicines m
            WHERE m.id = ANY(string_to_array({idList}, ',')::uuid[])
              AND m.is_active
            """).ToListAsync(cancellationToken);

        if (products.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "None of these items exists.");
        }

        var byId = products.ToDictionary(product => product.ProductId);
        var items = new List<LabelProductItem>();

        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var product))
            {
                continue;
            }

            var (barcode, barcodeType, isNew) = await EnsureBarcodeAsync(id, cancellationToken);
            var (internalCode, _, _) = await EnsureInternalBarcodeAsync(id, cancellationToken);
            items.Add(new LabelProductItem(product.ProductId, product.Sku, product.NameEn, product.NameAr,
                product.SellingPrice, barcode, barcodeType, isNew, internalCode));
        }

        return Ok(new { items });
    }

    /// <summary>
    /// The item's primary barcode, or an internal one generated and stored when it has none.
    /// A generated code that is already taken by another item moves on to the next attempt.
    /// </summary>
    private async Task<(string Barcode, string BarcodeType, bool IsNew)> EnsureBarcodeAsync(Guid productId,
        CancellationToken cancellationToken)
    {
        var existing = await ReadBarcodeAsync(productId, cancellationToken);
        if (existing is not null)
        {
            return (existing.Barcode, existing.BarcodeType, false);
        }

        for (var attempt = 0; attempt < GenerationAttempts; attempt++)
        {
            var code = InternalBarcode.Create(productId, attempt);
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_barcodes (id, medicine_id, barcode, barcode_type, source, is_primary)
                VALUES ({Guid.NewGuid()}, {productId}, {code}, {InternalBarcode.BarcodeType}, {InternalBarcode.Source}, TRUE)
                ON CONFLICT (barcode) DO NOTHING
                """, cancellationToken);

            if (inserted > 0)
            {
                return (code, InternalBarcode.BarcodeType, true);
            }

            // The insert lost a race, so the row is already there: read it back and use it. Generating a
            // second code here would give the same item two barcodes depending on who asked first.
            var raced = await ReadBarcodeAsync(productId, cancellationToken);
            if (raced is not null)
            {
                return (raced.Barcode, raced.BarcodeType, false);
            }
        }

        // Every attempt collided: another item already holds these codes, so print whichever one landed.
        var stored = await ReadBarcodeAsync(productId, cancellationToken);
        return stored is null
            ? (string.Empty, string.Empty, false)
            : (stored.Barcode, stored.BarcodeType, false);
    }

    /// <summary>
    /// The item's own code, the one the label carries. An international barcode stays on the record and is
    /// never printed, so this looks for an INTERNAL row and makes one when the item has none.
    /// </summary>
    private async Task<(string Barcode, string BarcodeType, bool IsNew)> EnsureInternalBarcodeAsync(Guid productId,
        CancellationToken cancellationToken)
    {
        var existing = await db.Database.SqlQuery<ExistingBarcodeRow>($"""
            SELECT barcode AS "Barcode", barcode_type AS "BarcodeType"
            FROM medicine_barcodes
            WHERE medicine_id = {productId} AND barcode_type = {InternalBarcode.BarcodeType}
            ORDER BY created_at
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (existing is not null)
        {
            return (existing.Barcode, existing.BarcodeType, false);
        }

        for (var attempt = 0; attempt < GenerationAttempts; attempt++)
        {
            var code = InternalBarcode.Create(productId, attempt);
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_barcodes (id, medicine_id, barcode, barcode_type, source, is_primary)
                VALUES ({Guid.NewGuid()}, {productId}, {code}, {InternalBarcode.BarcodeType}, {InternalBarcode.Source}, FALSE)
                ON CONFLICT (barcode) DO NOTHING
                """, cancellationToken);

            if (inserted > 0)
            {
                return (code, InternalBarcode.BarcodeType, true);
            }

            var raced = await db.Database.SqlQuery<ExistingBarcodeRow>($"""
                SELECT barcode AS "Barcode", barcode_type AS "BarcodeType"
                FROM medicine_barcodes
                WHERE medicine_id = {productId} AND barcode_type = {InternalBarcode.BarcodeType}
                ORDER BY created_at
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (raced is not null)
            {
                return (raced.Barcode, raced.BarcodeType, false);
            }
        }

        return (string.Empty, string.Empty, false);
    }

    private Task<ExistingBarcodeRow?> ReadBarcodeAsync(Guid productId, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<ExistingBarcodeRow>($"""
            SELECT barcode AS "Barcode", barcode_type AS "BarcodeType"
            FROM medicine_barcodes
            WHERE medicine_id = {productId}
            ORDER BY is_primary DESC, created_at
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);
}

public sealed record LabelProductsRequest(IReadOnlyList<Guid>? ProductIds);

public sealed record LabelProductQueryRow(Guid ProductId, string Sku, string NameEn, string NameAr,
    decimal SellingPrice);

public sealed record LabelProductItem(Guid ProductId, string Sku, string NameEn, string NameAr,
    decimal SellingPrice, string Barcode, string BarcodeType, bool IsNew, string InternalCode);

public sealed record ExistingBarcodeRow(string Barcode, string BarcodeType);
