using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The two prescription permissions proved against the roles table: entering a prescription needs
/// prescriptions.manage and dispensing one needs prescriptions.validate, and a user holding one is refused the
/// other. The second half matters as much: a pharmacist holding the grant writes the prescription normally.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class PrescriptionPermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task Entering_a_prescription_needs_prescriptions_manage()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);

        var nurse = await NewUserAsync(db);
        var refused = await Gateway(seed, nurse).CreateAsync(Write(await ProductOfBatchAsync(db, seed.BatchId)), CancellationToken.None);

        Assert.False(refused.IsSuccess);
        Assert.Equal(403, refused.StatusCode);
        Assert.Contains("prescriptions.manage", refused.Error!.Message);

        await PermissionGrants.GrantAsync(db, nurse, "prescriptions.manage");
        var written = await Gateway(seed, nurse).CreateAsync(Write(await ProductOfBatchAsync(db, seed.BatchId)), CancellationToken.None);

        // The message carries the database's own words when the write is refused before it commits, so a red
        // here says what went wrong rather than that the outcome is unknown.
        Assert.True(written.IsSuccess, written.Error?.Code + ": " + written.Error?.Message);
    }

    [Fact]
    public async Task Dispensing_a_prescription_needs_prescriptions_validate()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var pharmacist = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, pharmacist, "prescriptions.manage");
        var entered = await Gateway(seed, pharmacist).CreateAsync(Write(await ProductOfBatchAsync(db, seed.BatchId)), CancellationToken.None);
        Assert.True(entered.IsSuccess, entered.Error?.Code + ": " + entered.Error?.Message);
        var prescriptionId = entered.Value!.Header.Id;

        // The sale the dispense is recorded against.
        var sale = await new EfSaleWriteRepository(db).CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId,
            seed.UserId, [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)], [new SaleWritePayment("CASH", 57m)]));
        Assert.True(sale.Success, sale.ErrorMessage);

        // The same user, without prescriptions.validate, is refused the dispense.
        var refused = await Gateway(seed, pharmacist).DispenseAsync(prescriptionId, sale.SaleId,
            CancellationToken.None);
        Assert.False(refused.IsSuccess);
        Assert.Equal(403, refused.StatusCode);
        Assert.Contains("prescriptions.validate", refused.Error!.Message);

        await PermissionGrants.GrantAsync(db, pharmacist, "prescriptions.validate");
        var dispensed = await Gateway(seed, pharmacist).DispenseAsync(prescriptionId, sale.SaleId,
            CancellationToken.None);
        Assert.True(dispensed.IsSuccess, dispensed.Error?.Message);
    }

    private static PrescriptionWrite Write(Guid productId) => new(null, "Permission patient",
        "Dr Permission", "LIC-1", Pharmacy.Domain.Rules.CairoTime.Today, Pharmacy.Domain.Rules.CairoTime.Today.AddDays(30),
        0, [new PrescriptionItemWrite(productId, 1m, null, null, null, null)]);

    private static Task<Guid> ProductOfBatchAsync(PmsDbContext db, Guid batchId) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT medicine_id AS "Value" FROM batches WHERE id = {batchId}
            """).SingleAsync();

    private static PrescriptionGateway Gateway(SaleSeed.Seed seed, Guid userId) =>
        new(() => new SqlPrescriptionStore(NewContext,
            new SessionContext { UserId = userId, BranchId = seed.BranchId }));

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"rx-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Prescription user', TRUE)
            """);
        return id;
    }
}
