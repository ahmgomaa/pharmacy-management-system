using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A sale that carries a prescription writes the dispense with it: the link, the quantities, the MED-014
/// register entry and the invoice are one transaction, so a posted sale cannot exist without the register line
/// for the controlled medicine it sold, and a refused dispense cannot leave an invoice behind.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class PrescriptionInTheSaleTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1")
            .FirstAsync();

    private static async Task<Guid> AdminIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1")
            .FirstAsync();

    /// <summary>A controlled item on the shelf: a schedule-2 medicine with twenty units at this branch.</summary>
    private static async Task<(Guid BatchId, Guid ProductId)> ControlledBatchAsync(PmsDbContext db, Guid branchId,
        Guid userId)
    {
        var batchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var sku = "C" + Guid.NewGuid().ToString("N")[..10];

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, units_per_pack, selling_price, prescription_required,
                                   controlled_class, tax_rate_id)
            SELECT {productId}, {sku}, 'Controlled test item', 'صنف اختبار', 1, 100, TRUE, 'SCHEDULE_2',
                   (SELECT id FROM tax_rates ORDER BY effective_from DESC LIMIT 1)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {productId}, {sku}, DATE '2030-01-01', 'DAY', 50, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved) VALUES ({branchId}, {batchId}, 20, 0)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                         reference_type, reference_id, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 20, 50, 'TEST', {batchId}, {userId})
            """);

        return (batchId, productId);
    }

    private static async Task<Guid> PrescriptionAsync(PmsDbContext db, Guid branchId, Guid medicineId,
        decimal prescribed)
    {
        var id = Guid.NewGuid();
        var number = "RX-" + Guid.NewGuid().ToString("N")[..10];
        var validUntil = DateOnly.FromDateTime(DateTime.Today).AddDays(20);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescriptions (id, prescription_number, branch_id, patient_name, prescriber_name,
                                       issue_date, valid_until, refills_allowed, refills_used, status)
            VALUES ({id}, {number}, {branchId}, 'Patient for the sale', 'Dr Hana',
                    {validUntil} - 30, {validUntil}, 2, 0, 'PENDING')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescription_items (prescription_id, medicine_id, prescribed_quantity, dispensed_quantity)
            VALUES ({id}, {medicineId}, {prescribed}, 0)
            """);
        return id;
    }

    [Fact]
    public async Task A_controlled_sale_writes_its_register_entry_with_the_invoice()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, userId, 0m, null);

        var (batchId, productId) = await ControlledBatchAsync(db, branchId, userId);
        var prescription = await PrescriptionAsync(db, branchId, productId, 4m);

        var sale = await new EfSaleWriteRepository(db).CreateAsync(new SaleWriteRequest(shift.Id, branchId, userId,
            [new SaleWriteLine(batchId, 2)], [new SaleWritePayment("INSTAPAY", 200m)],
            PrescriptionId: prescription));

        Assert.True(sale.Success, sale.ErrorMessage);

        var register = await db.Database.SqlQuery<RegisterLine>($"""
            SELECT register_seq AS "Sequence", quantity_dispensed AS "Quantity", prescription_id AS "PrescriptionId",
                   medicine_id AS "MedicineId", batch_id AS "BatchId", controlled_class AS "ControlledClass",
                   patient_name AS "PatientName", pharmacist_id AS "PharmacistId"
            FROM controlled_register_entries WHERE sale_id = {sale.SaleId}
            """).ToListAsync();

        var line = Assert.Single(register);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal(prescription, line.PrescriptionId);
        Assert.Equal(productId, line.MedicineId);
        Assert.Equal(batchId, line.BatchId);
        Assert.Equal("SCHEDULE_2", line.ControlledClass);
        Assert.Equal("Patient for the sale", line.PatientName);
        Assert.Equal(userId, line.PharmacistId);

        // The clinical side of the same transaction: the receipt is linked and the prescription says what left.
        var linked = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sale_prescriptions
            WHERE sale_id = {sale.SaleId} AND prescription_id = {prescription}
            """).SingleAsync();
        Assert.Equal(1, linked);

        var dispensed = await db.Database.SqlQuery<decimal>($"""
            SELECT dispensed_quantity AS "Value" FROM prescription_items WHERE prescription_id = {prescription}
            """).SingleAsync();
        Assert.Equal(2m, dispensed);

        var status = await db.Database.SqlQuery<string>($"""
            SELECT status AS "Value" FROM prescriptions WHERE id = {prescription}
            """).SingleAsync();
        Assert.Equal("VALIDATED", status);
    }

    [Fact]
    public async Task A_sale_whose_dispense_is_refused_writes_nothing_at_all()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, userId, 0m, null);

        var (batchId, productId) = await ControlledBatchAsync(db, branchId, userId);
        // Two units prescribed, five on the cart: the dispense refuses, so the sale has to refuse with it.
        var prescription = await PrescriptionAsync(db, branchId, productId, 2m);
        var saleId = Guid.NewGuid();

        var sale = await new EfSaleWriteRepository(db).CreateAsync(new SaleWriteRequest(shift.Id, branchId, userId,
            [new SaleWriteLine(batchId, 5)], [new SaleWritePayment("INSTAPAY", 500m)],
            SaleId: saleId, PrescriptionId: prescription));

        Assert.False(sale.Success);
        Assert.Equal("OVER_DISPENSED", sale.ErrorCode);

        var sales = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sales WHERE id = {saleId}
            """).SingleAsync();
        Assert.Equal(0, sales);

        var items = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM sale_items WHERE sale_id = {saleId}
            """).SingleAsync();
        Assert.Equal(0, items);

        var register = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM controlled_register_entries WHERE sale_id = {saleId}
            """).SingleAsync();
        Assert.Equal(0, register);

        var onHand = await db.Database.SqlQuery<decimal>($"""
            SELECT on_hand AS "Value" FROM stock_balances WHERE batch_id = {batchId} AND branch_id = {branchId}
            """).SingleAsync();
        Assert.Equal(20m, onHand);

        var dispensed = await db.Database.SqlQuery<decimal>($"""
            SELECT dispensed_quantity AS "Value" FROM prescription_items WHERE prescription_id = {prescription}
            """).SingleAsync();
        Assert.Equal(0m, dispensed);
    }

    private sealed record RegisterLine(long Sequence, decimal Quantity, Guid PrescriptionId, Guid MedicineId,
        Guid BatchId, string ControlledClass, string PatientName, Guid PharmacistId);
}
