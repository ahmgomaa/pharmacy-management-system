using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The first sign-in's password change, run in process. A seeded password that survives the first session is
/// a password every installer in the country shares, so the flag has to clear and the old password has to stop
/// working - proved against the users table, not against a screen's claim.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class PasswordChangeTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task A_seeded_password_is_replaced_and_the_old_one_stops_working()
    {
        await using var db = NewContext();
        var hasher = new Argon2idPasswordHasher();
        var change = new PasswordChange(db, hasher);

        var userId = Guid.NewGuid();
        var username = "first-login-" + Guid.NewGuid().ToString("N")[..6];
        var seededPassword = "Seeded#2026";
        var newPassword = "Chosen#2026";
        var hash = hasher.Hash(seededPassword);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active, must_change_password)
            VALUES ({userId}, {username}, {hash}, 'Seeded user', TRUE, TRUE)
            """);

        // The flag a first sign-in reads.
        Assert.True(await MustChangeAsync(db, userId));

        // A weak password is refused and changes nothing.
        var weak = await change.ChangeAsync(userId, seededPassword, "short");
        Assert.False(weak.Success);
        Assert.Equal("WEAK_PASSWORD", weak.ErrorCode);
        Assert.True(await MustChangeAsync(db, userId));

        // A wrong current password is refused too.
        var wrong = await change.ChangeAsync(userId, "NotMyPassword#1", newPassword);
        Assert.False(wrong.Success);
        Assert.Equal("INVALID_PASSWORD", wrong.ErrorCode);

        var changed = await change.ChangeAsync(userId, seededPassword, newPassword);
        Assert.True(changed.Success, changed.ErrorMessage);

        // The flag is gone, the seeded password no longer verifies, and the chosen one does.
        Assert.False(await MustChangeAsync(db, userId));
        var stored = await db.Database.SqlQuery<string>($"""
            SELECT password_hash AS "Value" FROM users WHERE id = {userId}
            """).SingleAsync();
        Assert.False(hasher.Verify(seededPassword, stored));
        Assert.True(hasher.Verify(newPassword, stored));
    }

    private static async Task<bool> MustChangeAsync(PmsDbContext db, Guid userId) =>
        await db.Database.SqlQuery<bool>($"""
            SELECT must_change_password AS "Value" FROM users WHERE id = {userId}
            """).SingleAsync();
}
