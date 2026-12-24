using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Prescriptions;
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
        var gateway = new PrescriptionGateway(() => new SqlPrescriptionStore(NewContext, session));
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
        var gateway = new PrescriptionGateway(() => new SqlPrescriptionStore(NewContext, session));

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
    [Fact]
    public async Task The_detail_pane_fills_from_the_terminal_and_not_from_a_server()
    {
        // The pane under the list used to be a server read, so on an installed machine the prescription showed
        // no lines at all while they sat in prescription_items.
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var (id, number, _) = await PrescriptionAsync(db, branchId);

        // Its own medicine, tagged per run: a fresh CI database has no active medicine to borrow, and a fixed
        // sku collides with the same test's earlier row. This test failed on CI for the first reason.
        var sku = "RXMED-" + Guid.NewGuid().ToString("N")[..8];
        var nameEn = "Prescription pane item " + sku;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, tax_rate_id, selling_price)
            SELECT {sku}, {nameEn}, 'صنف', (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 10
            """);
        var medicine = await db.Database.SqlQuery<MedicinePick>($"""
            SELECT m.id AS "Id", m.name_en AS "NameEn" FROM medicines m WHERE m.sku = {sku}
            """).SingleAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescription_items (id, prescription_id, medicine_id, prescribed_quantity, dispensed_quantity)
            VALUES ({Guid.NewGuid()}, {id}, {medicine.Id}, 10, 0)
            """);

        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { BranchId = branchId };
        // The demo client knows nothing about this prescription, so a line carrying this medicine can only have
        // come from the terminal's own tables.
        var gateway = new PrescriptionGateway(() => new SqlPrescriptionStore(NewContext, session));
        var viewModel = new PrescriptionsViewModel(new DemoApiClient(), loc, gateway);

        await viewModel.LoadAsync();
        viewModel.Selected = Assert.Single(viewModel.Prescriptions, row => row.Id == id);
        await viewModel.LoadItemsAsync();

        var line = Assert.Single(viewModel.Items);
        Assert.Equal(medicine.Id, line.MedicineId);
        Assert.Equal(medicine.NameEn, line.MedicineName);
        Assert.Equal(10m, line.PrescribedQuantity);
    }

    [Fact]
    public async Task A_prescription_is_written_into_the_terminal_and_the_dialog_saves_it_with_no_server()
    {
        // A pharmacist on an installed machine could read a prescription and could not enter one. This is the
        // write: the dialog's own save, through the gateway, into the terminal's tables.
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);

        var pharmacistId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({pharmacistId}, {"rx-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Prescription Pharmacist', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, pharmacistId, "prescriptions.manage", "prescriptions.view");

        var sku = "RXW-" + Guid.NewGuid().ToString("N")[..8];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, tax_rate_id, selling_price)
            SELECT {sku}, {"Written item " + sku}, 'صنف', (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 10
            """);
        var medicineId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        var session = new SessionContext { UserId = pharmacistId, BranchId = branchId };
        var gateway = new PrescriptionGateway(() => new SqlPrescriptionStore(NewContext, session));
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new PrescriptionEditViewModel(new DemoApiClient(), loc, gateway);
        viewModel.PatientName = "Written Patient";
        viewModel.PrescriberName = "Dr Written";
        viewModel.Items.Add(new PrescriptionLineEdit(medicineId, sku, "صنف", "Written item", "NONE", false)
        {
            Quantity = 3
        });

        Assert.True(await viewModel.SaveAsync(), viewModel.StatusMessage);

        // The row and its line are in the terminal's tables, numbered by the branch's own sequence.
        var saved = await db.Database.SqlQuery<WrittenRow>($"""
            SELECT p.prescription_number AS "Number", p.status AS "Status",
                   (SELECT count(*)::int FROM prescription_items pi WHERE pi.prescription_id = p.id) AS "Lines"
            FROM prescriptions p
            WHERE p.branch_id = {branchId} AND p.patient_name = 'Written Patient'
            ORDER BY p.created_at DESC LIMIT 1
            """).SingleAsync();
        Assert.StartsWith("RX-", saved.Number);
        Assert.Equal("PENDING", saved.Status);
        Assert.Equal(1, saved.Lines);
    }

    private sealed record WrittenRow(string Number, string Status, int Lines);

    [Fact]
    public async Task The_controlled_register_is_read_from_the_terminal_and_asks_for_its_permission()
    {
        // The register is a legal record and the screen that shows it is where a pharmacist answers an
        // inspection. It was a server read.
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);

        var pharmacistId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({pharmacistId}, {"reg-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Register Pharmacist', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, pharmacistId, "clinical.view_controlled");

        var allowed = new PrescriptionGateway(() => new SqlPrescriptionStore(NewContext, new SessionContext { UserId = pharmacistId, BranchId = branchId }));
        var read = await allowed.GetRegisterAsync(null, null, null, CancellationToken.None);
        Assert.True(read.IsSuccess, read.Error?.Message);

        var refusedId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({refusedId}, {"reg-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'No Register', TRUE)
            """);
        var refused = new PrescriptionGateway(() => new SqlPrescriptionStore(NewContext, new SessionContext { UserId = refusedId, BranchId = branchId }));
        var denied = await refused.GetRegisterAsync(null, null, null, CancellationToken.None);

        Assert.False(denied.IsSuccess);
        Assert.Equal(403, denied.StatusCode);
        Assert.Equal("NOT_ALLOWED", denied.Error?.Code);
        Assert.Contains("clinical.view_controlled", denied.Error!.Message);

        // The same account, let in once the grant is written: a guard that refuses everybody would pass the
        // refusal above and fail here, and the register is a record a pharmacist has to be able to read.
        await PermissionGrants.GrantAsync(db, refusedId, "clinical.view_controlled");
        var allowedNow = await refused.GetRegisterAsync(null, null, null, CancellationToken.None);
        Assert.True(allowedNow.IsSuccess, allowedNow.Error?.Message);
    }

    private sealed record MedicinePick(Guid Id, string NameEn);

    private sealed class ServerMustNotBeCalled : DemoApiClient
    {
        public override Task<ApiResult<IReadOnlyList<PrescriptionDto>>> GetPrescriptionsAsync(string? query,
            string? status, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The prescription search went to the server, and there is no server here.");
    }
}
