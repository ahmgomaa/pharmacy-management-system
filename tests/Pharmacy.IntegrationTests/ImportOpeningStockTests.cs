using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Import;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A file that states a quantity must leave stock on a shelf, not only a catalogue. An import that writes
/// items and no batches looks successful and cannot sell anything: the first sale is where it fails, and by
/// then nobody connects it to the import.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ImportOpeningStockTests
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
    public async Task A_row_that_states_a_quantity_lands_on_a_shelf_and_in_the_ledger()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var sku = "IMPO-" + tag;

        await using var db = NewContext();

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, username, password_hash, full_name) VALUES ({userId}, {"import-" + tag}, 'x', 'Import test')
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO branches (id, code, name_en, name_ar) VALUES ({branchId}, {"BR-" + tag}, {"Branch " + tag}, {"فرع " + tag})
                """);

            // The import asks medicines.create before it writes, so the account it writes as has to hold it.
            await PermissionGrants.GrantAsync(db, userId, InProcessPermissions.MedicinesCreate);

            var header = ItemImportPreview.ReadHeader(["trade_name_en", "product_id", "price", "quantity", "expiry"]);
            var name = "Import stock item " + tag;
            var rows = new List<ImportRow>
            {
                new(header, [name, sku, "12.50", "40", "2028-06-01"], 2)
            };

            var writer = new EfItemImportWriter(db);
            var batch = await writer.WriteBatchAsync(rows, 0, 10, ItemClassifier.BarcodeStore, branchId, userId);

            Assert.Equal(1, batch.Added);

            Assert.Equal(40m, await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(sb.on_hand), 0)::numeric AS "Value"
                FROM stock_balances sb JOIN batches b ON b.id = sb.batch_id
                JOIN medicines m ON m.id = b.medicine_id
                WHERE sb.branch_id = {branchId} AND m.sku = {sku}
                """).SingleAsync());

            // The batch carries the expiry the row stated, and the ledger agrees with the balance.
            Assert.Equal(new DateOnly(2028, 6, 1), await db.Database
                .SqlQuery<DateOnly>($"""
                    SELECT b.expiration_date AS "Value" FROM batches b
                    JOIN medicines m ON m.id = b.medicine_id WHERE m.sku = {sku}
                    """).SingleAsync());

            Assert.Equal(40m, await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(sm.quantity_change), 0)::numeric AS "Value"
                FROM stock_movements sm JOIN batches b ON b.id = sm.batch_id
                JOIN medicines m ON m.id = b.medicine_id
                WHERE m.sku = {sku} AND sm.movement_type = 'OPENING_BALANCE'
                """).SingleAsync());
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stock_movements WHERE batch_id IN (SELECT b.id FROM batches b JOIN medicines m ON m.id = b.medicine_id WHERE m.sku = {0})", sku);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stock_balances WHERE batch_id IN (SELECT b.id FROM batches b JOIN medicines m ON m.id = b.medicine_id WHERE m.sku = {0})", sku);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM batches WHERE medicine_id IN (SELECT id FROM medicines WHERE sku = {0})", sku);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM medicine_barcodes WHERE medicine_id IN (SELECT id FROM medicines WHERE sku = {0})", sku);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM medicine_units WHERE medicine_id IN (SELECT id FROM medicines WHERE sku = {0})", sku);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM medicines WHERE sku = {0}", sku);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM branches WHERE id = {0}", branchId);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM user_roles WHERE user_id = {0}", userId);
            await db.Database.ExecuteSqlRawAsync("""
                DELETE FROM role_permissions WHERE role_id IN (
                    SELECT id FROM roles WHERE name LIKE 'test-role-%'
                    AND NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.role_id = roles.id))
                """);
            await db.Database.ExecuteSqlRawAsync("""
                DELETE FROM roles WHERE name LIKE 'test-role-%'
                AND NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.role_id = roles.id)
                """);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", userId);
        }
    }
}
