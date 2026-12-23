using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The pre-check the till runs before it takes the money, with no server. It is the first conversion with rules
/// rather than a read: getting it wrong takes a medicine out of the door it should not.
/// </summary>
public sealed class PrescriptionValidationTests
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

    private static async Task<Guid> ProductAsync(PmsDbContext db, string name)
    {
        var id = Guid.NewGuid();
        var sku = "P" + Guid.NewGuid().ToString("N")[..10];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            SELECT {id}, {sku}, {name}, 'صنف اختبار', 1, 10,
                   (SELECT id FROM tax_rates ORDER BY effective_from DESC LIMIT 1)
            """);
        return id;
    }

    private static async Task<Guid> PrescriptionAsync(PmsDbContext db, Guid branchId, string status,
        DateOnly validUntil, params (Guid MedicineId, decimal Prescribed)[] items)
    {
        var id = Guid.NewGuid();
        var number = "RX-" + Guid.NewGuid().ToString("N")[..10];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescriptions (id, prescription_number, branch_id, patient_name, prescriber_name,
                                       issue_date, valid_until, refills_allowed, refills_used, status)
            VALUES ({id}, {number}, {branchId}, 'Patient for validation', 'Dr Hana', {validUntil} - 30, {validUntil}, 2, 0, {status})
            """);

        foreach (var (medicineId, prescribed) in items)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO prescription_items (prescription_id, medicine_id, prescribed_quantity, dispensed_quantity)
                VALUES ({id}, {medicineId}, {prescribed}, 0)
                """);
        }

        return id;
    }

    [Fact]
    public async Task A_cart_that_fits_the_prescription_passes_and_one_over_the_quantity_does_not()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var product = await ProductAsync(db, "Prescribed item");
        var prescription = await PrescriptionAsync(db, branchId, "PENDING",
            DateOnly.FromDateTime(DateTime.Today).AddDays(20), (product, 10m));

        var session = new SessionContext { BranchId = branchId };
        var gateway = new PrescriptionGateway(new ServerMustNotBeCalled(), NewContext, session);

        var fits = await gateway.ValidateAsync(prescription,
            [new PrescriptionCartLineInput(product, 6m)], CancellationToken.None);
        Assert.True(fits.IsSuccess, fits.Error?.Message);
        Assert.True(fits.Value!.Ok);

        var over = await gateway.ValidateAsync(prescription,
            [new PrescriptionCartLineInput(product, 11m)], CancellationToken.None);
        Assert.False(over.IsSuccess);
        Assert.Equal("OVER_DISPENSED", over.Error?.Code);
        Assert.Contains("11", over.Error!.Message);
        Assert.Contains("10", over.Error!.Message);
    }

    [Fact]
    public async Task An_item_that_is_not_on_the_prescription_is_refused_by_name()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var prescribed = await ProductAsync(db, "On the prescription");
        var other = await ProductAsync(db, "Not on the prescription");
        var prescription = await PrescriptionAsync(db, branchId, "PENDING",
            DateOnly.FromDateTime(DateTime.Today).AddDays(20), (prescribed, 10m));

        var session = new SessionContext { BranchId = branchId };
        var gateway = new PrescriptionGateway(new ServerMustNotBeCalled(), NewContext, session);

        var refused = await gateway.ValidateAsync(prescription,
            [new PrescriptionCartLineInput(other, 1m)], CancellationToken.None);

        Assert.False(refused.IsSuccess);
        Assert.Equal("PRESCRIPTION_MISMATCH", refused.Error?.Code);
    }

    [Fact]
    public async Task An_expired_prescription_is_refused_before_anything_is_dispensed()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var product = await ProductAsync(db, "Expired prescription item");
        var yesterday = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);
        var prescription = await PrescriptionAsync(db, branchId, "PENDING", yesterday, (product, 10m));

        var session = new SessionContext { BranchId = branchId };
        var gateway = new PrescriptionGateway(new ServerMustNotBeCalled(), NewContext, session);

        var refused = await gateway.ValidateAsync(prescription,
            [new PrescriptionCartLineInput(product, 1m)], CancellationToken.None);

        Assert.False(refused.IsSuccess);
        Assert.Equal("PRESCRIPTION_EXPIRED", refused.Error?.Code);
    }

    [Fact]
    public async Task A_prescription_at_another_branch_is_not_found()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var product = await ProductAsync(db, "Other branch item");
        var prescription = await PrescriptionAsync(db, branchId, "PENDING",
            DateOnly.FromDateTime(DateTime.Today).AddDays(20), (product, 10m));

        // The session is on a branch that is not this one, so the prescription is not the till's to dispense.
        var session = new SessionContext { BranchId = Guid.NewGuid() };
        var gateway = new PrescriptionGateway(new ServerMustNotBeCalled(), NewContext, session);

        var refused = await gateway.ValidateAsync(prescription,
            [new PrescriptionCartLineInput(product, 1m)], CancellationToken.None);

        Assert.False(refused.IsSuccess);
        Assert.Equal("NOT_FOUND", refused.Error?.Code);
    }

    /// <summary>A client that fails the test if the pre-check reaches for a server that is not there.</summary>
    private sealed class ServerMustNotBeCalled : DemoApiClient
    {
        public override Task<ApiResult<PrescriptionCheckDto>> ValidatePrescriptionAsync(Guid prescriptionId,
            IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "The prescription pre-check went to the server, and there is no server here.");
    }
}
