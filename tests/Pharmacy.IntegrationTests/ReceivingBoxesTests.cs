using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Receiving;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A delivery counted in boxes reaching the shelf as pieces. The conversion lived only in a unit test: the
/// screen's own line multiplied the typed quantity by the unit's conversion, and nobody had proved that what
/// the warehouse typed as three boxes is what the shelf counts as sixty pieces, through the write that stores it.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ReceivingBoxesTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task Three_boxes_on_a_delivery_land_on_the_shelf_as_sixty_pieces()
    {
        await using var db = NewContext();
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();
        var userId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1").SingleAsync();

        // An item the catalogue knows in boxes of twenty.
        var sku = "BOX-" + Guid.NewGuid().ToString("N")[..8];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, tax_rate_id, selling_price, units_per_pack)
            SELECT {sku}, {"Boxed item " + sku}, 'صنف', (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 30, 20
            """);
        var productId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        // The units the catalogue gives it: a piece, and a box of twenty that is the purchase unit.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit,
                                        is_default_sale_unit, is_default_purchase_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE, FALSE),
                   ({productId}, 'Box', 'علبة', 20, FALSE, FALSE, TRUE)
            """);

        // The screen's own line, given the units the catalogue offers: the box is the pack, at twenty pieces.
        var line = new ReceivingLineItem(new MedicineDto(productId, sku, "صنف", "Boxed item", null, null, null, 20,
            30m, false, "NONE", true))
        {
            Quantity = 3,
            UnitCost = 200m,
            BatchNumber = "BOX-" + Guid.NewGuid().ToString("N")[..6],
            ExpiryDate = DateTime.Today.AddYears(2)
        };
        line.SetUnits([
            new SaleUnit(Guid.NewGuid(), "Piece", "قطعة", 1m, true),
            new SaleUnit(Guid.NewGuid(), "Box", "علبة", 20m, false)
        ]);

        Assert.Equal("Box", line.SelectedUnit!.NameEn);
        Assert.Equal(60m, line.BaseQuantity);
        Assert.Equal(10m, line.BaseUnitCost);

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new ReceivingGateway(new DemoApiClient(), null, null, session,
            () => new EfReceivingWriteRepository(NewContext()));

        var posted = await gateway.PostAsync(null,
        [
            new GoodsReceiptLineInput(productId, line.BatchNumber, line.Expiry, line.BaseQuantity, line.BaseUnitCost)
        ], null, CancellationToken.None);

        Assert.True(posted.IsSuccess, posted.Error?.Message);

        // The shelf counts pieces, and the batch's cost is the cost of one piece.
        var stored = await db.Database.SqlQuery<StoredRow>($"""
            SELECT coalesce(sum(sb.on_hand), 0)::numeric AS "OnHand", b.effective_unit_cost AS "UnitCost"
            FROM batches b
            LEFT JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
            WHERE b.medicine_id = {productId} AND b.batch_number = {line.BatchNumber}
            GROUP BY b.effective_unit_cost
            """).SingleAsync();

        Assert.Equal(60m, stored.OnHand);
        Assert.Equal(10m, stored.UnitCost);
    }

    private sealed record StoredRow(decimal OnHand, decimal UnitCost);
}
