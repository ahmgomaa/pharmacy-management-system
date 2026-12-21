using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Application.Modules.Identity;
using Pharmacy.Contracts.Common;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers.V1;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(
    LoginHandler loginHandler,
    PmsDbContext db,
    ICurrentRequestContext requestContext,
    IPasswordHasher passwordHasher,
    IAuditWriter auditWriter,
    IClock clock) : ControllerBase
{
    public const int MinPasswordLength = 8;

    [HttpPost("login")]
    [HttpPost("/auth/login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED", "Username and password are required."));
        }

        var workstation = Request.Headers.TryGetValue("X-Workstation", out var ws) ? ws.ToString() : null;
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();

        var result = await loginHandler.HandleAsync(request, cancellationToken, workstation, ipAddress);

        return result.Status switch
        {
            LoginStatus.Success => Ok(result.Response),
            LoginStatus.Locked => StatusCode(StatusCodes.Status423Locked,
                ApiError.For("ACCOUNT_LOCKED", "Too many failed sign-in attempts. Try again in a few minutes.")),
            LoginStatus.Disabled => StatusCode(StatusCodes.Status403Forbidden,
                ApiError.For("ACCOUNT_DISABLED", "This account is disabled.")),
            _ => Unauthorized(ApiError.For("INVALID_CREDENTIALS", "Invalid username or password."))
        };
    }

    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (requestContext.SessionId is null || requestContext.UserId is null)
        {
            return Unauthorized(ApiError.For("UNAUTHENTICATED", "No active session."));
        }

        var session = await db.UserSessions.SingleOrDefaultAsync(x => x.Id == requestContext.SessionId.Value, cancellationToken);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requestContext.UserId.Value, cancellationToken);

        if (session is not null && session.RevokedAt is null)
        {
            session.RevokedAt = clock.UtcNow;
            session.RevokedReason = "User logout";
        }

        db.LoginEvents.Add(new LoginEvent
        {
            UserId = requestContext.UserId,
            UsernameAttempted = user?.Username ?? string.Empty,
            Workstation = requestContext.Workstation,
            Result = "LOGOUT",
            Reason = "User logout",
            OccurredAt = clock.UtcNow
        });

        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpGet("sessions")]
    [Authorize]
    public async Task<IActionResult> ListSessions([FromQuery] bool all = false, CancellationToken cancellationToken = default)
    {
        if (requestContext.UserId is null)
        {
            return Unauthorized(ApiError.For("UNAUTHENTICATED", "No active session."));
        }

        var canManageAll = requestContext.HasPermission("users.manage");
        var now = clock.UtcNow;

        var query = db.UserSessions.AsNoTracking()
            .Where(x => x.RevokedAt == null && x.ExpiresAt > now);

        if (!(all && canManageAll))
        {
            query = query.Where(x => x.UserId == requestContext.UserId.Value);
        }

        var sessions = await query
            .OrderByDescending(x => x.LastSeenAt)
            .Select(x => new SessionDto(
                x.Id,
                x.UserId,
                x.TokenType,
                x.Workstation,
                x.DeviceName,
                x.IpAddress,
                x.StartedAt,
                x.LastSeenAt,
                x.ExpiresAt,
                x.Id == requestContext.SessionId))
            .ToListAsync(cancellationToken);

        return Ok(sessions);
    }

    [HttpDelete("sessions/{id:guid}")]
    [Authorize]
    public async Task<IActionResult> RevokeSession(Guid id, CancellationToken cancellationToken)
    {
        var session = await db.UserSessions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (session is null)
        {
            return NotFound(ApiError.For("SESSION_NOT_FOUND", "Session not found."));
        }

        if (session.UserId != requestContext.UserId && !requestContext.HasPermission("users.manage"))
        {
            return StatusCode(StatusCodes.Status403Forbidden,
                ApiError.For("FORBIDDEN", "You can only revoke your own sessions."));
        }

        if (session.RevokedAt is null)
        {
            session.RevokedAt = clock.UtcNow;
            session.RevokedReason = session.UserId == requestContext.UserId ? "Revoked by user" : "Revoked by administrator";
            await auditWriter.WriteAsync("SESSION_REVOKED", "user_sessions", session.Id, newValues: new { session.UserId, session.RevokedReason }, cancellationToken: cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        return NoContent();
    }

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null)
        {
            return Unauthorized(ApiError.For("UNAUTHENTICATED", "No active session."));
        }

        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < MinPasswordLength)
        {
            return BadRequest(ApiError.For(
                "WEAK_PASSWORD",
                $"Password must be at least {MinPasswordLength} characters long.",
                $"يجب أن تتكون كلمة المرور من {MinPasswordLength} أحرف على الأقل."));
        }

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == requestContext.UserId.Value && x.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return NotFound(ApiError.For("USER_NOT_FOUND", "User not found."));
        }

        if (!passwordHasher.Verify(request.CurrentPassword, user.PasswordHash))
        {
            return Unauthorized(ApiError.For("INVALID_PASSWORD", "Current password is incorrect."));
        }

        var now = clock.UtcNow;
        user.PasswordHash = passwordHasher.Hash(request.NewPassword);
        user.MustChangePassword = false;
        user.RowVersion++;
        user.UpdatedAt = now;

        // Revoke all other active sessions for this user.
        var otherSessions = await db.UserSessions
            .Where(x => x.UserId == user.Id && x.Id != requestContext.SessionId && x.RevokedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var other in otherSessions)
        {
            other.RevokedAt = now;
            other.RevokedReason = "Password changed";
        }

        await auditWriter.WriteAsync("PASSWORD_CHANGED", "users", user.Id, newValues: new { revokedOtherSessions = otherSessions.Count }, cancellationToken: cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return NoContent();
    }
}
