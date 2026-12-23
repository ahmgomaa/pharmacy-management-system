using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Finding a prescription with no server. A pharmacy that cannot check a prescription at the counter is not a
/// pharmacy, so the search reads the terminal's own database.
/// </summary>
public sealed class PrescriptionSearchTests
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

    private static async Task<(Guid Id, string Number, string Patient)> PrescriptionAsync(PmsDbContext db, Guid branchId)
    {
        var id = Guid.NewGuid();
        var number = "RX-" + Guid.NewGuid().ToString("N")[..10];
        var patient = "Patient " + number[3..7];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescriptions (id, prescription_number, branch_id, patient_name, prescriber_name,
                                       issue_date, valid_until, refills_allowed, refills_used, status)
            VALUES ({id}, {number}, {branchId}, {patient}, 'Dr Hana', CURRENT_DATE, CURRENT_DATE + 30, 1, 0, 'PENDING')
            """);
        return (id, number, patient);
    }

    [Fact]
    public async Task The_till_finds_the_prescription_in_its_own_database()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var (_, number, patient) = await PrescriptionAsync(db, branchId);

        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { BranchId = branchId };
        var gateway = new PrescriptionGateway(new ServerMustNotBeCalled(), NewContext, session);
        var sale = new SaleViewModel(new ServerMustNotBeCalled(), loc, "Cashier");
        sale.AttachPrescriptionGateway(gateway);

        var found = await gateway.SearchAsync(number, null, 20, CancellationToken.None);
        Assert.True(found.IsSuccess, found.Error?.Message);
        var match = Assert.Single(found.Value!);
        Assert.Equal(number, match.PrescriptionNumber);
        Assert.Equal(patient, match.PatientName);
        Assert.True(match.IsDispensable);

        // The same search by the patient's name, which is how a pharmacist usually has it.
        var byPatient = await gateway.SearchAsync(patient, null, 20, CancellationToken.None);
        Assert.Contains(byPatient.Value!, row => row.PrescriptionNumber == number);
    }

    [Fact]
    public async Task A_status_filter_is_applied_and_a_number_that_does_not_exist_returns_nothing()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var (id, number, _) = await PrescriptionAsync(db, branchId);

        var session = new SessionContext { BranchId = branchId };
        var gateway = new PrescriptionGateway(new ServerMustNotBeCalled(), NewContext, session);

        var pending = await gateway.SearchAsync(number, "PENDING", 20, CancellationToken.None);
        Assert.Single(pending.Value!);

        var dispensed = await gateway.SearchAsync(number, "DISPENSED", 20, CancellationToken.None);
        Assert.Empty(dispensed.Value!);

        var missing = await gateway.SearchAsync("RX-NOT-A-REAL-NUMBER-" + Guid.NewGuid().ToString("N")[..6], null, 20,
            CancellationToken.None);
        Assert.Empty(missing.Value!);

        // And the row is still there: a search that finds nothing changed nothing.
        var count = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM prescriptions WHERE id = {id}
            """).SingleAsync();
        Assert.Equal(1, count);
    }

    /// <summary>A client that fails the test if the search reaches for a server that is not there.</summary>
    private sealed class ServerMustNotBeCalled : DemoApiClient
    {
        public override Task<ApiResult<IReadOnlyList<PrescriptionDto>>> GetPrescriptionsAsync(string? query,
            string? status, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The prescription search went to the server, and there is no server here.");
    }
}
