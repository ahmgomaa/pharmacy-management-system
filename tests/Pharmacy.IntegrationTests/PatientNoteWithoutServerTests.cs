using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The note the pharmacy keeps by hand against a patient, written into the terminal's own table. The server's
/// endpoint carried prescriptions.manage and a 2000-character limit; both live in the gateway now, and this test
/// holds the refusal, the limit and the round trip through the card.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class PatientNoteWithoutServerTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").FirstAsync();

    private static async Task<(Guid Id, string Patient)> PatientAsync(PmsDbContext db, Guid branchId)
    {
        var patient = "Note Patient " + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prescriptions (id, prescription_number, branch_id, patient_name, prescriber_name,
                                       issue_date, valid_until, refills_allowed, refills_used, status)
            VALUES ({Guid.NewGuid()}, {"RX-" + Guid.NewGuid().ToString("N")[..10]}, {branchId}, {patient},
                    'Dr Note', CURRENT_DATE, CURRENT_DATE + 30, 1, 0, 'PENDING')
            """);
        return (Guid.NewGuid(), patient);
    }

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"note-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Note Writer', TRUE)
            """);
        return id;
    }

    [Fact]
    public async Task The_note_is_refused_without_prescriptions_manage_and_saved_once_it_is_granted()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var (_, patient) = await PatientAsync(db, branchId);
        var key = "name:" + patient.ToLowerInvariant();

        var userId = await NewUserAsync(db);
        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var gateway = new PatientsGateway(() => new SqlPatientsStore(NewContext, session));

        var refused = await gateway.SaveNoteAsync(key, "Allergic to penicillin", CancellationToken.None);
        Assert.False(refused.IsSuccess);
        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("NOT_ALLOWED", refused.Error?.Code);
        Assert.Equal(0, await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM patient_notes WHERE patient_key = {key}").SingleAsync());

        await PermissionGrants.GrantAsync(db, userId, "prescriptions.manage");

        var tooLong = await gateway.SaveNoteAsync(key, new string('x', 2001), CancellationToken.None);
        Assert.False(tooLong.IsSuccess);
        Assert.Equal("INVALID_REQUEST", tooLong.Error?.Code);

        var saved = await gateway.SaveNoteAsync(key, "Allergic to penicillin", CancellationToken.None);
        Assert.True(saved.IsSuccess, saved.Error?.Message);

        // The card is prescriptions.view's read, a different permission from writing the note; the note is
        // written by an account that may not read the card, which is the case this test just proved.
        await PermissionGrants.GrantAsync(db, userId, "prescriptions.view");
        var card = await gateway.GetCardAsync(key, CancellationToken.None);
        Assert.True(card.IsSuccess, card.Error?.Message);
        Assert.Equal("Allergic to penicillin", card.Value!.Patient.Note);
    }
}
