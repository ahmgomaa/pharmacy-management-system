using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.Infrastructure.Persistence;

public sealed record PasswordChangeResult(bool Success, string? ErrorCode = null, string? ErrorMessage = null,
    int StatusCode = 200)
{
    public static PasswordChangeResult Fail(string code, string message, int statusCode) =>
        new(false, code, message, statusCode);
}

/// <summary>
/// Changing a password against the database the terminal already holds, moved off AuthController.ChangePassword
/// so a first sign-in can be finished with no server in the path. The rules travel with it: the current
/// password has to be right, the new one has to be long enough, the must-change flag is cleared, and the
/// user's other sessions are revoked so a password change actually ends them.
/// </summary>
public sealed class PasswordChange(PmsDbContext db, Argon2idPasswordHasher hasher)
{
    /// <summary>The server's own minimum (AuthController.MinPasswordLength), kept the same here.</summary>
    public const int MinPasswordLength = 8;

    public async Task<PasswordChangeResult> ChangeAsync(Guid userId, string currentPassword, string newPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < MinPasswordLength)
        {
            return PasswordChangeResult.Fail("WEAK_PASSWORD",
                $"Password must be at least {MinPasswordLength} characters long.", 400);
        }

        var stored = await db.Database.SqlQuery<string>($"""
            SELECT password_hash AS "Value" FROM users WHERE id = {userId} AND deleted_at IS NULL
            """).FirstOrDefaultAsync(cancellationToken);
        if (stored is null)
        {
            return PasswordChangeResult.Fail("USER_NOT_FOUND", "User not found.", 404);
        }

        if (!hasher.Verify(currentPassword ?? string.Empty, stored))
        {
            return PasswordChangeResult.Fail("INVALID_PASSWORD", "Current password is incorrect.", 401);
        }

        var hash = hasher.Hash(newPassword);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE users SET password_hash = {hash}, must_change_password = FALSE, updated_at = NOW()
            WHERE id = {userId}
            """, cancellationToken);

        // A password change ends the sessions it was meant to end.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE user_sessions SET revoked_at = NOW(), revoked_reason = 'Password changed'
            WHERE user_id = {userId} AND revoked_at IS NULL
            """, cancellationToken);

        return new PasswordChangeResult(true);
    }
}
